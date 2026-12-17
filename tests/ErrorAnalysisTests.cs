using Studio;

partial class Tests
{
    static MemCoreEntry DiagnosticExample() => new(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero),
        18000, "4", 2, "4 МиБ · 2 потока", "", 100, "Пример · искусственные ошибки", "",
        Buffers: [new(1, 4, 512)], ErrorLimit: 20,
        Issues: [.. Enumerable.Repeat("mismatch 1 0 1740800 0 20000 1 1", 5),
            "mismatch 2 0 0 8000000000000000 20000 1 1", "mismatch 2 0 2000000 20000 0 1 1",
            "mismatch 2 0 2000128 20000 0 1 1"],
        Diagnostic: new(2, 1, Enumerable.Range(1, 8).Select(i => new Observation(i * 2000, 100, 87, 50 + i, 38)).ToArray(),
            58, 38, 48, 36, true));

    static void CheckAnalysis()
    {
        var item = DiagnosticExample();
        var model = new ErrorAnalysis(item);
        Check(model.Single == 7 && model.Rising[17] == 6 && model.Falling[17] == 2 &&
            model.Falling[63] == 1 && model.Report.Contains("696") &&
            model.Timeline().Contains("Интервал 00:00:02.000"), "directions, intervals and recheck totals");
        var old = new ErrorAnalysis(item with { Diagnostic = null });
        Check(old.Events.Length == 8 && old.Events.All(e => e.Sample == null), "alpha.14 without observations");
        var split = new ErrorAnalysis(item with
        {
            Buffers = [new(1, 4, 512), new(2, 2, 512)],
            Issues = ["mismatch 1 0 0 0 1 1 1", "mismatch 2 0 0 0 1 1 1", "bad", "mismatch 2 0 2097152 0 1 1 1"]
        });
        Check(split.Events.Length == 2 && split.Events[1].Buffer == 2 &&
            !split.Report.Contains("Повторяется смещение"), "renewed offsets and damaged data");
        Check(Sensors.RamTemperature([new("gpu", "GPU", "Memory", "°C", 85),
            new("a", "DIMM", "Temperature", "°C", 45) { IsRam = true },
            new("b", "Board", "DIMM 2", "°C", 49)]) == 49 && Sensors.RamTemperature([]) == null,
            "RAM temperature excludes GPU memory");
        var trace = new MemCoreTrace(true);
        var progress = new MemCoreProgress(1);
        var errors = new MemCoreErrors(1, 1);
        long tick = MemCoreTrace.GetTickCount64();
        trace.Sample(tick, 55, 39);
        Check(progress.Accept(1, 0, 0, 100 / MemCoreProgress.StepsPerPass) &&
            !trace.Accept($"issue 1 0 0 1 0 1 1 {tick} 100 101".Split(), errors, progress, 1) &&
            trace.Accept($"issue 1 0 0 1 0 1 1 {tick} 100 87".Split(), errors, progress, 1) &&
            trace.Finish(0).Events is [{ Cpu: 55, Ram: 39, Hits: 87 }], "trace validation and sensor pairing");
    }
}
