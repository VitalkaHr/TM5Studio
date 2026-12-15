using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Studio;

internal static class Tm5Window
{
    // Static controls observed in the supported, hash-checked TM5 0.13.1.
    const int Cycle = 400, Step = 453, Errors = 402, Remaining = 452, Configuration = 450;
    const uint GetText = 0x000D, AbortIfHung = 2;

    [DllImport("user32.dll")] static extern nint GetDlgItem(nint window, int id);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(nint control, StringBuilder name, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern nint SendMessageTimeout(nint control, uint message, nuint size,
        [Out] StringBuilder text, uint flags, uint milliseconds, out nuint result);

    [DllImport("user32.dll")] static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] static extern nint GetLastActivePopup(nint window);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint window);

    internal static void SetMinimized(Process process, bool minimize)
    {
        const int swMinimize = 6, swRestore = 9;
        process.Refresh();
        var window = process.MainWindowHandle;
        if (window == 0 || GetWindowThreadProcessId(window, out uint pid) == 0 ||
            pid != process.Id || GetDlgItem(window, Configuration) == 0) return;
        if (minimize)
        {
            if (IsWindowEnabled(window)) ShowWindowAsync(window, swMinimize);
            return;
        }
        ShowWindowAsync(window, swRestore);
        var popup = GetLastActivePopup(window);
        if (popup != 0 && GetWindowThreadProcessId(popup, out uint owner) != 0 && owner == pid)
            SetForegroundWindow(popup);
    }

    public static TestProgress? Read(Process process)
    {
        process.Refresh();
        var window = process.MainWindowHandle;
        if (window == 0 || !Owned(window) || GetDlgItem(window, Configuration) == 0) return null;
        return TestProgress.Parse(Field(Cycle), Field(Step), Field(Errors), Field(Remaining));

        bool Owned(nint handle) => GetWindowThreadProcessId(handle, out uint pid) != 0 && pid == process.Id;
        string Field(int id)
        {
            var control = GetDlgItem(window, id);
            if (control == 0 || !Owned(control)) return "";
            var buffer = new StringBuilder(64);
            if (GetClassName(control, buffer, buffer.Capacity) == 0 || buffer.ToString() != "Static") return "";
            buffer.Clear();
            return SendMessageTimeout(control, GetText, (nuint)buffer.Capacity, buffer,
                AbortIfHung, 60, out _) != 0 ? buffer.ToString().Trim() : "";
        }
    }
}
