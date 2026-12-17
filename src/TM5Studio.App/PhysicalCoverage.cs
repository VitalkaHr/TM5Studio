namespace Studio;

// Counts are scoped to one MemCore process. No frame identities cross the pipe.
internal sealed record PhysicalCoverage(int PageBytes, long WindowsBytes, int PagesPerPass, int[] UniqueByPass,
    int[][]? NewPages = null)
{
    internal const int LimitMiB = 1024;
    internal const int Cells = 128;
    internal int Boundary(int cell) => cell * PagesPerPass / Cells;
    internal int CellPages(int cell) => Boundary(cell + 1) - Boundary(cell);
    internal bool HasMap => Valid && NewPages != null && NewPages.Length == UniqueByPass.Length &&
        NewPages.Select((row, i) => row?.Length == Cells &&
            row.Select((n, cell) => n >= 0 && n <= CellPages(cell)).All(ok => ok) && row.Sum() == Gain(i)).All(ok => ok);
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

internal sealed class CoverageSession(bool enabled, bool renew, int passes, int threshold = 0, bool map = false)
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
            fields.Length != 6 + (map ? PhysicalCoverage.Cells : 0) ||
            fields is not ["coverage", var pass, var size, var count, var unique, var total, ..] ||
            pass != completed.ToString() || buffer.Pass != (renew ? completed : 1) ||
            !int.TryParse(size, out int page) || !int.TryParse(count, out int pages) ||
            (long)page * pages != buffer.MiB * 1048576L || !int.TryParse(unique, out int frames) ||
            !long.TryParse(total, out long bytes) || (!renew && frames != pages)) return false;
        if (Result is { } old && (old.PageBytes != page || old.WindowsBytes != bytes || old.PagesPerPass != pages))
            return false;
        var next = new PhysicalCoverage(page, bytes, pages, [.. Result?.UniqueByPass ?? [], frames]);
        if (!next.Valid) return false;
        if (map)
        {
            var row = new int[PhysicalCoverage.Cells];
            for (int i = 0; i < row.Length; ++i)
                if (!int.TryParse(fields[6 + i], out row[i])) return false;
            next = next with { NewPages = [.. Result?.NewPages ?? [], row] };
            if (!next.HasMap) return false;
        }
        Result = next;
        return true;
    }
}
