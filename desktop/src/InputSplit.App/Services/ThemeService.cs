using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace InputSplit.App.Services;

/// <summary>Applies the palette selected in Settings and keeps window title bars in sync.</summary>
public static class ThemeService
{
    public static bool IsDark { get; private set; } = true;

    public static void Apply(string theme)
    {
        var effective = theme switch
        {
            "light" => "light",
            "system" => IsSystemLight() ? "light" : "dark",
            _ => "dark",
        };
        IsDark = effective != "light";
        var application = Application.Current;
        if (application is null) return;
        var merged = application.Resources.MergedDictionaries;
        var dictionary = new ResourceDictionary
        {
            Source = new Uri($"Themes/{(IsDark ? "Dark" : "Light")}.xaml", UriKind.Relative),
        };
        if (merged.Count > 0) merged[0] = dictionary;
        else merged.Add(dictionary);
        foreach (Window window in application.Windows) WindowChrome.SetDarkTitleBar(window, IsDark);
    }

    public static bool IsSystemLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value != 0;
        }
        catch (Exception)
        {
            return false;
        }
    }
}

public static class WindowChrome
{
    private static readonly ConditionalWeakTable<Window, object> HookedWindows = [];
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmCornerRound = 2;
    private const int DwmColorNone = unchecked((int)0xFFFFFFFE);
    private const int WmGetMinMaxInfo = 0x0024;
    private const int WmWindowPosChanging = 0x0046;
    private const uint SwpNoSize = 0x0001;
    private const uint MonitorDefaultToNearest = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPos
    {
        public IntPtr Hwnd;
        public IntPtr HwndInsertAfter;
        public int X;
        public int Y;
        public int CX;
        public int CY;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public int Flags;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    public static void Attach(Window window)
    {
        window.SourceInitialized += (_, _) => InitializeChrome(window);
        if (new WindowInteropHelper(window).Handle != IntPtr.Zero) InitializeChrome(window);
    }

    private static void InitializeChrome(Window window)
    {
        ApplyChrome(window, ThemeService.IsDark);
        if (window.WindowStyle == WindowStyle.None) HookWindowProc(window);
    }

    private static void HookWindowProc(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        var source = HwndSource.FromHwnd(handle);
        if (source is null) return;
        // Keyed by window instance, not HWND: Windows reuses handle values after a window closes,
        // and a stale HWND entry would leave the next window on that handle without the clamps.
        if (!HookedWindows.TryAdd(window, new object())) return;
        source.AddHook(
            (IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                WindowProc(window, hwnd, msg, wParam, lParam, ref handled));
    }

    private static IntPtr WindowProc(
        Window window,
        IntPtr hwnd,
        int msg,
        IntPtr wParam,
        IntPtr lParam,
        ref bool handled)
    {
        if (msg == WmGetMinMaxInfo) ApplySizeLimits(window, hwnd, lParam);
        else if (msg == WmWindowPosChanging) ClampTrackedSize(window, hwnd, lParam);
        return IntPtr.Zero;
    }

    /// <summary>Keeps a borderless window inside the monitor work area and enforces its min/max resize limits.</summary>
    private static void ApplySizeLimits(Window window, IntPtr hwnd, IntPtr lParam)
    {
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero) return;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return;

        var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        var scale = GetDpiScale(hwnd);
        var minWidth = ToDevicePixels(window.MinWidth, scale);
        var minHeight = ToDevicePixels(window.MinHeight, scale);
        var maxWidth = ToDevicePixels(window.MaxWidth, scale);
        var maxHeight = ToDevicePixels(window.MaxHeight, scale);
        var workWidth = info.Work.Right - info.Work.Left;
        var workHeight = info.Work.Bottom - info.Work.Top;

        mmi.MaxPosition.X = info.Work.Left - info.Monitor.Left;
        mmi.MaxPosition.Y = info.Work.Top - info.Monitor.Top;
        mmi.MaxSize.X = workWidth;
        mmi.MaxSize.Y = workHeight;
        if (minWidth > 0) mmi.MinTrackSize.X = minWidth;
        if (minHeight > 0) mmi.MinTrackSize.Y = minHeight;
        mmi.MaxTrackSize.X = maxWidth > 0 ? Math.Min(workWidth, maxWidth) : workWidth;
        mmi.MaxTrackSize.Y = maxHeight > 0 ? Math.Min(workHeight, maxHeight) : workHeight;
        Marshal.StructureToPtr(mmi, lParam, false);
    }

    /// <summary>Backstop for programmatic resizes that skip the interactive sizing loop.</summary>
    private static void ClampTrackedSize(Window window, IntPtr hwnd, IntPtr lParam)
    {
        if (IsZoomed(hwnd) || IsIconic(hwnd)) return;
        var pos = Marshal.PtrToStructure<WindowPos>(lParam);
        if ((pos.Flags & SwpNoSize) != 0) return;

        var scale = GetDpiScale(hwnd);
        var minWidth = ToDevicePixels(window.MinWidth, scale);
        var minHeight = ToDevicePixels(window.MinHeight, scale);
        var changed = false;
        if (minWidth > 0 && pos.CX > 0 && pos.CX < minWidth)
        {
            pos.CX = minWidth;
            changed = true;
        }
        if (minHeight > 0 && pos.CY > 0 && pos.CY < minHeight)
        {
            pos.CY = minHeight;
            changed = true;
        }

        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor != IntPtr.Zero)
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                var workWidth = info.Work.Right - info.Work.Left;
                var workHeight = info.Work.Bottom - info.Work.Top;
                if (workWidth > 0 && pos.CX > workWidth)
                {
                    pos.CX = workWidth;
                    changed = true;
                }
                if (workHeight > 0 && pos.CY > workHeight)
                {
                    pos.CY = workHeight;
                    changed = true;
                }
            }
        }
        if (changed) Marshal.StructureToPtr(pos, lParam, false);
    }

    private static int ToDevicePixels(double dips, double scale)
    {
        if (double.IsNaN(dips) || double.IsInfinity(dips) || dips <= 0) return 0;
        return (int)Math.Ceiling(dips * scale);
    }

    private static double GetDpiScale(IntPtr hwnd)
    {
        var dpi = GetDpiForWindow(hwnd);
        return dpi > 0 ? dpi / 96.0 : 1.0;
    }

    private static void ApplyChrome(Window window, bool dark)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        ApplyDarkTitleBar(handle, dark);
        var round = DwmCornerRound;
        DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref round, sizeof(int));
        var none = DwmColorNone;
        DwmSetWindowAttribute(handle, DwmwaBorderColor, ref none, sizeof(int));
    }

    public static void SetDarkTitleBar(Window window, bool dark)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        ApplyDarkTitleBar(handle, dark);
    }

    private static void ApplyDarkTitleBar(IntPtr handle, bool dark)
    {
        var value = dark ? 1 : 0;
        if (DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref value, sizeof(int)) != 0)
            DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkModeBefore20H1, ref value, sizeof(int));
    }
}
