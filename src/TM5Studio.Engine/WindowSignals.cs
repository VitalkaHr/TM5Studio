namespace Studio;

// Each session has its own events. The helper owns the TM5 PID, never accepting a window handle from another process.
public sealed class WindowSignals : IDisposable
{
    readonly EventWaitHandle restore;
    readonly EventWaitHandle minimize;
    public WindowSignals(Guid session)
    {
        var prefix = @"Local\TM5Studio.Window." + session.ToString("N");
        restore = new(false, EventResetMode.AutoReset, prefix + ".Show");
        minimize = new(false, EventResetMode.AutoReset, prefix + ".Minimize");
    }
    public void Show() => restore.Set();
    public void Minimize() => minimize.Set();

    internal void Apply(System.Diagnostics.Process target)
    {
        if (restore.WaitOne(0))
        {
            minimize.Reset();
            Tm5Window.SetMinimized(target, false);
        }
        else if (minimize.WaitOne(0)) Tm5Window.SetMinimized(target, true);
    }
    public void Dispose()
    {
        restore.Dispose();
        minimize.Dispose();
    }
}
