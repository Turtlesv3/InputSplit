using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using InputSplit.App.Infrastructure;
using InputSplit.App.Services;
using InputSplit.Core;

namespace InputSplit.App.ViewModels;

public sealed class SettingsViewModel : ObservableObject
{
    private readonly AppHost _host;
    private readonly Dispatcher _dispatcher;
    private bool _updating;

    public SettingsViewModel(AppHost host)
    {
        _host = host;
        _dispatcher = Application.Current.Dispatcher;
        OpenDataFolderCommand = new RelayCommand(() => _host.OpenFolder(_host.AppDataDirectory));
        OpenLogsFolderCommand = new RelayCommand(() => _host.OpenFolder(_host.LogsDirectory));
        OpenDiagnosticsCommand = new RelayCommand(() => OpenDiagnosticsRequested?.Invoke());
        ExportDiagnosticsCommand = new RelayCommand(ExportDiagnostics);
        ShowWelcomeCommand = new RelayCommand(() => _host.ShowOnboarding());
        OpenReleasesCommand = new RelayCommand(() => _host.OpenUrl(_host.Updates.State.ReleaseUrl ?? ProductInfo.LatestReleaseUrl));
        CheckUpdatesCommand = new AsyncRelayCommand(CheckUpdatesAsync, () => !_busyUpdates, ReportError);
        InstallUpdateCommand = new AsyncRelayCommand(InstallUpdateAsync, () => CanInstallUpdate && !_busyUpdates, ReportError);
        ExportBackupCommand = new RelayCommand(ExportBackup);
        ImportBackupCommand = new AsyncRelayCommand(ImportBackupAsync, () => !_importingBackup, ReportError);
        ReportProblemCommand = new RelayCommand(ReportProblem);

        _updating = true;
        try
        {
            foreach (var name in FeatureNames.All)
                DefaultProtections.Add(new FeatureOption(name, host.Settings.DefaultFeatures.Get(name), OnDefaultProtectionChanged));
        }
        finally
        {
            _updating = false;
        }

        host.SettingsChanged += OnSettingsChanged;
        host.Helper.StateChanged += _ => _dispatcher.BeginInvoke(() => OnPropertyChanged(nameof(EmergencyHotkeyHint)));
        host.Updates.StateChanged += _ => _dispatcher.BeginInvoke(RaiseUpdateProperties);
        RaiseUpdateProperties();
    }

    public ObservableCollection<FeatureOption> DefaultProtections { get; } = [];
    public RelayCommand OpenDataFolderCommand { get; }
    public RelayCommand OpenLogsFolderCommand { get; }
    public RelayCommand OpenDiagnosticsCommand { get; }
    public RelayCommand ExportDiagnosticsCommand { get; }
    public RelayCommand ShowWelcomeCommand { get; }
    public RelayCommand OpenReleasesCommand { get; }
    public AsyncRelayCommand CheckUpdatesCommand { get; }
    public AsyncRelayCommand InstallUpdateCommand { get; }
    public RelayCommand ExportBackupCommand { get; }
    public AsyncRelayCommand ImportBackupCommand { get; }
    public RelayCommand ReportProblemCommand { get; }

    private bool _busyUpdates;
    private bool _importingBackup;

    public event Action? OpenDiagnosticsRequested;

    public string DataPath => _host.AppDataDirectory;
    public string LogPath => Path.Combine(_host.LogsDirectory, NativePaths.LogFileName);
    public string VersionText => $"InputSplit {_host.Version}";

    public string EmergencyHotkeyHint
    {
        get
        {
            var state = _host.Helper.State;
            var accelerator = string.IsNullOrEmpty(state.EmergencyHotkey) ? ProductInfo.EmergencyHotkey : state.EmergencyHotkey;
            if (state.Status != BackendStatus.Ready) return $"Stops every isolated game from anywhere. Shortcut: {accelerator}.";
            return state.EmergencyHotkeyRegistered
                ? $"Stops every isolated game from anywhere. Registered: {accelerator}."
                : $"Stops every isolated game from anywhere. Shortcut: {accelerator} (not registered).";
        }
    }

    // ----- general ---------------------------------------------------------------------

    public bool CloseToTray { get => Get(s => s.CloseToTray); set => Set(s => s.CloseToTray = value, value); }
    public bool StartMinimized { get => Get(s => s.StartMinimized); set => Set(s => s.StartMinimized = value, value); }
    public bool LaunchAtLogin { get => Get(s => s.LaunchAtLogin); set => Set(s => s.LaunchAtLogin = value, value); }
    public bool Notifications { get => Get(s => s.Notifications); set => Set(s => s.Notifications = value, value); }
    public bool VerboseLogging { get => Get(s => s.VerboseLogging); set => Set(s => s.VerboseLogging = value, value); }
    public bool ShowAllWindows { get => Get(s => s.ShowAllWindows); set => Set(s => s.ShowAllWindows = value, value); }
    public bool CheckForUpdates { get => Get(s => s.CheckForUpdates); set => Set(s => s.CheckForUpdates = value, value); }

    // ----- shortcuts and controllers ---------------------------------------------------

    public bool EmergencyHotkeyEnabled { get => Get(s => s.EmergencyHotkeyEnabled); set => Set(s => s.EmergencyHotkeyEnabled = value, value); }
    public bool GamepadHotkeyEnabled { get => Get(s => s.GamepadHotkeyEnabled); set => Set(s => s.GamepadHotkeyEnabled = value, value); }
    public bool OverlayHotkeyEnabled { get => Get(s => s.OverlayHotkeyEnabled); set => Set(s => s.OverlayHotkeyEnabled = value, value); }
    public bool RumbleFeedback { get => Get(s => s.RumbleFeedback); set => Set(s => s.RumbleFeedback = value, value); }
    public bool PadBridge { get => Get(s => s.PadBridge); set => Set(s => s.PadBridge = value, value); }
    public bool ControllerAlerts { get => Get(s => s.ControllerAlerts); set => Set(s => s.ControllerAlerts = value, value); }
    public bool BlockGameBarButton { get => Get(s => s.BlockGameBarButton); set => Set(s => s.BlockGameBarButton = value, value); }

    // ----- session defaults ------------------------------------------------------------

    public bool AntiCheatProtection
    {
        get => Get(s => s.AntiCheatProtection);
        set
        {
            if (value == _host.Settings.AntiCheatProtection) return;
            if (value)
            {
                _host.Settings.AntiCheatProtection = true;
                _host.Save();
                OnPropertyChanged();
                return;
            }
            _ = DisableAntiCheatAsync();
        }
    }

    private async Task DisableAntiCheatAsync()
    {
        bool accepted;
        try
        {
            accepted = await _host.ConfirmAntiCheatOffAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _host.Log.Warn($"Anti-cheat confirmation failed: {ex.Message}");
            accepted = false;
        }
        if (accepted)
        {
            _host.Settings.AntiCheatProtection = false;
            _host.Save();
        }
        // On decline this puts the toggle back; the setting stayed on the whole time.
        OnPropertyChanged(nameof(AntiCheatProtection));
    }

    public bool MoveWindowByDefault { get => Get(s => s.MoveWindowByDefault); set => Set(s => s.MoveWindowByDefault = value, value); }
    public bool RestoreOnExit { get => Get(s => s.RestoreOnExit); set => Set(s => s.RestoreOnExit = value, value); }
    public bool GameAudioToDisplay { get => Get(s => s.GameAudioToDisplay); set => Set(s => s.GameAudioToDisplay = value, value); }
    public bool TwoPlayers { get => Get(s => s.TwoPlayers); set => Set(s => s.TwoPlayers = value, value); }

    // ----- theme -----------------------------------------------------------------------

    public bool IsThemeDark
    {
        get => _host.Settings.Theme == "dark";
        set
        {
            if (value) SetTheme("dark");
        }
    }

    public bool IsThemeLight
    {
        get => _host.Settings.Theme == "light";
        set
        {
            if (value) SetTheme("light");
        }
    }

    public bool IsThemeSystem
    {
        get => _host.Settings.Theme == "system";
        set
        {
            if (value) SetTheme("system");
        }
    }

    private void SetTheme(string theme)
    {
        if (_host.Settings.Theme == theme) return;
        _host.Settings.Theme = theme;
        _host.Save();
        OnPropertyChanged(nameof(IsThemeDark));
        OnPropertyChanged(nameof(IsThemeLight));
        OnPropertyChanged(nameof(IsThemeSystem));
    }

    private void ExportDiagnostics()
    {
        var path = _host.ExportDiagnostics();
        if (path is not null) _host.Toast("Diagnostics saved", path, "success");
        else _host.Toast("Could not export diagnostics", "See the log file for details.", "warning");
    }

    // ----- updates, backup and reports ------------------------------------------------

    public bool CanInstallUpdate => _host.CanInstallUpdates;
    public bool IsDevBuild => !CanInstallUpdate;
    public bool CanInstallUpdateNow
    {
        get
        {
            if (!CanInstallUpdate || _busyUpdates) return false;
            var status = _host.Updates.State.Status;
            return status is UpdateStatus.Available or UpdateStatus.Ready;
        }
    }
    public string InstallUpdateLabel => _host.Updates.State.Status == UpdateStatus.Ready ? "Restart and update" : "Download and install";

    public string UpdateStatusTone => _host.Updates.State.Status switch
    {
        UpdateStatus.UpToDate => "success",
        UpdateStatus.Available or UpdateStatus.Downloading or UpdateStatus.Ready => "accent",
        UpdateStatus.Error => "danger",
        UpdateStatus.Checking or UpdateStatus.Installing => "info",
        _ => "neutral",
    };

    public string UpdateStatusText
    {
        get
        {
            var state = _host.Updates.State;
            return state.Status switch
            {
                UpdateStatus.Checking => "Checking\u2026",
                UpdateStatus.UpToDate => $"You have the latest version ({state.CurrentVersion}).",
                UpdateStatus.Available => $"Version {state.LatestVersion} is available",
                UpdateStatus.Downloading => state.Progress is int percent
                    ? $"Downloading\u2026 {percent}%"
                    : "Downloading\u2026",
                UpdateStatus.Ready => $"Version {state.LatestVersion} is ready to install. It also installs by itself the next time you quit InputSplit.",
                UpdateStatus.Installing => "Restarting to update\u2026",
                UpdateStatus.Error => "Could not check for updates. Check your internet connection and try again.",
                _ => CanInstallUpdate
                    ? "Checks GitHub every few hours and downloads new versions in the background. They install when you restart InputSplit."
                    : "This is a development build: updates install only in the installed app.",
            };
        }
    }

    private void RaiseUpdateProperties()
    {
        _dispatcher.BeginInvoke(() =>
        {
            OnPropertyChanged(nameof(UpdateStatusText));
            OnPropertyChanged(nameof(UpdateStatusTone));
            OnPropertyChanged(nameof(CanInstallUpdateNow));
            OnPropertyChanged(nameof(InstallUpdateLabel));
            OnPropertyChanged(nameof(CanInstallUpdate));
            OnPropertyChanged(nameof(IsDevBuild));
            OnPropertyChanged(nameof(CheckForUpdates));
            CheckUpdatesCommand.RaiseCanExecuteChanged();
            InstallUpdateCommand.RaiseCanExecuteChanged();
        });
    }

    private async Task CheckUpdatesAsync()
    {
        _busyUpdates = true;
        RaiseUpdateProperties();
        try
        {
            var state = await _host.Updates.CheckAsync().ConfigureAwait(true);
            if (state.Status == UpdateStatus.Error)
                _host.Toast("Update check failed", "Check your internet connection and try again.", "warning");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _host.Log.Warn($"Update check failed: {ex.Message}");
            _host.Toast("Update check failed", "Check your internet connection and try again.", "warning");
        }
        finally
        {
            _busyUpdates = false;
            RaiseUpdateProperties();
        }
    }

    private async Task InstallUpdateAsync()
    {
        _busyUpdates = true;
        RaiseUpdateProperties();
        try
        {
            await _host.Updates.InstallAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _host.Log.Warn($"Update install failed: {ex.Message}");
            _host.Toast("Update failed", "The update could not be downloaded. Try again later.", "warning");
        }
        finally
        {
            _busyUpdates = false;
            RaiseUpdateProperties();
        }
    }

    private void ExportBackup()
    {
        var path = _host.ExportBackup();
        if (path is not null) _host.Toast("Backup saved", path, "success");
    }

    private async Task ImportBackupAsync()
    {
        _importingBackup = true;
        ImportBackupCommand.RaiseCanExecuteChanged();
        try
        {
            var choice = _host.ChooseBackupImport();
            if (choice is not { } picked) return;
            var result = await _host.ImportBackupAsync(picked.Document, picked.IncludeSettings).ConfigureAwait(true);
            var detail = $"New profiles: {result.Added}. Updated: {result.Updated}.";
            if (result.Skipped > 0) detail += $" Skipped because of an invalid game file: {result.Skipped}.";
            _host.Toast("Backup imported", detail, result.Skipped > 0 ? "warning" : "success");
        }
        catch (Exception ex) when (ex is BackupFormatException or IOException or UnauthorizedAccessException)
        {
            _host.Log.Warn($"Backup import failed: {ex.Message}");
            _host.Toast("Import backup", ex is BackupFormatException ? ex.Message : "The file is not an InputSplit backup.", "warning");
        }
        finally
        {
            _importingBackup = false;
            ImportBackupCommand.RaiseCanExecuteChanged();
        }
    }

    private void ReportProblem()
    {
        var fileName = _host.ShowReportProblemDialog();
        if (fileName is not null)
            _host.Toast("Report saved", $"Attach {fileName} to the issue on the page that just opened.", "success");
    }

    private void ReportError(Exception ex) => _host.Log.Warn($"Settings action failed: {ex.Message}");

    private void OnDefaultProtectionChanged(FeatureOption option)
    {
        if (_updating) return;
        _host.Settings.DefaultFeatures.Set(option.Name, option.Enabled);
        _host.Save();
    }

    private void OnSettingsChanged()
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(OnSettingsChanged);
            return;
        }
        _updating = true;
        try
        {
            foreach (var option in DefaultProtections)
                option.SetEnabledSilently(_host.Settings.DefaultFeatures.Get(option.Name));
        }
        finally
        {
            _updating = false;
        }
        OnPropertyChanged(string.Empty);
    }

    private T Get<T>(Func<AppSettings, T> read) => read(_host.Settings);

    private void Set<T>(Action<AppSettings> write, T value, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
    {
        write(_host.Settings);
        _host.Save();
        OnPropertyChanged(propertyName);
    }
}
