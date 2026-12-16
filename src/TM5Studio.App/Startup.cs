using System.Runtime.CompilerServices;
using System.Windows;

namespace Studio;

internal static class Startup
{
    [STAThread]
    public static int Main(string[] args)
    {
        string role = args.FirstOrDefault() switch
        {
            "--host" => "TM5 host",
            "--sensors" => "Sensors",
            _ => "Studio"
        };
        CrashLog.Install(role);
        try
        {
            if (role == "TM5 host") return Engine.Host(args);
            if (role == "Sensors") return Sensors.Run(args);
            return RunWindow();
        }
        catch (Exception ex)
        {
            var path = CrashLog.Fatal("Main", ex);
            if (role == "Studio")
            {
                try
                {
                    var location = path == null ? "Не удалось записать журнал. Проверьте доступ к папке данных."
                        : $"Журнал сбоя сохранён в файле\n{path}";
                    MessageBox.Show($"Работа TM5 Studio прервана.\n{ex.GetBaseException().Message}\n\n{location}",
                        "TM5 Studio", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                catch (Exception) { /* The desktop itself may be unavailable. */ }
            }
            return 2;
        }
    }

    // Install process-level logging before loading the WPF window.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int RunWindow()
    {
        CrashLog.Stage = "WPF initialization";
        var app = new Application();
        ObserveDispatcher(app);
        CrashLog.Stage = "Main window";
        return app.Run(new MainWindow());
    }

    internal static void ObserveDispatcher(Application app)
    {
        app.DispatcherUnhandledException += (_, e) => CrashLog.Fatal("WPF Dispatcher", e.Exception);
    }
}
