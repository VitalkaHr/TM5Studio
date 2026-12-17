namespace Studio;

internal sealed record AlgorithmRate(double TotalMs, double WriteMs, double VerifyMs)
{
    internal static double Rate(int mib, double ms) => mib * 1000.0 / ms;
    internal bool Valid => WriteMs > 0 && VerifyMs > 0 && double.IsFinite(TotalMs) &&
        TotalMs + 0.000001 >= WriteMs + VerifyMs;
}

internal sealed record TeamResult(int Threads, double Ms, double Write, double Verify);

internal sealed record MemCorePerformance(int MiB, int Threads, string Simd, AlgorithmRate[] Algorithms,
    TeamResult[]? Teams = null, bool Renewed = false, bool Physical = false, TestPlan? Selection = null)
{
    internal double Total => Algorithms.Sum(x => x.TotalMs);
    internal TeamResult Summary => new(Threads, Total,
        AlgorithmRate.Rate(MiB * Algorithms.Length, Algorithms.Sum(x => x.WriteMs)),
        AlgorithmRate.Rate(MiB * Algorithms.Length, Algorithms.Sum(x => x.VerifyMs)));

    internal bool Valid => Algorithms != null &&
        (Selection == null ? Algorithms.Length is 9 or 11 : Selection.Valid && Algorithms.Length == Selection.Ids.Length) && MiB > 0 && MiB <= int.MaxValue / Algorithms.Length &&
        Threads is >= 1 and <= 16 && Algorithms.All(x => x?.Valid == true) &&
        (Teams == null || Teams.Length is > 0 and <= 5 &&
            Teams.All(x => x is { Threads: >= 1 and <= 16, Ms: > 0, Write: > 0, Verify: > 0 }));

    internal bool Comparable(MemCorePerformance other) => Valid && other.Valid && other.MiB == MiB &&
        Selection == other.Selection && Physical == other.Physical && Renewed == other.Renewed &&
        Algorithms.Length == other.Algorithms.Length && (Teams == null) == (other.Teams == null);
}

// Aggregate raw counter ticks per algorithm, then normalize to one pass.
// A skipped, duplicated or out-of-order metric invalidates the run.
internal sealed class MemCoreMetrics(int passes, TestPlan? plan = null)
{
    readonly int[] ids = (plan ?? TestPlan.Default).Ids;
    readonly AlgorithmRate[] times = new AlgorithmRate[(plan ?? TestPlan.Default).Ids.Length];
    int count;
    bool invalid;
    internal void Add(string[] fields)
    {
        if (fields.Length != 7 || count >= times.Length * passes ||
            !int.TryParse(fields[1], out int pass) || pass != 1 + count / times.Length ||
            !int.TryParse(fields[2], out int kind) || kind != ids[count % times.Length] ||
            !long.TryParse(fields[3], out long total) || !long.TryParse(fields[4], out long write) ||
            !long.TryParse(fields[5], out long read) || !long.TryParse(fields[6], out long hz) ||
            hz <= 0 || write <= 0 || read <= 0 || total < write || total - write < read)
        {
            invalid = true;
            return;
        }
        double unit = 1000.0 / hz / passes;
        var old = times[count % times.Length] ?? new AlgorithmRate(0, 0, 0);
        times[count % times.Length] = new(old.TotalMs + total * unit, old.WriteMs + write * unit, old.VerifyMs + read * unit);
        count++;
    }

    internal bool HasPasses(int completed) => !invalid && count == times.Length * completed;

    internal MemCorePerformance? Finish(int mib, int threads, string simd) =>
        HasPasses(passes) && mib > 0 ? new(mib, threads, simd, times, Selection: plan == TestPlan.Default ? null : plan) : null;
}

internal static class MemCoreBenchmark
{
    internal const int Size = 64;
    internal const int Rounds = 3;

    internal static int[] Schedule(int processors)
    {
        int limit = Math.Clamp(processors, 1, 16);
        int[] teams = [.. new[] { 1, 2, 4, 8 }.Where(n => n < limit), limit];
        return Enumerable.Range(0, Rounds).SelectMany(round =>
            Enumerable.Range(0, teams.Length).Select(i => teams[(i + round) % teams.Length])).ToArray();
    }

    internal static MemCorePerformance Select(IReadOnlyList<MemCorePerformance> runs)
    {
        var medians = runs.GroupBy(r => r.Threads).OrderBy(g => g.Key)
            .Select(g => g.OrderBy(r => r.Total).ElementAt(Rounds / 2)).ToArray();
        // Prefer a smaller team if it is within 3% of the fastest median.
        var choice = medians.First(r => r.Total <= medians.Min(x => x.Total) * 1.03);
        return choice with { Teams = medians.Select(x => x.Summary).ToArray() };
    }
}
