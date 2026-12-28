using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using InputSplit.App.Infrastructure;
using InputSplit.App.Services;
using InputSplit.App.Views;
using InputSplit.Core;

namespace InputSplit.App.ViewModels;

/// <summary>One seat's selectable setup, before it is sent to the coordinator.</summary>
public sealed class SeatTabItem : ObservableObject
{
    private bool _isSelected;
    private string _subtitle = "No game chosen";
    private string _statusText = "Not set up";
    private string _statusTone = "neutral";

    public SeatTabItem(int seat)
    {
        Seat = seat;
    }

    public int Seat { get; }
    public string Title => $"Player {Seat + 1}";

    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }
    public string Subtitle { get => _subtitle; set => SetProperty(ref _subtitle, value); }
    public string StatusText { get => _statusText; set => SetProperty(ref _statusText, value); }
    public string StatusTone { get => _statusTone; set => SetProperty(ref _statusTone, value); }
}

public sealed class DashboardViewModel : ObservableObject
{
    private sealed class SeatState
    {
        public SessionSnapshot Snapshot = SessionSnapshot.Idle;
        public TargetRef? Target;
        public int? ControllerSlot;
        public string? DisplayId;
        public bool MoveWindow;
        public bool AudioToDisplay;
        public bool RestoreOnExit;
        public FeatureFlags Features = new();
        public string? ActionError;
        public bool TargetOpen;
        public long LastReads = -1;
        public long LastReadsAt;
        public int ReadsPerSecond;
    }

    private readonly AppHost _host;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _refreshTimer;
    private readonly DispatcherTimer _elapsedTimer;
    private readonly AsyncRelayCommand _toggleCommand;
    private readonly AsyncRelayCommand _stopCommand;
    private readonly AsyncRelayCommand _refreshCommand;
    private readonly AsyncRelayCommand _chooseGameCommand;
    private readonly AsyncRelayCommand _chooseControllerCommand;
    private readonly AsyncRelayCommand _chooseDisplayCommand;
    private readonly RelayCommand _dismissCommand;

    private BackendState _backend = BackendState.Initial;
    private readonly SeatState[] _seats = [new SeatState(), new SeatState()];
    private int _selectedSeat;
    private bool _showSeatTabs;
    private List<WindowInfo> _windows = [];
    private List<ResolvedController> _resolvedControllers = [];
    private List<DisplayInfo> _displays = [];
    private bool _windowsLoaded;
    private bool _refreshing;
    private bool _initialized;
    private bool _active;
    private bool _updatingFeatures;

    private string _statusHeadline = "Starting";
    private string _statusDetail = "Waiting for the native helper.";
    private string _statusTone = "neutral";
    private string _elapsedText = "";
    private string _detectedApisText = "None detected yet";
    private string _audioSummary = "";
    private string _windowMovedText = "";
    private string _sessionTargetText = "";
    private string _errorHeadline = "";
    private string _errorDetail = "";
    private string _endedSummary = "";
    private string _uptimeText = "";

    public DashboardViewModel(AppHost host)
    {
        _host = host;
        _dispatcher = Application.Current.Dispatcher;
        _backend = host.Helper.State;
        var settings = host.Settings;
        for (var seat = 0; seat < SeatRules.SeatCount; seat++)
        {
            var state = _seats[seat];
            state.Snapshot = host.Seats.Snapshot(seat);
            state.MoveWindow = settings.MoveWindowByDefault;
            state.AudioToDisplay = settings.GameAudioToDisplay;
            state.RestoreOnExit = settings.RestoreOnExit;
            state.Features = settings.DefaultFeatures.Clone();
            state.ControllerSlot = seat == 0
                ? settings.LastControllerSlot
                : settings.LastControllerSlot is int lastSlot ? (lastSlot == 1 ? 0 : 1) : null;
            state.DisplayId = seat == 0 ? settings.LastDisplayId : null;
            state.TargetOpen = state.Target is not null;
        }
        _showSeatTabs = settings.TwoPlayers || _seats[1].Snapshot.Phase != IsolationPhase.Idle;

        BuildFeatures(_seats[0].Features);
        SeatTabs.Add(new SeatTabItem(0));
        SeatTabs.Add(new SeatTabItem(1));

        _toggleCommand = new AsyncRelayCommand(ToggleAsync, () => CanToggle, ReportError);
        _stopCommand = new AsyncRelayCommand(StopAsync, () => IsLive && !IsBusy, ReportError);
        _refreshCommand = new AsyncRelayCommand(() => RefreshSafeAsync(), () => _backend.Status == BackendStatus.Ready, ReportError);
        _chooseGameCommand = new AsyncRelayCommand(ChooseGameAsync, () => _backend.Status == BackendStatus.Ready && IsEditable, ReportError);
        _chooseControllerCommand = new AsyncRelayCommand(ChooseControllerAsync, () => IsEditable, ReportError);
        _chooseDisplayCommand = new AsyncRelayCommand(ChooseDisplayAsync, () => IsEditable, ReportError);
        _dismissCommand = new RelayCommand(Dismiss);
        SelectSeatCommand = new RelayCommand(parameter => { if (parameter is int seat) SelectSeat(seat); });
        SaveAsProfileCommand = new RelayCommand(OpenSaveProfileDialog, () => Current.Target is not null);
        OpenDiagnosticsCommand = new RelayCommand(() => OpenDiagnosticsRequested?.Invoke());

        _refreshTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(4) };
        _refreshTimer.Tick += (_, _) =>
        {
            if (_active && !IsLive && _backend.Status == BackendStatus.Ready) _ = RefreshSafeAsync();
        };
        _elapsedTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _elapsedTimer.Tick += (_, _) => UpdateElapsed();

        host.SettingsChanged += OnSettingsChanged;
        host.Seats.Changed += change =>
        {
            if (_dispatcher.CheckAccess()) OnSeatChanged(change);
            else _dispatcher.BeginInvoke(() => OnSeatChanged(change));
        };
        host.Helper.StateChanged += state =>
        {
            if (_dispatcher.CheckAccess()) ApplyBackend(state);
            else _dispatcher.BeginInvoke(() => ApplyBackend(state));
        };
        host.Helper.EventReceived += OnHelperEvent;
        host.Compat.Changed += () =>
        {
            if (_dispatcher.CheckAccess()) UpdateCompat();
            else _dispatcher.BeginInvoke(UpdateCompat);
        };

        UpdateSeatTabs();
        UpdateSessionFromSnapshot(Current.Snapshot);
        UpdateCompat();
        UpdateStatus();
    }

    private SeatState Current => _seats[_selectedSeat];

    public ObservableCollection<FeatureOption> Features { get; } = [];
    public ObservableCollection<SeatTabItem> SeatTabs { get; } = [];
    public ObservableCollection<FeatureStatusRow> SessionFeatures { get; } = [];
    public ObservableCollection<CounterRow> Counters { get; } = [];
    public ObservableCollection<WarningRow> Warnings { get; } = [];
    public ObservableCollection<string> Limitations { get; } = [];
    public ObservableCollection<string> DetectedApis { get; } = [];
    public IReadOnlyList<string> NoReadsTips { get; } =
    [
        "On Steam: open the game’s Properties → Controller and turn off Steam Input.",
        "Move a stick inside the game: some games only start reading the controller in a menu or a level.",
        "Check that controller support is turned on in the game’s own settings.",
        "Some games read controllers with DirectInput or Windows.Gaming.Input. Background support for those is still limited.",
    ];

    public event Action? OpenDiagnosticsRequested;

    public AsyncRelayCommand StopCommand => _stopCommand;
    public AsyncRelayCommand ToggleCommand => _toggleCommand;
    public AsyncRelayCommand RefreshCommand => _refreshCommand;
    public AsyncRelayCommand ChooseGameCommand => _chooseGameCommand;
    public AsyncRelayCommand ChooseControllerCommand => _chooseControllerCommand;
    public AsyncRelayCommand ChooseDisplayCommand => _chooseDisplayCommand;
    public RelayCommand DismissCommand => _dismissCommand;
    public RelayCommand SelectSeatCommand { get; }
    public RelayCommand SaveAsProfileCommand { get; }
    public RelayCommand OpenDiagnosticsCommand { get; }
    public int SelectedSeat => _selectedSeat;
    public bool ShowSeatTabs => _showSeatTabs;
    public TargetRef? SelectedTarget => Current.Target;

    // ----- seat selection ---------------------------------------------------------------

    public void SelectSeat(int seat)
    {
        if (seat is < 0 or >= SeatRules.SeatCount) return;
        if (seat == 1 && !_showSeatTabs) return;
        if (_selectedSeat == seat) return;
        _selectedSeat = seat;
        OnPropertyChanged(nameof(SelectedSeat));
        LoadFeaturesForSelectedSeat();
        UpdateSeatTabs();
        OnTargetPropertiesChanged();
        OnControllerPropertiesChanged();
        OnDisplayPropertiesChanged();
        OnPropertyChanged(nameof(MoveWindow));
        OnPropertyChanged(nameof(AudioToDisplay));
        OnPropertyChanged(nameof(RestoreOnExit));
        UpdateSessionFromSnapshot(Current.Snapshot);
        UpdateStatus();
    }

    private void UpdateSeatVisibility()
    {
        // The second seat is shown while "Two players" is on, or while it still holds a game.
        var show = _host.Settings.TwoPlayers || _seats[1].Snapshot.Phase != IsolationPhase.Idle;
        if (show != _showSeatTabs)
        {
            _showSeatTabs = show;
            OnPropertyChanged(nameof(ShowSeatTabs));
        }
        if (!show && _selectedSeat != 0) SelectSeat(0);
    }

    private void UpdateSeatTabs()
    {
        for (var seat = 0; seat < SeatRules.SeatCount; seat++)
        {
            var state = _seats[seat];
            var snap = state.Snapshot;
            var item = SeatTabs[seat];
            item.IsSelected = seat == _selectedSeat;
            var target = snap.Phase == IsolationPhase.Idle ? state.Target : (snap.Target ?? state.Target);
            var game = target is null
                ? "No game chosen"
                : string.IsNullOrWhiteSpace(target.Title) ? target.ExeName : target.Title;
            var slot = snap.Phase == IsolationPhase.Idle ? state.ControllerSlot : snap.ControllerSlot;
            item.Subtitle = slot is int s ? $"{game} · Slot {s + 1}" : game;
            var (label, tone) = SeatStatus(state, snap);
            item.StatusText = label;
            item.StatusTone = tone;
        }
    }

    private (string Text, string Tone) SeatStatus(SeatState state, SessionSnapshot snap)
    {
        switch (snap.Phase)
        {
            case IsolationPhase.Checking:
            case IsolationPhase.Starting:
            case IsolationPhase.Stopping:
                return ("Isolating", "info");
            case IsolationPhase.Failed:
                return ("Error", "danger");
            case IsolationPhase.Running:
                if (snap.ControllerSlot is int slot && !IsControllerConnected(slot))
                    return ("Controller disconnected", "warning");
                var degraded = snap.Features.Any(f => f.State is "failed" or "unsupported");
                return degraded || snap.Limitations.Count > 0 ? ("Limited support", "warning") : ("Active", "success");
            default:
                if (_backend.Status != BackendStatus.Ready)
                {
                    return _backend.Status is BackendStatus.Starting or BackendStatus.Restarting
                        ? ("Isolating", "info")
                        : ("Error", "danger");
                }
                return state.Target is not null ? ("Ready", "accent") : ("Not set up", "neutral");
        }
    }

    private static bool HasAnyEnabled(FeatureFlags flags)
    {
        foreach (var name in FeatureNames.All)
            if (flags.Get(name)) return true;
        return false;
    }

    private static FeatureFlags EffectiveFlags(SeatState state)
    {
        var flags = state.Features.Clone();
        // "Any controller" means there is no slot to lock to.
        if (state.ControllerSlot is null) flags.XInputSlotLock = false;
        return flags;
    }

    private bool HasFeaturesFor(SeatState state) => HasAnyEnabled(EffectiveFlags(state));

    /// <summary>Why the shown seat's game cannot run next to the other player's game.</summary>
    private SeatConflict? SeatClashFor(int seat)
    {
        var state = _seats[seat];
        if (state.Target is null) return null;
        var flags = EffectiveFlags(state);
        var candidate = new SeatCandidate(
            state.Target.Pid,
            flags.XInputSlotLock ? state.ControllerSlot : null,
            flags.XInputBackground);
        for (var other = 0; other < SeatRules.SeatCount; other++)
        {
            if (other == seat) continue;
            var clash = SeatRules.Conflict(candidate, _seats[other].Snapshot);
            if (clash is not null) return clash;
        }
        return null;
    }

    private void LoadFeaturesForSelectedSeat()
    {
        _updatingFeatures = true;
        try
        {
            foreach (var feature in Features)
                feature.SetEnabledSilently(Current.Features.Get(feature.Name));
            UpdateFeatureLocks();
        }
        finally
        {
            _updatingFeatures = false;
        }
        OnPropertyChanged(nameof(HasFeatures));
    }

    private void AdoptSession(SeatState state, SessionSnapshot snap)
    {
        var flags = new FeatureFlags();
        foreach (var name in FeatureNames.All) flags.Set(name, false);
        foreach (var feature in snap.Features) flags.Set(feature.Name, feature.State != "off");
        state.Target = snap.Target;
        state.ControllerSlot = snap.ControllerSlot ?? state.ControllerSlot;
        state.DisplayId = snap.DisplayId;
        state.MoveWindow = snap.DisplayId is not null;
        if (snap.Features.Count > 0) state.Features = flags;
        state.TargetOpen = true;
    }

    // ----- actions ---------------------------------------------------------------------

    public async Task<bool> StartFromHotkeyAsync(int seat, int? slot = null)
    {
        if (seat is < 0 or >= SeatRules.SeatCount) return false;
        var state = _seats[seat];
        if (SeatRules.IsSeatTaken(state.Snapshot) ||
            state.Target is null ||
            (_backend.Status != BackendStatus.Ready) ||
            (_windowsLoaded && !state.TargetOpen) ||
            !HasFeaturesFor(state) ||
            (seat == 1 && !_host.Settings.TwoPlayers))
        {
            if (seat == _selectedSeat) UpdateStatus();
            return false;
        }
        var requestSlot = state.ControllerSlot;
        var otherTaken = false;
        for (var other = 0; other < SeatRules.SeatCount; other++)
        {
            if (other != seat && SeatRules.IsSeatTaken(_seats[other].Snapshot)) otherTaken = true;
        }
        // Next to another player, "any controller" takes the pressing controller.
        if (requestSlot is null && otherTaken && slot is int pressed) requestSlot = pressed;
        var flags = state.Features.Clone();
        flags.XInputSlotLock = flags.XInputSlotLock && requestSlot is not null;
        var display = state.DisplayId;
        var request = new StartRequest(
            state.Target,
            requestSlot,
            display,
            state.MoveWindow && display is not null,
            state.RestoreOnExit,
            state.AudioToDisplay && display is not null,
            !_host.Settings.AntiCheatProtection,
            flags);
        state.ActionError = null;
        try
        {
            var snapshot = await _host.Seats.StartAsync(seat, request, _host.ConfirmRiskAsync);
            return snapshot.Phase is IsolationPhase.Running or IsolationPhase.Starting;
        }
        catch (HelperException ex)
        {
            state.ActionError = ex.Message;
            _host.Log.Warn($"Controller shortcut could not start isolation: {ex.Message}");
            if (seat == _selectedSeat) UpdateStatus();
            return false;
        }
    }

    public void OnActivated()
    {
        _active = true;
        _refreshTimer.Start();
        _elapsedTimer.Start();
        if (_backend.Status == BackendStatus.Ready) _ = RefreshSafeAsync();
    }

    public void OnDeactivated()
    {
        _active = false;
        _refreshTimer.Stop();
        _elapsedTimer.Stop();
    }

    public void SetTargetFromSelection(WindowInfo window) => SetTargetForSeat(window, _selectedSeat);

    private void SetTargetForSeat(WindowInfo window, int seat)
    {
        var state = _seats[seat];
        _windowsLoaded = true;
        state.TargetOpen = true;
        state.ActionError = null;
        state.Target = new TargetRef(window.Pid, window.Hwnd, window.Title, window.ExeName, window.ExePath);
        // Picking a new game replaces a finished or failed session's callout.
        if (state.Snapshot.Phase is IsolationPhase.Ended or IsolationPhase.Failed)
        {
            _host.Seats.Dismiss(seat);
            state.Snapshot = _host.Seats.Snapshot(seat);
        }
        if (seat == _selectedSeat)
        {
            OnTargetPropertiesChanged();
            UpdateCompat();
            UpdateStatus();
        }
        UpdateSeatTabs();
    }

    /// <summary>Loads a saved profile into <paramref name="seat"/>'s setup without starting isolation.</summary>
    public void ApplyProfile(ProfileRecord profile, WindowInfo window, int seat)
    {
        if (seat is < 0 or >= SeatRules.SeatCount) return;
        var state = _seats[seat];
        state.MoveWindow = profile.MoveWindow;
        state.RestoreOnExit = profile.RestoreOnExit;
        state.ControllerSlot = profile.ControllerSlot;
        state.DisplayId = profile.DisplayId;
        if (state.DisplayId is not null && _displays.Count > 0 && _displays.All(d => d.Id != state.DisplayId))
        {
            if (seat == 0)
            {
                var saved = _host.Settings.LastDisplayId;
                if (saved is not null && _displays.Any(d => d.Id == saved)) state.DisplayId = saved;
            }
            else
            {
                state.DisplayId = null;
            }
        }
        state.Features = profile.Features.Clone();
        SetTargetForSeat(window, seat);
        if (seat == _selectedSeat)
        {
            LoadFeaturesForSelectedSeat();
            UpdateFeatureLocks();
            OnControllerPropertiesChanged();
            OnDisplayPropertiesChanged();
            OnPropertyChanged(nameof(MoveWindow));
            OnPropertyChanged(nameof(AudioToDisplay));
            OnPropertyChanged(nameof(RestoreOnExit));
            OnPropertyChanged(nameof(HasFeatures));
            UpdateCompat();
            UpdateStatus();
        }
        UpdateSeatTabs();
    }

    public void OpenSaveProfileDialog()
    {
        var state = Current;
        if (state.Target is null) return;
        var display = _displays.FirstOrDefault(d => d.Id == state.DisplayId);
        var flags = new FeatureFlags();
        foreach (var feature in Features) flags.Set(feature.Name, feature.EffectiveEnabled);
        var prefill = new ProfileRecord
        {
            Name = string.IsNullOrWhiteSpace(state.Target.Title) ? state.Target.ExeName : state.Target.Title,
            ExeName = state.Target.ExeName,
            ExePath = state.Target.ExePath,
            ControllerSlot = state.ControllerSlot,
            DisplayId = state.DisplayId,
            DisplayName = display?.Name,
            MoveWindow = state.MoveWindow,
            RestoreOnExit = state.RestoreOnExit,
            Features = flags,
        };
        var dialog = new ProfileEditorDialog(_host, null, prefill);
        if (dialog.ShowOwned(Application.Current.MainWindow) == true)
        {
            var name = dialog.SavedProfile?.Name ?? prefill.Name;
            _host.Toast($"Profile “{name}” saved", "", "success");
        }
    }

    private async Task ToggleAsync()
    {
        if (Current.Snapshot.IsLive) await StopAsync();
        else await StartAsync();
    }

    private async Task StartAsync()
    {
        var seat = _selectedSeat;
        var state = _seats[seat];
        var target = state.Target;
        if (!CanStart || target is null) return;
        state.ActionError = null;
        var flags = EffectiveFlags(state);
        var display = state.DisplayId;
        var request = new StartRequest(
            target,
            state.ControllerSlot,
            display,
            state.MoveWindow && display is not null,
            state.RestoreOnExit,
            state.AudioToDisplay && display is not null,
            !_host.Settings.AntiCheatProtection,
            flags);

        try
        {
            await _host.Seats.StartAsync(seat, request, _host.ConfirmRiskAsync);
        }
        catch (HelperException ex)
        {
            state.ActionError = ex.Message;
            _host.Log.Warn($"Could not start isolation: {ex.Message}");
        }
        if (_windowsLoaded)
        {
            state.TargetOpen = _windows.Any(w => w.Pid == target.Pid && w.Hwnd == target.Hwnd);
            OnPropertyChanged(nameof(TargetSubtitle));
            OnPropertyChanged(nameof(TargetMissing));
        }
        UpdateSeatTabs();
        if (seat == _selectedSeat)
        {
            UpdateCompat();
            UpdateStatus();
        }
    }

    private async Task StopAsync()
    {
        var seat = _selectedSeat;
        var state = _seats[seat];
        try
        {
            await _host.Seats.StopAsync(seat);
        }
        catch (HelperException ex)
        {
            state.ActionError = ex.Message;
            _host.Log.Warn($"Could not stop isolation: {ex.Message}");
        }
        if (seat == _selectedSeat) UpdateStatus();
    }

    private void Dismiss()
    {
        var seat = _selectedSeat;
        _seats[seat].ActionError = null;
        _host.Seats.Dismiss(seat);
        _ = RefreshSafeAsync();
        if (seat == _selectedSeat) UpdateStatus();
    }

    private void ReportError(Exception ex)
    {
        Current.ActionError = ex.Message;
        _host.Log.Error($"Command failed: {ex.Message}");
        UpdateStatus();
    }

    // ----- pickers ---------------------------------------------------------------------

    private async Task ChooseGameAsync()
    {
        if (_backend.Status != BackendStatus.Ready) return;

        // Always ask the helper for the live window list; never show a cached one.
        List<WindowInfo> windows;
        try
        {
            windows = await FetchWindowsAsync();
            ApplyWindows(new WindowList { Windows = windows });
        }
        catch (HelperException ex)
        {
            Current.ActionError = ex.Message;
            _host.Log.Warn($"Could not list windows: {ex.Message}");
            UpdateStatus();
            return;
        }

        List<PickerItem> Build(List<WindowInfo> source, bool showAll)
        {
            // Unchecked lists only windows that look like games; the toggle shows every open window.
            IEnumerable<WindowInfo> filtered = showAll ? source : source.Where(w => w.IsLikelyGame);
            return filtered
                .OrderByDescending(w => w.IsLikelyGame)
                .ThenByDescending(w => w.GameScore)
                .ThenByDescending(w => w.IsForeground)
                .ThenBy(w => w.ExeName, StringComparer.OrdinalIgnoreCase)
                .Select(w => new PickerItem
                {
                    Key = w,
                    Title = string.IsNullOrWhiteSpace(w.Title) ? w.ExeName : w.Title,
                    Subtitle = $"{w.ExeName} · PID {w.Pid} · {ArchitectureLabel(w.Architecture)}" +
                               (w.Elevated ? " · elevated" : "") +
                               (w.Accessible ? "" : " · protected"),
                    Badge = w.IsLikelyGame ? "Game" : w.IsForeground ? "Foreground" : "",
                    Marks = BuildGameMarks(w.ExeName),
                    Glyph = "\uE7FC",
                })
                .ToList();
        }

        var dialog = new PickerDialog(
            "Choose a game",
            "Pick the window InputSplit should keep running in the background.",
            "Search by game or executable…",
            Build(windows, _host.Settings.ShowAllWindows),
            allowShowAll: true,
            showAll: _host.Settings.ShowAllWindows,
            rebuild: showAll => Build(windows, showAll),
            liveRefresh: async showAll =>
            {
                // The dialog polls while it is open so closed games disappear and new PIDs show up.
                var live = await FetchWindowsAsync();
                windows = live;
                ApplyWindows(new WindowList { Windows = live });
                return Build(live, showAll);
            },
            emptyFilteredHint: "No likely games are open. Tick “Show every open window” to list every app.");
        var accepted = dialog.ShowOwned(Application.Current.MainWindow);
        if (dialog.ShowAllValue != _host.Settings.ShowAllWindows)
        {
            _host.Settings.ShowAllWindows = dialog.ShowAllValue;
            _host.SaveQuiet();
        }
        if (accepted == true && dialog.SelectedItem?.Key is WindowInfo chosen)
        {
            SetTargetFromSelection(chosen);
        }
    }

    /// <summary>Compatibility marks for one game picker row: built-in list first, then history.</summary>
    private List<BadgeItem> BuildGameMarks(string exeName)
    {
        var marks = new List<BadgeItem>();
        var kind = CompatCatalog.Lookup(exeName)?.Kind;
        if (kind is not null)
        {
            var (tone, text) = kind switch
            {
                "blocked" => ("danger", "Protected"),
                "online" => ("warning", "Online"),
                "launcher" => ("warning", "Launcher"),
                _ => ("neutral", ""),
            };
            if (text.Length > 0) marks.Add(new BadgeItem { Text = text, Tone = tone });
            return marks;
        }
        var outcome = _host.Compat.Get(exeName)?.Outcome;
        var (historyTone, historyText) = outcome switch
        {
            "works" => ("success", "Worked before"),
            "limited" => ("info", "Limited before"),
            "failed" => ("warning", "Failed before"),
            _ => ("neutral", ""),
        };
        if (historyText.Length > 0) marks.Add(new BadgeItem { Text = historyText, Tone = historyTone });
        return marks;
    }

    private Task ChooseControllerAsync()
    {
        var items = new List<PickerItem>
        {
            new()
            {
                Key = null,
                Title = "Any controller",
                Subtitle = Current.ControllerSlot is null
                    ? "The game keeps reading whichever controller it already uses."
                    : "Do not pin the game to a specific controller slot.",
                Badge = Current.ControllerSlot is null ? "Current" : "",
                Glyph = "\uE7FC",
            },
        };
        foreach (var controller in _resolvedControllers.OrderBy(c => c.Slot))
        {
            var details = ControllerLabels.Summary(controller);
            items.Add(new PickerItem
            {
                Key = controller.Slot,
                Title = $"Controller {controller.Slot + 1}",
                Subtitle = details,
                Badge = controller.Connected ? "Connected" : "",
                Glyph = "\uE7FC",
                Enabled = controller.Connected,
            });
        }

        var dialog = new PickerDialog(
            "Choose a controller",
            "The isolated game plays as this controller; other connected controllers also drive player 1. Choose Any for games that read all pads.",
            "Search controllers…",
            items);
        var accepted = dialog.ShowOwned(Application.Current.MainWindow);
        if (accepted == true && dialog.SelectedItem is not null)
        {
            Current.ControllerSlot = dialog.SelectedItem.Key is int slot ? slot : null;
            if (_selectedSeat == 0)
            {
                _host.Settings.LastControllerSlot = Current.ControllerSlot;
                _host.SaveQuiet();
            }
            OnControllerPropertiesChanged();
            UpdateSeatTabs();
            UpdateStatus();
        }
        return Task.CompletedTask;
    }

    private Task ChooseDisplayAsync()
    {
        var items = new List<PickerItem>
        {
            new()
            {
                Key = null,
                Title = "Leave the game where it is",
                Subtitle = "Do not move the game window and leave its sound on the current device.",
                Badge = Current.DisplayId is null ? "Current" : "",
                Glyph = "\uE7F4",
            },
        };
        foreach (var display in _displays)
        {
            var badges = new List<string>();
            if (display.IsPrimary) badges.Add("Primary");
            if (display.IsLikelyTv) badges.Add("TV");
            items.Add(new PickerItem
            {
                Key = display.Id,
                Title = display.Name,
                Subtitle = $"{display.Bounds.Width}×{display.Bounds.Height} · {display.RefreshRate} Hz" +
                           (string.IsNullOrEmpty(display.Connection) ? "" : $" · {display.Connection}") +
                           (display.Scale > 0 && Math.Abs(display.Scale - 1.0) > 0.01 ? $" · {display.Scale * 100:F0}%" : ""),
                Badge = string.Join(" · ", badges),
                Glyph = "\uE7F4",
            });
        }

        var dialog = new PickerDialog(
            "Choose a screen",
            "The game window can be moved to this screen and its sound can play there.",
            "Search screens…",
            items);
        var accepted = dialog.ShowOwned(Application.Current.MainWindow);
        if (accepted == true && dialog.SelectedItem is not null)
        {
            Current.DisplayId = dialog.SelectedItem.Key as string;
            if (_selectedSeat == 0)
            {
                _host.Settings.LastDisplayId = Current.DisplayId;
                _host.SaveQuiet();
            }
            OnDisplayPropertiesChanged();
            UpdateStatus();
        }
        return Task.CompletedTask;
    }

    // ----- refresh ---------------------------------------------------------------------

    private async Task RefreshSafeAsync()
    {
        if (_backend.Status != BackendStatus.Ready || _refreshing) return;
        _refreshing = true;
        try
        {
            // listWindows is always read live from the helper; there is no cached window list.
            var windowsTask = _host.Helper.RequestAsync<WindowList>("listWindows", new { excludePids = new[] { Environment.ProcessId } });
            var controllersTask = _host.Helper.RequestAsync<ControllerList>("listControllers");
            var displaysTask = _host.Helper.RequestAsync<DisplayList>("listDisplays");
            await Task.WhenAll(windowsTask, controllersTask, displaysTask);
            ApplyWindows(windowsTask.Result);
            ApplyControllers(controllersTask.Result, !_initialized);
            ApplyDisplays(displaysTask.Result, !_initialized);
            _initialized = true;
        }
        catch (HelperException ex)
        {
            if (ex.Code is not ("backendUnavailable" or "helperExited"))
                _host.Log.Warn($"Refresh failed: {ex.Message}");
        }
        catch (Exception ex)
        {
            _host.Log.Warn($"Refresh failed: {ex.Message}");
        }
        finally
        {
            _refreshing = false;
        }
    }

    private async Task<List<WindowInfo>> FetchWindowsAsync()
    {
        var list = await _host.Helper.RequestAsync<WindowList>("listWindows", new { excludePids = new[] { Environment.ProcessId } });
        return list.Windows;
    }

    private void ApplyWindows(WindowList list)
    {
        _windows = list.Windows;
        _windowsLoaded = true;
        foreach (var state in _seats)
            state.TargetOpen = state.Target is not null && _windows.Any(w => w.Pid == state.Target.Pid && w.Hwnd == state.Target.Hwnd);
        OnPropertyChanged(nameof(TargetSubtitle));
        OnPropertyChanged(nameof(TargetMissing));
        OnTargetPropertiesChanged();
        UpdateSeatTabs();
        UpdateStatus();
    }

    private void ApplyControllers(ControllerList list, bool initial)
    {
        _resolvedControllers = GamepadModels.Resolve(list);
        if (initial)
        {
            var saved = _host.Settings.LastControllerSlot;
            _seats[0].ControllerSlot = saved ?? _resolvedControllers.FirstOrDefault(c => c.Connected)?.Slot;
            // Player 2 starts on another controller than player 1.
            if (_seats[1].ControllerSlot is null || _seats[1].ControllerSlot == _seats[0].ControllerSlot)
                _seats[1].ControllerSlot = _seats[0].ControllerSlot is int slot ? (slot == 1 ? 0 : 1) : null;
        }
        OnControllerPropertiesChanged();
        UpdateSeatTabs();
        UpdateStatus();
    }

    private void ApplyDisplays(DisplayList list, bool initial)
    {
        _displays = list.Displays;
        var changed = false;
        for (var seat = 0; seat < SeatRules.SeatCount; seat++)
        {
            var state = _seats[seat];
            var valid = state.DisplayId is not null && _displays.Any(d => d.Id == state.DisplayId);
            if (initial)
            {
                if (seat == 0)
                {
                    var saved = _host.Settings.LastDisplayId;
                    state.DisplayId = saved is not null && _displays.Any(d => d.Id == saved)
                        ? saved
                        : (_displays.FirstOrDefault(d => d.IsPrimary) ?? _displays.FirstOrDefault())?.Id;
                    _host.Settings.LastDisplayId = state.DisplayId;
                    _host.SaveQuiet();
                    changed = true;
                }
            }
            else if (state.DisplayId is not null && !valid)
            {
                state.DisplayId = seat == 0
                    ? (_displays.FirstOrDefault(d => d.IsPrimary) ?? _displays.FirstOrDefault())?.Id
                    : null;
                if (seat == 0)
                {
                    _host.Settings.LastDisplayId = state.DisplayId;
                    _host.SaveQuiet();
                }
                changed = true;
            }
        }
        if (changed || initial)
        {
            OnDisplayPropertiesChanged();
            UpdateStatus();
        }
    }

    private void OnHelperEvent(HelperEvent helperEvent)
    {
        if (helperEvent.Name is not ("controllersChanged" or "displaysChanged")) return;
        _dispatcher.BeginInvoke(() =>
        {
            if (_backend.Status == BackendStatus.Ready && _active) _ = RefreshSafeAsync();
        });
    }

    private void ApplyBackend(BackendState state)
    {
        _backend = state;
        _refreshCommand.RaiseCanExecuteChanged();
        _chooseGameCommand.RaiseCanExecuteChanged();
        if (state.Status == BackendStatus.Ready)
        {
            if (_active) _ = RefreshSafeAsync();
        }
        UpdateSeatTabs();
        UpdateStatus();
    }

    // ----- session ---------------------------------------------------------------------

    private void OnSeatChanged(SeatChange change)
    {
        var seat = change.Seat;
        if (seat is < 0 or >= SeatRules.SeatCount) return;
        var state = _seats[seat];
        var snapshot = change.Snapshot;
        if (snapshot.Phase is IsolationPhase.Checking or IsolationPhase.Starting) state.ActionError = null;

        // Started outside the dashboard (profile, tray, controller shortcut, automatic start): show that setup.
        var adopt = snapshot.Phase == IsolationPhase.Checking &&
                    snapshot.Target is not null &&
                    snapshot.Target.Pid != state.Target?.Pid;
        state.Snapshot = snapshot;
        if (adopt) AdoptSession(state, snapshot);

        UpdateSeatTabs();
        UpdateSeatVisibility();

        if (adopt)
        {
            if (seat == 0 || _showSeatTabs)
            {
                if (_selectedSeat == seat)
                {
                    LoadFeaturesForSelectedSeat();
                    OnTargetPropertiesChanged();
                    OnControllerPropertiesChanged();
                    OnDisplayPropertiesChanged();
                    OnPropertyChanged(nameof(MoveWindow));
                    OnPropertyChanged(nameof(AudioToDisplay));
                    OnPropertyChanged(nameof(RestoreOnExit));
                    UpdateSessionFromSnapshot(snapshot);
                    UpdateCompat();
                    UpdateStatus();
                }
                else
                {
                    SelectSeat(seat);
                }
                return;
            }
        }

        if (seat == _selectedSeat)
        {
            UpdateSessionFromSnapshot(snapshot);
            UpdateCompat();
            UpdateStatus();
        }
        else
        {
            UpdateStatus();
        }
    }

    private void UpdateSessionFromSnapshot(SessionSnapshot snap)
    {
        var state = Current;
        if (snap.Target is not null && (state.Target is null || state.Target.Pid != snap.Target.Pid || state.Target.Hwnd != snap.Target.Hwnd))
        {
            state.Target = snap.Target;
            state.TargetOpen = true;
            OnTargetPropertiesChanged();
        }

        OnPropertyChanged(nameof(IsLive));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsStopping));
        OnPropertyChanged(nameof(IsEditable));
        OnPropertyChanged(nameof(ShowSessionCard));
        OnPropertyChanged(nameof(ShowSessionError));
        OnPropertyChanged(nameof(ShowDismiss));
        OnPropertyChanged(nameof(ShowRunningDetails));
        OnPropertyChanged(nameof(SessionTargetText));
        OnPropertyChanged(nameof(ErrorHeadline));
        OnPropertyChanged(nameof(ErrorDetail));
        OnPropertyChanged(nameof(EndedSummary));
        OnPropertyChanged(nameof(ShowEndedCallout));
        OnPropertyChanged(nameof(EndedText));
        OnPropertyChanged(nameof(EndedTone));
        OnPropertyChanged(nameof(ShowErrorCallout));
        OnPropertyChanged(nameof(ErrorCalloutText));
        OnPropertyChanged(nameof(AudioSummary));
        OnPropertyChanged(nameof(WindowMovedText));
        OnPropertyChanged(nameof(AudioOnDisplayText));
        OnPropertyChanged(nameof(ShowAudioOnDisplay));
        OnPropertyChanged(nameof(ShowDisplayMove));
        OnPropertyChanged(nameof(DetectedApisText));
        OnPropertyChanged(nameof(HasDetectedApis));
        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(HasLimitations));
        OnPropertyChanged(nameof(HasCounters));
        OnPropertyChanged(nameof(ShowSessionDiagnostics));
        OnPropertyChanged(nameof(ShowControllerUnread));
        OnPropertyChanged(nameof(ControllerProofTone));
        OnPropertyChanged(nameof(ControllerProofText));
        OnPropertyChanged(nameof(SaveAsProfileCommand));

        SessionTargetText = snap.Target is null
            ? ""
            : $"{snap.Target.ExeName} · PID {snap.Target.Pid}";
        ErrorHeadline = snap.Phase == IsolationPhase.Failed ? "Could not start isolation" : "Session ended";
        ErrorDetail = snap.ErrorMessage ?? "";
        EndedSummary = snap.Phase == IsolationPhase.Ended && snap.ErrorMessage is null
            ? FeatureCatalog.EndReasonText(snap.EndedReason)
            : "";
        AudioSummary = snap.AudioDevice is { Length: > 0 } device ? $"Game sound routed to {device}" : "";
        WindowMovedText = snap.WindowMoved ? "Game window moved to the selected screen" : "";
        DetectedApisText = snap.DetectedApis.Count == 0 ? "None detected yet" : string.Join(", ", snap.DetectedApis);

        SessionFeatures.Clear();
        if (snap.Phase == IsolationPhase.Running)
        {
            foreach (var feature in snap.Features.Where(f => f.State != "off"))
            {
                SessionFeatures.Add(new FeatureStatusRow
                {
                    Name = feature.Name,
                    Label = FeatureCatalog.Label(feature.Name),
                    State = feature.State,
                    StateText = FeatureCatalog.StateText(feature),
                    Detail = FeatureCatalog.Detail(feature),
                });
            }
        }

        Counters.Clear();
        DetectedApis.Clear();
        foreach (var api in snap.DetectedApis) DetectedApis.Add(api);
        if (snap.Counters is { } counters && snap.Phase == IsolationPhase.Running)
        {
            var reads = SessionEvaluator.ControllerReads(counters);
            var now = Environment.TickCount64;
            if (state.LastReads >= 0 && now > state.LastReadsAt)
                state.ReadsPerSecond = (int)Math.Max(0, Math.Round((reads - state.LastReads) * 1000.0 / (now - state.LastReadsAt)));
            state.LastReads = reads;
            state.LastReadsAt = now;

            Counters.Add(new CounterRow { Label = "Controller reads", Value = reads.ToString("N0") });
            Counters.Add(new CounterRow { Label = "Keyboard input hidden", Value = counters.BlockedKeyboard.ToString("N0") });
            Counters.Add(new CounterRow { Label = "Mouse input hidden", Value = counters.BlockedMouse.ToString("N0") });
            Counters.Add(new CounterRow { Label = "Focus changes hidden", Value = counters.SwallowedFocusEvents.ToString("N0") });
            Counters.Add(new CounterRow { Label = "Cursor grabs blocked", Value = counters.BlockedCursorCalls.ToString("N0") });
        }
        else
        {
            state.LastReads = -1;
            state.ReadsPerSecond = 0;
        }
        OnPropertyChanged(nameof(ReadsPerSecond));
        OnPropertyChanged(nameof(TotalReadsText));
        OnPropertyChanged(nameof(BlockedKeyboardText));
        OnPropertyChanged(nameof(BlockedMouseText));
        OnPropertyChanged(nameof(SwallowedFocusText));
        OnPropertyChanged(nameof(BlockedCursorText));
        OnPropertyChanged(nameof(ShowSessionDiagnostics));

        Warnings.Clear();
        foreach (var warning in snap.Warnings)
            Warnings.Add(new WarningRow { Code = warning.Code, Message = FeatureCatalog.WarningText(warning.Code) });
        Limitations.Clear();
        foreach (var limitation in snap.Limitations)
            Limitations.Add(FeatureCatalog.LimitationText(limitation));

        OnPropertyChanged(nameof(HasDetectedApis));
        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(HasLimitations));
        OnPropertyChanged(nameof(HasCounters));
        OnPropertyChanged(nameof(ShowControllerUnread));

        UpdateElapsed();
    }

    private void UpdateElapsed()
    {
        var snap = Current.Snapshot;
        string text;
        if (snap.Phase == IsolationPhase.Running && snap.StartedAt is { } started)
        {
            var elapsed = DateTimeOffset.UtcNow - started;
            if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
            var formatted = elapsed.TotalHours >= 1
                ? $"{(int)elapsed.TotalHours}:{elapsed.Minutes:00}:{elapsed.Seconds:00}"
                : $"{elapsed.Minutes}:{elapsed.Seconds:00}";
            text = $"Running for {formatted}";
        }
        else if (snap.Phase == IsolationPhase.Stopping)
        {
            text = "Stopping…";
        }
        else if (snap.Phase is IsolationPhase.Checking or IsolationPhase.Starting)
        {
            text = "Starting…";
        }
        else
        {
            text = "";
        }
        if (_uptimeText != text)
        {
            _uptimeText = text;
            OnPropertyChanged(nameof(UptimeText));
        }
        if (_elapsedText == text) return;
        _elapsedText = text;
        OnPropertyChanged(nameof(ElapsedText));
        OnPropertyChanged(nameof(HasElapsed));
    }

    // ----- settings --------------------------------------------------------------------

    private void OnSettingsChanged()
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(OnSettingsChanged);
            return;
        }
        for (var seat = 0; seat < SeatRules.SeatCount; seat++)
        {
            var state = _seats[seat];
            state.MoveWindow = _host.Settings.MoveWindowByDefault;
            state.AudioToDisplay = _host.Settings.GameAudioToDisplay;
            state.RestoreOnExit = _host.Settings.RestoreOnExit;
            if (state.Snapshot.IsLive || state.Snapshot.IsBusy) continue;
            // Session defaults edited on the Settings page feed each idle seat until its next start.
            state.Features = _host.Settings.DefaultFeatures.Clone();
        }
        if (!Current.Snapshot.IsLive && !Current.Snapshot.IsBusy)
            LoadFeaturesForSelectedSeat();

        OnPropertyChanged(nameof(MoveWindow));
        OnPropertyChanged(nameof(AudioToDisplay));
        OnPropertyChanged(nameof(RestoreOnExit));
        OnPropertyChanged(nameof(HasFeatures));
        UpdateSeatVisibility();
        UpdateSeatTabs();
        UpdateCompat();
        UpdateStatus();
    }

    private void BuildFeatures(FeatureFlags defaults)
    {
        _updatingFeatures = true;
        try
        {
            Features.Clear();
            foreach (var name in FeatureNames.All)
                Features.Add(new FeatureOption(name, defaults.Get(name), OnFeatureChanged));
            UpdateFeatureLocks();
        }
        finally
        {
            _updatingFeatures = false;
        }
    }

    private void UpdateFeatureLocks()
    {
        var lockOption = Features.FirstOrDefault(f => f.Name == FeatureNames.XInputSlotLock);
        if (lockOption is null) return;
        if (Current.ControllerSlot is null) lockOption.SetLocked("Pick a specific controller above to use this.");
        else lockOption.SetLocked("");
    }

    private void OnFeatureChanged(FeatureOption option)
    {
        if (_updatingFeatures || Current.Snapshot.IsLive) return;
        Current.Features.Set(option.Name, option.Enabled);
        OnPropertyChanged(nameof(HasFeatures));
        UpdateSeatTabs();
        UpdateStatus();
    }

    // ----- compatibility ---------------------------------------------------------------

    private bool _showCannotIsolate;
    private bool _showLauncher;
    private bool _showOnline;
    private bool _showRiskOff;
    private bool _showLastTime;
    private string _lastTimeTone = "info";
    private string _lastTimeText = "";

    public bool ShowCannotIsolate { get => _showCannotIsolate; private set => SetProperty(ref _showCannotIsolate, value); }
    public bool ShowLauncher { get => _showLauncher; private set => SetProperty(ref _showLauncher, value); }
    public bool ShowOnline { get => _showOnline; private set => SetProperty(ref _showOnline, value); }
    public bool ShowRiskOff { get => _showRiskOff; private set => SetProperty(ref _showRiskOff, value); }
    public bool ShowLastTime { get => _showLastTime; private set => SetProperty(ref _showLastTime, value); }
    public string LastTimeTone { get => _lastTimeTone; private set => SetProperty(ref _lastTimeTone, value); }
    public string LastTimeText { get => _lastTimeText; private set => SetProperty(ref _lastTimeText, value); }

    private void UpdateCompat()
    {
        var target = Current.Target;
        var snap = Current.Snapshot;
        var exe = target?.ExeName;
        var kind = exe is not null && !IsLive && snap.Phase != IsolationPhase.Failed
            ? CompatCatalog.Lookup(exe)?.Kind
            : null;
        var last = exe is not null && !IsLive && snap.Phase != IsolationPhase.Failed
            ? _host.Compat.Get(exe)
            : null;
        var antiCheatOn = _host.Settings.AntiCheatProtection;
        ShowCannotIsolate = kind == "blocked" && antiCheatOn;
        ShowLauncher = kind == "launcher";
        ShowOnline = kind == "online" && !ShowCannotIsolate;
        ShowRiskOff = !antiCheatOn && (kind == "blocked" || kind == "online");
        ShowLastTime = last is not null;
        LastTimeTone = last?.Outcome == "works" ? "success" : "info";
        LastTimeText = last?.Outcome switch
        {
            "works" => "Last time on this PC everything worked with this game.",
            "limited" => "Last time on this PC some protections did not work with this game.",
            "failed" => "Last time on this PC InputSplit could not start inside this game.",
            _ => "",
        };
        OnPropertyChanged(nameof(StatusHeadline));
    }

    // ----- computed properties ---------------------------------------------------------

    public bool HasTarget => Current.Target is not null;
    public string TargetTitle => Current.Target is null
        ? ""
        : string.IsNullOrWhiteSpace(Current.Target.Title) ? Current.Target.ExeName : Current.Target.Title;
    public string TargetSubtitle => Current.Target is null
        ? ""
        : $"{Current.Target.ExeName} · PID {Current.Target.Pid}" + (_windowsLoaded ? (Current.TargetOpen ? " · running" : " · window closed") : "");
    public bool TargetMissing => Current.Target is not null && _windowsLoaded && !Current.TargetOpen;
    public bool HasFeatures => Features.Any(f => f.EffectiveEnabled);
    public bool IsLive => Current.Snapshot.IsLive;
    public bool IsBusy => Current.Snapshot.IsBusy;
    public bool IsRunning => Current.Snapshot.Phase == IsolationPhase.Running;
    public bool IsStopping => Current.Snapshot.Phase == IsolationPhase.Stopping;
    public bool IsEditable => !IsLive && !IsBusy;
    public bool ShowSessionCard => Current.Snapshot.Phase is not IsolationPhase.Idle;
    public bool ShowSessionError => Current.Snapshot.Phase == IsolationPhase.Failed || (Current.Snapshot.Phase == IsolationPhase.Ended && Current.Snapshot.ErrorMessage is not null);
    public bool ShowDismiss => Current.Snapshot.Phase is IsolationPhase.Failed or IsolationPhase.Ended;
    public bool ShowRunningDetails => Current.Snapshot.Phase == IsolationPhase.Running;
    public bool HasElapsed => _elapsedText.Length > 0;
    public bool HasDetectedApis => DetectedApis.Count > 0;
    public bool HasWarnings => Warnings.Count > 0;
    public bool HasLimitations => Limitations.Count > 0;
    public bool HasCounters => Counters.Count > 0;
    public bool HasDisplay => Current.DisplayId is not null;
    public bool ShowSessionDiagnostics => IsRunning && Current.Snapshot.Counters is not null;
    public string UptimeText => _uptimeText;

    // Setup tiles
    public string GameTileTitle => Current.Target is null ? "Choose a game" : TargetTitle;
    public string GameTileSubtitle => Current.Target is null ? "Start the game first, then pick its window." : $"{Current.Target.ExeName} · PID {Current.Target.Pid}";
    public bool GameTileEmpty => Current.Target is null;
    public bool GameTileWarn => TargetMissing;
    public string GameTileHint
    {
        get
        {
            if (IsLive || IsBusy) return "Stop isolation before changing the game.";
            if (_backend.Status != BackendStatus.Ready) return "The InputSplit service is not running.";
            return Current.Target is null ? "Choose the game window to isolate." : "Choose a different game window.";
        }
    }
    public string ControllerTileHint
    {
        get
        {
            if (IsLive || IsBusy) return "Stop isolation before changing the controller.";
            return "Choose which controller the game reads.";
        }
    }
    public string DisplayTileHint
    {
        get
        {
            if (IsLive || IsBusy) return "Stop isolation before changing the screen.";
            return "Choose where the game window and sound go.";
        }
    }

    public string ControllerTileTitle => Current.ControllerSlot is int slot ? $"Slot {slot + 1}" : "Any controller";
    public string ControllerTileSubtitle
    {
        get
        {
            if (Current.ControllerSlot is not int slot) return "The game reads every controller";
            var controller = _resolvedControllers.FirstOrDefault(c => c.Slot == slot);
            return controller is { Connected: true } ? ControllerLabels.Name(controller) : "Not connected";
        }
    }
    public bool ControllerTileWarn => Current.ControllerSlot is int slot && !IsControllerConnected(slot);

    public string DisplayTileTitle => _displays.FirstOrDefault(d => d.Id == Current.DisplayId)?.Name ?? "Keep current screen";
    public string DisplayTileSubtitle
    {
        get
        {
            var display = _displays.FirstOrDefault(d => d.Id == Current.DisplayId);
            return display is null
                ? "The game window stays where it is"
                : $"{display.Bounds.Width}×{display.Bounds.Height} · {display.RefreshRate} Hz" +
                  (display.IsLikelyTv ? " · TV" : "");
        }
    }
    public bool HasSelectedDisplay => _displays.Any(d => d.Id == Current.DisplayId);
    public bool ShowDisplayMove => HasSelectedDisplay && !IsLive;
    public string DisplayMoveText => Current.MoveWindow ? "Move the game to this screen" : "Keep the game where it is";
    public bool ShowAudioOnDisplay => IsLive && Current.Snapshot.AudioDevice is { Length: > 0 };
    public string AudioOnDisplayText => Current.Snapshot.AudioDevice is { Length: > 0 } device ? $"Game sound: {device}" : "";
    public string DisplayGlyph => _displays.FirstOrDefault(d => d.Id == Current.DisplayId)?.IsLikelyTv == true ? "\uE7F4" : "\uE7F8";

    // Callouts
    public bool ShowEndedCallout => Current.Snapshot.Phase == IsolationPhase.Ended && Current.Snapshot.EndedReason is not null;
    public string EndedText => FeatureCatalog.EndReasonText(Current.Snapshot.EndedReason);
    public string EndedTone => Current.Snapshot.ErrorMessage is not null ? "warning" : "success";
    public bool ShowErrorCallout => Current.Snapshot.Phase == IsolationPhase.Failed ||
                                    (Current.Snapshot.Phase == IsolationPhase.Ended && Current.Snapshot.ErrorMessage is not null) ||
                                    (Current.ActionError is not null && _backend.Status == BackendStatus.Ready && !IsLive);
    public string ErrorCalloutTitle => "Something went wrong";
    public string ErrorCalloutText => (Current.Snapshot.Phase is IsolationPhase.Failed or IsolationPhase.Ended) && Current.Snapshot.ErrorMessage is not null
        ? FeatureCatalog.ErrorText(Current.Snapshot.ErrorCode, Current.Snapshot.ErrorMessage)
        : Current.ActionError ?? "";

    // Live diagnostics
    public int ReadsPerSecond => Current.ReadsPerSecond;
    public string TotalReadsText => Counters.Count > 0 ? $"Total {Counters[0].Value}" : "Total 0";
    public string BlockedKeyboardText => Current.Snapshot.Counters?.BlockedKeyboard.ToString("N0") ?? "0";
    public string BlockedMouseText => Current.Snapshot.Counters?.BlockedMouse.ToString("N0") ?? "0";
    public string SwallowedFocusText => Current.Snapshot.Counters?.SwallowedFocusEvents.ToString("N0") ?? "0";
    public string BlockedCursorText => Current.Snapshot.Counters?.BlockedCursorCalls.ToString("N0") ?? "0";
    public bool ShowControllerUnread => IsRunning && Current.Snapshot.Features.Any(f => f.Name == FeatureNames.XInputBackground && f.State == "unsupported");
    public string ControllerProofTone
    {
        get
        {
            var state = Current.Snapshot.Features.FirstOrDefault(f => f.Name == FeatureNames.XInputBackground)?.State;
            return state switch { "active" => "success", "unsupported" => "warning", _ => "info" };
        }
    }
    public string ControllerProofText
    {
        get
        {
            var state = Current.Snapshot.Features.FirstOrDefault(f => f.Name == FeatureNames.XInputBackground)?.State;
            return state switch
            {
                "active" => "The game is reading the controller",
                "unsupported" => "The game is not reading the controller through XInput",
                _ => "Waiting for the game to read the controller…",
            };
        }
    }

    public string SessionTargetText { get => _sessionTargetText; private set => SetProperty(ref _sessionTargetText, value); }
    public string ElapsedText => _elapsedText;
    public string DetectedApisText { get => _detectedApisText; private set => SetProperty(ref _detectedApisText, value); }
    public string AudioSummary { get => _audioSummary; private set => SetProperty(ref _audioSummary, value); }
    public string WindowMovedText { get => _windowMovedText; private set => SetProperty(ref _windowMovedText, value); }
    public string ErrorHeadline { get => _errorHeadline; private set => SetProperty(ref _errorHeadline, value); }
    public string ErrorDetail { get => _errorDetail; private set => SetProperty(ref _errorDetail, value); }
    public string EndedSummary { get => _endedSummary; private set => SetProperty(ref _endedSummary, value); }

    public string StatusHeadline { get => _statusHeadline; private set => SetProperty(ref _statusHeadline, value); }
    public string StatusDetail { get => _statusDetail; private set => SetProperty(ref _statusDetail, value); }
    public string StatusTone { get => _statusTone; private set => SetProperty(ref _statusTone, value); }
    public string ToggleLabel => IsLive
        ? (IsStopping ? "Stopping…" : "Stop isolation")
        : (IsBusy ? "Starting…" : "Start isolation");
    public string ToggleGlyph => IsLive ? "\uE71A" : "\uE768";
    public bool IsStopAction => IsLive;

    public string? CannotStartReason
    {
        get
        {
            if (IsLive || IsBusy) return null;
            if (_backend.Status != BackendStatus.Ready) return "The InputSplit service is not running.";
            if (_selectedSeat == 1 && !_host.Settings.TwoPlayers) return "Turn on “Two players” to use the second seat.";
            if (Current.Target is null) return "Choose a game first.";
            if (TargetMissing) return "This window is no longer open";
            if (Current.Snapshot.Phase == IsolationPhase.Checking) return "Checking the game…";
            if (!HasFeatures) return "Turn on at least one protection.";
            if (ShowCannotIsolate) return "This game cannot be isolated.";
            if (SeatClashFor(_selectedSeat) is { } clash) return SeatRules.ConflictMessage(clash);
            return null;
        }
    }

    public string StartHint => CannotStartReason ?? "Start isolation (Ctrl+Enter)";

    public bool CanStart =>
        _backend.Status == BackendStatus.Ready &&
        HasTarget &&
        !TargetMissing &&
        HasFeatures &&
        IsEditable &&
        Current.Snapshot.Phase is IsolationPhase.Idle or IsolationPhase.Ended or IsolationPhase.Failed &&
        CannotStartReason is null;

    public bool CanToggle => IsLive ? !IsBusy : CanStart;

    public int? SelectedControllerSlot
    {
        get => Current.ControllerSlot;
        set
        {
            if (Current.ControllerSlot == value) return;
            Current.ControllerSlot = value;
            OnPropertyChanged();
            OnControllerPropertiesChanged();
            UpdateSeatTabs();
            UpdateStatus();
        }
    }

    public string ControllerSummary
    {
        get
        {
            if (Current.ControllerSlot is not int slot) return "Any controller";
            var controller = _resolvedControllers.FirstOrDefault(c => c.Slot == slot);
            if (controller is null || !controller.Connected) return $"Controller {slot + 1} · not connected";
            return $"Controller {slot + 1} · {ControllerLabels.Summary(controller)}";
        }
    }

    public string DisplaySummary
    {
        get
        {
            var display = _displays.FirstOrDefault(d => d.Id == Current.DisplayId);
            if (display is null) return "Leave the game where it is";
            return $"{display.Name} · {display.Bounds.Width}×{display.Bounds.Height} · {display.RefreshRate} Hz" +
                   (display.IsLikelyTv ? " · TV" : "");
        }
    }

    public bool MoveWindow
    {
        get => Current.MoveWindow;
        set
        {
            if (Current.MoveWindow == value) return;
            Current.MoveWindow = value;
            if (_selectedSeat == 0)
            {
                _host.Settings.MoveWindowByDefault = value;
                _host.SaveQuiet();
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(DisplayMoveText));
            OnPropertyChanged(nameof(ToggleLabel));
            UpdateStatus();
        }
    }

    public bool AudioToDisplay
    {
        get => Current.AudioToDisplay;
        set
        {
            if (Current.AudioToDisplay == value) return;
            Current.AudioToDisplay = value;
            if (_selectedSeat == 0)
            {
                _host.Settings.GameAudioToDisplay = value;
                _host.SaveQuiet();
            }
            OnPropertyChanged();
        }
    }

    public bool RestoreOnExit
    {
        get => Current.RestoreOnExit;
        set
        {
            if (Current.RestoreOnExit == value) return;
            Current.RestoreOnExit = value;
            if (_selectedSeat == 0)
            {
                _host.Settings.RestoreOnExit = value;
                _host.SaveQuiet();
            }
            OnPropertyChanged();
        }
    }

    // ----- status ----------------------------------------------------------------------

    private void UpdateStatus()
    {
        var snap = Current.Snapshot;
        var actionError = Current.ActionError;
        var backend = _backend;
        string headline;
        string detail;
        string tone;

        if (snap.Phase == IsolationPhase.Checking)
        {
            (headline, detail, tone) = ("Isolating", "Checking the game…", "info");
        }
        else if (snap.Phase == IsolationPhase.Starting)
        {
            (headline, detail, tone) = ("Isolating", "Connecting to the game…", "info");
        }
        else if (snap.Phase == IsolationPhase.Stopping)
        {
            (headline, detail, tone) = ("Isolating", "Returning the game to normal…", "info");
        }
        else if (snap.Phase == IsolationPhase.Running)
        {
            var disconnectedSlot = snap.ControllerSlot is int slot && !IsControllerConnected(slot) ? slot : (int?)null;
            var degraded = snap.Features.Where(f => f.State is "failed" or "unsupported").ToList();
            if (disconnectedSlot is not null)
            {
                (headline, detail, tone) = (
                    "Controller disconnected",
                    "Isolation is running, but the selected controller is not connected.",
                    "warning");
            }
            else if (degraded.Count > 0 || snap.Limitations.Count > 0)
            {
                (headline, detail, tone) = (
                    "Limited support",
                    "Isolation is running, but some protections are not available for this game.",
                    "warning");
            }
            else
            {
                (headline, detail, tone) = (
                    "Active",
                    "The game keeps its controller while you use the keyboard and mouse elsewhere.",
                    "success");
            }
        }
        else if (snap.Phase == IsolationPhase.Failed)
        {
            (headline, detail, tone) = (
                "Error",
                FeatureCatalog.ErrorText(snap.ErrorCode, snap.ErrorMessage ?? "Isolation could not start."),
                "danger");
        }
        else if (snap.Phase == IsolationPhase.Ended && snap.ErrorMessage is not null)
        {
            (headline, detail, tone) = (
                "Error",
                FeatureCatalog.ErrorText(snap.ErrorCode, snap.ErrorMessage),
                "danger");
        }
        else if (backend.Status is BackendStatus.Starting or BackendStatus.Restarting)
        {
            (headline, detail, tone) = ("Isolating", "Starting the InputSplit service…", "info");
        }
        else if (backend.Status != BackendStatus.Ready)
        {
            (headline, detail, tone) = ("Error", "The InputSplit service is not available.", "danger");
        }
        else if (actionError is not null)
        {
            (headline, detail, tone) = ("Error", actionError, "danger");
        }
        else if (!HasTarget)
        {
            (headline, detail, tone) = ("Not set up", "Choose a game to get started.", "neutral");
        }
        else if (TargetMissing)
        {
            (headline, detail, tone) = ("Error", "This window is no longer open. Choose the game again.", "danger");
        }
        else if (!HasFeatures)
        {
            (headline, detail, tone) = ("Not set up", "Turn on at least one protection.", "neutral");
        }
        else if (ShowCannotIsolate)
        {
            (headline, detail, tone) = ("Error", "This game cannot be isolated.", "danger");
        }
        else if (SeatClashFor(_selectedSeat) is { } clash)
        {
            (headline, detail, tone) = ("Not set up", SeatRules.ConflictMessage(clash), "warning");
        }
        else
        {
            (headline, detail, tone) = ("Ready", "Everything is set. Start isolation when the game is running.", "accent");
        }

        StatusHeadline = headline;
        StatusDetail = detail;
        StatusTone = tone;
        OnPropertyChanged(nameof(ToggleLabel));
        OnPropertyChanged(nameof(ToggleGlyph));
        OnPropertyChanged(nameof(IsStopAction));
        OnPropertyChanged(nameof(StartHint));
        OnPropertyChanged(nameof(CannotStartReason));
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanToggle));
        OnPropertyChanged(nameof(IsEditable));
        OnPropertyChanged(nameof(IsLive));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(HasFeatures));
        OnPropertyChanged(nameof(GameTileTitle));
        OnPropertyChanged(nameof(GameTileSubtitle));
        OnPropertyChanged(nameof(GameTileEmpty));
        OnPropertyChanged(nameof(GameTileWarn));
        OnPropertyChanged(nameof(GameTileHint));
        OnPropertyChanged(nameof(ControllerTileTitle));
        OnPropertyChanged(nameof(ControllerTileSubtitle));
        OnPropertyChanged(nameof(ControllerTileWarn));
        OnPropertyChanged(nameof(ControllerTileHint));
        OnPropertyChanged(nameof(DisplayTileTitle));
        OnPropertyChanged(nameof(DisplayTileSubtitle));
        OnPropertyChanged(nameof(DisplayTileHint));
        OnPropertyChanged(nameof(ShowDisplayMove));
        OnPropertyChanged(nameof(DisplayMoveText));
        OnPropertyChanged(nameof(ShowAudioOnDisplay));
        OnPropertyChanged(nameof(AudioOnDisplayText));
        OnPropertyChanged(nameof(DisplayGlyph));
        OnPropertyChanged(nameof(ShowEndedCallout));
        OnPropertyChanged(nameof(EndedText));
        OnPropertyChanged(nameof(EndedTone));
        OnPropertyChanged(nameof(ShowErrorCallout));
        OnPropertyChanged(nameof(ErrorCalloutText));
        OnPropertyChanged(nameof(ShowSessionDiagnostics));
        OnPropertyChanged(nameof(UptimeText));
        OnPropertyChanged(nameof(ShowControllerUnread));
        OnPropertyChanged(nameof(ControllerProofTone));
        OnPropertyChanged(nameof(ControllerProofText));
        OnPropertyChanged(nameof(SaveAsProfileCommand));
        OnPropertyChanged(nameof(ShowSeatTabs));
        _toggleCommand.RaiseCanExecuteChanged();
        _stopCommand.RaiseCanExecuteChanged();
        _refreshCommand.RaiseCanExecuteChanged();
        _chooseGameCommand.RaiseCanExecuteChanged();
        _chooseControllerCommand.RaiseCanExecuteChanged();
        _chooseDisplayCommand.RaiseCanExecuteChanged();
        SaveAsProfileCommand.RaiseCanExecuteChanged();
    }

    private void OnTargetPropertiesChanged()
    {
        OnPropertyChanged(nameof(SelectedTarget));
        OnPropertyChanged(nameof(HasTarget));
        OnPropertyChanged(nameof(TargetTitle));
        OnPropertyChanged(nameof(TargetSubtitle));
        OnPropertyChanged(nameof(TargetMissing));
        UpdateCompat();
    }

    private void OnControllerPropertiesChanged()
    {
        UpdateFeatureLocks();
        OnPropertyChanged(nameof(SelectedControllerSlot));
        OnPropertyChanged(nameof(ControllerSummary));
        OnPropertyChanged(nameof(ControllerTileTitle));
        OnPropertyChanged(nameof(ControllerTileSubtitle));
        OnPropertyChanged(nameof(ControllerTileWarn));
    }

    private void OnDisplayPropertiesChanged()
    {
        OnPropertyChanged(nameof(DisplaySummary));
        OnPropertyChanged(nameof(HasDisplay));
        OnPropertyChanged(nameof(HasSelectedDisplay));
        OnPropertyChanged(nameof(DisplayTileTitle));
        OnPropertyChanged(nameof(DisplayTileSubtitle));
        OnPropertyChanged(nameof(ShowDisplayMove));
        OnPropertyChanged(nameof(DisplayGlyph));
    }

    private bool IsControllerConnected(int slot) =>
        _resolvedControllers.Any(c => c.Slot == slot && c.Connected);

    private static string ArchitectureLabel(string architecture) => architecture switch
    {
        "x64" => "64-bit",
        "x86" => "32-bit",
        "arm64" => "ARM64",
        _ => architecture,
    };

}
