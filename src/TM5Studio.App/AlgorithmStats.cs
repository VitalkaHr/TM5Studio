namespace Studio;

internal sealed record AlgorithmStat(int Kind, long Phases, double Seconds, long VerifiedBytes,
    int Errors, int VerifiedErrors, long? FirstMs)
{
    internal string? PerGiB => VerifiedBytes > 0 ? $"{VerifiedErrors * 1073741824.0 / VerifiedBytes:F2}" : null;
}

// A timing message precedes progress. Keep elapsed time and errors for a
// truncated phase, but commit its denominator only on confirmed progress.
internal sealed class AlgorithmStats(TestPlan plan)
{
    readonly Dictionary<int, AlgorithmStat> rows = plan.Ids.ToDictionary(i => i,
        i => new AlgorithmStat(i, 0, 0, 0, 0, 0, null));
    internal AlgorithmStat[] Snapshot() => rows.Values.OrderBy(x => x.Kind).ToArray();
    bool timed;
    int pending;

    internal void Issue(int kind, long ms)
    {
        var row = rows[kind];
        rows[kind] = row with { Errors = row.Errors + 1, FirstMs = Math.Min(row.FirstMs ?? ms, ms) };
        ++pending;
    }

    internal bool Timing(string[] fields, MemCoreProgress progress)
    {
        if (timed || progress.Complete || fields is not ["timing", var k, var p, var ticks, var frequency] ||
            k != progress.Kind.ToString() || p != progress.Phase.ToString() ||
            !long.TryParse(ticks, out long elapsed) || elapsed < 0 ||
            !long.TryParse(frequency, out long hz) || hz <= 0) return false;
        int kind = progress.Kind;
        var row = rows[kind];
        rows[kind] = row with { Seconds = row.Seconds + (double)elapsed / hz };
        timed = true;
        return true;
    }

    internal bool CompletePhase(int kind, int phase, int mib)
    {
        if (!timed || !rows.TryGetValue(kind, out var row)) return false;
        long bytes = MemCoreProgress.Reads(kind, phase) ? mib * 1048576L : 0;
        if (kind == 11 && bytes != 0)
            bytes = ((bytes / 8 + 19 - phase / 2) / 20) * 8;
        rows[kind] = row with { Phases = row.Phases + 1, VerifiedBytes = row.VerifiedBytes + bytes,
            VerifiedErrors = row.VerifiedErrors + pending };
        pending = 0;
        timed = false;
        return true;
    }
}
