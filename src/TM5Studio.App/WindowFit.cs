using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Studio;

internal static class WindowFit
{
    [StructLayout(LayoutKind.Sequential)]
    struct Bounds { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int Size; public Bounds Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint hwnd, out Bounds rect);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);

    internal static Size Initial(Size desired, Size work) =>
        new(Math.Min(desired.Width, Math.Floor(work.Width * .92)),
            Math.Min(desired.Height, Math.Floor(work.Height * .90)));

    // WPF sizes are DIPs. Monitor rectangles and SetWindowPos use screen coordinates.
    public static Action Attach(Window window, double minContentWidth, double minContentHeight,
        Func<double, double, Size>? adapt = null)
    {
        var desired = new Size(window.Width, window.Height);
        window.MinWidth = 320;
        window.MinHeight = 240;
        var panel = (FrameworkElement)window.Content;
        window.Content = null;
        var scroll = new ScrollViewer
        {
            Content = panel, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = window.Background, Focusable = false
        };
        window.Content = scroll;
        void Layout(double w, double h)
        {
            var limit = adapt?.Invoke(w, h) ?? new Size(minContentWidth, minContentHeight);
            bool vertical = h < limit.Height;
            bool horizontal = w - (vertical ? SystemParameters.VerticalScrollBarWidth : 0) < limit.Width;
            if (horizontal) h -= SystemParameters.HorizontalScrollBarHeight;
            vertical |= h < limit.Height;
            if (vertical) w -= SystemParameters.VerticalScrollBarWidth;
            scroll.HorizontalScrollBarVisibility = horizontal ? ScrollBarVisibility.Visible : ScrollBarVisibility.Disabled;
            scroll.VerticalScrollBarVisibility = vertical ? ScrollBarVisibility.Visible : ScrollBarVisibility.Disabled;
            panel.Width = Math.Max(limit.Width, Math.Floor(w));
            panel.Height = Math.Max(limit.Height, Math.Floor(h));
        }
        scroll.SizeChanged += (_, e) => Layout(e.NewSize.Width, e.NewSize.Height);
        var handle = new WindowInteropHelper(window);
        nint last = 0;
        bool pending = false;
        void Fit(bool first)
        {
            if (window.WindowState != WindowState.Normal || handle.Handle == 0) return;
            var monitor = MonitorFromWindow(handle.Handle, 2);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(monitor, ref info) || !GetWindowRect(handle.Handle, out var r)) return;
            bool changed = last != monitor;
            last = monitor;
            var area = info.Work;
            var dpi = VisualTreeHelper.GetDpi(window);
            var width = area.Right - area.Left;
            var height = area.Bottom - area.Top;
            var work = new Size(width / dpi.DpiScaleX, height / dpi.DpiScaleY);
            var fit = Initial(desired, work);
            // Preserve a manually resized window, but leave room on a smaller destination screen.
            if (changed && !first)
            {
                width = (int)Math.Floor(width * .92);
                height = (int)Math.Floor(height * .90);
            }
            int w = first || r.Right - r.Left > width ? (int)Math.Round(fit.Width * dpi.DpiScaleX) : r.Right - r.Left;
            int h = first || r.Bottom - r.Top > height ? (int)Math.Round(fit.Height * dpi.DpiScaleY) : r.Bottom - r.Top;
            int x = Math.Clamp(first ? (r.Right + r.Left - w) / 2 : r.Left, area.Left, area.Right - w);
            int y = Math.Clamp(first ? (r.Bottom + r.Top - h) / 2 : r.Top, area.Top, area.Bottom - h);
            if (x == r.Left && y == r.Top && w == r.Right - r.Left && h == r.Bottom - r.Top) return;
            SetWindowPos(handle.Handle, 0, x, y, w, h, 0x14); // keep z-order and activation
        }
        void Schedule()
        {
            if (pending) return;
            pending = true;
            window.Dispatcher.InvokeAsync(() => { pending = false; Fit(false); });
        }
        window.SourceInitialized += (_, _) =>
        {
            HwndSource.FromHwnd(handle.Handle)?.AddHook((nint hwnd, int msg, nint wp, nint lp, ref bool handled) =>
            {
                if (msg is 0x007e or 0x001a or 0x0232) Schedule(); // display, work area, end of move
                return 0;
            });
        };
        window.Loaded += (_, _) => Fit(true);
        window.StateChanged += (_, _) => Schedule();
        window.DpiChanged += (_, _) => Schedule();
        window.LocationChanged += (_, _) =>
        {
            if (last != 0 && MonitorFromWindow(handle.Handle, 2) != last) Schedule();
        };
        return () =>
        {
            if (scroll.ActualWidth > 0) Layout(scroll.ActualWidth, scroll.ActualHeight);
        };
    }
}
