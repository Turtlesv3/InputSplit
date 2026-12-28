using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using InputSplit.App.Infrastructure;
using InputSplit.App.Services;
using InputSplit.Core;

namespace InputSplit.App.Views;

public sealed class LibraryGameRow
{
    public LibraryGame Game { get; init; } = new();
    public string Name => Game.Name;
    public string ExeName => Game.ExeName;
    public string StoreText => Game.Store switch
    {
        "steam" => "Steam",
        "epic" => "Epic Games",
        "gog" => "GOG",
        _ => Game.Store,
    };
    public bool HasProfile { get; init; }
    public string CompatBadge { get; init; } = "";
    public string CompatTone { get; init; } = "warning";
    public string CompatHint { get; init; } = "";
    public bool HasCompatBadge => CompatBadge.Length > 0;
}

public partial class LibraryDialog : Window
{
    private readonly AppHost _host;
    private readonly ObservableCollection<LibraryGameRow> _rows = [];
    private IReadOnlyList<LibraryGame> _games = [];
    private string _store = "all";
    private bool _loading;
    private bool _scanned;
    private bool _picking;
    private bool _buildingStores;

    public LibraryDialog(AppHost host)
    {
        _host = host;
        InitializeComponent();
        Title = "Add a game from your library";
        TitleText.Text = Title;
        List.ItemsSource = _rows;
        Loaded += async (_, _) => await ScanAsync();
    }

    public LibraryGame? PickedGame { get; private set; }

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

    private async Task ScanAsync()
    {
        if (_loading) return;
        _loading = true;
        RescanButton.IsEnabled = false;
        StoreTrack.IsEnabled = false;
        StoreTrack.Opacity = 0.5;
        LoadingText.Visibility = Visibility.Visible;
        List.Visibility = Visibility.Collapsed;
        EmptyPanel.Visibility = Visibility.Collapsed;
        NoMatchText.Visibility = Visibility.Collapsed;
        CountText.Text = "";
        try
        {
            _games = await Task.Run(LibraryScanner.Scan);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _host.Log.Warn($"Library scan failed: {ex.Message}");
            _games = [];
        }
        finally
        {
            _loading = false;
            _scanned = true;
            RescanButton.IsEnabled = true;
            StoreTrack.IsEnabled = true;
            StoreTrack.Opacity = 1.0;
            LoadingText.Visibility = Visibility.Collapsed;
        }
        if (!IsLoaded) return;
        BuildStoreFilter();
        ApplyFilter();
    }

    private void BuildStoreFilter()
    {
        _buildingStores = true;
        try
        {
            StorePanel.Children.Clear();
            var present = new[] { "steam", "epic", "gog" }.Where(s => _games.Any(g => g.Store == s)).ToList();
            if (_store != "all" && !present.Contains(_store)) _store = "all";
            if (present.Count >= 2)
            {
                AddStoreButton("all", "All");
                foreach (var store in present)
                    AddStoreButton(store, store switch { "steam" => "Steam", "epic" => "Epic Games", "gog" => "GOG", _ => store });
                StoreTrack.Visibility = Visibility.Visible;
            }
            else
            {
                StoreTrack.Visibility = Visibility.Collapsed;
            }
        }
        finally
        {
            _buildingStores = false;
        }
    }

    private void AddStoreButton(string key, string label)
    {
        var button = new RadioButton
        {
            Style = (Style)FindResource("Segment"),
            GroupName = "LibraryStores",
            Content = label,
            IsChecked = _store == key,
            Margin = new Thickness(0, 0, 3, 0),
            Tag = key,
        };
        button.Checked += (_, _) =>
        {
            if (_buildingStores || _loading) return;
            _store = key;
            ApplyFilter();
        };
        StorePanel.Children.Add(button);
    }

    private void ApplyFilter()
    {
        var query = SearchBox.Text.Trim();
        SearchPlaceholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        var shown = _games
            .Where(g => _store == "all" || g.Store == _store)
            .Where(g => query.Length == 0 ||
                        g.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        g.ExeName.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();

        _rows.Clear();
        foreach (var game in shown)
        {
            var kind = CompatCatalog.Lookup(game.ExeName)?.Kind;
            var (badge, tone, hint) = kind switch
            {
                "blocked" => ("Protected", "danger", "Protected by anti-cheat. InputSplit refuses to isolate this game."),
                "online" => ("Online", "warning", "Online game. InputSplit is made for single-player and offline games."),
                "launcher" => ("Launcher", "warning", "A game launcher, not the game. Start the game and choose its window instead."),
                _ => ("", "warning", ""),
            };
            _rows.Add(new LibraryGameRow
            {
                Game = game,
                HasProfile = _host.Profiles.Profiles.Any(p => string.Equals(p.ExeName, game.ExeName, StringComparison.OrdinalIgnoreCase)),
                CompatBadge = badge,
                CompatTone = tone,
                CompatHint = hint,
            });
        }

        if (!_scanned)
        {
            List.Visibility = Visibility.Collapsed;
            EmptyPanel.Visibility = Visibility.Collapsed;
            NoMatchText.Visibility = Visibility.Collapsed;
            CountText.Text = "";
            return;
        }
        if (_games.Count == 0)
        {
            List.Visibility = Visibility.Collapsed;
            EmptyPanel.Visibility = Visibility.Visible;
            NoMatchText.Visibility = Visibility.Collapsed;
            CountText.Text = "";
        }
        else if (_rows.Count == 0)
        {
            List.Visibility = Visibility.Collapsed;
            EmptyPanel.Visibility = Visibility.Collapsed;
            NoMatchText.Visibility = Visibility.Visible;
            CountText.Text = "";
        }
        else
        {
            List.Visibility = Visibility.Visible;
            EmptyPanel.Visibility = Visibility.Collapsed;
            NoMatchText.Visibility = Visibility.Collapsed;
            CountText.Text = $"{_rows.Count} game{(_rows.Count == 1 ? "" : "s")}";
        }
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_loading || !_scanned) return;
        ApplyFilter();
    }

    private async void OnRescanClick(object sender, RoutedEventArgs e) => await ScanAsync();

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
    }

    private void OnListMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_picking) return;
        var source = e.OriginalSource as DependencyObject;
        while (source is not null && source is not ListBoxItem)
            source = VisualTreeHelper.GetParent(source);
        if (source is ListBoxItem { DataContext: LibraryGameRow row }) Pick(row.Game);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && List.SelectedItem is LibraryGameRow row)
        {
            Pick(row.Game);
            e.Handled = true;
        }
        else if (e.Key == Key.Down && SearchBox.IsKeyboardFocusWithin && List.Items.Count > 0)
        {
            if (List.SelectedItem is null) List.SelectedIndex = 0;
            List.Focus();
            e.Handled = true;
        }
    }

    private void Pick(LibraryGame game)
    {
        if (_picking) return;
        _picking = true;
        PickedGame = game;
        DialogResult = true;
    }
}
