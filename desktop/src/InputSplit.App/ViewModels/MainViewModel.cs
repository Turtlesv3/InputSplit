using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using InputSplit.App.Infrastructure;
using InputSplit.App.Services;
using InputSplit.Core;

namespace InputSplit.App.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    public const string RepoUrl = "https://github.com/narkotrxll/InputSplit";
    public const string IssuesUrl = "https://github.com/narkotrxll/InputSplit/issues";
    public const string LicenseUrl = "https://github.com/narkotrxll/InputSplit/blob/main/LICENSE";
    public const string DocsUrl = "https://github.com/narkotrxll/InputSplit/tree/main/docs";

    private readonly AppHost _host;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _toastTimer;
    private List<ControllerInfo> _controllers = [];
    private string _page = "dashboard";
    private object _currentPage;
    private string _pageTitle = "Dashboard";
    private string _pageSubtitle = "Pick a game, a controller and a screen — then start.";
    private string _windowTitle = "InputSplit";
    private bool _canRetry;
    private bool _windowActive;

    private string _sidebarStatusText = "Starting service…";
    private string _sidebarStatusTone = "info";
    private string _sidebarEmergencyText = "Emergency stop: Ctrl+Alt+Shift+Q";
    private string _headerStatusText = "Starting";
    private string _headerStatusTone = "neutral";

    private bool _diagnosticsOpen;
    private string _diagTab = "logs";
    private string _diagFilter = "all";
    private string _sessionJson = "{}";
    private string _diagHelperVersion = "—";
    private string _diagWindowsBuild = "—";
    private string _diagElevated = "No";

    private string _toastTitle = "";
    private string _toastBody = "";
    private string _toastTone = "neutral";
    private string _toastActionLabel = "";
    private Action? _toastAction;
    private bool _toastVisible;

    public MainViewModel(AppHost host)
    {
        _host = host;
        _dispatcher = Application.Current.Dispatcher;
        Dashboard = new DashboardViewModel(host);
        Applications = new ApplicationsViewModel(host, Dashboard, SelectTargetFromApplications, () => Navigate("dashboard"), OpenProfileEditorFromSelection);
        Controllers = new ControllersViewModel(host);
        Profiles = new ProfilesViewModel(host, Dashboard, () => Navigate("dashboard"));
        SettingsPage = new SettingsViewModel(host);
        About = new AboutViewModel(host);
        Automatic = new AutomaticStartWatcher(host, (profile, window, seat) => Dashboard.ApplyProfile(profile, window, seat));

        Dashboard.OpenDiagnosticsRequested += () => IsDiagnosticsOpen = true;
        Applications.OpenDiagnosticsRequested += () => IsDiagnosticsOpen = true;
        Profiles.OpenDiagnosticsRequested += () => IsDiagnosticsOpen = true;
        About.OpenDiagnosticsRequested += () => IsDiagnosticsOpen = true;
        SettingsPage.OpenDiagnosticsRequested += () => IsDiagnosticsOpen = true;
        Controllers.OpenDiagnosticsRequested += () => IsDiagnosticsOpen = true;

        GoDashboardCommand = new RelayCommand(() => Navigate("dashboard"));
        GoApplicationsCommand = new RelayCommand(() => Navigate("applications"));
        GoControllersCommand = new RelayCommand(() => Navigate("controllers"));
        GoProfilesCommand = new RelayCommand(() => Navigate("profiles"));
        GoSettingsCommand = new RelayCommand(() => Navigate("settings"));
        GoAboutCommand = new RelayCommand(() => Navigate("about"));
        OpenDiagnosticsCommand = new RelayCommand(() => IsDiagnosticsOpen = true);
        CloseDiagnosticsCommand = new RelayCommand(() => IsDiagnosticsOpen = false);
        RetryCommand = new AsyncRelayCommand(RetryAsync, () => _host.Helper.State.Status is BackendStatus.Crashed or BackendStatus.Unavailable, ReportError);

        DiagAllCommand = new RelayCommand(() => SetDiagFilter("all"));
        DiagWarningsCommand = new RelayCommand(() => SetDiagFilter("warn"));
        DiagErrorsCommand = new RelayCommand(() => SetDiagFilter("error"));
        DiagLogsTabCommand = new RelayCommand(() => SetDiagTab("logs"));
        DiagSessionTabCommand = new RelayCommand(() => SetDiagTab("session"));
        DiagSystemTabCommand = new RelayCommand(() => SetDiagTab("system"));
        DiagControllersTabCommand = new RelayCommand(() => SetDiagTab("controllers"));
        CopyJsonCommand = new RelayCommand(CopySessionJson);
        OpenLogFolderCommand = new RelayCommand(() => _host.OpenFolder(_host.LogsDirectory));
        ExportDiagnosticsCommand = new RelayCommand(ExportDiagnostics);
        DismissToastCommand = new RelayCommand(HideToast);
        ToastActionCommand = new RelayCommand(RunToastAction);

        _toastTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
        _toastTimer.Tick += (_, _) => HideToast();

        _currentPage = Dashboard;
        host.ToastRequested += message => _dispatcher.BeginInvoke(() => ShowToast(message));
        host.Helper.StateChanged += state => _dispatcher.BeginInvoke(() => OnBackendState(state));
        host.Seats.Changed += _ => _dispatcher.BeginInvoke(OnSessionChanged);
        Dashboard.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(DashboardViewModel.StatusHeadline) or nameof(DashboardViewModel.StatusTone))
                UpdateHeader();
        };
        host.Helper.EventReceived += OnHelperEvent;
        host.Log.EntryAdded += entry => _dispatcher.BeginInvoke(() => OnLogEntry(entry));

        RebuildDiagnostics();
        UpdateHeader();
    }

    public DashboardViewModel Dashboard { get; }
    public ApplicationsViewModel Applications { get; }
    public ControllersViewModel Controllers { get; }
    public ProfilesViewModel Profiles { get; }
    public SettingsViewModel SettingsPage { get; }
    public AboutViewModel About { get; }
    public AutomaticStartWatcher Automatic { get; }

    public RelayCommand GoDashboardCommand { get; }
    public RelayCommand GoApplicationsCommand { get; }
    public RelayCommand GoControllersCommand { get; }
    public RelayCommand GoProfilesCommand { get; }
    public RelayCommand GoSettingsCommand { get; }
    public RelayCommand GoAboutCommand { get; }
    public RelayCommand OpenDiagnosticsCommand { get; }
    public RelayCommand CloseDiagnosticsCommand { get; }
    public AsyncRelayCommand RetryCommand { get; }

    public RelayCommand DiagAllCommand { get; }
    public RelayCommand DiagWarningsCommand { get; }
    public RelayCommand DiagErrorsCommand { get; }
    public RelayCommand DiagLogsTabCommand { get; }
    public RelayCommand DiagSessionTabCommand { get; }
    public RelayCommand DiagSystemTabCommand { get; }
    public RelayCommand DiagControllersTabCommand { get; }
    public RelayCommand CopyJsonCommand { get; }
    public RelayCommand OpenLogFolderCommand { get; }
    public RelayCommand ExportDiagnosticsCommand { get; }
    public RelayCommand DismissToastCommand { get; }
    public RelayCommand ToastActionCommand { get; }

    public ObservableCollection<LogRow> DiagRows { get; } = [];
    public DiagControllersViewModel DiagControllers { get; } = new();

    public object CurrentPage
    {
        get => _currentPage;
        private set => SetProperty(ref _currentPage, value);
    }

    public string PageTitle
    {
        get => _pageTitle;
        private set => SetProperty(ref _pageTitle, value);
    }

    public string PageSubtitle
    {
        get => _pageSubtitle;
        private set => SetProperty(ref _pageSubtitle, value);
    }

    public string CurrentPageName => _page;

    public string HeaderStatusText => _headerStatusText;
    public string HeaderStatusTone => _headerStatusTone;

    public string SidebarStatusText { get => _sidebarStatusText; private set => SetProperty(ref _sidebarStatusText, value); }
    public string SidebarStatusTone { get => _sidebarStatusTone; private set => SetProperty(ref _sidebarStatusTone, value); }
    public string SidebarEmergencyText { get => _sidebarEmergencyText; private set => SetProperty(ref _sidebarEmergencyText, value); }

    public string WindowTitle
    {
        get => _windowTitle;
        private set => SetProperty(ref _windowTitle, value);
    }

    public bool CanRetry
    {
        get => _canRetry;
        private set => SetProperty(ref _canRetry, value);
    }

    public string VersionText => $"Version {_host.Version}";

    public bool IsDashboardSelected
    {
        get => _page == "dashboard";
        set { if (value) Navigate("dashboard"); }
    }

    public bool IsApplicationsSelected
    {
        get => _page == "applications";
        set { if (value) Navigate("applications"); }
    }

    public bool IsControllersSelected
    {
        get => _page == "controllers";
        set { if (value) Navigate("controllers"); }
    }

    public bool IsProfilesSelected
    {
        get => _page == "profiles";
        set { if (value) Navigate("profiles"); }
    }

    public bool IsSettingsSelected
    {
        get => _page == "settings";
        set { if (value) Navigate("settings"); }
    }

    public bool IsAboutSelected
    {
        get => _page == "about";
        set { if (value) Navigate("about"); }
    }

    // ----- diagnostics drawer -----------------------------------------------------------

    public bool IsDiagnosticsOpen
    {
        get => _diagnosticsOpen;
        set
        {
            if (!SetProperty(ref _diagnosticsOpen, value)) return;
            if (value)
            {
                RebuildDiagnostics();
                UpdateDiagnosticsInfo();
                if (_host.Helper.State.Status == BackendStatus.Ready) _ = LoadControllersAsync();
            }
        }
    }

    public bool IsDiagLogsTab => _diagTab == "logs";
    public bool IsDiagSessionTab => _diagTab == "session";
    public bool IsDiagSystemTab => _diagTab == "system";
    public bool IsDiagControllersTab => _diagTab == "controllers";
    public bool IsDiagAll => _diagFilter == "all";
    public bool IsDiagWarnings => _diagFilter == "warn";
    public bool IsDiagErrors => _diagFilter == "error";
    public bool IsDiagRowsEmpty => DiagRows.Count == 0;
    public string SessionJson { get => _sessionJson; private set => SetProperty(ref _sessionJson, value); }
    public string DiagAppVersion => _host.Version;
    public string DiagRuntime => $".NET {Environment.Version} · WPF";
    public string DiagHelperVersion { get => _diagHelperVersion; private set => SetProperty(ref _diagHelperVersion, value); }
    public string DiagWindowsBuild { get => _diagWindowsBuild; private set => SetProperty(ref _diagWindowsBuild, value); }
    public string DiagElevated { get => _diagElevated; private set => SetProperty(ref _diagElevated, value); }
    public string DiagDataFolder => _host.AppDataDirectory;

    private void SetDiagTab(string tab)
    {
        if (_diagTab == tab) return;
        _diagTab = tab;
        OnPropertyChanged(nameof(IsDiagLogsTab));
        OnPropertyChanged(nameof(IsDiagSessionTab));
        OnPropertyChanged(nameof(IsDiagSystemTab));
        OnPropertyChanged(nameof(IsDiagControllersTab));
        if (tab == "controllers" && _host.Helper.State.Status == BackendStatus.Ready) _ = LoadControllersAsync();
    }

    private void SetDiagFilter(string filter)
    {
        if (_diagFilter == filter) return;
        _diagFilter = filter;
        OnPropertyChanged(nameof(IsDiagAll));
        OnPropertyChanged(nameof(IsDiagWarnings));
        OnPropertyChanged(nameof(IsDiagErrors));
        RebuildDiagnostics();
    }

    private void RebuildDiagnostics()
    {
        DiagRows.Clear();
        var entries = _host.Log.All();
        for (var i = entries.Count - 1; i >= 0; i--)
        {
            var entry = entries[i];
            if (MatchesDiag(entry)) DiagRows.Add(ToLogRow(entry));
        }
        OnPropertyChanged(nameof(IsDiagRowsEmpty));
        UpdateSessionJson();
    }

    private void OnLogEntry(LogEntry entry)
    {
        if (MatchesDiag(entry))
        {
            DiagRows.Insert(0, ToLogRow(entry));
            while (DiagRows.Count > 1000) DiagRows.RemoveAt(DiagRows.Count - 1);
            OnPropertyChanged(nameof(IsDiagRowsEmpty));
        }
    }

    private bool MatchesDiag(LogEntry entry) => _diagFilter switch
    {
        "warn" => entry.Level is "warn" or "error",
        "error" => entry.Level == "error",
        _ => true,
    };

    private static LogRow ToLogRow(LogEntry entry) => new()
    {
        Time = entry.Time.ToLocalTime().ToString("HH:mm:ss"),
        Level = entry.Level,
        Source = entry.Source,
        Message = entry.Message,
        Tone = entry.Level switch
        {
            "error" => "danger",
            "warn" => "warning",
            "debug" => "neutral",
            _ => "info",
        },
    };

    private void UpdateSessionJson()
    {
        try
        {
            var seats = _host.Seats.All().Select((snap, seat) => new
            {
                seat,
                phase = snap.Phase.ToString().ToLowerInvariant(),
                sessionId = snap.SessionId,
                target = snap.Target is null ? null : new { exeName = snap.Target.ExeName, pid = snap.Target.Pid },
                controllerSlot = snap.ControllerSlot,
                displayId = snap.DisplayId,
                startedAt = snap.StartedAt?.ToString("O"),
                features = snap.Features.Select(f => new { name = f.Name, state = f.State, reason = f.Reason }),
                limitations = snap.Limitations,
                warnings = snap.Warnings.Select(w => new { code = w.Code, message = w.Message }),
                error = snap.ErrorCode is null && snap.ErrorMessage is null ? null : new { code = snap.ErrorCode, message = snap.ErrorMessage },
                endedReason = snap.EndedReason,
                counters = snap.Counters,
                detectedApis = snap.DetectedApis,
                windowMoved = snap.WindowMoved,
                audioDevice = snap.AudioDevice,
            }).ToList();
            var view = new
            {
                seats,
                twoPlayers = _host.Settings.TwoPlayers,
            };
            SessionJson = JsonSerializer.Serialize(view, new JsonSerializerOptions(JsonDefaults.Options) { WriteIndented = true });
        }
        catch (Exception)
        {
            SessionJson = "{}";
        }
    }

    private void UpdateDiagnosticsInfo()
    {
        var state = _host.Helper.State;
        DiagHelperVersion = $"{(string.IsNullOrEmpty(state.HelperVersion) ? "—" : state.HelperVersion)} ({state.Status})";
        DiagWindowsBuild = state.WindowsBuild is int build ? build.ToString() : "—";
        DiagElevated = state.IsElevated ? "Yes" : "No";
        DiagControllers.SetHelperStatus(state.Status == BackendStatus.Ready);
    }

    private void CopySessionJson()
    {
        try
        {
            Clipboard.SetText(SessionJson);
            ShowToast(new ToastMessage("Copied", "", "success", null, null));
        }
        catch (Exception ex)
        {
            _host.Log.Warn($"Clipboard unavailable: {ex.Message}");
        }
    }

    private void ExportDiagnostics()
    {
        var path = _host.ExportDiagnostics();
        if (path is not null) ShowToast(new ToastMessage("Diagnostics saved", path, "success", null, null));
    }

    // ----- toast ------------------------------------------------------------------------

    public bool IsToastVisible { get => _toastVisible; private set => SetProperty(ref _toastVisible, value); }
    public string ToastTitle { get => _toastTitle; private set => SetProperty(ref _toastTitle, value); }
    public string ToastBody { get => _toastBody; private set => SetProperty(ref _toastBody, value); }
    public string ToastTone { get => _toastTone; private set => SetProperty(ref _toastTone, value); }
    public string ToastActionLabel { get => _toastActionLabel; private set { if (SetProperty(ref _toastActionLabel, value)) OnPropertyChanged(nameof(HasToastAction)); } }
    public bool HasToastAction => _toastActionLabel.Length > 0;

    private void ShowToast(ToastMessage message)
    {
        ToastTitle = message.Title;
        ToastBody = message.Body;
        ToastTone = message.Tone;
        _toastAction = message.Action;
        ToastActionLabel = message.ActionLabel ?? "";
        IsToastVisible = true;
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromSeconds(message.Action is null ? 4 : 7);
        _toastTimer.Start();
    }

    private void HideToast()
    {
        _toastTimer.Stop();
        IsToastVisible = false;
        _toastAction = null;
        ToastActionLabel = "";
    }

    private void RunToastAction()
    {
        var action = _toastAction;
        HideToast();
        action?.Invoke();
    }

    // ----- navigation -------------------------------------------------------------------

    /// <summary>
    /// Runs the current page's timers and polling only while the window is actually on screen
    /// (not hidden in the tray or minimized).
    /// </summary>
    public void SetWindowActive(bool active)
    {
        if (_windowActive == active) return;
        _windowActive = active;
        Automatic.SetWindowActive(active);
        if (active) ActivatePage(_page);
        else DeactivatePage(_page);
    }

    private void ActivatePage(string page)
    {
        if (page == "dashboard") Dashboard.OnActivated();
        if (page == "applications") Applications.OnActivated();
        if (page == "controllers") Controllers.OnActivated();
        if (page == "profiles") Profiles.OnActivated();
    }

    private void DeactivatePage(string page)
    {
        if (page == "dashboard") Dashboard.OnDeactivated();
        if (page == "applications") Applications.OnDeactivated();
        if (page == "controllers") Controllers.OnDeactivated();
        if (page == "profiles") Profiles.OnDeactivated();
    }

    public void Navigate(string page)
    {
        if (_page == page)
        {
            RaiseSelection();
            return;
        }
        if (_windowActive) DeactivatePage(_page);
        _page = page;
        CurrentPage = page switch
        {
            "applications" => Applications,
            "controllers" => Controllers,
            "profiles" => Profiles,
            "settings" => SettingsPage,
            "about" => About,
            _ => Dashboard,
        };
        PageTitle = page switch
        {
            "applications" => "Applications",
            "controllers" => "Controllers",
            "profiles" => "Profiles",
            "settings" => "Settings",
            "about" => "About",
            _ => "Dashboard",
        };
        PageSubtitle = page switch
        {
            "applications" => "Choose the window of the game that should keep its controller.",
            "controllers" => "Choose the controller the game should use, and test it.",
            "profiles" => "Save a setup per game and apply it with one click.",
            "settings" => "Defaults and behaviour of InputSplit.",
            "about" => "",
            _ => "Pick a game, a controller and a screen — then start.",
        };
        OnPropertyChanged(nameof(CurrentPageName));
        if (_windowActive) ActivatePage(_page);
        RaiseSelection();
    }

    private void SelectTargetFromApplications(WindowInfo window)
    {
        Dashboard.SetTargetFromSelection(window);
    }

    private void OpenProfileEditorFromSelection()
    {
        Dashboard.OpenSaveProfileDialog();
    }

    public void OnBackendState(BackendState state)
    {
        RetryCommand.RaiseCanExecuteChanged();
        if (state.Status == BackendStatus.Ready)
        {
            _ = LoadControllersAsync();
            if (_page == "applications") Applications.OnBackendReady();
            if (_page == "profiles") Profiles.OnBackendReady();
        }
        UpdateHeader();
        UpdateDiagnosticsInfo();
    }

    private async Task LoadControllersAsync()
    {
        try
        {
            var list = await _host.Helper.RequestAsync<ControllerList>("listControllers");
            ApplyControllerList(list);
        }
        catch (HelperException)
        {
        }
    }

    private void ApplyControllerList(ControllerList? list)
    {
        if (list is null) return;
        _controllers = list.Controllers ?? [];
        DiagControllers.Update(GamepadModels.Resolve(list));
        UpdateHeader();
    }

    private void OnHelperEvent(HelperEvent helperEvent)
    {
        if (helperEvent.Name != "controllersChanged") return;
        try
        {
            var list = helperEvent.Data.Deserialize<ControllerList>(JsonDefaults.Options);
            if (list is null) return;
            _dispatcher.BeginInvoke(() => ApplyControllerList(list));
        }
        catch (JsonException)
        {
        }
    }

    public void OnSessionChanged()
    {
        UpdateHeader();
        UpdateSessionJson();
    }

    private void RaiseSelection()
    {
        OnPropertyChanged(nameof(IsDashboardSelected));
        OnPropertyChanged(nameof(IsApplicationsSelected));
        OnPropertyChanged(nameof(IsControllersSelected));
        OnPropertyChanged(nameof(IsProfilesSelected));
        OnPropertyChanged(nameof(IsSettingsSelected));
        OnPropertyChanged(nameof(IsAboutSelected));
    }

    private async Task RetryAsync()
    {
        await _host.Helper.RestartAsync();
    }

    private void ReportError(Exception ex) => _host.Log.Error($"Main action failed: {ex.Message}");

    private void UpdateHeader()
    {
        var backend = _host.Helper.State;

        SidebarStatusText = backend.Status switch
        {
            BackendStatus.Ready => "Service running",
            BackendStatus.Starting => "Starting service…",
            BackendStatus.Restarting => "Restarting service…",
            BackendStatus.Crashed => "Service stopped",
            _ => "Service unavailable",
        };
        SidebarStatusTone = backend.Status switch
        {
            BackendStatus.Ready => "success",
            BackendStatus.Starting or BackendStatus.Restarting => "info",
            BackendStatus.Crashed => "danger",
            _ => "neutral",
        };
        var hotkey = string.IsNullOrEmpty(backend.EmergencyHotkey) ? "Ctrl+Alt+Shift+Q" : backend.EmergencyHotkey;
        SidebarEmergencyText = $"Emergency stop: {hotkey}";

        var liveGames = _host.Seats.All()
            .Where(v => v.IsLive && v.Target is not null)
            .Select(v => v.Target!.ExeName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        WindowTitle = liveGames.Count > 0 ? $"InputSplit — {string.Join(", ", liveGames)}" : "InputSplit";
        CanRetry = backend.Status is BackendStatus.Crashed or BackendStatus.Unavailable &&
                   backend.Reason is not "stopped" and not "helperMissing";

        // The header pill follows whichever seat is doing something; the selected seat's
        // status wins only when every seat is idle.
        var (headerText, headerTone) = ComputeHeaderStatus();
        if (headerText != _headerStatusText)
        {
            _headerStatusText = headerText;
            OnPropertyChanged(nameof(HeaderStatusText));
        }
        if (headerTone != _headerStatusTone)
        {
            _headerStatusTone = headerTone;
            OnPropertyChanged(nameof(HeaderStatusTone));
        }
    }

    private (string Text, string Tone) ComputeHeaderStatus()
    {
        var views = _host.Seats.All();
        var running = views.FirstOrDefault(v => v.Phase == IsolationPhase.Running);
        if (running is not null)
        {
            if (running.ControllerSlot is int slot &&
                _controllers.Count > 0 &&
                !_controllers.Any(c => c.Slot == slot && c.Connected))
            {
                return ("Controller disconnected", "warning");
            }
            var degraded = running.Features.Any(f => f.State is "failed" or "unsupported");
            return degraded || running.Limitations.Count > 0
                ? ("Limited support", "warning")
                : ("Active", "success");
        }
        if (views.Any(v => v.Phase is IsolationPhase.Checking or IsolationPhase.Starting or IsolationPhase.Stopping))
            return ("Isolating", "info");
        if (views.Any(v => v.Phase == IsolationPhase.Failed || (v.Phase == IsolationPhase.Ended && v.ErrorMessage is not null)))
            return ("Error", "danger");
        return (Dashboard.StatusHeadline, Dashboard.StatusTone);
    }
}
