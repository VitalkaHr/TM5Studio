using System.Globalization;

namespace Studio;

internal sealed class MemCoreErrors(int limit, int threads)
{
    internal const int Maximum = 1000;
    internal List<string> Issues { get; } = [];
    internal int[] Bits { get; } = new int[64];
    internal BufferFault? First { get; private set; }
    internal int Count => Issues.Count;

    internal bool Accept(string line, MemCoreProgress progress, int mib)
    {
        if (Count >= limit || line.Length > 96) return false;
        string normalized = line.StartsWith("issue ", StringComparison.Ordinal) ? "mismatch" + line[5..] : line;
        var fault = BufferFault.Parse(normalized, progress.CurrentPass, mib);
        if (fault == null) return false;
        var fields = normalized.Split(' ');
        if (!progress.ExpectedRead(int.Parse(fields[2]), int.Parse(fields[7])) || int.Parse(fields[6]) > threads)
            return false;
        ulong mask = ulong.Parse(fields[4], NumberStyles.HexNumber, CultureInfo.InvariantCulture)
                   ^ ulong.Parse(fields[5], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        for (int i = 0; i < Bits.Length; ++i)
            if ((mask & (1UL << i)) != 0) ++Bits[i];
        First ??= fault;
        Issues.Add(normalized);
        return true;
    }

    internal static string Describe(int[] bits)
    {
        var changed = Enumerable.Range(0, 64).Where(i => bits[i] > 0).OrderByDescending(i => bits[i]);
        return $"Изменений битов — {bits.Sum(x => (long)x)}. Позиция × число изменений\n" +
            string.Join("  ·  ", changed.Select(i => $"{i} × {bits[i]}"));
    }
}
