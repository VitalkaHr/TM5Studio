namespace Studio;

// Counts are scoped to one MemCore process. No frame identities cross the pipe.
internal sealed record PhysicalCoverage(int PageBytes, long WindowsBytes, int PagesPerPass, int[] UniqueByPass)
{
    internal const int LimitMiB = 256;
    internal bool Valid => PageBytes is >= 4096 and <= 1048576 && 1048576 % PageBytes == 0 &&
        PagesPerPass > 0 && (long)PagesPerPass * PageBytes <= LimitMiB * 1048576L &&
        WindowsBytes > 0 && UniqueByPass is { Length: > 0 and <= 20 } &&
        UniqueByPass[0] == PagesPerPass && UniqueByPass.Select((count, i) =>
            count >= PagesPerPass && (long)count * PageBytes <= WindowsBytes &&
            (i == 0 || count >= UniqueByPass[i - 1] && count - UniqueByPass[i - 1] <= PagesPerPass)).All(ok => ok);

    internal string Summary
    {
        get
        {
            if (!Valid) return "Охват не подтверждён";
            int unique = UniqueByPass[^1];
            long bytes = (long)unique * PageBytes;
            int repeats = PagesPerPass * UniqueByPass.Length - unique;
            return $"AWE · уникальных страниц {unique:N0} · повторов {repeats:N0} · {bytes / 1048576.0:F2} МиБ ({100.0 * bytes / WindowsBytes:F4} % ОЗУ Windows)";
        }
    }

    internal int Gain(int index) => UniqueByPass[index] - (index == 0 ? 0 : UniqueByPass[index - 1]);
    internal int ConsecutiveRepeats => UniqueByPass.Reverse().TakeWhile(x => x == UniqueByPass[^1]).Count() - 1;
    internal string Description => !Valid ? "Охват не подтверждён" :
        Summary + $"\nСтраница {PageBytes} Б · уникальных страниц по итогам проходов {string.Join(" → ", UniqueByPass)}" +
        $"\nНовых по проходам · {string.Join(" / ", Enumerable.Range(0, UniqueByPass.Length).Select(Gain))}";
}

internal sealed class CoverageSession(bool enabled, bool renew, int passes, int threshold = 0)
{
    internal PhysicalCoverage? Result { get; private set; }
    internal bool Ready(int completed) => !enabled || (Result?.UniqueByPass.Length ?? 0) == completed;
    internal bool ShouldStop => enabled && threshold is >= 1 and <= 5 && Result is { } result &&
        result.UniqueByPass.Length < passes && result.ConsecutiveRepeats >= threshold;
    internal bool Complete => Ready(passes);
    internal bool ConfirmStop(int exit, string last, int completed) => exit == 6 && ShouldStop &&
        Ready(completed) && last == $"plateau {completed} {threshold}";

    internal bool Accept(string[] fields, int completed, BufferAllocation? buffer)
    {
        if (!enabled || ShouldStop || buffer == null || completed < 1 || completed > passes || !Ready(completed - 1) ||
            fields is not ["coverage", var pass, var size, var count, var unique, var total] ||
            pass != completed.ToString() || buffer.Pass != (renew ? completed : 1) ||
            !int.TryParse(size, out int page) || !int.TryParse(count, out int pages) ||
            (long)page * pages != buffer.MiB * 1048576L || !int.TryParse(unique, out int frames) ||
            !long.TryParse(total, out long bytes) || (!renew && frames != pages)) return false;
        if (Result is { } old && (old.PageBytes != page || old.WindowsBytes != bytes || old.PagesPerPass != pages))
            return false;
        var next = new PhysicalCoverage(page, bytes, pages, [.. Result?.UniqueByPass ?? [], frames]);
        if (!next.Valid) return false;
        Result = next;
        return true;
    }
}
