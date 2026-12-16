using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace Studio;

// Keep the data path independent of Engine's embedded TM5 inventory during startup.
internal static class Storage
{
    internal static readonly bool Portable = File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag"));
    internal static readonly string Data = Portable ? Path.Combine(AppContext.BaseDirectory, "Data") :
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TM5Studio");
}

internal static class CrashLog
{
    internal static string Folder => Path.Combine(Storage.Data, "Crashes");
    internal static string Stage { get; set; } = "Startup";
    static string role = "Studio";
    static int reporting;
    static string? report;

    internal static void Install(string component)
    {
        role = component;
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception error) Fatal("AppDomain", error);
        };
    }

    // Dispatcher, Main and AppDomain can all see the same fatal error.
    internal static string? Fatal(string source, Exception error)
    {
        if (Interlocked.Exchange(ref reporting, 1) == 0)
            report = Write(source, error);
        return report;
    }

    internal static string? Write(string source, Exception? error, int? exitCode = null, string? folder = null)
    {
        try
        {
            folder ??= Folder;
            var now = DateTimeOffset.Now;
            var version = typeof(CrashLog).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            var details = error?.ToString() ?? "";
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (profile.Length > 3)
                details = details.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
            var text = new StringBuilder()
                .AppendLine($"TM5 Studio {version}")
                .AppendLine($"Time: {now:O}")
                .AppendLine($"System: {Environment.OSVersion.Version} {RuntimeInformation.ProcessArchitecture} / .NET {Environment.Version}")
                .AppendLine($"Portable: {Storage.Portable}")
                .AppendLine($"Process: {role} ({Environment.ProcessId})")
                .AppendLine($"Stage: {Stage}")
                .AppendLine($"Source: {source}");
            if (exitCode is int code) text.AppendLine($"Exit: {code} (0x{code:X8})");
            if (error != null) text.AppendLine($"HRESULT: 0x{error.HResult:X8}").AppendLine(details);
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"Crash-{now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.txt");
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            using var writer = new StreamWriter(file, new UTF8Encoding(true));
            writer.Write(text);
            writer.Flush();
            file.Flush(true);
            return path;
        }
        catch (Exception)
        {
            // A removed or read-only USB drive must not hide the original error.
            return null;
        }
    }
}
