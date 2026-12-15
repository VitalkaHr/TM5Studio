using System.Text.Json;

namespace Studio;

public sealed record RunPoint(double Second, double? CpuCelsius, double? RamPercent);

public sealed record RunRecord(Guid Id, DateTimeOffset Started, string Profile, double DurationSeconds, Result Result,
    double? MaxCpuCelsius, double? MaxRamPercent, double SampleIntervalSeconds, RunPoint[] Samples)
{
    public string? ComputerName { get; init; }
    public RunSetup? Setup { get; init; }
    public ErrorTrace? Diagnostics { get; init; }
}

public sealed class RunCapture(Guid id, DateTimeOffset started, string profile)
{
    public string? ComputerName { get; init; }
    public RunSetup? Setup { get; set; }
    public ErrorTracker Errors { get; } = new();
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
        if (!double.IsFinite(second) || second < 0 || (samples.Count > 0 && second < samples[^1].Second)) return;
        if (temperature is not (> 0 and < 150)) temperature = null;
        if (ramPercent is not (>= 0 and <= 100)) ramPercent = null;
        ObserveTemperature(temperature);
        if (ramPercent is double ram) MaxRamPercent = Math.Max(MaxRamPercent ?? ram, ram);
        samples.Add(new(second, temperature, ramPercent));
        if (samples.Count > SampleLimit) Compact();
    }

    // Retain original timestamps and independent extrema for both series.
    void Compact()
    {
        var source = samples.ToArray();
        // Try the previous bucket width first as only the latest data is unsummarized.
        while (true)
        {
            samples.Clear();
            foreach (var group in source.GroupBy(p => Math.Floor(p.Second / interval)))
            {
                var cpu = group.Where(p => p.CpuCelsius.HasValue);
                var ram = group.Where(p => p.RamPercent.HasValue);
                RunPoint?[] points = [group.First(), group.Last(),
                    cpu.MinBy(p => p.CpuCelsius), cpu.MaxBy(p => p.CpuCelsius),
                    ram.MinBy(p => p.RamPercent), ram.MaxBy(p => p.RamPercent),
                    group.FirstOrDefault(p => p.CpuCelsius == null),
                    group.FirstOrDefault(p => p.RamPercent == null)];
                samples.AddRange(points.OfType<RunPoint>().Distinct().OrderBy(p => p.Second));
            }
            if (samples.Count <= SampleLimit * 3 / 4) return;
            interval *= 2;
        }
    }

    public RunRecord Finish(double duration, Result result) =>
        new(id, started, profile, duration, result, MaxCpuCelsius, MaxRamPercent, interval, samples.ToArray()) { Diagnostics = Errors.Snapshot(), Setup = this.Setup, ComputerName = this.ComputerName };
}

public static class RunHistory
{
    const string FileName = "telemetry.json";

    public static void Save(string folder, RunRecord run)
    {
        Directory.CreateDirectory(folder);
        Write(Path.Combine(folder, FileName), run);
    }

    internal static void Write(string path, RunRecord run)
    {
        var temp = path + ".tmp";
        using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(output, run);
            output.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }

    static bool Valid(RunRecord run)
    {
        if (run.Samples is not { Length: > 0 and <= RunCapture.SampleLimit } ||
            string.IsNullOrWhiteSpace(run.Profile) || run.Started == default || !Enum.IsDefined(run.Result) ||
            !double.IsFinite(run.SampleIntervalSeconds) || run.SampleIntervalSeconds < 1 ||
            !double.IsFinite(run.DurationSeconds) || run.DurationSeconds < 0 ||
            run.DurationSeconds > TimeSpan.FromDays(365).TotalSeconds ||
            run.MaxCpuCelsius is not (null or > 0 and < 150) ||
            run.MaxRamPercent is not (null or >= 0 and <= 100)) return false;
        double previous = 0;
        foreach (var point in run.Samples)
        {
            if (point == null || !double.IsFinite(point.Second) || point.Second < previous ||
                point.Second > run.DurationSeconds ||
                point.CpuCelsius is double cpu && !(cpu > 0 && cpu <= run.MaxCpuCelsius) ||
                point.RamPercent is double ram && !(ram >= 0 && ram <= run.MaxRamPercent)) return false;
            previous = point.Second;
        }
        if (run.ComputerName != null && !ComputerProfile.Valid(run.ComputerName)) return false;
        if (run.Setup is { } setup && (setup.Target < 0 || setup.Threads is < 0 or > 64 ||
            setup.Limit is < 0 or >= 150 || setup.Actual <= 0 || !Enum.IsDefined(setup.Reason))) return false;
        return run.Diagnostics?.Valid(run.DurationSeconds) ?? true;
    }

    public static IReadOnlyList<RunRecord> Load(string runsFolder) => Load(runsFolder, CancellationToken.None);

    public static IReadOnlyList<RunRecord> Load(string runsFolder, CancellationToken token)
    {
        if (!Directory.Exists(runsFolder)) return [];
        List<RunRecord> runs = [];
        foreach (var folder in Directory.EnumerateDirectories(runsFolder))
        {
            token.ThrowIfCancellationRequested();
            if (!Guid.TryParseExact(Path.GetFileName(folder), "N", out var id)) continue;
            try
            {
                var path = Path.Combine(folder, FileName);
                bool pending = !File.Exists(path);
                if (pending) path = Path.Combine(folder, RunCheckpoint.Pending);
                if (!File.Exists(path) || new FileInfo(path).Length > 1024 * 1024) continue;
                // The writer holds this file exclusively. A crash releases the handle.
                using var lease = pending ? File.Open(Path.Combine(folder, RunCheckpoint.Marker),
                    FileMode.Open, FileAccess.Read, FileShare.Read) : null;
                if (pending && File.Exists(Path.Combine(folder, FileName))) continue;
                using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                if (JsonSerializer.Deserialize<RunRecord>(input) is { } run && run.Id == id && Valid(run))
                {
                    if (!pending) runs.Add(run);
                    else if (run.Result == Result.Running) runs.Add(run with { Result = Result.Interrupted });
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            { /* An incomplete or older run does not hide the rest of the history. */ }
        }
        return runs.OrderByDescending(r => r.Started).ToArray();
    }
}
