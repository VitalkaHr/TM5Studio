namespace Studio;

public static class Cycle
{
    public static int[] Sequence(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            var fields = line.Split('=', 2);
            if (fields.Length != 2 || !fields[0].Trim().Equals("Test Sequence", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = fields[1].Split(',');
            if (parts.Length > 32) return [];
            var steps = new int[parts.Length];
            for (int i = 0; i < steps.Length; i++)
                if (!int.TryParse(parts[i], out steps[i]) || steps[i] is < 0 or > 15) return [];
            return steps;
        }
        return [];
    }

    public static int? Finished(TestProgress? progress) =>
        progress is { Step: int step, Total: int total } && total is > 0 and <= 32 && step >= 0 && step <= total
            ? Math.Max(0, step - 1) : null;
}

public enum Cue { None, Error, Finished }

public sealed class SessionAlerts
{
    bool error, finished;

    public Cue Observe(Result result, bool stopping)
    {
        if (result is Result.Errors or Result.Fault && !error)
        {
            error = true;
            return Cue.Error;
        }
        if (result is Result.Passed or Result.Completed && !finished && !error && !stopping)
        {
            finished = true;
            return Cue.Finished;
        }
        return Cue.None;
    }
}
