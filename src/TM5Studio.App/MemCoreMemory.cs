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
