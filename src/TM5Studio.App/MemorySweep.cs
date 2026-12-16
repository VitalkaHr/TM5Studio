using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Studio;

internal sealed record SweepDiagnostics(int? BackgroundPermille, double ShortestMs, bool Adaptive = true)
{
    internal const int TargetMs = 12;
    internal bool Valid => (BackgroundPermille is null or >= 0 and <= 1000)
        && ShortestMs > 0 && double.IsFinite(ShortestMs);
    internal bool Short => ShortestMs < TargetMs / 2;
    internal bool Busy => BackgroundPermille >= 200;
}

internal sealed record SweepPoint(int KiB, double Ns, double Read, double Write, double Copy, int Noise = 0, SweepDiagnostics? Diagnostics = null)
{
    internal static string Size(int kib) => kib < 1024 ? $"{kib} КиБ" : $"{kib / 1024.0:G4} МиБ";
    internal string Quality(bool pinned)
    {
        if (Diagnostics is not { } d) return "—";
        if (d.Busy || System.Numerics.BitOperations.PopCount((uint)Noise) >= 2) return "Низкая";
        if (Noise != 0 || !pinned || d.Short || d.BackgroundPermille == null) return "Средняя";
        return "Высокая";
    }

    internal string Details(bool pinned)
    {
        if (Diagnostics is not { } d) return "В старой серии нет оценки условий.";
        string cpu = d.BackgroundPermille is int bg ? $"{bg / 10.0:F1} %" : "нет данных";
        return $"Фон ЦП ≈ {cpu} · минимальная медиана {d.ShortestMs:F2} мс\n" +
            $"Операций с разбросом >20 % — {System.Numerics.BitOperations.PopCount((uint)Noise)} из 4" +
            (pinned ? "" : "\nБез привязки к ядру") +
            (d.Short ? "\nКороткий замер (<6 мс)" : "") + (d.Busy ? "\nВысокий фон (≥20 %)" : "");
    }

    internal bool Valid => Diagnostics?.Valid != false && Ns > 0 && Read > 0 && Write > 0 && Copy > 0 && double.IsFinite(Ns + Read + Write + Copy);
}

internal sealed record SweepResult(DateTimeOffset Started, int Limit, bool Pinned, int L1, int L2, int L3,
    SweepPoint[] Points, int Threads = 1, int Repeats = 3, RamTimings? Timings = null)
{
    [JsonIgnore] public string Summary => $"{Started.LocalDateTime:dd.MM.yyyy HH:mm:ss}   ·   до {Limit} МиБ   ·   {Threads} пот." +
        (Points.FirstOrDefault()?.Diagnostics?.Adaptive switch { true => " · адапт.", false => " · фикс.", _ => "" });
    internal static int Count(int limit) => limit is 1 or 8 or 64 or 256 ? 9 + (int)Math.Log2(limit) : 0;
    internal bool Valid => Threads is >= 1 and <= 16 && Repeats is 3 or 5 && Timings?.Valid != false
        && Count(Limit) > 0 && Points?.Length == Count(Limit)
        && Points.Select((p, i) => p?.KiB == (4 << i) && p.Valid && p.Diagnostics?.Adaptive == Points[0].Diagnostics?.Adaptive && p.Noise is >= 0 and <= 15).All(ok => ok);

    internal void Save(string folder)
    {
        if (!Valid) throw new InvalidDataException("Серия измерений не завершена.");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{Started.UtcTicks:D19}-{Guid.NewGuid():N}.json");
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this));
        File.Move(path + ".tmp", path);
    }

    internal static IEnumerable<SweepResult> Recent(string folder)
    {
        if (!Directory.Exists(folder)) yield break;
        foreach (var path in Directory.EnumerateFiles(folder, "*.json").OrderDescending().Take(100))
        {
            SweepResult? item;
            try
            {
                if (new FileInfo(path).Length > 65536) continue;
                item = JsonSerializer.Deserialize<SweepResult>(File.ReadAllText(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                continue;
            }
            if (item?.Valid == true) yield return item;
        }
    }
}

internal sealed class MemorySweep(int limit, int threads = 1, RamTimings? timings = null)
{
    readonly DateTimeOffset started = DateTimeOffset.Now;
    readonly List<SweepPoint> samples = [];
    long hz;
    int l1, l2, l3;
    bool pinned, done, invalid, extended, diagnostic, adaptive;
    internal IReadOnlyList<SweepPoint> Samples => samples;
    long Payload(int kib)
    {
        int minimum = extended ? (threads > 1 && kib <= 1024 ? 256 : 64) : 32;
        return Math.Max(minimum * 1048576L, kib * 1024L);
    }
    internal SweepResult Snapshot() => new(started, limit, pinned, l1, l2, l3, samples.ToArray(), threads, extended ? 5 : 3, timings);

    internal void Accept(string line)
    {
        if (invalid) return;
        if (done) { invalid = true; return; }
        var parts = line.Split(' ');
        if (hz == 0 && parts is ["sweep", var frequency, "0" or "1", var a, var b, var c, ..]
            && ((parts.Length == 6 && threads == 1) ||
                ((parts.Length == 8 || (parts.Length == 9 && parts[8] is "12" or "0")) && parts[6] == threads.ToString() && parts[7] == "5"))
            && long.TryParse(frequency, out hz) && hz > 0 && int.TryParse(a, out l1) && l1 >= 0
            && int.TryParse(b, out l2) && l2 >= 0 && int.TryParse(c, out l3) && l3 >= 0)
        {
            extended = parts.Length >= 8;
            diagnostic = parts.Length == 9;
            adaptive = diagnostic && parts[8] == "12";
            pinned = parts[2] == "1";
            return;
        }
        if (line == "done") { done = true; return; }
        if (diagnostic)
        {
            if (!AcceptDiagnostic(parts)) invalid = true;
            return;
        }
        if (hz > 0 && samples.Count < SweepResult.Count(limit) &&
            parts is ["point", var size, var count, var delay, var bytes, var rd, var wr, var cp, var flags] &&
            int.TryParse(flags, out int noise) && noise is >= 0 and <= 15 &&
            int.TryParse(size, out int kib) && kib == (4 << samples.Count) &&
            long.TryParse(count, out long hops) && hops == Math.Max(extended ? 524288 : 262144, kib * 16) &&
            long.TryParse(delay, out long latency) && latency > 0 &&
            long.TryParse(bytes, out long volume) && volume == Payload(kib) &&
            long.TryParse(rd, out long read) && read > 0 && long.TryParse(wr, out long write) && write > 0 &&
            long.TryParse(cp, out long copy) && copy > 0)
        {
            double scale = volume / 1048576.0 * hz;
            samples.Add(new(kib, latency * 1e9 / hz / hops, scale / read, scale / write, scale / copy, noise));
            return;
        }
        invalid = true;
    }

    bool AcceptDiagnostic(string[] parts)
    {
        if (parts.Length != 12 || parts[0] != "point" || samples.Count >= SweepResult.Count(limit)) return false;
        Span<long> n = stackalloc long[12];
        for (int i = 1; i < parts.Length; ++i)
            if (!long.TryParse(parts[i], out n[i]) || n[i] < 0) return false;
        int kib = 4 << samples.Count;
        long minVolume = adaptive ? Math.Max(64 * 1048576, kib * 1024) : Payload(kib);
        bool Multiple(long value, long unit) => !adaptive ? value == unit : value >= unit && value <= 32 * unit && value % unit == 0;
        if (n[1] != kib || !Multiple(n[2], Math.Max(524288, kib * 16)) ||
            !Multiple(n[4], minVolume) || !Multiple(n[9], minVolume) || !Multiple(n[10], minVolume) ||
            n[8] > 15 || n[11] > 1001) return false;
        long shortest = Math.Min(Math.Min(n[3], n[5]), Math.Min(n[6], n[7]));
        if (shortest == 0) return false;
        double Rate(long bytes, long ticks) => bytes / 1048576.0 * hz / ticks;
        samples.Add(new(kib, n[3] * 1e9 / hz / n[2], Rate(n[4], n[5]), Rate(n[9], n[6]), Rate(n[10], n[7]),
            (int)n[8], new(n[11] == 1001 ? null : (int)n[11], shortest * 1000.0 / hz, adaptive)));
        return true;
    }

    internal bool Complete => !invalid && done && Snapshot().Valid;
}
