using Studio;
using System.IO;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Text.Json.Nodes;

partial class Tests
{
    static void CheckDiagnostics(bool preview)
    {
        var root = Path.Combine(Path.GetTempPath(), "TM5Studio-Diagnostics-" + Guid.NewGuid().ToString("N"));
        var id = Guid.NewGuid();
        var folder = Path.Combine(root, id.ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var capture = new RunCapture(id, DateTimeOffset.UtcNow, "Демо • искусственные данные");
            for (int i = 0; i <= 120; i++)
                capture.Observe(i, 42 + Math.Min(i, 20) + Math.Sin(i / 3d) * 4, 45 + Math.Min(i * 4, 40) + Math.Cos(i / 3d));
            var tracker = capture.Errors;
            int[] sequence = [4, 12, 4];
            var step = new TestProgress(1, 2, 3, 0, 100);
            tracker.Observe(10, step, sequence);
            Check(tracker.Observe(24.125, step with { Errors = 2 }, sequence) &&
                !tracker.Observe(25, step with { Errors = 2 }, sequence), "counter jump grouped and duplicate ignored");
            tracker.Observe(48, step with { Errors = 3, Step = 3 }, sequence);
            tracker.Observe(65, step with { Errors = 4, Step = 3 }, sequence);
            tracker.Observe(80, null, sequence);
            tracker.Observe(92, step with { Errors = 5, Cycle = 2 }, sequence);
            var events = tracker.Snapshot().Window;
            Check(events.Length == 4 && events[0] == new ErrorEvent(24.125, 2, 1, 2, 12, null) &&
                events[1].Algorithm == null && events[2].Algorithm == 4 && events[3].Algorithm == null,
                "step and cycle transitions do not invent algorithm numbers");
            var uncertain = new ErrorTracker();
            uncertain.Observe(0, step with { Errors = 3 }, sequence);
            uncertain.Observe(1, step with { Errors = 4 }, [2, 3]);
            uncertain.Observe(2, step with { Errors = 1 }, sequence);
            Check(uncertain.Snapshot() is { Counter: 4, Window.Length: 2 } &&
                uncertain.Snapshot().Window.All(e => e.Algorithm == null), "first poll, mismatched profile and stale counter");

            var log = Path.Combine(folder, "Log.txt");
            var tail = new JournalTail();
            double elapsed = 24.5;
            tail.Lines += lines => tracker.ReadLines(elapsed, lines);
            tail.Reset += tracker.ResetJournal;
            File.WriteAllText(log, "0:00:23 Error in test 12\n0:00:23 Ошибка в те");
            tail.Update(log, false);
            tail.Update(log, false);
            Check(tracker.Snapshot().LogLines == 1, "partial journal detail and repeated poll");
            File.AppendAllText(log, "сте №12\n");
            tail.Update(log, false);
            elapsed = 49;
            File.AppendAllText(log, "0:00:47 Сбой в тесте 4\n");
            tail.Update(log, false);
            elapsed = 66;
            File.AppendAllText(log, "0:01:04 Error in test 4\n");
            tail.Update(log, false);
            elapsed = 93;
            File.AppendAllText(log, "0:01:31 Error in test 12\nDetected 5 errors");
            tail.Update(log, true);
            var run = capture.Finish(120, Result.Errors);
            var trace = run.Diagnostics!;
            Check(trace is { LogLines: 5, Reported: 5, Counter: 5 } &&
                trace.Journal[1] == new ErrorEvent(24.5, 1, null, null, 12, 23) &&
                trace.Journal[2].Algorithm == 4, "independent RU/EN events and summary");
            Check(DiagnosticReport.Statistics(trace, true).Contains("№12 × 3") &&
                DiagnosticReport.Statistics(trace, false).Contains("№12 × 2"), "statistics separate window and journal");
            Check(!tracker.ReadLines(94, "An error 59942 occurred\nFailed to allocate memory\n"), "allocation fault excluded");
            File.WriteAllText(log, "Error in test 99\n");
            tail.Update(log, true);
            Check(tracker.Snapshot() is { LogLines: 1, Journal: [{ Algorithm: null }] } && trace.LogLines == 5,
                "journal replacement resets only current log snapshot");
            RunHistory.Save(folder, run);
            var saved = RunHistory.Load(root).Single();
            Check(saved.Diagnostics!.Journal.SequenceEqual(trace.Journal) &&
                saved.Diagnostics.Window.SequenceEqual(trace.Window), "diagnostic history round trip");
            var export = Path.Combine(root, "отчёт.txt");
            DiagnosticReport.Save(export, saved, "Ошибки памяти");
            var report = File.ReadAllText(export);
            Check(report.Contains("00:00:24.125") && report.Contains("Цикл 1") && report.Contains("№12 × 3") &&
                report.Contains("00:01:31") && !report.Contains(root), "UTF-8 report and timestamps");
            var viewer = new RunHistoryWindow(root);
            viewer.Show();
            var operation = viewer.Loading;
            var frame = new DispatcherFrame();
            operation.ContinueWith(_ => viewer.Dispatcher.BeginInvoke(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            operation.GetAwaiter().GetResult();
            var list = (ListBox)viewer.FindName("Events");
            Check(list.Items.Count == 4 && ((Button)viewer.FindName("Export")).IsEnabled, "history counter view");
            ((ComboBox)viewer.FindName("SourcePicker")).SelectedIndex = 1;
            viewer.UpdateLayout();
            Check(list.Items.Count == 5 && ((TextBlock)viewer.FindName("Statistics")).Text.Contains("№12 × 3"),
                "history switches to journal");
            if (preview)
            {
                Directory.CreateDirectory("research/v0.2.8");
                Save(viewer, "research/v0.2.8/history.png");
                File.Copy(export, "research/v0.2.8/demo.txt", true);
            }
            viewer.Close();
            RunHistory.Save(folder, run with { Diagnostics = trace with { Window = [events[0] with { Second = 999 }] } });
            Check(RunHistory.Load(root).Count == 0, "reject out-of-session errors");
            var path = Path.Combine(folder, "telemetry.json");
            var old = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            old.Remove("Diagnostics");
            File.WriteAllText(path, old.ToJsonString());
            Check(RunHistory.Load(root).Single().Diagnostics == null, "pre-0.2.8 record without details");
            var flood = new ErrorTracker();
            for (int i = 0; i <= ErrorTracker.Limit; i++)
            {
                flood.Observe(i, step with { Errors = i + 1 }, sequence);
                flood.ReadLines(i, "Error in test 0\n");
            }
            var bounded = flood.Snapshot();
            Check(bounded.Valid(2000) && bounded.Window.Length == ErrorTracker.Limit &&
                bounded.Journal.Length == ErrorTracker.Limit && bounded.LogLines == ErrorTracker.Limit + 1 &&
                bounded.JournalTotals[0] == ErrorTracker.Limit + 1 && DiagnosticReport.Statistics(bounded, true).Contains("Первые"), "bounded details keep totals and mark partial statistics");
        }
        finally { Directory.Delete(root, true); }
    }
}
