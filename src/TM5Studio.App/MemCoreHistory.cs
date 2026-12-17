using System.IO;
using System.Text.Json;

namespace Studio;

internal sealed record MemCoreEntry(DateTimeOffset Started, long ElapsedMs,
    string Requested, int Passes, string Configuration, string Speed,
    int Percent, string Title, string Detail, string? Profile = null,
    RatePoint[]? Rates = null, HeatPoint[]? Heat = null, int? AlgorithmCount = null,
    MemCorePerformance? Performance = null, BufferAllocation[]? Buffers = null, PhysicalCoverage? Coverage = null,
    int StopAfter = 0, bool AutoStopped = false, BufferFault? Fault = null)
{
    internal bool HasMap => Coverage?.HasMap == true || Fault?.Valid == true;
    public string Summary => $"{Started.LocalDateTime:dd.MM.yyyy HH:mm:ss}   ·   {Profile}   ·   {Title}   ·   {Percent}%";
    string Work => Performance?.Teams is { } teams ? $"{teams.Length * MemCoreBenchmark.Rounds} замеров" :
        Profile == "Бенчмарк" ? "серия прервана" :
        AutoStopped && Coverage is { Valid: true } c ? $"{c.UniqueByPass.Length} из {Passes} прох." : $"{Passes} прох.";
    public string Description => $"{Profile ?? "alpha.2"} · {Configuration} · {Work} · {ElapsedMs / 1000.0:F2} с\n{Speed}\n" +
        (Coverage == null ? "" : Coverage.Description + "\n") +
        (StopAfter > 0 ? $"Автоостановка после проходов без прироста подряд — {StopAfter}. " : "") +
        (AlgorithmCount is int count ? $"Алгоритмов в плане — {count}. " : "") + Detail +
        (Buffers is { Length: > 0 and <= 20 } && Buffers.All(b => b != null)
            ? "\nБуфер / резерв, МиБ · " + string.Join(" · ", Buffers.Select(b => $"{b.Pass}) {b.MiB} / {b.Reserve}")) : "");
}

internal sealed class MemCoreHistory(string folder)
{
    // One file per attempt. A disconnected drive cannot truncate earlier results.
    internal void Save(MemCoreEntry entry)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{entry.Started.UtcTicks:D19}-{Guid.NewGuid():N}.json");
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(entry));
        File.Move(tmp, path);
    }

    internal IEnumerable<MemCoreEntry> Recent()
    {
        if (!Directory.Exists(folder)) yield break;
        foreach (var path in Directory.EnumerateFiles(folder, "*.json").OrderDescending().Take(100))
        {
            MemCoreEntry? entry;
            try
            {
                if (new FileInfo(path).Length > 65536) continue;
                entry = JsonSerializer.Deserialize<MemCoreEntry>(File.ReadAllText(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                continue;
            }
            if (entry is { Title.Length: > 0, Percent: >= 0 and <= 100 }) yield return entry;
        }
    }
}
