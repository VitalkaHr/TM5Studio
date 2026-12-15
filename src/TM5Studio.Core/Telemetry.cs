using System.Runtime.InteropServices;

namespace Studio;

public sealed class Telemetry : IDisposable
{
    // PDH translates the English counter paths on localized systems.
    [DllImport("pdh.dll")] static extern uint PdhOpenQueryW(nint source, nint data, out nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern uint PdhAddEnglishCounterW(nint query, string path, nint data, out nint counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll")] static extern uint PdhGetFormattedCounterValue(nint counter, uint format, nint type, out CounterValue value);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(nint query);
    [StructLayout(LayoutKind.Sequential)]
    struct CounterValue { public uint Status; public double Value; }
    nint query, cpu, pages;
    public Telemetry()
    {
        if (PdhOpenQueryW(0, 0, out query) != 0) return;
        if (PdhAddEnglishCounterW(query, @"\Processor(_Total)\% Processor Time", 0, out cpu) != 0) cpu = 0;
        if (PdhAddEnglishCounterW(query, @"\Memory\Pages/sec", 0, out pages) != 0) pages = 0;
    }
    static double? Value(nint counter)
    {
        const uint PdhFmtDouble = 0x200;
        if (counter == 0 || PdhGetFormattedCounterValue(counter, PdhFmtDouble, 0, out var v) != 0 ||
            v.Status > 1 || !double.IsFinite(v.Value) || v.Value < 0) return null;
        return v.Value;
    }
    public (double? Cpu, double? Pages) Sample()
    {
        if (query == 0 || PdhCollectQueryData(query) != 0) return (null, null);
        return (Value(cpu), Value(pages));
    }
    public void Dispose()
    {
        if (query != 0) PdhCloseQuery(query);
        query = 0;
    }
}

public sealed class History
{
    public const int Seconds = 60;
    readonly Queue<(double Time, double Value)> points = new();
    public IEnumerable<(double Time, double Value)> Points => points;
    public double? Peak => points.Count == 0 ? null : points.Max(p => p.Value);
    public void Add(double now, double? value)
    {
        while (points.Count > 0 && now - points.Peek().Time > Seconds) points.Dequeue();
        if (value is double v && double.IsFinite(v)) points.Enqueue((now, v));
    }
}
