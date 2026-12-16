using System.IO;
using System.Windows;
using Studio;

partial class Tests
{
    static void CheckCrashReports()
    {
        var root = Path.Combine("research", "crash-tests", Guid.NewGuid().ToString("N"));
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Check(CrashLog.Folder == Path.Combine(Engine.Data, "Crashes"), "crash folder follows application storage");
        try
        {
            throw new InvalidOperationException("outer " + home, new IOException("inner failure"));
        }
        catch (InvalidOperationException ex)
        {
            var path = CrashLog.Write("unit", ex, folder: root)!;
            var text = File.ReadAllText(path);
            Check(text.Contains("inner failure") && text.Contains("outer") && text.Contains("CheckCrashReports")
                && text.Contains("HRESULT") && text.Contains("System.InvalidOperationException"), "crash details and stack");
            Check(home.Length <= 3 || !text.Contains(home, StringComparison.OrdinalIgnoreCase), "redacted user profile");
            Check(CrashLog.Write("blocked", ex, folder: path) == null && File.ReadAllText(path) == text,
                "unwritable log destination preserves original report");
        }
        var files = new string?[8];
        Parallel.For(0, files.Length, i => files[i] = CrashLog.Write("MemCore", null, unchecked((int)0xc0000005), root));
        Check(files.Distinct().Count() == files.Length && files.All(f => f != null && File.ReadAllText(f).Contains("0xC0000005")),
            "concurrent exit reports have unique paths");
    }

    // Only the test executable can request this probe, inside an isolated portable copy.
    static void ProbeDispatcher(Application app)
    {
        Check(Engine.Portable, "isolated portable crash probe");
        CrashLog.Install("Studio");
        CrashLog.Stage = "Synthetic startup";
        Startup.ObserveDispatcher(app);
        app.Dispatcher.BeginInvoke(new Action(() => throw new InvalidOperationException("dispatcher probe")));
        try { app.Run(); }
        catch (InvalidOperationException ex) when (ex.Message == "dispatcher probe")
        {
            var path = CrashLog.Fatal("Main", ex);
            Check(path != null && File.ReadAllText(path).Contains("Source: WPF Dispatcher") &&
                File.ReadAllText(path).Contains("Synthetic startup"), "dispatcher error propagated and recorded");
            return;
        }
        throw new Exception("Dispatcher exception was swallowed");
    }
}
