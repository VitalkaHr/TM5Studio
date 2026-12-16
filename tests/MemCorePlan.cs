using Studio;

partial class Tests
{
    static void CheckMemCorePlan()
    {
        int[] counts = [2, 2, 2, 2, 2, 2, 6, 4, 3];
        Check(MemCoreProgress.StepsPerPass == 25, "MemCore plan length");
        foreach (int passes in new[] { 1, 2, 20 })
        {
            var progress = new MemCoreProgress(passes);
            int steps = 0;
            for (int pass = 1; pass <= passes; pass++)
            for (int k = 0; k < counts.Length; k++)
            for (int op = 0; op < counts[k]; op++)
                if (progress.Complete || progress.CurrentPass != pass ||
                    !progress.Description.Contains(MemCoreProgress.Plan[k].Phases[op]) ||
                    !progress.Accept(pass, k, op, ++steps * 100 / (25 * passes)))
                    throw new Exception($"Invalid stage {pass}/{k}/{op}");
            Check(progress.Complete, $"MemCore {passes} passes");
            Check(!progress.Accept(passes, 8, 2, 100) && !progress.Complete, "MemCore extra phase rejected");
        }
        var broken = new MemCoreProgress(1);
        Check(broken.Accept(1, 0, 0, 4) && !broken.Accept(1, 1, 0, 12) && !broken.Complete,
            "MemCore missing phase rejected");
        var error = MemCoreWindow.Finish(1, "mismatch 2 6 8192 FFFFFFFFFFFFFFFF 7FFFFFFFFFFFFFFF 2 4", false);
        Check(error.Detail.Contains("March C−") && error.Detail.Contains("↓") && error.Detail.Contains("63"),
            "MemCore reverse sweep and bit 63");
    }
}
