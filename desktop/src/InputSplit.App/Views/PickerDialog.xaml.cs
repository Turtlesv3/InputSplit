using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using InputSplit.App.Infrastructure;
using InputSplit.App.ViewModels;
using InputSplit.Core;

namespace InputSplit.App.Views;

public partial class PickerDialog : Window
{
    private readonly Func<bool, List<PickerItem>>? _rebuild;
    private readonly Func<bool, Task<List<PickerItem>>>? _liveRefresh;
    private readonly string? _emptyFilteredHint;
    private readonly DispatcherTimer? _liveTimer;
    private readonly ObservableCollection<PickerItem> _visible = [];
    private List<PickerItem> _source;
    private bool _showAll;
    private bool _loading = true;
    private bool _refreshing;
    private bool _closed;
    private bool _loaded;

    public PickerDialog(
        string title,
        string subtitle,
        string searchPlaceholder,
        List<PickerItem> items,
        bool allowShowAll = false,
        bool showAll = false,
        Func<bool, List<PickerItem>>? rebuild = null,
        Func<bool, Task<List<PickerItem>>>? liveRefresh = null,
        string? emptyFilteredHint = null)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        SubtitleText.Text = subtitle;
        SearchPlaceholder.Text = searchPlaceholder;
        AutomationProperties.SetName(SearchBox, searchPlaceholder);
        AutomationProperties.SetName(List, title);
        _source = items;
        _rebuild = rebuild;
        _liveRefresh = liveRefresh;
        _emptyFilteredHint = emptyFilteredHint;
        _showAll = showAll;
        List.ItemsSource = _visible;

        if (allowShowAll)
        {
            ShowAllToggle.Visibility = Visibility.Visible;
            ShowAllToggle.IsChecked = showAll;
        }
        else
        {
            ShowAllToggle.Visibility = Visibility.Collapsed;
        }
        _loading = false;
        ApplyFilter();

        if (_liveRefresh is not null)
        {
            _liveTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(1200) };
            _liveTimer.Tick += async (_, _) => await RefreshLiveAsync();
            Loaded += async (_, _) =>
            {
                if (_loaded) return;
                _loaded = true;
                await RefreshLiveAsync();
                if (!_closed) _liveTimer?.Start();
            };
            Closed += (_, _) =>
            {
                _closed = true;
                _liveTimer?.Stop();
            };
        }
    }

    public PickerItem? SelectedItem => List.SelectedItem as PickerItem;
    public bool ShowAllValue => _showAll;

    public bool? ShowOwned(Window? owner)
    {
        if (owner is not null && owner.IsVisible && !ReferenceEquals(owner, this))
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        return ShowDialog();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Services.WindowChrome.Attach(this);
        Motion.AnimateDialogWindow(this);
        SearchBox.Focus();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (_loaded) _ = RefreshLiveAsync();
    }

    private async Task RefreshLiveAsync()
    {
        if (_liveRefresh is null || _refreshing || _closed) return;
        _refreshing = true;
        var showAll = _showAll;
        try
        {
            var items = await _liveRefresh(showAll);
            if (_closed || showAll != _showAll) return;
            if (SameItems(_source, items)) return;
            _source = items;
            // Do not jump to an unrelated window when the highlighted one disappeared.
            ApplyFilter(autoSelectIfMissing: false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Keep the current list if the helper is busy; the next tick retries.
        }
        finally
        {
            _refreshing = false;
        }
    }

    private static bool SameItems(IReadOnlyList<PickerItem> a, IReadOnlyList<PickerItem> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            var x = a[i];
            var y = b[i];
            if (!SameKey(x.Key, y.Key) || x.Title != y.Title || x.Subtitle != y.Subtitle ||
                x.Badge != y.Badge || x.Glyph != y.Glyph || x.Enabled != y.Enabled ||
                !SameMarks(x.Marks, y.Marks))
                return false;
        }
        return true;
    }

    private static bool SameMarks(IReadOnlyList<BadgeItem> a, IReadOnlyList<BadgeItem> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (!string.Equals(a[i].Text, b[i].Text, StringComparison.Ordinal) ||
                !string.Equals(a[i].Tone, b[i].Tone, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    private static bool SameKey(object? a, object? b) => (a, b) switch
    {
        (WindowInfo x, WindowInfo y) => x.Pid == y.Pid && x.Hwnd == y.Hwnd,
        (null, null) => true,
        _ => Equals(a, b),
    };

    private void ApplyFilter(bool autoSelectIfMissing = true)
    {
        var query = SearchBox.Text.Trim();
        SearchPlaceholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var previous = SelectedItem;
        _visible.Clear();
        IEnumerable<PickerItem> items = _source;
        if (query.Length > 0)
        {
            items = items.Where(i =>
                i.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                i.Subtitle.Contains(query, StringComparison.OrdinalIgnoreCase));
        }
        foreach (var item in items) _visible.Add(item);

        var restored = false;
        if (previous is not null)
        {
            var match = _visible.FirstOrDefault(i => i.Enabled && SameKey(i.Key, previous.Key));
            if (match is not null)
            {
                List.SelectedItem = match;
                restored = true;
            }
        }
        if (!restored && autoSelectIfMissing)
        {
            var first = _visible.FirstOrDefault(i => i.Enabled);
            if (first is not null) List.SelectedItem = first;
        }
        EmptyPanel.Visibility = _visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_visible.Count == 0)
        {
            EmptyHint.Text = query.Length > 0
                ? "Nothing matches your search."
                : !_showAll && _emptyFilteredHint is not null
                    ? _emptyFilteredHint
                    : "No open windows found.";
        }
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        SelectButton.IsEnabled = SelectedItem is { Enabled: true };
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        ApplyFilter();
    }

    private void OnShowAllChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _showAll = ShowAllToggle.IsChecked == true;
        if (_rebuild is not null)
        {
            _source = _rebuild(_showAll);
            ApplyFilter();
        }
        _ = RefreshLiveAsync();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelection();

    private void OnSelectClick(object sender, RoutedEventArgs e) => Accept();

    private void OnItemDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SelectedItem is { Enabled: true }) Accept();
    }

    private void Accept()
    {
        if (SelectedItem is { Enabled: true })
        {
            DialogResult = true;
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Accept();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            DialogResult = false;
            e.Handled = true;
        }
        else if (e.Key == Key.Down && SearchBox.IsKeyboardFocusWithin && _visible.Count > 0)
        {
            if (List.SelectedItem is null)
            {
                var first = _visible.FirstOrDefault(i => i.Enabled);
                if (first is not null) List.SelectedItem = first;
            }
            List.Focus();
            e.Handled = true;
        }
    }
}
