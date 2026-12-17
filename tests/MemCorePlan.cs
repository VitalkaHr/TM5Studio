using Studio;

partial class Tests
{
    static void CheckMemCorePlan()
    {
        CheckCoverage();
        CheckMemCoreSelections();
        CheckAnalysis();
        var stream = new MemCoreProgress(1, true);
        var errors = new MemCoreErrors(2, 3);
        Check(!errors.Accept("issue 1 0 0 0 1 1 1", stream, 1)
            && stream.Accept(1, 0, 0, 100 / MemCoreProgress.StepsPerPass)
            && !errors.Accept("issue 1 0 0 0 1 4 1", stream, 1)
            && !errors.Accept("issue 2 0 0 0 1 1 1", stream, 1)
            && errors.Accept("issue 1 0 8 0 8000000000000001 3 1", stream, 1)
            && errors.Accept("issue 1 0 16 F E 1 1", stream, 1)
            && !errors.Accept("issue 1 0 24 F E 2 1", stream, 1)
            && errors.Count == 2 && errors.Bits.Sum() == 3 && errors.Bits[0] == 2 &&
            errors.Bits[63] == 1 && errors.First?.Offset == 8, "global error cap, phase, thread and XOR bits");
        Check(MemoryBudget.Calculate(new(8192, 4096, 2048)) == new MemoryBudget(4096, 4096, 512, 1536)
            && MemoryBudget.Calculate(new(8192, 4096, 8192)).Limit == 3072
            && MemoryBudget.Calculate(new(8192, 511, 4096)).Limit == 0, "memory reserve and commit limit");
        foreach (bool auto in new[] { true, false })
        {
            var session = new BufferSession(true, 2, auto);
            Check(session.Accept(["buffer", "1", "64", "512"], 64, 0)
                && !session.Accept(["buffer", "2", "64", "512"], 64, 1)
                && !session.Accept(["released", "1"], 64, 0)
                && session.Accept(["released", "1"], 64, 1) && !session.Complete && session.Active == null
                && session.Accept(["buffer", "2", "48", "512"], 64, 1) == auto
                && session.Complete == auto, $"renewal order and resize auto={auto}");
        }
        var fixedSession = new BufferSession(false, 2, false);
        Check(!fixedSession.Accept(["buffer", "1", "1", "511"], 1, 0)
            && fixedSession.Accept(["buffer", "1", "1", "512"], 1, 0)
            && !fixedSession.Accept(["released", "1"], 1, 1) && fixedSession.Complete,
            "fixed buffer remains across passes");
        int[] counts = [2, 2, 2, 2, 2, 2, 6, 4, 3, 4, 2];
        Check(MemCoreProgress.StepsPerPass == 31, "MemCore plan length");
        foreach (int passes in new[] { 1, 2, 20 })
        {
            var progress = new MemCoreProgress(passes);
            int steps = 0;
            for (int pass = 1; pass <= passes; pass++)
            for (int k = 0; k < counts.Length; k++)
            for (int op = 0; op < counts[k]; op++)
                if (progress.Complete || progress.CurrentPass != pass ||
                    !progress.Description.Contains(MemCoreProgress.Plan[k].Phases[op]) ||
                    !progress.Accept(pass, k, op, ++steps * 100 / (31 * passes)))
                    throw new Exception($"Invalid stage {pass}/{k}/{op}");
            Check(progress.Complete, $"MemCore {passes} passes");
            Check(!progress.Accept(passes, 8, 2, 100) && !progress.Complete, "MemCore extra phase rejected");
        }
        var lines = new[] { "clean SSE2" }.Concat(Enumerable.Range(0, 18).Select(i =>
            $"detected {i} {DetectionReport.Trials(i)} {DetectionReport.Trials(i)}")).Append("complete").ToArray();
        Check(DetectionReport.Parse(lines, 0)?.Hits.Sum() == 150 &&
            DetectionReport.Parse(lines[..^1], 0) == null, "diagnostic completion required");
        lines[1] = "detected 0 2 3";
        Check(DetectionReport.Parse(lines, 0) == null, "diagnostic false success rejected");
        lines[^1] = "missed";
        Check(DetectionReport.Parse(lines, 1)?.Hits.Sum() == 149, "diagnostic partial detection");
        lines[1] = lines[2];
        Check(DetectionReport.Parse(lines, 1) == null, "diagnostic duplicate rejected");
        var broken = new MemCoreProgress(1);
        Check(broken.Accept(1, 0, 0, 3) && !broken.Accept(1, 1, 0, 12) && !broken.Complete,
            "MemCore missing phase rejected");
        var error = MemCoreWindow.Finish(1, "mismatch 2 6 8192 FFFFFFFFFFFFFFFF 7FFFFFFFFFFFFFFF 2 4", false);
        Check(error.Detail.Contains("March C−") && error.Detail.Contains("↓") && error.Detail.Contains("63"),
            "MemCore reverse sweep and bit 63");
    }
}
