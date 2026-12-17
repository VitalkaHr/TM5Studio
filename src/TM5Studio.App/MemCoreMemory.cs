using System.Runtime.InteropServices;

namespace Studio;

internal sealed record MemoryBudget(int Used, int Available, int Reserve, int Limit)
{
    [DllImport("kernel32.dll")]
    static extern bool GetPhysicallyInstalledSystemMemory(out ulong kib);

    internal static int? Installed() =>
        GetPhysicallyInstalledSystemMemory(out var kib) && kib / 1024 is > 0 and <= int.MaxValue
            ? (int)(kib / 1024) : null;

    internal static MemoryBudget Calculate(MemoryState state)
    {
        int free = Math.Min(state.Available, state.CommitFree);
        int reserve = Math.Max(512, free / 4);
        return new(state.Total - state.Available, state.Available, reserve, Math.Max(0, free - reserve));
    }
}

// Match the native hash table and PFN array, rounding their combined
// footprint up to whole MiB. The engine rechecks before each allocation.
internal sealed record AweBudget(int Reserve, int Metadata, int Limit, int MaxCoverage)
{
    internal const int ExtendedAbove = 256;
    internal static AweBudget Calculate(MemoryState state, int mib, int allocations, int pageBytes)
    {
        if (mib is < 1 or > PhysicalCoverage.LimitMiB || allocations is < 1 or > 20 ||
            pageBytes < 4096 || 1048576 % pageBytes != 0) throw new ArgumentOutOfRangeException();
        int free = Math.Min(state.Available, state.CommitFree);
        int reserve = Math.Max(mib > ExtendedAbove ? 1024 : 512, free / 4);
        int pages = mib * 1048576 / pageBytes;
        int slots = 1;
        while (slots < 2 * pages * allocations) slots *= 2;
        int metadata = ((slots + pages) * sizeof(ulong) + 1048575) / 1048576;
        return new(reserve, metadata, Math.Max(0, free - reserve - metadata),
            Math.Min(state.Total, mib * allocations));
    }

    internal string Describe(int mib) => (mib > Limit ? $"Не хватает {mib - Limit:N0} МиБ. " : "") +
        $"AWE · блокировка {mib:N0} МиБ · учёт до {Metadata:N0} МиБ · резерв {Reserve:N0} МиБ" +
        $"\nТеоретический охват до {MaxCoverage:N0} МиБ. Windows может вернуть те же страницы.";
}

internal sealed record BufferAllocation(int Pass, int MiB, int Reserve);

internal sealed class BufferSession(bool renew, int passes, bool automatic)
{
    internal List<BufferAllocation> Allocations { get; } = [];
    internal BufferAllocation? Active { get; private set; }
    internal bool Complete => Active != null && Allocations.Count == (renew ? passes : 1);

    internal bool Accept(string[] fields, int configured, int completedPasses)
    {
        if (fields is ["released", var previous] && renew && Active is { } current &&
            current.Pass == completedPasses && completedPasses < passes && previous == current.Pass.ToString())
        {
            Active = null;
            return true;
        }
        if (Active != null || configured <= 0 || completedPasses != Allocations.Count ||
            fields is not ["buffer", var number, var size, var reserve] ||
            !int.TryParse(number, out int pass) || pass != Allocations.Count + 1 || pass > passes ||
            !int.TryParse(size, out int mib) || mib <= 0 || ((pass == 1 || !automatic) && mib != configured) ||
            !int.TryParse(reserve, out int reserved) || reserved < 512) return false;
        Active = new(pass, mib, reserved);
        Allocations.Add(Active);
        return true;
    }
}
