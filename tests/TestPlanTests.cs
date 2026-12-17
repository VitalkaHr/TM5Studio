using Studio;
using System.IO;

partial class Tests
{
    static void CheckMemCoreSelections()
    {
        var all = new TestPlan(TestPlan.FullMask, 300, 123);
        Check(all.Steps == 92 && all.Ids.Length == 18 && TestPlan.Default.Steps == 31 &&
            !new TestPlan(0).Valid && !new TestPlan(1, 7).Valid && !new TestPlan(1, 10, 0).Valid, "plan bounds");
        var plan = new TestPlan(1 << 11);
        var stats = new AlgorithmStats(plan);
        var progress = new MemCoreProgress(1, false, plan);
        for (int i = 0; i < 40; ++i)
        {
            if (i == 1) stats.Issue(11, 50);
            if (!stats.Timing(["timing", "11", i.ToString(), "25", "1000"], progress) ||
                !progress.Accept(1, 11, i, (i + 1) * 100 / 40) || !stats.CompletePhase(11, i, 1))
                throw new Exception("Modulo-20 protocol");
        }
        stats.Issue(11, 200);
        Check(progress.Complete && stats.Snapshot() is
            [{ VerifiedBytes: 1048576, Errors: 2, VerifiedErrors: 1, FirstMs: 50 }] &&
            stats.Snapshot()[0].PerGiB == $"{1024:F2}", "modulo residues, partial error excluded from ratio");
        var metrics = new MemCoreMetrics(1, plan);
        metrics.Add(["metric", "1", "11", "100", "20", "40", "1000"]);
        var result = metrics.Finish(1, 2, "SSE2")!;
        Check(result.Valid && !result.Comparable(result with { Selection = new(1 << 12) }) &&
            !result.Comparable(result with { Selection = plan with { Seed = 2 } }), "compare identical plans only");
        var path = Path.Combine("research", "memcore", Guid.NewGuid().ToString("N"), "Profiles");
        var saved = new SavedPlan("Мой тест", all);
        saved.Save(path);
        bool duplicate = false;
        try { saved.Save(path); } catch (InvalidDataException) { duplicate = true; }
        Check(duplicate && SavedPlan.Load(path).Single() == saved, "portable profile roundtrip without overwrite");
    }
}
