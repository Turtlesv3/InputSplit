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
        Updates = new UpdateService(Version, CanInstallUpdates, log, applyUpdate: async (packagePath, version) =>
        {
            var handler = ApplyUpdateHandler;
            if (handler is null) throw new InvalidOperationException("Applying an update is not available.");
            await handler(packagePath, version).ConfigureAwait(false);
        });
    }

    public AppLog Log { get; }
    public SettingsStore SettingsStore { get; }
    public AppSettings Settings => SettingsStore.Settings;
    public HelperClient Helper { get; }
    public SeatCoordinator Seats { get; }
    public ProfilesStore Profiles { get; }
    public PlaytimeStore Playtime { get; }
    public CompatHistoryStore Compat { get; }
    public UpdateService Updates { get; }
    /// <summary>Set by the application: extracts the verified package and restarts into it.</summary>
    public Func<string, string, Task>? ApplyUpdateHandler { get; set; }
    /// <summary>Updates install only when the installed/staged layout is present.</summary>
    public bool CanInstallUpdates => File.Exists(Path.Combine(AppContext.BaseDirectory, "uninstall.ps1"));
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
        if (_appliedAutoUpdates != Settings.CheckForUpdates)
        {
            _appliedAutoUpdates = Settings.CheckForUpdates;
            Updates.SetAutomatic(Settings.CheckForUpdates);
        }
        ApplyHelperSettings();
    }

    private bool? _appliedAutoUpdates;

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

    /// <summary>Builds a diagnostics report (no window titles, no typed text).</summary>
    public string BuildDiagnosticsReport() =>
        IssueReport.Build(Version, Helper.State, Seats.All(), Settings.Raw, Log.All());

    /// <summary>Asks where to save a diagnostics report and writes it; null when cancelled or failed.</summary>
    public string? ExportDiagnostics()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export diagnostics",
            FileName = $"inputsplit-diagnostics-{DateTime.Now:yyyy-MM-dd}.txt",
            Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*",
            DefaultExt = ".txt",
        };
        if (dialog.ShowDialog() != true) return null;
        try
        {
            File.WriteAllText(dialog.FileName, BuildDiagnosticsReport(), new UTF8Encoding(false));
            Log.Info($"Diagnostics report saved to {dialog.FileName}");
            return dialog.FileName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Log.Warn($"Could not export diagnostics: {ex.Message}");
            return null;
        }
    }

    /// <summary>Saves a redacted report to Downloads and opens a pre-filled GitHub issue.</summary>
    public string? ReportProblem(string? whatHappened = null, string? expected = null)
    {
        try
        {
            var report = BuildDiagnosticsReport();
            var (path, fileName) = IssueReport.SaveReport(report);
            Log.Info($"Problem report saved as {fileName}");
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            var url = IssueReport.BuildIssueUrl(
                Version,
                Helper.State,
                Seats.All(),
                fileName,
                whatHappened: string.IsNullOrWhiteSpace(whatHappened) ? "What happened?" : whatHappened.Trim(),
                expected: string.IsNullOrWhiteSpace(expected) ? "What did you expect to happen?" : expected.Trim());
            OpenUrl(url);
            return fileName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Warn($"Could not create the problem report: {ex.Message}");
            return null;
        }
    }

    /// <summary>Writes a backup file (profiles, settings, play time); null when cancelled.</summary>
    public string? ExportBackup()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export profiles and settings",
            FileName = $"inputsplit-backup-{DateTime.Now:yyyy-MM-dd}.json",
            Filter = "InputSplit backup (*.json)|*.json|All files (*.*)|*.*",
            DefaultExt = ".json",
        };
        if (dialog.ShowDialog() != true) return null;
        try
        {
            var json = BackupService.Build(Profiles.Profiles, Settings, Playtime.Games, Version);
            File.WriteAllText(dialog.FileName, json, new UTF8Encoding(false));
            Log.Info($"Backup exported ({Profiles.Profiles.Count} profiles)");
            return dialog.FileName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Log.Warn($"Could not export the backup: {ex.Message}");
            return null;
        }
    }

    /// <summary>Asks for a backup file and validates it; null when cancelled.</summary>
    public BackupDocument? ChooseBackupFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Import profiles and settings",
            Filter = "InputSplit backup (*.json)|*.json|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dialog.ShowDialog() != true) return null;
        var info = new FileInfo(dialog.FileName);
        if (info.Length > BackupService.MaxBytes)
            throw new BackupFormatException("The file is too large to be a backup.");
        string json;
        try
        {
            json = File.ReadAllText(dialog.FileName, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new BackupFormatException($"The backup could not be read ({ex.Message}).");
        }
        return BackupService.Parse(json);
    }

    public async Task<BackupImportResult> ImportBackupAsync(BackupDocument document, bool includeSettings)
    {
        var result = await BackupService.ImportAsync(document, Profiles, Playtime, SettingsStore, includeSettings, Log).ConfigureAwait(true);
        if (includeSettings)
        {
            ApplyPreferences();
            await SettingsStore.SaveAsync().ConfigureAwait(true);
            InvokeSettingsChanged();
        }
        Log.Info($"Backup imported: {result.Added} added, {result.Updated} updated, {result.Skipped} skipped");
        return result;
    }

    /// <summary>Shows the report dialog; returns the saved report file name, or null when cancelled.</summary>
    public string? ShowReportProblemDialog()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess()) return dispatcher.Invoke(ShowReportProblemDialog);
        var dialog = new ReportProblemDialog();
        if (ShowOwned(dialog) != true) return null;
        return ReportProblem(dialog.WhatHappened, dialog.Expected);
    }

    /// <summary>Picks a backup file and asks whether to include settings; null when cancelled.</summary>
    public (BackupDocument Document, bool IncludeSettings)? ChooseBackupImport()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess()) return dispatcher.Invoke(ChooseBackupImport);
        var document = ChooseBackupFile();
        if (document is null) return null;
        var dialog = new BackupImportDialog(document.Profiles.Count, document.Playtime?.Count ?? 0);
        if (ShowOwned(dialog) != true) return null;
        return (document, dialog.IncludeSettings);
    }

    private void InvokeSettingsChanged()
    {
        try
        {
            SettingsChanged?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Error($"Settings handler failed: {ex.Message}");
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
