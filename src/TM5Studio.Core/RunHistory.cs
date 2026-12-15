using System.Text.Json;

namespace Studio;

public sealed record RunPoint(double Second, double? CpuCelsius, double? RamPercent);

public sealed record RunRecord(Guid Id, DateTimeOffset Started, string Profile, double DurationSeconds, Result Result,
    double? MaxCpuCelsius, double? MaxRamPercent, double SampleIntervalSeconds, RunPoint[] Samples);

public sealed class RunCapture(Guid id, DateTimeOffset started, string profile)
{
    public const int SampleLimit = 3600;
    readonly List<RunPoint> samples = [];
    double interval = 1;
    public double? MaxCpuCelsius { get; private set; }
    public double? MaxRamPercent { get; private set; }

    public void ObserveTemperature(double? temperature)
    {
        if (temperature is double cpu and > 0 and < 150) MaxCpuCelsius = Math.Max(MaxCpuCelsius ?? cpu, cpu);
    }

    public void Observe(double second, double? temperature, double? ramPercent)
    {
        if (!double.IsFinite(second) || second < 0) return;
        if (temperature is not (> 0 and < 150)) temperature = null;
        if (ramPercent is not (>= 0 and <= 100)) ramPercent = null;
        ObserveTemperature(temperature);
        if (ramPercent is double ram) MaxRamPercent = Math.Max(MaxRamPercent ?? ram, ram);
        if (samples.Count > 0 && second - samples[^1].Second < interval - 0.1) return;
        if (samples.Count >= SampleLimit)
        {
            for (int i = 1; i < samples.Count / 2; i++) samples[i] = samples[i * 2];
            samples.RemoveRange(SampleLimit / 2, SampleLimit / 2);
            interval *= 2;
            if (second - samples[^1].Second < interval - 0.1) return;
        }
        samples.Add(new(second, temperature, ramPercent));
    }

    public RunRecord Finish(double duration, Result result) =>
        new(id, started, profile, duration, result, MaxCpuCelsius, MaxRamPercent, interval, samples.ToArray());
}

public static class RunHistory
{
    const string FileName = "telemetry.json";

    public static void Save(string folder, RunRecord run)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, FileName);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(run));
        File.Move(temp, path, overwrite: true);
    }

    public static IReadOnlyList<RunRecord> Load(string runsFolder)
    {
        if (!Directory.Exists(runsFolder)) return [];
        List<RunRecord> runs = [];
        foreach (var folder in Directory.EnumerateDirectories(runsFolder))
        {
            if (!Guid.TryParseExact(Path.GetFileName(folder), "N", out var id)) continue;
            try
            {
                var path = Path.Combine(folder, FileName);
                if (!File.Exists(path) || new FileInfo(path).Length > 1024 * 1024) continue;
                using var input = File.OpenRead(path);
                if (JsonSerializer.Deserialize<RunRecord>(input) is { } run && run.Id == id &&
                    run.Samples is { Length: <= RunCapture.SampleLimit } && run.Samples.All(p => p != null) &&
                    run.Profile != null && run.SampleIntervalSeconds >= 1 && run.DurationSeconds >= 0)
                    runs.Add(run);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            { /* An incomplete or older run does not hide the rest of the history. */ }
        }
        return runs.OrderByDescending(r => r.Started).ToArray();
    }
}
