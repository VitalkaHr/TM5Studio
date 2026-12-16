using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Studio;

internal sealed record SweepPoint(int KiB, double Ns, double Read, double Write, double Copy, int Noise = 0)
{
    internal static string Size(int kib) => kib < 1024 ? $"{kib} КиБ" : $"{kib / 1024.0:G4} МиБ";
    internal bool Valid => Ns > 0 && Read > 0 && Write > 0 && Copy > 0 && double.IsFinite(Ns + Read + Write + Copy);
}

internal sealed record SweepResult(DateTimeOffset Started, int Limit, bool Pinned, int L1, int L2, int L3,
    SweepPoint[] Points, int Threads = 1, int Repeats = 3, RamTimings? Timings = null)
{
    [JsonIgnore] public string Summary => $"{Started.LocalDateTime:dd.MM.yyyy HH:mm:ss}   ·   до {Limit} МиБ   ·   {Threads} пот.";
    internal static int Count(int limit) => limit is 1 or 8 or 64 or 256 ? 9 + (int)Math.Log2(limit) : 0;
    internal bool Valid => Threads is >= 1 and <= 16 && Repeats is 3 or 5 && Timings?.Valid != false
        && Count(Limit) > 0 && Points?.Length == Count(Limit)
        && Points.Select((p, i) => p?.KiB == (4 << i) && p.Valid && p.Noise is >= 0 and <= 15).All(ok => ok);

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
    bool pinned, done, invalid, extended;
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
                (parts.Length == 8 && parts[6] == threads.ToString() && parts[7] == "5"))
            && long.TryParse(frequency, out hz) && hz > 0 && int.TryParse(a, out l1) && l1 >= 0
            && int.TryParse(b, out l2) && l2 >= 0 && int.TryParse(c, out l3) && l3 >= 0)
        {
            extended = parts.Length == 8;
            pinned = parts[2] == "1";
            return;
        }
        if (line == "done") { done = true; return; }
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

    internal bool Complete => !invalid && done && Snapshot().Valid;
}
