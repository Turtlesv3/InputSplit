using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using InputSplit.App.Infrastructure;
using InputSplit.App.Views;
using InputSplit.Core;

namespace InputSplit.App.Services;

/// <summary>The overlay window side of the FPS readout, one window per player seat.</summary>
public interface IOverlayScreen : IDisposable
{
    /// <summary>
    /// Shows (or moves) the overlay of <paramref name="seat"/> on the monitor at
    /// <paramref name="monitor"/> (physical pixels, null: the primary monitor).
    /// Returns that monitor's refresh rate in Hz, if known.
    /// </summary>
    double? Show(int seat, PixelRect? monitor);

    void Update(int seat, OverlayContent content);

    void Hide(int seat);
}

/// <summary>
/// WPF side of the overlay window, mirroring src/main/overlay-window.ts: a 340x180 transparent,
/// click-through, never-focused, always-on-top window in the top-left corner of the monitor
/// showing the game. A game in exclusive fullscreen covers it; windowed and borderless games
/// do not. Placement and sizing use Win32 physical pixels because the helper reports monitor
/// bounds in physical pixels, while the content inside scales with the monitor DPI.
/// </summary>
public sealed class OverlayWindows : IOverlayScreen
{
    private const int Width = 340;
    private const int Height = 180;
    private const int Margin = 16;

    private const uint MonitorDefaultToPrimary = 1;
    private const uint MonitorDefaultToNearest = 2;
    private const int EnumCurrentSettings = -1;

    private static readonly IntPtr HwndTopmost = new(-1);
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const uint SwpNoOwnerZOrder = 0x0200;

    private readonly Dispatcher? _dispatcher;
    private readonly Dictionary<int, Entry> _windows = [];

    public OverlayWindows()
    {
        _dispatcher = Application.Current?.Dispatcher;
    }

    public double? Show(int seat, PixelRect? monitor)
    {
        // Resolve the monitor on the calling thread so the refresh rate can be returned right
        // away; all window work is posted to the UI thread without blocking the caller.
        var target = MonitorFor(monitor);
        Post(() =>
        {
            var entry = GetOrCreate(seat);
            entry.Monitor = monitor;
            Place(entry);
        });
        return target.RefreshHz;
    }

    public void Update(int seat, OverlayContent content) => Post(() =>
    {
        if (!_windows.TryGetValue(seat, out var entry)) return;
        entry.Window.Render(content);
        if (entry.Shown) return;
        entry.Shown = true;
        entry.Window.Opacity = 1;
        if (entry.Window.Content is FrameworkElement root)
            Motion.Reveal(root, fromX: 0, fromY: 8, fromScale: 1, fade: true, durationMs: 220);
    });

    public void Hide(int seat) => Post(() =>
    {
        if (_windows.Remove(seat, out var entry)) Close(entry);
    });

    public void Dispose()
    {
        var dispatcher = _dispatcher ?? Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;
        if (dispatcher.CheckAccess())
        {
            CloseAll();
            return;
        }
        try
        {
            dispatcher.Invoke(CloseAll);
        }
        catch (Exception ex) when (ex is TaskCanceledException or InvalidOperationException)
        {
        }
    }

    private void CloseAll()
    {
        foreach (var entry in _windows.Values.ToArray()) Close(entry);
        _windows.Clear();
    }

    private Entry GetOrCreate(int seat)
    {
        if (_windows.TryGetValue(seat, out var existing)) return existing;
        var window = new OverlayWindow
        {
            Left = 0,
            Top = 0,
            Opacity = 0,
            ShowInTaskbar = false,
            ShowActivated = false,
            Focusable = false,
            Topmost = true,
        };
        var entry = new Entry(window);
        window.DpiChanged += (_, _) => window.Dispatcher.BeginInvoke(() =>
        {
            // WPF applies its own suggested rect when the window lands on a monitor with another
            // scale; put it back on the game's monitor corner in physical pixels.
            if (_windows.TryGetValue(seat, out var current) && ReferenceEquals(current, entry) && !entry.Placing)
                Place(entry);
        });
        window.Closed += (_, _) =>
        {
            if (_windows.TryGetValue(seat, out var current) && ReferenceEquals(current, entry))
                _windows.Remove(seat);
        };
        _windows[seat] = entry;
        window.Show();
        return entry;
    }

    private static void Close(Entry entry)
    {
        try
        {
            entry.Window.Close();
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static void Place(Entry entry)
    {
        var window = entry.Window;
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        var target = MonitorFor(entry.Monitor);
        entry.Placing = true;
        try
        {
            var scale = DpiScaleOf(target.Handle);
            var width = (int)Math.Round(Width * scale, MidpointRounding.AwayFromZero);
            var height = (int)Math.Round(Height * scale, MidpointRounding.AwayFromZero);
            var margin = (int)Math.Round(Margin * scale, MidpointRounding.AwayFromZero);
            // Re-asserted every time: a borderless game may put itself on top as well.
            SetWindowPos(handle, HwndTopmost, target.Bounds.Left + margin, target.Bounds.Top + margin,
                width, height, SwpNoActivate | SwpShowWindow | SwpNoOwnerZOrder);
        }
        finally
        {
            entry.Placing = false;
        }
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

    private static MonitorTarget MonitorFor(PixelRect? bounds)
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
        {
            var hz = RefreshRateOf(info.DeviceName);
            return new MonitorTarget(monitor, info.Monitor, hz);
        }
        return new MonitorTarget(IntPtr.Zero,
            new NativeRect { Left = 0, Top = 0, Right = 1920, Bottom = 1080 }, null);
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

    private static double? RefreshRateOf(string deviceName)
    {
        if (string.IsNullOrEmpty(deviceName)) return null;
        try
        {
            var mode = new DevMode { DmDeviceName = "", DmFormName = "" };
            mode.DmSize = (ushort)Marshal.SizeOf<DevMode>();
            if (EnumDisplaySettingsW(deviceName, EnumCurrentSettings, ref mode) && mode.DmDisplayFrequency > 1)
                return mode.DmDisplayFrequency;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
        }
        return null;
    }

    private sealed class Entry(OverlayWindow window)
    {
        public OverlayWindow Window { get; } = window;
        public PixelRect? Monitor { get; set; }
        public bool Placing { get; set; }
        public bool Shown { get; set; }
    }

    private readonly record struct MonitorTarget(IntPtr Handle, NativeRect Bounds, double? RefreshHz);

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

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DmDeviceName;

        public ushort DmSpecVersion;
        public ushort DmDriverVersion;
        public ushort DmSize;
        public ushort DmDriverExtra;
        public uint DmFields;
        public int DmPositionX;
        public int DmPositionY;
        public uint DmDisplayOrientation;
        public uint DmDisplayFixedOutput;
        public short DmColor;
        public short DmDuplex;
        public short DmYResolution;
        public short DmTTOption;
        public short DmCollate;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DmFormName;

        public ushort DmLogPixels;
        public uint DmBitsPerPel;
        public uint DmPelsWidth;
        public uint DmPelsHeight;
        public uint DmDisplayFlags;
        public uint DmDisplayFrequency;
        public uint DmICMMethod;
        public uint DmICMIntent;
        public uint DmMediaType;
        public uint DmDitherType;
        public uint DmReserved1;
        public uint DmReserved2;
        public uint DmPanningWidth;
        public uint DmPanningHeight;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfoEx info);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy,
        uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsW(string deviceName, int modeNum, ref DevMode devMode);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);
}
