using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using InputSplit.App.Infrastructure;
using InputSplit.App.Services;
using InputSplit.App.Views;
using InputSplit.Core;

namespace InputSplit.App.ViewModels;

public sealed class ProfileCard : ObservableObject
{
    private ProfileRecord _record = new();
    private bool _isApplying;
    private bool _isPlaying;
    private bool _gameRunning;
    private bool _canApply;
    private bool _canPlay;
    private string _controllerBadge = "Any controller";
    private string _displayBadge = "Current screen";
    private bool _hasPlaytime;
    private string _playtimeBadge = "";
    private string _protectionsBadge = "";
    private string _lastUsedText = "Never used";
    private string _applyHint = "Apply this profile to the running game.";
    private string _playHint = "Launch the game and start isolation.";

    public ProfileRecord Record => _record;
    public string Id => _record.Id;
    public string Name => _record.Name;
    public string ExeName => _record.ExeName;
    public string ControllerBadge => _controllerBadge;
    public string DisplayBadge => _displayBadge;
    public bool HasPlaytime => _hasPlaytime;
    public string PlaytimeBadge => _playtimeBadge;
    public bool AutoStart => _record.AutoStart;
    public string ProtectionsBadge => _protectionsBadge;
    public string LastUsedText => _lastUsedText;
    public string Initials => string.IsNullOrWhiteSpace(Name)
        ? "?"
        : string.Concat(Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpperInvariant(w[0])));

    public string ApplyActionName => IsApplying ? $"Applying {Name}…" : $"Apply profile {Name}";
    public string PlayActionName => IsPlaying ? $"Starting {Name}…" : $"Play {Name}";
    public string EditActionName => $"Edit profile {Name}";
    public string DeleteActionName => $"Delete profile {Name}";

    /// <summary>Copies the record's display fields in place so the card keeps its container and keyboard focus.</summary>
    public void Update(
        ProfileRecord record,
        string controllerBadge,
        string displayBadge,
        bool hasPlaytime,
        string playtimeBadge,
        string protectionsBadge,
        string lastUsedText)
    {
        var sameRecord = ReferenceEquals(_record, record);
        var oldName = _record.Name;
        var oldExe = _record.ExeName;
        var oldAuto = _record.AutoStart;
        _record = record;
        if (!sameRecord)
        {
            OnPropertyChanged(nameof(Record));
            OnPropertyChanged(nameof(Id));
        }
        if (!string.Equals(oldName, record.Name, StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(Initials));
            OnPropertyChanged(nameof(ApplyActionName));
            OnPropertyChanged(nameof(PlayActionName));
            OnPropertyChanged(nameof(EditActionName));
            OnPropertyChanged(nameof(DeleteActionName));
        }
        if (!string.Equals(oldExe, record.ExeName, StringComparison.Ordinal)) OnPropertyChanged(nameof(ExeName));
        if (oldAuto != record.AutoStart) OnPropertyChanged(nameof(AutoStart));
        SetField(ref _controllerBadge, controllerBadge, nameof(ControllerBadge));
        SetField(ref _displayBadge, displayBadge, nameof(DisplayBadge));
        if (_hasPlaytime != hasPlaytime)
        {
            _hasPlaytime = hasPlaytime;
            OnPropertyChanged(nameof(HasPlaytime));
        }
        SetField(ref _playtimeBadge, playtimeBadge, nameof(PlaytimeBadge));
        SetField(ref _protectionsBadge, protectionsBadge, nameof(ProtectionsBadge));
        SetField(ref _lastUsedText, lastUsedText, nameof(LastUsedText));
    }

    private void SetField(ref string field, string value, string propertyName)
    {
        if (string.Equals(field, value, StringComparison.Ordinal)) return;
        field = value;
        OnPropertyChanged(propertyName);
    }

    public bool IsApplying
    {
        get => _isApplying;
        set
        {
            if (!SetProperty(ref _isApplying, value)) return;
            OnPropertyChanged(nameof(ApplyLabel));
            OnPropertyChanged(nameof(ApplyActionName));
        }
    }

    public string ApplyLabel => IsApplying ? "Applying…" : "Apply";

    public bool IsPlaying
    {
        get => _isPlaying;
        set
        {
            if (!SetProperty(ref _isPlaying, value)) return;
            OnPropertyChanged(nameof(PlayLabel));
            OnPropertyChanged(nameof(PlayActionName));
        }
    }

    public string PlayLabel => IsPlaying ? "Starting…" : "Play";

    /// <summary>Whether the profile's game currently has a window that Apply would isolate.</summary>
    public bool GameRunning
    {
        get => _gameRunning;
        set => SetProperty(ref _gameRunning, value);
    }

    public bool CanApply
    {
        get => _canApply;
        set => SetProperty(ref _canApply, value);
    }

    public string ApplyHint
    {
        get => _applyHint;
        set => SetProperty(ref _applyHint, value);
    }

    public void SetApplyState(bool canApply, string hint)
    {
        CanApply = canApply;
        ApplyHint = hint;
    }

    public bool CanPlay
    {
        get => _canPlay;
        set => SetProperty(ref _canPlay, value);
    }

    public string PlayHint
    {
        get => _playHint;
        set => SetProperty(ref _playHint, value);
    }

    public void SetPlayState(bool canPlay, string hint)
    {
        CanPlay = canPlay;
        PlayHint = hint;
    }
}

public sealed class ProfilesViewModel : ObservableObject
{
    private readonly AppHost _host;
    private readonly Dispatcher _dispatcher;
    private readonly DashboardViewModel _dashboard;
    private readonly Action _goDashboard;
    private readonly AutomaticStartWatcher _automatic;
    private readonly DispatcherTimer _playtimeTimer;
    private readonly DispatcherTimer _runningTimer;
    private HashSet<string> _runningExes = new(StringComparer.OrdinalIgnoreCase);
    private bool _active;
    private bool _applying;
    private bool _playing;
    private bool _checkingRunning;
    private int _runningGeneration;
    private string _applyingId = "";
    private string _playingId = "";

    public ProfilesViewModel(
        AppHost host,
        DashboardViewModel dashboard,
        Action goDashboard,
        AutomaticStartWatcher automatic)
    {
        _host = host;
        _dispatcher = Application.Current.Dispatcher;
        _dashboard = dashboard;
        _goDashboard = goDashboard;
        _automatic = automatic;

        NewProfileCommand = new RelayCommand(() => OpenEditor(null, null));
        AddFromLibraryCommand = new RelayCommand(OpenLibrary);
        EditCommand = new RelayCommand(p =>
        {
            if (p is ProfileCard card) OpenEditor(card.Record, null);
        });
        DeleteCommand = new AsyncRelayCommand(
            p => p is ProfileCard card ? DeleteAsync(card) : Task.CompletedTask,
            p => p is ProfileCard,
            ReportError);
        ApplyCommand = new AsyncRelayCommand(
            p => p is ProfileCard card ? ApplyAsync(card) : Task.CompletedTask,
            p => p is ProfileCard card && card.CanApply,
            ReportError);
        PlayCommand = new AsyncRelayCommand(
            p => p is ProfileCard card ? PlayAsync(card) : Task.CompletedTask,
            p => p is ProfileCard card && card.CanPlay,
            ReportError);
        OpenDiagnosticsCommand = new RelayCommand(() => OpenDiagnosticsRequested?.Invoke());

        _playtimeTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(15) };
        _playtimeTimer.Tick += (_, _) =>
        {
            if (_active && _host.Seats.AnyTaken) Refresh();
        };
        _runningTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(1500) };
        _runningTimer.Tick += (_, _) => _ = CheckRunningAsync();

        host.Profiles.Changed += () => _dispatcher.BeginInvoke(Refresh);
        host.Playtime.Changed += () => _dispatcher.BeginInvoke(Refresh);
        host.Seats.Changed += _ => _dispatcher.BeginInvoke(OnSessionChanged);
        host.SettingsChanged += () => _dispatcher.BeginInvoke(Refresh);
        host.Helper.StateChanged += state => _dispatcher.BeginInvoke(() =>
        {
            RaiseApplyState();
            if (state.Status == BackendStatus.Ready && _active)
            {
                Refresh();
                _ = CheckRunningAsync();
            }
        });

        Refresh();
    }

    public ObservableCollection<ProfileCard> Rows { get; } = [];
    public RelayCommand NewProfileCommand { get; }
    public RelayCommand AddFromLibraryCommand { get; }
    public RelayCommand EditCommand { get; }
    public AsyncRelayCommand DeleteCommand { get; }
    public AsyncRelayCommand ApplyCommand { get; }
    public AsyncRelayCommand PlayCommand { get; }
    public RelayCommand OpenDiagnosticsCommand { get; }

    public event Action? OpenDiagnosticsRequested;

    public bool HasProfiles => Rows.Count > 0;
    public bool IsEmpty => Rows.Count == 0;
    public string CountText => Rows.Count == 0 ? "" : $"{Rows.Count} saved profile{(Rows.Count == 1 ? "" : "s")}";
    /// <summary>Why no profile can be applied right now, or null when one can.</summary>
    public string? ApplyBlockedReason
    {
        get
        {
            if (_applying) return null;
            if (_host.Helper.State.Status != BackendStatus.Ready) return "The InputSplit service is not running.";
            if (_host.Seats.FreeSeat(_host.Settings.TwoPlayers) is null)
            {
                return _host.Settings.TwoPlayers
                    ? "Every player is already playing. Stop one first."
                    : "A game is already isolated. Stop it first, or turn on Two players in Settings to run a second game.";
            }
            return null;
        }
    }

    public string ApplyHint => ApplyBlockedReason ?? "Apply this profile to the running game.";
    public bool CanApply => !_applying && ApplyBlockedReason is null;

    private void RaiseApplyState()
    {
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(ApplyBlockedReason));
        OnPropertyChanged(nameof(ApplyHint));
        foreach (var card in Rows)
        {
            UpdateCardApplyState(card);
            UpdateCardPlayState(card);
        }
        ApplyCommand.RaiseCanExecuteChanged();
        PlayCommand.RaiseCanExecuteChanged();
    }

    private string? PlayBlockedReasonFor(ProfileCard card)
    {
        if (_playing)
            return card.IsPlaying || card.Id == _playingId
                ? "Starting this profile…"
                : "Another profile is being started.";
        if (_host.Helper.State.Status != BackendStatus.Ready) return "The InputSplit service is not running.";
        if (_host.Seats.FreeSeat(_host.Settings.TwoPlayers) is null)
        {
            return _host.Settings.TwoPlayers
                ? "Every player is already playing. Stop one first."
                : "A game is already isolated. Stop it first, or turn on Two players in Settings to run a second game.";
        }
        return null;
    }

    private void UpdateCardPlayState(ProfileCard card)
    {
        card.IsPlaying = _playing && card.Id == _playingId;
        var reason = PlayBlockedReasonFor(card);
        card.SetPlayState(reason is null, reason ?? "Launch the game and start isolation.");
    }

    private string? ApplyBlockedReasonFor(ProfileCard card)
    {
        if (_applying)
            return card.IsApplying || card.Id == _applyingId
                ? "Applying this profile…"
                : "Another profile is being applied.";
        if (_host.Helper.State.Status != BackendStatus.Ready) return "The InputSplit service is not running.";
        if (!card.GameRunning) return $"{card.ExeName} is not running. Start the game first.";
        if (_host.Seats.FreeSeat(_host.Settings.TwoPlayers) is null)
        {
            return _host.Settings.TwoPlayers
                ? "Every player is already playing. Stop one first."
                : "A game is already isolated. Stop it first, or turn on Two players in Settings to run a second game.";
        }
        return null;
    }

    private void UpdateCardApplyState(ProfileCard card)
    {
        card.IsApplying = _applying && card.Id == _applyingId;
        var reason = ApplyBlockedReasonFor(card);
        card.SetApplyState(reason is null, reason ?? "Apply this profile to the running game.");
    }

    private void ApplyRunningExes(HashSet<string> running)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => ApplyRunningExes(running));
            return;
        }
        _runningExes = running;
        foreach (var card in Rows)
        {
            card.GameRunning = running.Contains(card.ExeName);
            UpdateCardApplyState(card);
            UpdateCardPlayState(card);
        }
        ApplyCommand.RaiseCanExecuteChanged();
        PlayCommand.RaiseCanExecuteChanged();
    }

    private async Task CheckRunningAsync()
    {
        if (_checkingRunning || !_active || _host.Helper.State.Status != BackendStatus.Ready) return;
        var names = _host.Profiles.Profiles
            .Select(p => p.ExeName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (names.Length == 0)
        {
            ApplyRunningExes(new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            return;
        }
        _checkingRunning = true;
        var generation = ++_runningGeneration;
        try
        {
            // findProcesses is a cheap toolhelp scan; listWindows only runs when a profile's
            // process is actually open, so Apply follows the same window check it performs.
            var running = await _host.Helper.RequestAsync<JsonElement>("findProcesses", new { names });
            if (generation != _runningGeneration) return;
            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (running.TryGetProperty("running", out var array) && array.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in array.EnumerateArray())
                {
                    var name = item.GetString();
                    if (!string.IsNullOrWhiteSpace(name)) present.Add(name);
                }
            }
            if (present.Count == 0)
            {
                ApplyRunningExes(new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                return;
            }
            var list = await _host.Helper.RequestAsync<WindowList>("listWindows", new { excludePids = new[] { Environment.ProcessId } });
            if (generation != _runningGeneration) return;
            var withWindows = new HashSet<string>(
                list.Windows.Where(w => present.Contains(w.ExeName)).Select(w => w.ExeName),
                StringComparer.OrdinalIgnoreCase);
            ApplyRunningExes(withWindows);
        }
        catch (HelperException ex) when (ex.Code is "backendUnavailable" or "helperExited")
        {
        }
        catch (Exception ex) when (ex is HelperException or JsonException or IOException)
        {
            _host.Log.Warn($"Profiles: could not check running games: {ex.Message}");
        }
        finally
        {
            _checkingRunning = false;
        }
    }

    public void OnActivated()
    {
        _active = true;
        _playtimeTimer.Start();
        _runningTimer.Start();
        Refresh();
        _ = CheckRunningAsync();
    }

    public void OnDeactivated()
    {
        _active = false;
        _runningGeneration++;
        _playtimeTimer.Stop();
        _runningTimer.Stop();
    }

    public void OnBackendReady() => Refresh();

    public void Refresh()
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(Refresh);
            return;
        }
        var now = DateTimeOffset.UtcNow;
        var snaps = _host.Seats.All();
        var profiles = _host.Profiles.Profiles;

        void Fill(ProfileCard card, ProfileRecord profile)
        {
            var played = _host.Playtime.Get(profile.ExeName)?.TotalMs ?? 0;
            foreach (var snap in snaps)
            {
                if (snap.Phase == IsolationPhase.Running && snap.StartedAt is { } started &&
                    string.Equals(snap.Target?.ExeName, profile.ExeName, StringComparison.OrdinalIgnoreCase))
                {
                    var running = (now - started).TotalMilliseconds;
                    if (running > 0) played += (long)running;
                }
            }
            var enabled = FeatureNames.All.Count(profile.Features.Get);
            card.GameRunning = _runningExes.Contains(profile.ExeName);
            card.Update(
                profile,
                profile.ControllerSlot is int slot ? $"Slot {slot + 1}" : "Any controller",
                string.IsNullOrWhiteSpace(profile.DisplayName) ? "Current screen" : profile.DisplayName!,
                played >= 60_000,
                $"{FormatPlaytime(played)} played",
                $"{enabled}/{FeatureNames.All.Length} protections",
                string.IsNullOrWhiteSpace(profile.LastUsedAt) ? "Never used" : $"Last used {FormatRelativeDate(profile.LastUsedAt!)}");
        }

        // Reuse the row objects when the same profiles are listed so the 15 s playtime tick does
        // not recreate every card under the user's keyboard focus or pointer.
        var sameOrder = Rows.Count == profiles.Count;
        if (sameOrder)
        {
            for (var i = 0; i < profiles.Count; i++)
            {
                if (!string.Equals(Rows[i].Id, profiles[i].Id, StringComparison.Ordinal))
                {
                    sameOrder = false;
                    break;
                }
            }
        }
        if (sameOrder)
        {
            for (var i = 0; i < profiles.Count; i++) Fill(Rows[i], profiles[i]);
        }
        else
        {
            Rows.Clear();
            foreach (var profile in profiles)
            {
                var card = new ProfileCard();
                Fill(card, profile);
                Rows.Add(card);
            }
        }
        OnPropertyChanged(nameof(HasProfiles));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CountText));
        RaiseApplyState();
    }

    private void OnSessionChanged()
    {
        RaiseApplyState();
        if (_active) Refresh();
    }

    private void OpenEditor(ProfileRecord? profile, ProfileRecord? prefill)
    {
        var dialog = new ProfileEditorDialog(_host, profile, prefill);
        if (dialog.ShowOwned(Application.Current.MainWindow) == true)
        {
            var name = dialog.SavedProfile?.Name ?? prefill?.Name ?? profile?.Name ?? "Profile";
            _host.Toast($"Profile “{name}” saved", "", "success");
        }
    }

    private void OpenLibrary()
    {
        var dialog = new LibraryDialog(_host);
        if (dialog.ShowOwned(Application.Current.MainWindow) != true || dialog.PickedGame is not LibraryGame game) return;
        var existing = _host.Profiles.FindByExe(game.ExeName);
        if (existing is not null)
        {
            OpenEditor(existing, null);
            return;
        }
        var prefill = new ProfileRecord
        {
            Name = game.Name,
            ExeName = game.ExeName,
            ExePath = game.ExePath,
            ControllerSlot = _host.Settings.LastControllerSlot,
            DisplayId = _host.Settings.LastDisplayId,
            MoveWindow = _host.Settings.MoveWindowByDefault,
            RestoreOnExit = _host.Settings.RestoreOnExit,
            Features = _host.Settings.DefaultFeatures.Clone(),
        };
        OpenEditor(null, prefill);
    }

    private async Task ApplyAsync(ProfileCard card)
    {
        if (_applying || !card.CanApply) return;
        _applying = true;
        _applyingId = card.Id;
        card.IsApplying = true;
        RaiseApplyState();
        try
        {
            if (_host.Helper.State.Status != BackendStatus.Ready)
            {
                _host.Toast("Could not apply profile", "The InputSplit service is not running.", "warning");
                return;
            }
            List<WindowInfo> windows;
            try
            {
                var list = await _host.Helper.RequestAsync<WindowList>("listWindows", new { excludePids = new[] { Environment.ProcessId } });
                windows = list.Windows;
            }
            catch (HelperException ex)
            {
                _host.Log.Warn($"Profiles: could not list windows: {ex.Message}");
                _host.Toast("Could not apply profile", FeatureCatalog.ErrorText(ex.Code, ex.Message), "warning");
                return;
            }
            var exe = card.Record.ExeName;
            var window = windows
                .Where(w => string.Equals(w.ExeName, exe, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(w => w.IsForeground)
                .ThenByDescending(w => w.GameScore)
                .ThenByDescending(w => w.Hwnd)
                .FirstOrDefault();
            if (window is null)
            {
                _host.Toast(card.Name, $"{exe} is not running. Start the game, then apply the profile again.", "warning");
                return;
            }
            // The shown player is playing: set the profile up for the free player instead.
            var seat = _dashboard.SelectedSeat;
            if (_dashboard.IsLive || _dashboard.IsBusy)
            {
                var free = _host.Seats.FreeSeat(_host.Settings.TwoPlayers);
                if (free is null)
                {
                    _host.Toast("Could not apply profile", "Every player is already playing. Stop one first.", "warning");
                    return;
                }
                seat = free.Value;
                _dashboard.SelectSeat(seat);
            }
            _dashboard.ApplyProfile(card.Record, window, seat);
            try
            {
                await _host.Profiles.MarkUsedAsync(card.Id);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _host.Log.Warn($"Could not mark profile as used: {ex.Message}");
            }
            _host.Toast("Profile applied", card.Name, "success");
            _goDashboard();
        }
        finally
        {
            _applying = false;
            _applyingId = "";
            foreach (var row in Rows) row.IsApplying = false;
            if (_active) Refresh();
            else RaiseApplyState();
        }
    }

    private async Task PlayAsync(ProfileCard card)
    {
        if (_playing || !card.CanPlay) return;
        _playing = true;
        _playingId = card.Id;
        card.IsPlaying = true;
        RaiseApplyState();
        _goDashboard();
        _host.Toast($"Starting {card.Name}", "InputSplit will isolate it as soon as the game window appears.", "info");
        try
        {
            await _automatic.PlayProfileAsync(card.Id);
            _host.Toast(card.Name, "Isolation started.", "success");
        }
        catch (Exception ex) when (ex is InvalidOperationException or HelperException or IOException)
        {
            _host.Log.Warn($"Play failed for {card.Name}: {ex.Message}");
            _host.Toast($"Could not play {card.Name}", ex.Message, "warning");
        }
        finally
        {
            _playing = false;
            _playingId = "";
            card.IsPlaying = false;
            if (_active) Refresh();
            else RaiseApplyState();
        }
    }

    private async Task DeleteAsync(ProfileCard card)
    {
        var confirmed = _host.ShowConfirm(
            $"Delete “{card.Name}”?",
            "The profile will be removed. This does not affect the game.",
            "Delete",
            null,
            danger: true);
        if (!confirmed) return;
        try
        {
            await _host.Profiles.DeleteAsync(card.Id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _host.Toast("Could not delete profile", ex.Message, "danger");
            return;
        }
        _host.Toast("Profile deleted", card.Name, "neutral");
    }

    private void ReportError(Exception ex)
    {
        _host.Log.Warn($"Profiles: {ex.Message}");
        _applying = false;
        _applyingId = "";
        _playing = false;
        _playingId = "";
        RaiseApplyState();
    }

    private static string FormatPlaytime(long ms)
    {
        var minutes = Math.Max(1, (int)(ms / 60_000));
        var hours = minutes / 60;
        var rest = minutes % 60;
        if (hours == 0) return $"{minutes} min";
        return rest == 0 ? $"{hours} h" : $"{hours} h {rest} min";
    }

    private static string FormatRelativeDate(string iso)
    {
        if (!DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when))
            return iso;
        var diff = DateTimeOffset.UtcNow - when;
        if (diff < TimeSpan.Zero) diff = TimeSpan.Zero;
        var minutes = (int)Math.Round(diff.TotalMinutes);
        if (minutes < 60) return minutes == 1 ? "1 minute ago" : $"{minutes} minutes ago";
        var hours = (int)Math.Round(minutes / 60.0);
        if (hours < 24) return hours == 1 ? "1 hour ago" : $"{hours} hours ago";
        var days = (int)Math.Round(hours / 24.0);
        if (days <= 0) return "today";
        return days == 1 ? "yesterday" : $"{days} days ago";
    }
}
