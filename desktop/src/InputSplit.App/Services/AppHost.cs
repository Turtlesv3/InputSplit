using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using InputSplit.App.Views;
using InputSplit.Core;

namespace InputSplit.App.Services;

public sealed record ToastMessage(string Title, string Body, string Tone, string? ActionLabel, Action? Action);

public sealed record ConfirmBullet(string Text, bool Danger = false);

public enum ConfirmTone
{
    Primary,
    Danger,
}

/// <summary>Shared services for the view models: persistence, live preference application, dialogs.</summary>
public sealed class AppHost
{
    public AppHost(AppLog log, SettingsStore settingsStore, HelperClient helper, SeatCoordinator seats)
    {
        Log = log;
        SettingsStore = settingsStore;
        Helper = helper;
        Seats = seats;
        Profiles = new ProfilesStore(NativePaths.ProfilesPath, log);
        Playtime = new PlaytimeStore(NativePaths.PlaytimePath, log);
        Compat = new CompatHistoryStore(NativePaths.CompatHistoryPath, log);
        Profiles.Load();
        Playtime.Load();
        Compat.Load();
    }

    public AppLog Log { get; }
    public SettingsStore SettingsStore { get; }
    public AppSettings Settings => SettingsStore.Settings;
    public HelperClient Helper { get; }
    public SeatCoordinator Seats { get; }
    public ProfilesStore Profiles { get; }
    public PlaytimeStore Playtime { get; }
    public CompatHistoryStore Compat { get; }
    public string Version => NativePaths.AppVersion;
    public string AppDataDirectory => NativePaths.AppDataDirectory;
    public string LogsDirectory => NativePaths.LogsDirectory;
    public string? HelperPath => Helper.ExecutablePath;

    public event Action? SettingsChanged;
    public event Action<ToastMessage>? ToastRequested;

    public void Toast(string title, string body = "", string tone = "neutral", string? actionLabel = null, Action? action = null)
    {
        try
        {
            ToastRequested?.Invoke(new ToastMessage(title, body, tone, actionLabel, action));
        }
        catch (Exception ex)
        {
            Log.Error($"Toast handler failed: {ex.Message}");
        }
    }

    /// <summary>Applies everything that takes effect immediately, then persists in the background.</summary>
    public void Save()
    {
        ApplyPreferences();
        var snapshot = Log;
        _ = SettingsStore.SaveAsync().ContinueWith(
            t => { if (t.Exception is not null) snapshot.Warn($"Could not save settings: {t.Exception.GetBaseException().Message}"); },
            TaskScheduler.Default);
        try
        {
            SettingsChanged?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Error($"Settings handler failed: {ex.Message}");
        }
    }

    public async Task SaveAsync()
    {
        ApplyPreferences();
        await SettingsStore.SaveAsync().ConfigureAwait(false);
        try
        {
            SettingsChanged?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Error($"Settings handler failed: {ex.Message}");
        }
    }

    /// <summary>Persists a background preference (last controller, last screen) without re-applying everything.</summary>
    public void SaveQuiet()
    {
        _ = SettingsStore.SaveAsync().ContinueWith(
            t => { if (t.Exception is not null) Log.Warn($"Could not save settings: {t.Exception.GetBaseException().Message}"); },
            TaskScheduler.Default);
    }

    private bool? _appliedLaunchAtLogin;
    private string? _appliedStartupExe;
    private bool _startupApplied;

    public void ApplyPreferences()
    {
        Log.Verbose = Settings.VerboseLogging;
        ThemeService.Apply(Settings.Theme);
        var exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "";
        if (exe.Length > 0 && (!_startupApplied || _appliedLaunchAtLogin != Settings.LaunchAtLogin || _appliedStartupExe != exe))
        {
            StartupRegistration.Apply(Settings.LaunchAtLogin, exe, Log);
            _startupApplied = true;
            _appliedLaunchAtLogin = Settings.LaunchAtLogin;
            _appliedStartupExe = exe;
        }
        ApplyHelperSettings();
    }

    public void ApplyHelperSettings()
    {
        if (Helper.State.Status != BackendStatus.Ready) return;
        _ = ApplyHelperSettingsAsync();
    }

    private async Task ApplyHelperSettingsAsync()
    {
        try
        {
            await Helper.SetEmergencyHotkeyAsync(Settings.EmergencyHotkeyEnabled).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warn($"Emergency hotkey: {ex.Message}");
        }
        try
        {
            await Helper.RequestAsync<JsonElement>("setGamepadHotkey", new { enabled = Settings.GamepadHotkeyEnabled }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warn($"Controller shortcut: {ex.Message}");
        }
        try
        {
            await Helper.RequestAsync<JsonElement>("setOverlayHotkey", new { enabled = Settings.OverlayHotkeyEnabled }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warn($"Overlay shortcut: {ex.Message}");
        }
        try
        {
            await Helper.RequestAsync<JsonElement>("setPadBridge", new { enabled = Settings.PadBridge }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warn($"Pad bridge: {ex.Message}");
        }
    }

    public Task<bool> ConfirmRiskAsync(RiskInfo risk)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            return Task.FromResult(ShowRiskDialog(risk));
        }
        return dispatcher.InvokeAsync(() => ShowRiskDialog(risk)).Task;
    }

    public Task<bool> ConfirmAntiCheatOffAsync()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) return Task.FromResult(ShowAntiCheatOffDialog());
        return dispatcher.InvokeAsync(ShowAntiCheatOffDialog).Task;
    }

    private static bool ShowRiskDialog(RiskInfo risk)
    {
        var dialog = new RiskDialog(risk);
        return ShowOwned(dialog) == true;
    }

    private static bool ShowAntiCheatOffDialog()
    {
        var dialog = new ConfirmDialog(
            "Turn off anti-cheat protection?",
            "InputSplit will stop refusing games with anti-cheat. It loads its code into the game, the same way some cheats do, and it does not hide this from the anti-cheat.",
            [
                new ConfirmBullet("The game can ban your account for it, sometimes days later and permanently.", Danger: true),
                new ConfirmBullet("Some anti-cheats stop the game from starting or close it anyway."),
                new ConfirmBullet("InputSplit will warn you again before every online or anti-cheat game."),
            ],
            "Turn off, I accept the risk",
            ConfirmTone.Danger);
        return ShowOwned(dialog) == true;
    }

    public bool ShowConfirm(string title, string body, string confirmLabel, IReadOnlyList<ConfirmBullet>? bullets = null, bool danger = true, string cancelLabel = "Cancel")
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            return dispatcher.Invoke(() => ShowConfirm(title, body, confirmLabel, bullets, danger, cancelLabel));
        }
        var dialog = new ConfirmDialog(title, body, bullets ?? [], confirmLabel, danger ? ConfirmTone.Danger : ConfirmTone.Primary, cancelLabel);
        return ShowOwned(dialog) == true;
    }

    public void ShowOnboarding()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(ShowOnboarding);
            return;
        }
        var dialog = new OnboardingDialog(this);
        ShowOwned(dialog);
    }

    private static bool? ShowOwned(Window dialog)
    {
        if (Application.Current?.MainWindow is { IsVisible: true } owner && !ReferenceEquals(owner, dialog))
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        return dialog.ShowDialog();
    }

    /// <summary>Writes a diagnostics report (no window titles, no typed text) and returns its path.</summary>
    public string? ExportDiagnostics()
    {
        try
        {
            var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (!Directory.Exists(downloads)) downloads = AppDataDirectory;
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var path = Path.Combine(downloads, $"inputsplit-diagnostics-{stamp}.json");
            var seats = Seats.All();
            var backend = Helper.State;
            var logs = Log.All().TakeLast(400).Select(e => new
            {
                time = e.Time.ToString("O"),
                level = e.Level,
                source = e.Source,
                message = e.Message,
            });
            var report = new
            {
                appVersion = Version,
                generatedAt = DateTimeOffset.UtcNow.ToString("O"),
                backend = new
                {
                    status = backend.Status,
                    reason = backend.Reason,
                    helperVersion = backend.HelperVersion,
                    windowsBuild = backend.WindowsBuild,
                    isElevated = backend.IsElevated,
                    hookDllFound = backend.HookDllFound,
                    emergencyHotkey = backend.EmergencyHotkey,
                    emergencyHotkeyRegistered = backend.EmergencyHotkeyRegistered,
                },
                settings = SettingsStore.Settings.Raw,
                seats = seats.Select((snap, seat) => new
                {
                    seat,
                    phase = snap.Phase.ToString(),
                    sessionId = snap.SessionId,
                    target = snap.Target is null ? null : new { exeName = snap.Target.ExeName, pid = snap.Target.Pid },
                    controllerSlot = snap.ControllerSlot,
                    displayId = snap.DisplayId,
                    startedAt = snap.StartedAt?.ToString("O"),
                    features = snap.Features.Select(f => new { f.Name, f.State, Reason = f.Reason }),
                    warnings = snap.Warnings.Select(w => new { w.Code, w.Message }),
                    limitations = snap.Limitations,
                    errorCode = snap.ErrorCode,
                    errorMessage = snap.ErrorMessage,
                    endedReason = snap.EndedReason,
                    counters = snap.Counters,
                    detectedApis = snap.DetectedApis,
                    windowMoved = snap.WindowMoved,
                    audioDevice = snap.AudioDevice,
                }),
                log = logs,
            };
            var json = JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonDefaults.Options) { WriteIndented = true });
            File.WriteAllText(path, json, new UTF8Encoding(false));
            Log.Info($"Diagnostics report saved to {path}");
            return path;
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not export diagnostics: {ex.Message}");
            return null;
        }
    }

    public void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not open {path}: {ex.Message}");
        }
    }

    public void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not open {url}: {ex.Message}");
        }
    }
}
