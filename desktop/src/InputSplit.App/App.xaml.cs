using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using InputSplit.App.Infrastructure;
using InputSplit.App.Services;
using InputSplit.App.ViewModels;
using InputSplit.Core;

namespace InputSplit.App;

public partial class App : Application
{
    private const string MutexName = @"Local\InputSplit.Desktop.SingleInstance";
    private const string ShowEventName = @"Local\InputSplit.Desktop.Show";
    private const string ExitEventName = @"Local\InputSplit.Desktop.Exit";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _showEvent;
    private EventWaitHandle? _exitEvent;
    private RegisteredWaitHandle? _showWait;
    private RegisteredWaitHandle? _exitWait;
    private AppLog? _log;
    private SettingsStore? _settingsStore;
    private HelperClient? _helper;
    private SeatCoordinator? _seats;
    private AppHost? _host;
    private OverlayService? _overlay;
    private NoticeWindows? _notices;
    private GameBarGuard? _gameBar;
    private ControllerAlertService? _controllerAlerts;
    private MainViewModel? _main;
    private MainWindow? _window;
    private TrayService? _tray;

    private bool _exiting;
    private bool _trayHintShown;
    private bool _togglingHotkey;
    private int? _lastHotkeySlot;
    private string _previousStatus = BackendStatus.Starting;
    private readonly IsolationPhase[] _previousPhases = new IsolationPhase[SeatRules.SeatCount];
    private readonly SessionSnapshot?[] _runningSnapshots = new SessionSnapshot?[SeatRules.SeatCount];
    private bool _onboardingChecked;
    private bool _windowActive;
    private DispatcherTimer? _startupTrimTimer;
    private DispatcherTimer? _windowBoundsTimer;
    private bool _windowPlacementReady;
    private bool _windowBoundsDirty;
    private bool _appliedDarkTheme;

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var args = e.Args ?? [];
        var startHiddenArg = args.Any(a => string.Equals(a, "--hidden", StringComparison.OrdinalIgnoreCase) ||
                                           string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
        var exitArg = args.Any(a => string.Equals(a, "--exit", StringComparison.OrdinalIgnoreCase));

        _instanceMutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        if (!createdNew)
        {
            // Another InputSplit is already running: forward the request (show or exit) and leave.
            SignalExistingInstance(exitArg);
            _instanceMutex.Dispose();
            _instanceMutex = null;
            Shutdown(0);
            return;
        }
        if (exitArg)
        {
            // --exit only asks a running instance to stop; with none running there is nothing to do.
            _instanceMutex.ReleaseMutex();
            _instanceMutex.Dispose();
            _instanceMutex = null;
            Shutdown(0);
            return;
        }

        // The events live as long as the mutex owner; thread-pool waits forward requests to the UI thread.
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        _showWait = ThreadPool.RegisterWaitForSingleObject(
            _showEvent,
            (_, timedOut) =>
            {
                if (timedOut || _exiting) return;
                Dispatcher.BeginInvoke(() => ShowMainWindow());
            },
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);

        _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
        _exitWait = ThreadPool.RegisterWaitForSingleObject(
            _exitEvent,
            (_, timedOut) =>
            {
                if (timedOut) return;
                Dispatcher.BeginInvoke(RequestExit);
            },
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);

        _log = new AppLog(NativePaths.LogsDirectory);
        _settingsStore = new SettingsStore(NativePaths.SettingsPath, _log);
        var settings = _settingsStore.Load();
        _log.Verbose = settings.VerboseLogging;
        _log.Info($"InputSplit {NativePaths.AppVersion} starting (WPF desktop shell)");

        ThemeService.Apply(settings.Theme);
        _appliedDarkTheme = ThemeService.IsDark;

        _helper = new HelperClient(NativePaths.FindHelperExecutable(), _log);
        _seats = new SeatCoordinator(_helper, _log);
        _host = new AppHost(_log, _settingsStore, _helper, _seats);
        _host.ApplyUpdateHandler = ApplyUpdateAsync;
        _host.Updates.Found += OnUpdateFound;
        _overlay = new OverlayService(_helper, _seats, new OverlayWindows(), _log);
        _notices = new NoticeWindows();
        _gameBar = new GameBarGuard(
            new RegExeGameBarSetting(),
            Path.Combine(NativePaths.AppDataDirectory, "gamebar-restore.json"),
            message => _log?.Warn(message));
        _ = _gameBar.RecoverAsync();
        _controllerAlerts = new ControllerAlertService(
            _helper, _seats, _settingsStore, _log, _notices,
            (text, good) => Dispatcher.BeginInvoke(() =>
            {
                if (_host?.Settings.Notifications == true)
                    _tray?.ShowBalloon("InputSplit", text, warning: !good);
            }));
        _host.SettingsChanged += OnHostSettingsChanged;
        _host.ApplyPreferences();

        _main = new MainViewModel(_host);
        _window = new MainWindow { DataContext = _main };
        MainWindow = _window;
        _window.IsVisibleChanged += (_, _) => UpdateWindowActive();
        _window.StateChanged += (_, _) =>
        {
            UpdateWindowActive();
            ScheduleWindowBoundsSave();
        };
        _window.LocationChanged += (_, _) => ScheduleWindowBoundsSave();
        _window.SizeChanged += (_, _) => ScheduleWindowBoundsSave();
        _window.Closing += (_, _) => FlushWindowBounds();

        _tray = new TrayService(
            open: () => ShowMainWindow(),
            openSettings: () => ShowMainWindow("settings"),
            stopIsolation: () => _ = StopFromTrayAsync(),
            exit: RequestExit,
            playProfile: id => _ = PlayProfileFromTrayAsync(id),
            profiles: TrayProfiles,
            toastClosed: TrimWorkingSetIfInactive);

        _startupTrimTimer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(3) };
        _startupTrimTimer.Tick += (_, _) =>
        {
            _startupTrimTimer?.Stop();
            _startupTrimTimer = null;
            if (_exiting) return;
            if (_windowActive) TrimWorkingSetPages();
            else TrimWorkingSet();
        };
        _startupTrimTimer.Start();

        _helper.StateChanged += OnBackendStateChanged;
        _helper.EventReceived += OnHelperEvent;
        _seats.Changed += OnSeatChanged;
        _seats.Outcome += OnSeatOutcome;

        WindowChrome.Attach(_window);
        new WindowInteropHelper(_window).EnsureHandle();
        RestoreWindowPlacement(settings);

        var startHidden = startHiddenArg || settings.StartMinimized;
        if (!startHidden) ShowMainWindow();

        _ = StartHelperAsync();
    }

    private static void SignalExistingInstance(bool exit)
    {
        // The owner may still be creating its events right after acquiring the mutex.
        var name = exit ? ExitEventName : ShowEventName;
        for (var attempt = 0; attempt < 12; attempt++)
        {
            try
            {
                using var handle = EventWaitHandle.OpenExisting(name);
                handle.Set();
                return;
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                Thread.Sleep(150);
            }
        }
    }

    private async Task StartHelperAsync()
    {
        if (_helper is null) return;
        try
        {
            await _helper.StartAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log?.Error($"Helper start failed: {ex.Message}");
        }
    }

    // ----- window / tray ---------------------------------------------------------------

    private void UpdateWindowActive()
    {
        if (_window is null || _main is null) return;
        var active = _window.IsVisible && _window.WindowState != WindowState.Minimized;
        if (active == _windowActive) return;
        _windowActive = active;
        _main.SetWindowActive(active);
        if (!active) TrimWorkingSet();
    }

    private void TrimWorkingSetIfInactive()
    {
        if (!_windowActive && !_exiting) TrimWorkingSet();
    }

    // Hidden to the tray or minimized: hand resident pages back to Windows until shown again.
    private static void TrimWorkingSet()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        TrimWorkingSetPages();
    }

    private static void TrimWorkingSetPages() =>
        SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));

    // ----- window placement -------------------------------------------------------------

    /// <summary>Applies the last saved placement (clamped to the current desktop) before first show.</summary>
    private void RestoreWindowPlacement(AppSettings settings)
    {
        if (_window is null) return;
        _window.WindowStartupLocation = WindowStartupLocation.Manual;
        var work = SystemParameters.WorkArea;
        var area = new WindowPlacementArea(
            SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth,
            SystemParameters.VirtualScreenHeight,
            work.Left,
            work.Top,
            work.Width,
            work.Height);
        var bounds = WindowPlacement.Clamp(settings.WindowBounds, area);
        _window.Left = bounds.Left;
        _window.Top = bounds.Top;
        _window.Width = bounds.Width;
        _window.Height = bounds.Height;
        if (bounds.Maximized) _window.WindowState = WindowState.Maximized;
    }

    private void ScheduleWindowBoundsSave()
    {
        if (!_windowPlacementReady || _exiting || _window is null) return;
        if (!CaptureWindowBounds()) return;
        if (_windowBoundsTimer is null)
        {
            _windowBoundsTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(450),
            };
            _windowBoundsTimer.Tick += (_, _) => FlushWindowBounds();
        }
        _windowBoundsTimer.Stop();
        _windowBoundsTimer.Start();
    }

    private void FlushWindowBounds()
    {
        _windowBoundsTimer?.Stop();
        if (!_windowPlacementReady || _window is null) return;
        CaptureWindowBounds();
        if (_exiting || !_windowBoundsDirty || _settingsStore is null) return;
        _windowBoundsDirty = false;
        _ = SaveWindowBoundsAsync();
    }

    private async Task SaveWindowBoundsAsync()
    {
        if (_settingsStore is null) return;
        try
        {
            await _settingsStore.SaveAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log?.Warn($"Window placement save failed: {ex.Message}");
        }
    }

    /// <summary>Records the normal window rectangle (and maximized state) if it changed.</summary>
    private bool CaptureWindowBounds()
    {
        if (!_windowPlacementReady || _window is null || _host is null) return false;
        var state = _window.WindowState;
        // Minimized windows report their old normal position; keep the last valid placement.
        if (state == WindowState.Minimized) return false;

        WindowBounds captured;
        if (state == WindowState.Maximized)
        {
            var restore = _window.RestoreBounds;
            if (restore.IsEmpty || !IsUsable(restore.Width) || !IsUsable(restore.Height) ||
                !double.IsFinite(restore.Left) || !double.IsFinite(restore.Top)) return false;
            captured = new WindowBounds
            {
                Left = Math.Round(restore.Left),
                Top = Math.Round(restore.Top),
                Width = Math.Round(restore.Width),
                Height = Math.Round(restore.Height),
                Maximized = true,
            };
        }
        else
        {
            var width = _window.ActualWidth > 0 ? _window.ActualWidth : _window.Width;
            var height = _window.ActualHeight > 0 ? _window.ActualHeight : _window.Height;
            if (!IsUsable(width) || !IsUsable(height) ||
                !double.IsFinite(_window.Left) || !double.IsFinite(_window.Top)) return false;
            captured = new WindowBounds
            {
                Left = Math.Round(_window.Left),
                Top = Math.Round(_window.Top),
                Width = Math.Round(width),
                Height = Math.Round(height),
                Maximized = false,
            };
        }

        if (_host.Settings.WindowBounds is { } current && SameWindowBounds(current, captured)) return false;
        _host.Settings.WindowBounds = captured;
        _windowBoundsDirty = true;
        return true;
    }

    private void CaptureWindowBoundsOnUiThread()
    {
        if (_window is null) return;
        if (_window.Dispatcher.CheckAccess())
        {
            CaptureWindowBounds();
            return;
        }
        try
        {
            _window.Dispatcher.Invoke(() => CaptureWindowBounds());
        }
        catch (Exception ex) when (ex is TaskCanceledException or InvalidOperationException)
        {
        }
    }

    private static bool IsUsable(double value) => double.IsFinite(value) && value > 0;

    private static bool SameWindowBounds(WindowBounds a, WindowBounds b) =>
        a.Maximized == b.Maximized &&
        Math.Abs(a.Left - b.Left) < 0.01 &&
        Math.Abs(a.Top - b.Top) < 0.01 &&
        Math.Abs(a.Width - b.Width) < 0.01 &&
        Math.Abs(a.Height - b.Height) < 0.01;

    public void ShowMainWindow(string? page = null)
    {
        if (_exiting || _window is null) return;
        if (!_window.Dispatcher.CheckAccess())
        {
            _window.Dispatcher.BeginInvoke(() => ShowMainWindow(page));
            return;
        }
        if (page is not null) _main?.Navigate(page);
        if (!_window.IsVisible) _window.Show();
        _windowPlacementReady = true;
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        if (!_window.IsActive)
        {
            // Windows only lets the foreground change through user input; a brief topmost flip is the reliable fallback.
            _window.Topmost = true;
            _window.Topmost = false;
        }
        _window.Focus();
        MaybeShowOnboarding();
    }

    /// <summary>Shows the welcome guide once per run, after the window is on screen and the helper is up.</summary>
    private void MaybeShowOnboarding()
    {
        if (_onboardingChecked || _host is null || _window is null) return;
        if (!_window.IsVisible || _host.Settings.OnboardingCompleted) return;
        var status = _host.Helper.State.Status;
        if (status is BackendStatus.Starting or BackendStatus.Restarting) return;
        _onboardingChecked = true;
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            if (_host is not null && !_host.Settings.OnboardingCompleted) _host.ShowOnboarding();
        }));
    }

    /// <summary>Called from MainWindow.OnClosing: returns false when the close should turn into hide-to-tray.</summary>
    public bool AllowWindowClose()
    {
        if (_exiting) return true;
        if (_host is null || !_host.Settings.CloseToTray)
        {
            // The window is going away for real; shut the process down through the normal exit path.
            RequestExit();
            return true;
        }
        _window?.Hide();
        if (!_trayHintShown)
        {
            _trayHintShown = true;
            _tray?.ShowBalloon("InputSplit is still running", "Isolation keeps working in the background. Right-click the tray icon to exit.");
        }
        return false;
    }

    // ----- updates ---------------------------------------------------------------------

    private string? _pendingUpdateScript;

    private Task ApplyUpdateAsync(string packagePath, string version)
    {
        // Re-verify right before staging: the file may have changed after the check.
        var digest = _host?.Updates.ReadyInstallerDigest;
        if (digest is null || !UpdateInstaller.VerifyDigest(packagePath, digest))
            throw new InvalidOperationException("The downloaded update failed its checksum.");
        PreparePendingUpdate(packagePath, version);
        Dispatcher.BeginInvoke(RequestExit);
        return Task.CompletedTask;
    }

    private void PreparePendingUpdate(string packagePath, string version)
    {
        if (_pendingUpdateScript is not null) return;
        var staging = UpdateInstaller.Extract(packagePath, version);
        var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, ProductInfo.AppExeName);
        var installDirectory = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        _pendingUpdateScript = UpdateInstaller.WriteApplyScript(staging, installDirectory, exe, Environment.ProcessId);
        _log?.Info($"Update {version} staged; it installs when InputSplit exits");
    }

    private void OnUpdateFound(UpdateFound found)
    {
        if (_host is null || !_host.Settings.Notifications) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (found.Ready)
                _tray?.ShowBalloon($"InputSplit {found.Version} is ready",
                    "It installs when you restart InputSplit. Open Settings to restart now.");
            else
                _tray?.ShowBalloon($"InputSplit {found.Version} is available",
                    "Open InputSplit to see the update.");
        });
    }

    public void RequestExit()
    {
        if (_exiting) return;
        // Capture on the UI thread before any awaits: the window may be shutting down by then.
        CaptureWindowBoundsOnUiThread();
        _exiting = true;
        _ = ExitAsync();
    }

    private async Task ExitAsync()
    {
        _log?.Info("InputSplit exiting");
        try
        {
            var overlay = _overlay;
            _overlay = null;
            overlay?.Dispose();
            _main?.Automatic.Dispose();
            _controllerAlerts?.Dispose();
            if (_seats is not null)
            {
                try
                {
                    await _seats.StopAllAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _log?.Warn($"Stop on exit: {ex.Message}");
                }
            }
            if (_gameBar is not null)
            {
                try
                {
                    await _gameBar.SetAsync(false).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _log?.Warn($"Game Bar restore: {ex.Message}");
                }
            }
            if (_settingsStore is not null)
            {
                try
                {
                    await _settingsStore.SaveAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _log?.Warn($"Settings on exit: {ex.Message}");
                }
            }
            if (_helper is not null)
            {
                try
                {
                    await _helper.StopAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _log?.Warn($"Helper stop on exit: {ex.Message}");
                }
            }
            if (_pendingUpdateScript is null && _host is not null)
            {
                var package = _host.Updates.ReadyInstallerPath;
                var digest = _host.Updates.ReadyInstallerDigest;
                var version = _host.Updates.State.LatestVersion;
                if (package is not null && digest is not null && version is not null &&
                    UpdateInstaller.VerifyDigest(package, digest))
                {
                    try
                    {
                        PreparePendingUpdate(package, version);
                    }
                    catch (Exception ex)
                    {
                        _log?.Warn($"Could not stage the update: {ex.Message}");
                    }
                }
            }
        }
        finally
        {
            await Dispatcher.InvokeAsync(() =>
            {
                _notices?.Dispose();
                _notices = null;
                _tray?.Dispose();
                _tray = null;
                if (_pendingUpdateScript is string script)
                {
                    _pendingUpdateScript = null;
                    try
                    {
                        Process.Start(new ProcessStartInfo(
                            "powershell.exe",
                            $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{script}\"")
                        {
                            UseShellExecute = false,
                            CreateNoWindow = true,
                        });
                    }
                    catch (Exception ex)
                    {
                        _log?.Warn($"Could not start the update script: {ex.Message}");
                    }
                }
                _log?.Close();
                Shutdown(0);
            });
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _windowBoundsTimer?.Stop();
        _windowBoundsTimer = null;
        try
        {
            _showWait?.Unregister(null);
            _exitWait?.Unregister(null);
            _showEvent?.Dispose();
            _exitEvent?.Dispose();
            _tray?.Dispose();
        }
        catch (Exception)
        {
        }
        _instanceMutex?.ReleaseMutex();
        _instanceMutex?.Dispose();
        _instanceMutex = null;
        base.OnExit(e);
    }

    // ----- helper + session events -----------------------------------------------------

    private void OnBackendStateChanged(BackendState state)
    {
        var previous = _previousStatus;
        _previousStatus = state.Status;

        if (state.Status == BackendStatus.Ready && previous != BackendStatus.Ready)
        {
            _log?.Info($"Native helper ready (version {state.HelperVersion ?? "?"}, hook DLL {(state.HookDllFound ? "found" : "missing")})");
            _host?.ApplyHelperSettings();
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (state.Status == BackendStatus.Crashed && _host is not null && _host.Settings.Notifications)
            {
                _tray?.ShowBalloon("Native helper stopped",
                    "The helper crashed and could not be restarted. Open InputSplit and press Retry.", warning: true);
            }
            MaybeShowOnboarding();
        });
    }

    private void OnHelperEvent(HelperEvent helperEvent)
    {
        switch (helperEvent.Name)
        {
            case "log":
                try
                {
                    var entry = helperEvent.Data.Deserialize<LogEvent>(JsonDefaults.Options);
                    if (entry is not null) _log?.Log(entry.Level, entry.Source, entry.Message);
                }
                catch (JsonException)
                {
                }
                break;
            case "gamepadHotkey":
                try
                {
                    var hotkey = helperEvent.Data.Deserialize<GamepadHotkey>(JsonDefaults.Options);
                    if (hotkey is not null && hotkey.Slot is >= 0 and <= 3)
                    {
                        var slot = hotkey.Slot;
                        // Arrives on the helper read loop; the dashboard it starts lives on the UI thread.
                        Dispatcher.BeginInvoke(() => _ = HandleGamepadHotkeyAsync(slot));
                    }
                }
                catch (JsonException)
                {
                }
                break;
            case "overlayHotkey":
                try
                {
                    var hotkey = helperEvent.Data.Deserialize<GamepadHotkey>(JsonDefaults.Options);
                    if (hotkey is not null && hotkey.Slot is >= 0 and <= 3)
                    {
                        var slot = hotkey.Slot;
                        Dispatcher.BeginInvoke(() => _ = HandleOverlayHotkeyAsync(slot));
                    }
                }
                catch (JsonException)
                {
                }
                break;
        }
    }

    private async Task HandleOverlayHotkeyAsync(int slot)
    {
        if (_host is null || _overlay is null || !_host.Settings.OverlayHotkeyEnabled) return;
        try
        {
            var result = await _overlay.ToggleAsync(slot);
            Rumble(slot, result == "nothing" ? "error" : result);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _host.Log.Warn($"Overlay shortcut failed: {ex.Message}");
        }
    }

    private void OnHostSettingsChanged()
    {
        if (_host is not null && !_host.Settings.OverlayHotkeyEnabled) _overlay?.CloseAll();
        SyncGameBar();
        RefreshThemeBrushesIfChanged();
    }

    // DynamicResource lookups follow a palette swap on their own. Brushes produced by
    // ToneToBrushConverter / StateToBrushConverter are plain objects captured when the binding was
    // evaluated, so after a runtime theme switch those bindings are re-evaluated once here.
    private void RefreshThemeBrushesIfChanged()
    {
        if (_appliedDarkTheme == ThemeService.IsDark) return;
        _appliedDarkTheme = ThemeService.IsDark;
        void Refresh()
        {
            foreach (Window window in Windows)
            {
                if (window.IsLoaded) ConverterBrushRefresh.Refresh(window);
            }
        }
        if (Dispatcher.CheckAccess()) Refresh();
        else Dispatcher.BeginInvoke(Refresh);
    }

    private static class ConverterBrushRefresh
    {
        private static readonly ConcurrentDictionary<Type, DependencyProperty[]> PropertyCache = new();

        public static void Refresh(DependencyObject root)
        {
            var pending = new Stack<DependencyObject>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                var node = pending.Pop();
                if (node is Visual)
                {
                    var count = VisualTreeHelper.GetChildrenCount(node);
                    for (var i = 0; i < count; i++) pending.Push(VisualTreeHelper.GetChild(node, i));
                }
                foreach (var property in PropertiesFor(node.GetType()))
                {
                    BindingExpression? expression;
                    try
                    {
                        expression = BindingOperations.GetBindingExpression(node, property);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
                    {
                        continue;
                    }
                    if (expression?.ParentBinding.Converter is ToneToBrushConverter or StateToBrushConverter)
                        expression.UpdateTarget();
                }
            }
        }

        private static DependencyProperty[] PropertiesFor(Type type) => PropertyCache.GetOrAdd(type, static t =>
        {
            var found = new List<DependencyProperty>();
            for (var current = t; current is not null && current != typeof(object); current = current.BaseType)
            {
                foreach (var field in current.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    if (field.FieldType == typeof(DependencyProperty) && field.GetValue(null) is DependencyProperty property)
                        found.Add(property);
                }
            }
            return found.ToArray();
        });
    }

    private void SyncGameBar()
    {
        if (_gameBar is null || _host is null || _seats is null) return;
        var blocked = _host.Settings.BlockGameBarButton && _seats.All().Any(view => view.IsLive);
        _ = _gameBar.SetAsync(blocked);
    }

    private async Task HandleGamepadHotkeyAsync(int slot)
    {
        if (_host is null || _seats is null || _main is null) return;
        if (_togglingHotkey || !_host.Settings.GamepadHotkeyEnabled) return;
        _togglingHotkey = true;
        _lastHotkeySlot = slot;
        _host.Log.Info($"Controller shortcut pressed on slot {slot + 1}");
        try
        {
            var stopSeat = SeatToStop(slot);
            if (stopSeat is not null)
            {
                try
                {
                    await _seats.StopAsync(stopSeat.Value);
                    Rumble(slot, "off");
                }
                catch (HelperException ex)
                {
                    _host.Log.Warn($"Controller shortcut could not stop isolation: {ex.Message}");
                    Rumble(slot, "error");
                }
                return;
            }

            if (_host.Helper.State.Status != BackendStatus.Ready) { Rumble(slot, "error"); return; }
            if (_seats.All().Any(s => s.Phase is IsolationPhase.Checking or IsolationPhase.Starting))
            {
                Rumble(slot, "error");
                return;
            }
            var free = _seats.FreeSeat(_host.Settings.TwoPlayers);
            if (free is null)
            {
                Rumble(slot, "error");
                return;
            }

            bool started;
            try
            {
                started = await _main.Dashboard.StartFromHotkeyAsync(free.Value, slot);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _host.Log.Warn($"Controller shortcut failed: {ex.Message}");
                started = false;
            }
            if (!started)
            {
                Rumble(slot, "error");
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_host is not null && _host.Settings.Notifications)
                        _tray?.ShowBalloon("Nothing to start", "Choose a game and at least one protection before using the controller shortcut.");
                });
            }
        }
        finally
        {
            _togglingHotkey = false;
        }
    }

    /// <summary>The seat the shortcut on <paramref name="slot"/> stops: that player's game, a shared game, or the only game.</summary>
    private int? SeatToStop(int slot)
    {
        if (_seats is null || _host is null) return null;
        var views = _seats.All();
        for (var seat = 0; seat < views.Count; seat++)
        {
            if (SeatRules.IsSeatTaken(views[seat]) && views[seat].ControllerSlot == slot) return seat;
        }
        for (var seat = 0; seat < views.Count; seat++)
        {
            if (SeatRules.IsSeatTaken(views[seat]) && views[seat].ControllerSlot is null) return seat;
        }
        var taken = Enumerable.Range(0, views.Count).Where(seat => SeatRules.IsSeatTaken(views[seat])).ToList();
        return _seats.FreeSeat(_host.Settings.TwoPlayers) is null && taken.Count == 1 ? taken[0] : null;
    }

    private void OnSeatChanged(SeatChange change)
    {
        SyncGameBar();
        Dispatcher.BeginInvoke(() => HandleSeatSnapshot(change.Seat, change.Snapshot));
    }

    private void OnSeatOutcome(SessionOutcome outcome)
    {
        var host = _host;
        if (host is null) return;
        _ = host.Compat.RecordAsync(outcome.ExeName, outcome.Outcome).ContinueWith(t =>
        {
            var error = t.Exception?.GetBaseException();
            if (error is not null) host.Log.Warn($"Compatibility memory: {error.Message}");
        }, TaskScheduler.Default);
    }

    private void HandleSeatSnapshot(int seat, SessionSnapshot snapshot)
    {
        if (_host is null) return;
        UpdateTray();

        var previous = _previousPhases[seat];
        _previousPhases[seat] = snapshot.Phase;
        if (snapshot.Phase == IsolationPhase.Running) _runningSnapshots[seat] = snapshot;
        if (previous == snapshot.Phase) return;

        var focused = _window is not null && _window.IsVisible && _window.IsActive;
        var exe = snapshot.Target?.ExeName ?? "The game";

        if (snapshot.Phase == IsolationPhase.Running)
        {
            var slot = snapshot.ControllerSlot ?? _lastHotkeySlot;
            Rumble(slot, "on");
            if (_host.Settings.Notifications && !focused)
                _tray?.ShowBalloon("Isolation started", $"{exe} keeps running in the background.");
            return;
        }

        // Play time counts from the start of isolation until it stops for any reason.
        if (previous == IsolationPhase.Running) RecordPlaytime(seat, snapshot);

        var wasLive = previous is IsolationPhase.Running or IsolationPhase.Starting or IsolationPhase.Stopping or IsolationPhase.Checking;
        if (!wasLive) return;

        if (previous is IsolationPhase.Running or IsolationPhase.Stopping) Rumble(snapshot.ControllerSlot ?? _lastHotkeySlot, "off");

        if (snapshot.Phase == IsolationPhase.Ended)
        {
            var unexpected = snapshot.ErrorMessage is not null;
            if (unexpected)
            {
                _host.Log.Warn($"Isolation ended unexpectedly: {snapshot.ErrorMessage}");
                if (_host.Settings.Notifications && !focused)
                    _tray?.ShowBalloon("Isolation ended", $"{exe} is back to normal. {snapshot.ErrorMessage}", warning: true);
            }
            else if (snapshot.EndedReason != SessionEndReasons.Stopped)
            {
                if (_host.Settings.Notifications && !focused)
                    _tray?.ShowBalloon("Isolation ended", $"{exe}: {FeatureCatalog.EndReasonText(snapshot.EndedReason)}");
            }
        }
        else if (snapshot.Phase == IsolationPhase.Failed)
        {
            if (_host.Settings.Notifications && !focused)
                _tray?.ShowBalloon("Could not start isolation", snapshot.ErrorMessage ?? "Isolation failed.", warning: true);
        }
    }

    private void UpdateTray()
    {
        if (_seats is null || _host is null || _tray is null) return;
        var live = _seats.All().Where(s => s.IsLive).ToList();
        var names = live
            .Select(s => s.Target?.ExeName)
            .Where(name => !string.IsNullOrEmpty(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        _tray.Update(live.Count > 0, names.Count > 0 ? string.Join(", ", names) : null,
            _host.Seats.FreeSeat(_host.Settings.TwoPlayers) is not null);
    }

    private void RecordPlaytime(int seat, SessionSnapshot snapshot)
    {
        var host = _host;
        if (host is null) return;
        var source = _runningSnapshots[seat] ?? snapshot;
        _runningSnapshots[seat] = null;
        if (source.Target is null || source.StartedAt is null) return;
        var durationMs = (long)Math.Max(0, (DateTimeOffset.UtcNow - source.StartedAt.Value).TotalMilliseconds);
        var exe = source.Target.ExeName;
        _ = host.Playtime.RecordSessionAsync(exe, durationMs).ContinueWith(t =>
        {
            var error = t.Exception?.GetBaseException();
            if (error is not null) host.Log.Warn($"Play time: {error.Message}");
        }, TaskScheduler.Default);
    }

    private void Rumble(int? slot, string pattern)
    {
        if (slot is not int value || _host is null || _helper is null) return;
        if (!_host.Settings.RumbleFeedback) return;
        if (_helper.State.Status != BackendStatus.Ready) return;
        _ = _helper.RequestAsync<JsonElement>("rumble", new { slot = value, pattern })
            .ContinueWith(t => { _ = t.Exception; }, TaskScheduler.Default);
    }

    private IReadOnlyList<TrayProfile> TrayProfiles()
    {
        if (_host is null) return [];
        return _host.Profiles.Profiles
            .OrderByDescending(p => p.LastUsedAt ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Take(6)
            .Select(p => new TrayProfile(p.Id, string.IsNullOrWhiteSpace(p.Name) ? p.ExeName : p.Name))
            .ToList();
    }

    private async Task PlayProfileFromTrayAsync(string profileId)
    {
        if (_main is null || _host is null) return;
        var profile = _host.Profiles.Profiles.FirstOrDefault(p => p.Id == profileId);
        var name = profile?.Name ?? "Profile";
        try
        {
            await _main.Automatic.PlayProfileAsync(profileId);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or HelperException)
        {
            _log?.Warn($"Tray play failed for {name}: {ex.Message}");
            _tray?.ShowBalloon("Could not play profile", ex.Message, warning: true);
        }
    }

    private async Task StopFromTrayAsync()
    {
        if (_seats is null) return;
        try
        {
            await _seats.StopAllAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log?.Warn($"Stop from tray: {ex.Message}");
        }
    }
}
