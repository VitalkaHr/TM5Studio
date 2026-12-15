using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Studio;

public static class Engine
{
    static readonly Dictionary<string, string> Hashes = JsonSerializer.Deserialize<Dictionary<string, string>>(
        JsonDocument.Parse(typeof(Engine).Assembly.GetManifestResourceStream("inventory.json")!)
        .RootElement)!;
    public static readonly string[] Profiles = Hashes.Keys.Where(k => k.EndsWith(".cfg"))
        .Select(k => Path.GetFileNameWithoutExtension(k)).ToArray();
    public static readonly int[] Minutes = [1, 5, 15, 30, 60, 90, 120, 180];
    public static readonly bool Portable = File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag"));
    public static string SavePath(string folder) => Portable && Path.GetFullPath(folder).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase)
        ? Path.GetRelativePath(AppContext.BaseDirectory, folder) : folder;
    public static string RestorePath(string? folder)
    {
        if (!string.IsNullOrWhiteSpace(folder))
        {
            try
            {
                var path = Portable ? Path.GetFullPath(folder, AppContext.BaseDirectory) : folder;
                if (!Portable || File.Exists(Path.Combine(path, "TM5.exe"))) return path;
            }
            catch (ArgumentException) { }
        }
        return Locate() ?? "";
    }
    public static readonly string Data = Portable ? Path.Combine(AppContext.BaseDirectory, "Data") : Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "TM5Studio");
    public static string Folder(Guid id) => Path.Combine(Data, "Runs", id.ToString("N"));
    public static string? Locate()
    {
        if (Portable)
        {
            var local = Path.Combine(AppContext.BaseDirectory, "TM5");
            return File.Exists(Path.Combine(local, "TM5.exe")) ? local : null;
        }
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            foreach (var sub in new[] { "TM5", "research/v0.13.1/original" })
            {
                var path = Path.Combine(dir.FullName, sub);
                if (File.Exists(Path.Combine(path, "TM5.exe"))) return path;
            }
        return null;
    }
    public static void Check(string source, int profile, string? target = null)
    {
        foreach (var key in new[] { "TM5.exe", "TM5.dll", "bin/MT0.dll", "bin/" + Profiles[profile] + ".cfg" })
        {
            var bytes = File.ReadAllBytes(Path.Combine(source, key));
            if (!Convert.ToHexStringLower(SHA256.HashData(bytes)).Equals(Hashes[key]))
                throw new InvalidDataException("Контрольная сумма не совпадает. " + key);
            if (target != null)
            {
                using var output = new FileStream(Path.Combine(target, key), FileMode.CreateNew);
                output.Write(bytes);
            }
        }
    }
    public static bool Busy()
    {
        var items = Process.GetProcessesByName("TM5");
        foreach (var p in items) p.Dispose();
        return items.Length != 0;
    }
    public static string Log(Guid id)
    {
        using var stream = new FileStream(Path.Combine(Folder(id), "Log.txt"), FileMode.Open,
            FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
    public static string Signal(Guid id) => @"Local\TM5Studio.Stop." + id.ToString("N");

    public static int Host(string[] args)
    {
        try
        {
            if (args.Length >= 7 && args[6] != HelperAccount.Current) return HelperAccount.Mismatch;
            if (args.Length is not (6 or 7 or 9) || !Guid.TryParseExact(args[1], "N", out var id)
                || !int.TryParse(args[2], out int profile) || !int.TryParse(args[3], out int minutes)
                || !Minutes.Contains(minutes) || args[4] is not ("9" or "10")) return 2;
            int target = 0, threads = 0;
            if (args.Length == 9 && (!int.TryParse(args[7], out target) || !int.TryParse(args[8], out threads))) return 2;
            using var stop = EventWaitHandle.OpenExisting(Signal(id));
            using var mutex = new Mutex(true, @"Local\TM5Studio.Engine", out bool first);
            if (!first || Busy()) return 3;
            var run = Folder(id);
            if (Directory.Exists(run)) return 2;
            Directory.CreateDirectory(Path.Combine(run, "bin"));
            Check(args[5], profile, run);
            File.WriteAllText(Path.Combine(run, "TM5.ini"), $"[Settings]\r\nCapable={args[4]}\r\nDebug Level=1\r\n");
            if (stop.WaitOne(0) || Busy()) return 3;
            var plan = args.Length == 9
                ? LaunchPlan.Calculate(MemoryState.Read(), new(target, threads, Native: target == 0),
                    Environment.ProcessorCount, args[4] == "10")
                : new LaunchPlan(0, -1, 0, null, null);
            if (plan.Error != null) return LaunchPlan.Refused;
            var info = new ProcessStartInfo(Path.Combine(run, "TM5.exe"),
                $"Config File=\"{Profiles[profile]}.cfg\" Minutes={minutes} {plan.Arguments}")
            { WorkingDirectory = run, UseShellExecute = false };
            using var windows = new WindowSignals(id);
            using var process = Process.Start(info)!;
            using var cancel = new CancellationTokenSource();
            var token = cancel.Token;
            var pid = process.Id;
            _ = Task.Run(() => ProgressFeed.Publish(id, pid, token));
            try { Watch(process, stop, windows); }
            finally { cancel.Cancel(); }
            return process.ExitCode == 0 ? 0 : 4;
        }
        catch (Exception) { return 2; }
    }

    public static void Watch(Process process, WaitHandle stop) => Watch(process, stop, null);

    static void Watch(Process process, WaitHandle stop, WindowSignals? windows)
    {
        var sinceClose = new Stopwatch();
        while (!process.WaitForExit(350))
        {
            try { windows?.Apply(process); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            { /* Window may have disappeared while the process was exiting. */ }
            if (!stop.WaitOne(0) || sinceClose.IsRunning && sinceClose.Elapsed < TimeSpan.FromSeconds(3)) continue;
            try
            {
                process.Refresh();
                if (process.CloseMainWindow()) sinceClose.Restart();
            }
            catch (InvalidOperationException) when (process.HasExited) { return; }
        }
    }
}
