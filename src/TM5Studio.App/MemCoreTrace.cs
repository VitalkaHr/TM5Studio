using System.Runtime.InteropServices;

namespace Studio;

internal sealed record Observation(long Ms, int Trials, int Hits, double? Cpu, double? Ram);
internal sealed record DiagnosticRun(int Completed, int VerifiedBuffer, Observation[] Events,
    double? PeakCpu, double? PeakRam, double? InitialCpu, double? InitialRam, bool Recheck);

internal sealed class MemCoreTrace(bool recheck)
{
    // Same Windows monotonic clock as the workers. Only elapsed time is persisted.
    [DllImport("kernel32.dll")]
    internal static extern long GetTickCount64();
    readonly long start = GetTickCount64();
    readonly Queue<(long Tick, double? Cpu, double? Ram)> samples = new();
    readonly List<Observation> events = [];
    double? peakCpu, peakRam, initialCpu, initialRam;
    internal long LastMs => events[^1].Ms;
    internal int VerifiedBuffer { get; set; }

    internal void Sample(long tick, double? cpu, double? ram)
    {
        if (GetTickCount64() - tick > 3000) return;
        if (samples.Count == 512) samples.Dequeue();
        samples.Enqueue((tick, cpu, ram));
        initialCpu ??= cpu;
        initialRam ??= ram;
        if (cpu is double c) peakCpu = Math.Max(peakCpu ?? c, c);
        if (ram is double r) peakRam = Math.Max(peakRam ?? r, r);
    }

    internal bool Accept(string[] fields, MemCoreErrors errors, MemCoreProgress progress, int mib)
    {
        if (fields.Length != 11 || fields[0] != "issue" ||
            !long.TryParse(fields[8], out long tick) || tick < start || tick > GetTickCount64() ||
            !int.TryParse(fields[9], out int trials) || trials < 0 || trials > (recheck ? 100 : 0) ||
            !int.TryParse(fields[10], out int hits) || hits < 0 || hits > trials ||
            !errors.Accept(string.Join(" ", fields, 0, 8), progress, mib)) return false;
        var sample = samples.LastOrDefault(s => s.Tick <= tick && tick - s.Tick <= 3000);
        events.Add(new(tick - start, trials, hits, sample.Cpu, sample.Ram));
        return true;
    }

    internal DiagnosticRun Finish(int passes) =>
        new(passes, VerifiedBuffer, events.ToArray(), peakCpu, peakRam, initialCpu, initialRam, recheck);
}
