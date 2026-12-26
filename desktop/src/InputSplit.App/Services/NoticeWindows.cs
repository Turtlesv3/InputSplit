// Short banners at the top of the game's monitor ("Controller disconnected"), ported from
// src/main/notice-window.ts: click-through, never focused, always on top, closes itself.
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using InputSplit.App.Infrastructure;
using InputSplit.App.Views;
using InputSplit.Core;

namespace InputSplit.App.Services;

public sealed class NoticeWindows : IDisposable
{
    private const double Width = 560;
    private const double Height = 68;
    private const double MarginDip = 24;
    private const int ShowMs = 6000;

    private const uint MonitorDefaultToPrimary = 1;
    private const uint MonitorDefaultToNearest = 2;
    private static readonly IntPtr HwndTopmost = new(-1);
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const uint SwpNoOwnerZOrder = 0x0200;

    private readonly Dispatcher? _dispatcher;
    private readonly DispatcherTimer? _timer;
    private NoticeWindow? _window;
    private PixelRect? _monitor;

    public NoticeWindows()
    {
        _dispatcher = Application.Current?.Dispatcher;
        if (_dispatcher is not null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher) { Interval = TimeSpan.FromMilliseconds(ShowMs) };
            _timer.Tick += (_, _) => CloseOnUi();
        }
    }

    /// <summary>Shows <paramref name="text"/> on the monitor at <paramref name="monitor"/> (physical pixels; null: primary).</summary>
    public void Show(PixelRect? monitor, string text, bool good) => Post(() => ShowOnUi(monitor, text, good));

    public void Close() => Post(CloseOnUi);

    public void Dispose()
    {
        var dispatcher = _dispatcher ?? Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;
        if (dispatcher.CheckAccess())
        {
            CloseOnUi();
            return;
        }
        try
        {
            dispatcher.Invoke(CloseOnUi);
        }
        catch (Exception ex) when (ex is TaskCanceledException or InvalidOperationException)
        {
        }
    }

    private void ShowOnUi(PixelRect? monitor, string text, bool good)
    {
        if (_window is null)
        {
            var window = new NoticeWindow
            {
                Left = 0,
                Top = 0,
                Opacity = 0,
                ShowInTaskbar = false,
                ShowActivated = false,
                Focusable = false,
                Topmost = true,
            };
            window.DpiChanged += (_, _) => window.Dispatcher.BeginInvoke(() => Place(window, _monitor));
            _window = window;
            window.Show();
        }
        _monitor = monitor;
        _window.SetText(text, good);
        Place(_window, monitor);
        _window.Opacity = 1;
        if (Motion.Enabled && _window.Content is FrameworkElement root)
            Motion.Reveal(root, fromX: 0, fromY: -10, fromScale: 1, fade: true, durationMs: 220);
        _timer?.Stop();
        _timer?.Start();
    }

    private void CloseOnUi()
    {
        _timer?.Stop();
        var window = _window;
        _window = null;
        if (window is null) return;
        void CloseWindow()
        {
            try
            {
                window.Close();
            }
            catch (InvalidOperationException)
            {
            }
        }
        if (Motion.Enabled && window.IsVisible && window.Content is FrameworkElement root)
        {
            Motion.Dismiss(root, durationMs: 140, toX: 0, toY: -8, toScale: 1, completed: CloseWindow);
            return;
        }
        CloseWindow();
    }

    private void Place(NoticeWindow window, PixelRect? monitor)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        var target = MonitorFor(monitor);
        var scale = DpiScaleOf(target.Handle);
        var width = (int)Math.Round(Width * scale, MidpointRounding.AwayFromZero);
        var height = (int)Math.Round(Height * scale, MidpointRounding.AwayFromZero);
        var margin = (int)Math.Round(MarginDip * scale, MidpointRounding.AwayFromZero);
        var monitorWidth = target.Bounds.Right - target.Bounds.Left;
        var x = target.Bounds.Left + (monitorWidth - width) / 2;
        var y = target.Bounds.Top + margin;
        SetWindowPos(handle, HwndTopmost, x, y, width, height, SwpNoActivate | SwpShowWindow | SwpNoOwnerZOrder);
    }

    private void Post(Action action)
    {
        var dispatcher = _dispatcher ?? Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;
        if (dispatcher.CheckAccess())
        {
            action();
            return;
        }
        try
        {
            dispatcher.BeginInvoke(action);
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static (IntPtr Handle, NativeRect Bounds) MonitorFor(PixelRect? bounds)
    {
        IntPtr monitor;
        if (bounds is PixelRect rect)
        {
            var center = new NativePoint { X = rect.X + rect.Width / 2, Y = rect.Y + rect.Height / 2 };
            monitor = MonitorFromPoint(center, MonitorDefaultToNearest);
        }
        else
        {
            monitor = MonitorFromPoint(new NativePoint(), MonitorDefaultToPrimary);
        }
        var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>(), DeviceName = "" };
        if (monitor != IntPtr.Zero && GetMonitorInfoW(monitor, ref info))
            return (monitor, info.Monitor);
        return (IntPtr.Zero, new NativeRect { Left = 0, Top = 0, Right = 1920, Bottom = 1080 });
    }

    private static double DpiScaleOf(IntPtr monitor)
    {
        if (monitor == IntPtr.Zero) return 1.0;
        try
        {
            if (GetDpiForMonitor(monitor, 0, out var dpiX, out _) == 0 && dpiX > 0) return dpiX / 96.0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
        }
        return 1.0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public int Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfoEx info);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);
}
