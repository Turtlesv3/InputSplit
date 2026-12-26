using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using InputSplit.App.Infrastructure;
using InputSplit.App.Services;
using InputSplit.Core;

namespace InputSplit.App.ViewModels;

public sealed class WindowRow : ObservableObject
{
    private bool _isSelected;

    public WindowRow(WindowInfo window, bool isSelected, IEnumerable<BadgeItem> badges)
    {
        Window = window;
        _isSelected = isSelected;
        foreach (var badge in badges) Badges.Add(badge);
    }

    public WindowInfo Window { get; }
    public long Hwnd => Window.Hwnd;
    public int Pid => Window.Pid;
    public string Title => string.IsNullOrWhiteSpace(Window.Title) ? Window.ExeName : Window.Title;
    public string ExeName => Window.ExeName;
    public string PidText => $"PID {Window.Pid}";
    public ObservableCollection<BadgeItem> Badges { get; } = [];
    public bool HasBadges => Badges.Count > 0;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (!SetProperty(ref _isSelected, value)) return;
            OnPropertyChanged(nameof(SelectLabel));
            OnPropertyChanged(nameof(SelectGlyph));
            OnPropertyChanged(nameof(ShowSelectGlyph));
        }
    }

    public string SelectLabel => _isSelected ? "Selected" : "Select";
    public string SelectGlyph => _isSelected ? "\uE73E" : "";
    public bool ShowSelectGlyph => _isSelected;
}

public sealed class ApplicationsViewModel : ObservableObject
{
    private static readonly string[] BadgeHints =
    [
        "steam", "epic", "gog", "xbox", "ea", "ubisoft", "unity", "unreal", "xinput", "sdl", "fullscreenWindow",
    ];

    private readonly AppHost _host;
    private readonly Dispatcher _dispatcher;
    private readonly DashboardViewModel _dashboard;
    private readonly Action<WindowInfo> _selectTarget;
    private readonly Action _goDashboard;
    private readonly Action? _openProfileEditor;
    private readonly DispatcherTimer _timer;
    private List<WindowInfo> _windows = [];
    private TargetRef? _selected;
    private bool _loadedOnce;
    private bool _loading;
    private bool _refreshing;
    private bool _active;
    private string _query = "";
    private string _errorText = "";

    public ApplicationsViewModel(
        AppHost host,
        DashboardViewModel dashboard,
        Action<WindowInfo> selectTarget,
        Action goDashboard,
        Action? openProfileEditor = null)
    {
        _host = host;
        _dispatcher = Application.Current.Dispatcher;
        _dashboard = dashboard;
        _selectTarget = selectTarget;
        _goDashboard = goDashboard;
        _openProfileEditor = openProfileEditor;
        _selected = dashboard.SelectedTarget ?? host.Seats.All().Select(s => s.Target).FirstOrDefault(t => t is not null);

        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync(), () => _host.Helper.State.Status == BackendStatus.Ready, ReportError);
        SelectWindowCommand = new RelayCommand(p =>
        {
            if (p is WindowRow row) Select(row.Window);
            else if (p is WindowInfo window) Select(window);
        });
        SetGamesFilterCommand = new RelayCommand(() => ShowAll = false);
        SetAllFilterCommand = new RelayCommand(() => ShowAll = true);
        OpenDiagnosticsCommand = new RelayCommand(() => OpenDiagnosticsRequested?.Invoke());
        SaveProfileCommand = new RelayCommand(() => _openProfileEditor?.Invoke(), () => _openProfileEditor is not null && _selected is not null);

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(2500) };
        _timer.Tick += (_, _) =>
        {
            if (_active && _host.Helper.State.Status == BackendStatus.Ready) _ = RefreshAsync();
        };

        host.Helper.StateChanged += state => _dispatcher.BeginInvoke(() =>
        {
            RefreshCommand.RaiseCanExecuteChanged();
            if (state.Status == BackendStatus.Ready && _active) _ = RefreshAsync();
        });
        host.SettingsChanged += () => _dispatcher.BeginInvoke(OnSettingsChanged);
        host.Compat.Changed += () => _dispatcher.BeginInvoke(RebuildRows);
        host.Seats.Changed += change => _dispatcher.BeginInvoke(() =>
        {
            var target = change.Snapshot.Target;
            if (target is not null) _selected = target;
            OnPropertyChanged(nameof(CanSelect));
            OnPropertyChanged(nameof(HasSelection));
            SaveProfileCommand.RaiseCanExecuteChanged();
            RebuildRows();
        });
        _dashboard.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(DashboardViewModel.IsEditable) or nameof(DashboardViewModel.IsLive) or nameof(DashboardViewModel.IsBusy))
                OnPropertyChanged(nameof(CanSelect));
            if (args.PropertyName == nameof(DashboardViewModel.SelectedTarget) && _dashboard.SelectedTarget is not null)
            {
                _selected = _dashboard.SelectedTarget;
                OnPropertyChanged(nameof(HasSelection));
                SaveProfileCommand.RaiseCanExecuteChanged();
                RebuildRows();
            }
        };
    }

    public ObservableCollection<WindowRow> Rows { get; } = [];
    public AsyncRelayCommand RefreshCommand { get; }
    public RelayCommand SelectWindowCommand { get; }
    public RelayCommand SetGamesFilterCommand { get; }
    public RelayCommand SetAllFilterCommand { get; }
    public RelayCommand OpenDiagnosticsCommand { get; }
    public RelayCommand SaveProfileCommand { get; }
    public bool HasSelection => _selected is not null;

    public event Action? OpenDiagnosticsRequested;

    public bool IsLoading { get => _loading; private set { if (SetProperty(ref _loading, value)) { OnPropertyChanged(nameof(ShowSkeleton)); OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(ShowEmptyActions)); } } }
    public bool HasLoadedOnce { get => _loadedOnce; private set { if (SetProperty(ref _loadedOnce, value)) { OnPropertyChanged(nameof(ShowSkeleton)); OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(ShowEmptyActions)); } } }
    public bool ShowSkeleton => IsLoading && !HasLoadedOnce;
    public bool IsEmpty => !IsLoading && Rows.Count == 0;
    public bool ShowEmptyActions => IsEmpty && Query.Length == 0;

    public string Query
    {
        get => _query;
        set
        {
            if (!SetProperty(ref _query, value ?? "")) return;
            RebuildRows();
        }
    }

    public string EmptyTitle
    {
        get
        {
            if (Query.Length > 0) return $"Nothing matches “{Query}”";
            return ShowAll ? "No windows found" : "No games found";
        }
    }

    public string EmptyDescription => Query.Length > 0
        ? ""
        : ShowAll
            ? "No open windows were found. Refresh after opening an app."
            : "Start your game, then refresh. Not listed? Switch to “All windows”.";

    public bool ShowRows => Rows.Count > 0;

    public bool HasError => _errorText.Length > 0;
    public string ErrorText { get => _errorText; private set { if (SetProperty(ref _errorText, value)) OnPropertyChanged(nameof(HasError)); } }

    public bool ShowAll
    {
        get => _host.Settings.ShowAllWindows;
        set
        {
            if (_host.Settings.ShowAllWindows == value) return;
            _host.Settings.ShowAllWindows = value;
            _host.SaveQuiet();
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsGamesFilter));
            OnPropertyChanged(nameof(IsAllFilter));
            RebuildRows();
        }
    }

    public bool IsGamesFilter
    {
        get => !ShowAll;
        set { if (value) ShowAll = false; }
    }

    public bool IsAllFilter
    {
        get => ShowAll;
        set { if (value) ShowAll = true; }
    }

    public bool CanSelect => _dashboard.IsEditable;

    public void OnActivated()
    {
        _active = true;
        _timer.Start();
        if (_host.Helper.State.Status == BackendStatus.Ready) _ = RefreshAsync();
    }

    public void OnDeactivated()
    {
        _active = false;
        _timer.Stop();
    }

    public void OnBackendReady()
    {
        if (_active) _ = RefreshAsync();
    }

    public void OnWindowActivated()
    {
        if (_active && _host.Helper.State.Status == BackendStatus.Ready) _ = RefreshAsync();
    }

    private void OnSettingsChanged()
    {
        OnPropertyChanged(nameof(ShowAll));
        OnPropertyChanged(nameof(IsGamesFilter));
        OnPropertyChanged(nameof(IsAllFilter));
        RebuildRows();
    }

    private async Task RefreshAsync()
    {
        if (_host.Helper.State.Status != BackendStatus.Ready || _refreshing) return;
        _refreshing = true;
        IsLoading = true;
        try
        {
            var list = await _host.Helper.RequestAsync<WindowList>("listWindows", new { excludePids = new[] { Environment.ProcessId } });
            _windows = list.Windows;
            HasLoadedOnce = true;
            ErrorText = "";
        }
        catch (HelperException ex)
        {
            if (ex.Code is not ("backendUnavailable" or "helperExited"))
                ErrorText = FeatureCatalog.ErrorText(ex.Code, ex.Message);
        }
        catch (Exception ex)
        {
            ErrorText = ex.Message;
        }
        finally
        {
            IsLoading = false;
            _refreshing = false;
        }
        RebuildRows();
    }

    private void RebuildRows()
    {
        var selected = _selected;
        var query = Query.Trim();
        IEnumerable<WindowInfo> filtered = _windows
            .Where(w => ShowAll || w.IsLikelyGame)
            .Where(w => query.Length == 0 ||
                        w.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        w.ExeName.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(w => w.GameScore)
            .ThenBy(w => w.Title, StringComparer.OrdinalIgnoreCase);
        Rows.Clear();
        foreach (var window in filtered)
        {
            var isSelected = selected is not null && selected.Pid == window.Pid && selected.Hwnd == window.Hwnd;
            Rows.Add(new WindowRow(window, isSelected, BuildBadges(window)));
        }
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(ShowRows));
        OnPropertyChanged(nameof(ShowEmptyActions));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyDescription));
    }

    private IEnumerable<BadgeItem> BuildBadges(WindowInfo window)
    {
        if (window.Architecture == "x86") yield return new BadgeItem { Text = "32-bit", Tone = "neutral" };
        if (window.Elevated || !window.Accessible) yield return new BadgeItem { Text = "Administrator", Tone = "warning" };
        if (window.IsMinimized) yield return new BadgeItem { Text = "Minimized", Tone = "neutral" };

        var kind = CompatCatalog.Lookup(window.ExeName)?.Kind;
        if (kind is not null)
        {
            var (tone, text) = kind switch
            {
                "blocked" => ("danger", "Protected"),
                "online" => ("warning", "Online"),
                "launcher" => ("warning", "Launcher"),
                _ => ("neutral", ""),
            };
            if (text.Length > 0) yield return new BadgeItem { Text = text, Tone = tone };
        }
        else
        {
            var outcome = _host.Compat.Get(window.ExeName)?.Outcome;
            if (outcome is not null)
            {
                var (tone, text) = outcome switch
                {
                    "works" => ("success", "Worked before"),
                    "limited" => ("info", "Limited before"),
                    "failed" => ("warning", "Failed before"),
                    _ => ("neutral", ""),
                };
                if (text.Length > 0) yield return new BadgeItem { Text = text, Tone = tone };
            }
        }

        var hints = window.Hints ?? [];
        foreach (var hint in BadgeHints.Where(h => hints.Contains(h)).Take(4))
            yield return new BadgeItem { Text = FeatureCatalog.HintLabel(hint), Tone = "neutral" };
    }

    private void Select(WindowInfo window)
    {
        if (!CanSelect)
        {
            _host.Toast("Cannot change while isolation is running", "Stop isolation on the dashboard first.", "warning");
            return;
        }
        _selected = new TargetRef(window.Pid, window.Hwnd, window.Title, window.ExeName, window.ExePath);
        _selectTarget(window);
        var blocked = false;
        var entry = CompatCatalog.Lookup(window.ExeName);
        if (entry?.Kind == "blocked" && _host.Settings.AntiCheatProtection) blocked = true;
        var name = string.IsNullOrWhiteSpace(window.Title) ? window.ExeName : window.Title;
        _host.Toast(
            $"{name} selected",
            blocked ? "Cannot be isolated" : "Ready to isolate",
            blocked ? "warning" : "success",
            "Go to dashboard",
            _goDashboard);
        OnPropertyChanged(nameof(HasSelection));
        SaveProfileCommand.RaiseCanExecuteChanged();
        RebuildRows();
    }

    private void ReportError(Exception ex) => _host.Log.Warn($"Applications: {ex.Message}");
}
