using System.Text.RegularExpressions;

namespace Studio;

// Second is Studio elapsed time at detection. LogSecond is TM5's own clock.
public sealed record ErrorEvent(double Second, int Count, int? Cycle, int? Step, int? Algorithm, int? LogSecond);

public sealed record ErrorTrace(int? Counter, int? Reported, int LogLines, ErrorEvent[] Window, ErrorEvent[] Journal)
{
    // Bins 0..15 correspond to profile algorithms. The last bin is unresolved.
    public const int Unknown = 16;
    public int[] WindowTotals { get; init; } = [];
    public int[] JournalTotals { get; init; } = [];

    static bool Consistent(int[] totals, ErrorEvent[] details, int count)
    {
        if (totals is not { Length: Unknown + 1 } || totals.Any(n => n < 0) ||
            totals.Sum(n => (long)n) != count) return false;
        long[] observed = new long[Unknown + 1];
        foreach (var e in details) observed[e.Algorithm ?? Unknown] += e.Count;
        return observed.Select((n, i) => n <= totals[i]).All(ok => ok) &&
            (details.Length == ErrorTracker.Limit || observed.Sum() == count);
    }

    public bool Valid(double duration)
    {
        if (Counter < 0 || Reported <= 0 || LogLines < 0 ||
            Window is not { Length: <= ErrorTracker.Limit } || Journal is not { Length: <= ErrorTracker.Limit }) return false;
        foreach (var list in new[] { Window, Journal })
        {
            double previous = 0;
            foreach (var e in list)
            {
                if (e == null || !double.IsFinite(e.Second) || e.Second < previous || e.Second > duration ||
                    e.Count <= 0 || e.Cycle <= 0 || e.Step is < 1 or > 32 || e.Algorithm is < 0 or > 15 || e.LogSecond < 0)
                    return false;
                previous = e.Second;
            }
        }
        return Consistent(WindowTotals, Window, Counter ?? 0) && Consistent(JournalTotals, Journal, LogLines) &&
            Window.All(e => e.LogSecond == null && (e.Algorithm == null || e.Cycle != null && e.Step != null)) &&
            Journal.All(e => e.Count == 1 && e.Step == null && e.Cycle == null);
    }
}

public sealed partial class ErrorTracker
{
    public const int Limit = 1024;
    readonly List<ErrorEvent> window = [], journal = [];
    readonly int[] windowTotals = new int[ErrorTrace.Unknown + 1];
    readonly int[] journalTotals = new int[ErrorTrace.Unknown + 1];
    int? counter, reported;
    int logLines;
    TestProgress? previous;

    public ErrorTrace Snapshot() => new(counter, reported, logLines, window.ToArray(), journal.ToArray())
    {
        WindowTotals = windowTotals.ToArray(),
        JournalTotals = journalTotals.ToArray()
    };

    public bool Observe(double second, TestProgress? progress, int[] sequence)
    {
        var before = previous;
        previous = progress;
        if (progress?.Errors is not int count || count < 0 || count < counter)
        {
            previous = null;
            return false;
        }
        int delta = count - (counter ?? 0);
        counter = count;
        if (delta == 0) return false;
        // An increase spanning a transition cannot safely be assigned to either test.
        bool stable = before != null && before.Cycle == progress.Cycle && before.Step == progress.Step &&
            before.Total == progress.Total && progress.Cycle > 0 && progress.Step > 0;
        int? algorithm = stable && progress.Total == sequence.Length && progress.Step <= sequence.Length
            ? sequence[progress.Step!.Value - 1] : null;
        if (algorithm is < 0 or > 15) algorithm = null;
        windowTotals[algorithm ?? ErrorTrace.Unknown] += delta;
        if (window.Count < Limit)
            window.Add(new(second, delta, progress.Cycle, progress.Step > 0 ? progress.Step : null, algorithm, null));
        return true;
    }

    [GeneratedRegex(@"(?i)\b(?:error in test|ошибка в тесте|сбой в тесте)\b(?:[ \t]*[№#:]?[ \t]*([0-9]+)\b)?")]
    private static partial Regex Detail();
    [GeneratedRegex(@"(?i)\bdetected[ \t]+([1-9][0-9]*)[ \t]+errors?\b")]
    private static partial Regex Summary();
    [GeneratedRegex(@"^\s*([0-9]{1,5}):([0-5][0-9]):([0-5][0-9])\s")]
    private static partial Regex Time();

    public void ResetJournal()
    {
        reported = null;
        logLines = 0;
        journal.Clear();
        Array.Clear(journalTotals);
    }

    public bool ReadLines(double second, string block)
    {
        if (!Detail().IsMatch(block) && !Summary().IsMatch(block)) return false;
        int start = logLines;
        foreach (var line in block.Split('\n'))
        {
            var summary = Summary().Match(line);
            if (summary.Success && int.TryParse(summary.Groups[1].Value, out int total))
                reported = Math.Max(reported ?? 0, total);
            var match = Detail().Match(line);
            if (!match.Success) continue;
            if (logLines == int.MaxValue) continue;
            logLines++;
            int? algorithm = int.TryParse(match.Groups[1].Value, out int n) && n <= 15 ? n : null;
            journalTotals[algorithm ?? ErrorTrace.Unknown]++;
            if (journal.Count >= Limit) continue;
            var time = Time().Match(line);
            int? seconds = time.Success ? int.Parse(time.Groups[1].Value) * 3600 +
                int.Parse(time.Groups[2].Value) * 60 + int.Parse(time.Groups[3].Value) : null;
            journal.Add(new(second, 1, null, null, algorithm, seconds));
        }
        return logLines > start;
    }
}
