using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using InputSplit.App.Infrastructure;
using InputSplit.App.Services;
using InputSplit.App.ViewModels;
using InputSplit.Core;
using Microsoft.Win32;

namespace InputSplit.App.Views;

public sealed class ProfileChoice
{
    public object? Key { get; init; }
    public string Title { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public string Badge { get; init; } = "";
    public string Glyph { get; init; } = "\uE7FC";
}

public partial class ProfileEditorDialog : Window
{
    private readonly AppHost _host;
    private readonly ProfileRecord? _profile;
    private readonly ProfileRecord? _prefill;
    private readonly TargetRef? _selectedGame;
    private readonly ObservableCollection<FeatureOption> _features = [];
    private readonly ObservableCollection<ProfileChoice> _controllerChoices = [];
    private readonly ObservableCollection<ProfileChoice> _displayChoices = [];

    private string _name = "";
    private string _exeName = "";
    private string? _exePath;
    private int? _controllerSlot;
    private string? _displayId;
    private List<ResolvedController> _controllers = [];
    private List<DisplayInfo> _displays = [];
    private bool _initializing = true;
    private bool _saving;

    public ProfileEditorDialog(AppHost host, ProfileRecord? profile, ProfileRecord? prefill, TargetRef? selectedGame = null)
    {
        _host = host;
        _profile = profile;
        _prefill = prefill;
        _selectedGame = selectedGame;
        InitializeComponent();

        Title = profile is not null ? "Edit profile" : "New profile";
        TitleText.Text = Title;

        if (profile is not null)
        {
            _name = profile.Name;
            _exeName = profile.ExeName;
            _exePath = profile.ExePath;
            _controllerSlot = profile.ControllerSlot;
            _displayId = profile.DisplayId;
            MoveWindowToggle.IsChecked = profile.MoveWindow;
            RestoreToggle.IsChecked = profile.RestoreOnExit;
            AutoStartToggle.IsChecked = profile.AutoStart;
            foreach (var name in FeatureNames.All)
                _features.Add(new FeatureOption(name, profile.Features.Get(name)));
        }
        else
        {
            _name = prefill?.Name ?? "";
            _exeName = prefill?.ExeName ?? "";
            _exePath = prefill?.ExePath;
            _controllerSlot = prefill is not null ? prefill.ControllerSlot : host.Settings.LastControllerSlot;
            _displayId = prefill is not null ? prefill.DisplayId : host.Settings.LastDisplayId;
            MoveWindowToggle.IsChecked = prefill?.MoveWindow ?? host.Settings.MoveWindowByDefault;
            RestoreToggle.IsChecked = prefill?.RestoreOnExit ?? host.Settings.RestoreOnExit;
            AutoStartToggle.IsChecked = false;
            var flags = (prefill?.Features ?? host.Settings.DefaultFeatures).Clone();
            foreach (var name in FeatureNames.All)
                _features.Add(new FeatureOption(name, flags.Get(name)));
        }

        NameBox.Text = _name;
        ExeNameText.Text = _exeName.Length > 0 ? _exeName : "—";
        ExePathText.Text = _exePath ?? "";
        ExePathText.Visibility = string.IsNullOrEmpty(_exePath) ? Visibility.Collapsed : Visibility.Visible;
        UseSelectedButton.Visibility = selectedGame is not null && profile is null ? Visibility.Visible : Visibility.Collapsed;
        PrefillHint.Visibility = prefill is not null && profile is null ? Visibility.Visible : Visibility.Collapsed;

        ControllerList.ItemsSource = _controllerChoices;
        DisplayList.ItemsSource = _displayChoices;
        ProtectionsList.ItemsSource = _features;

        BuildControllerChoices();
        BuildDisplayChoices();
        SelectCurrentChoices();
        UpdateMoveWindowEnabled();

        _initializing = false;
        UpdateValidity();
        Loaded += async (_, _) => await LoadDevicesAsync();
    }

    public ProfileRecord? SavedProfile { get; private set; }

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
        NameBox.Focus();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape && !_saving)
        {
            DialogResult = false;
            e.Handled = true;
        }
    }

    private async Task LoadDevicesAsync()
    {
        if (_host.Helper.State.Status != BackendStatus.Ready) return;
        try
        {
            var controllersTask = _host.Helper.RequestAsync<ControllerList>("listControllers");
            var displaysTask = _host.Helper.RequestAsync<DisplayList>("listDisplays");
            await Task.WhenAll(controllersTask, displaysTask);
            _controllers = GamepadModels.Resolve(controllersTask.Result);
            _displays = displaysTask.Result.Displays;
        }
        catch (HelperException)
        {
            return;
        }
        if (!IsLoaded) return;
        RebuildChoices();
    }

    private void RebuildChoices()
    {
        // Rebuilding the item sources briefly clears each ListBox selection; keep that silent
        // so the user's saved controller and screen are not replaced by "Any" / "Current".
        _initializing = true;
        try
        {
            BuildControllerChoices();
            BuildDisplayChoices();
            SelectCurrentChoicesCore();
        }
        finally
        {
            _initializing = false;
        }
    }

    private void BuildControllerChoices()
    {
        _controllerChoices.Clear();
        _controllerChoices.Add(new ProfileChoice
        {
            Key = null,
            Title = "Any controller",
            Subtitle = "The game keeps reading whichever controller it already uses.",
            Glyph = "\uE7FC",
        });
        for (var slot = 0; slot < 4; slot++)
        {
            var controller = _controllers.FirstOrDefault(c => c.Slot == slot);
            var connected = controller?.Connected ?? false;
            var subtitle = connected ? ControllerLabels.Summary(controller!) : "Not connected";
            _controllerChoices.Add(new ProfileChoice
            {
                Key = slot,
                Title = $"Slot {slot + 1}",
                Subtitle = subtitle,
                Badge = connected ? "Connected" : "",
                Glyph = "\uE7FC",
            });
        }
    }

    private void BuildDisplayChoices()
    {
        _displayChoices.Clear();
        _displayChoices.Add(new ProfileChoice
        {
            Key = null,
            Title = "Current screen",
            Subtitle = "Leave the game where it is.",
            Glyph = "\uE7F8",
        });
        foreach (var display in _displays)
        {
            var badges = new List<string>();
            if (display.IsPrimary) badges.Add("Main");
            if (display.IsLikelyTv) badges.Add("TV");
            _displayChoices.Add(new ProfileChoice
            {
                Key = display.Id,
                Title = display.Name,
                Subtitle = $"{display.Bounds.Width}×{display.Bounds.Height} · {display.RefreshRate} Hz",
                Badge = string.Join(" · ", badges),
                Glyph = display.IsLikelyTv ? "\uE7F4" : "\uE7F8",
            });
        }
    }

    private void SelectCurrentChoices()
    {
        _initializing = true;
        try
        {
            SelectCurrentChoicesCore();
        }
        finally
        {
            _initializing = false;
        }
    }

    private void SelectCurrentChoicesCore()
    {
        ControllerList.SelectedItem = _controllerChoices.FirstOrDefault(c => Equals(c.Key, _controllerSlot))
                                       ?? _controllerChoices.FirstOrDefault();
        DisplayList.SelectedItem = _displayChoices.FirstOrDefault(d => Equals(d.Key, _displayId))
                                   ?? _displayChoices.FirstOrDefault();
    }

    private void OnChoiceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        if (sender is ListBox list && list.SelectedItem is null)
        {
            // Keep a choice selected: clearing the highlight must not silently change the saved value.
            _initializing = true;
            try
            {
                if (ReferenceEquals(list, ControllerList))
                    list.SelectedItem = _controllerChoices.FirstOrDefault(c => Equals(c.Key, _controllerSlot))
                                        ?? _controllerChoices.FirstOrDefault();
                else if (ReferenceEquals(list, DisplayList))
                    list.SelectedItem = _displayChoices.FirstOrDefault(d => Equals(d.Key, _displayId))
                                        ?? _displayChoices.FirstOrDefault();
            }
            finally
            {
                _initializing = false;
            }
            return;
        }
        if (ReferenceEquals(sender, ControllerList))
            _controllerSlot = (ControllerList.SelectedItem as ProfileChoice)?.Key as int?;
        else if (ReferenceEquals(sender, DisplayList))
        {
            _displayId = (DisplayList.SelectedItem as ProfileChoice)?.Key as string;
            UpdateMoveWindowEnabled();
        }
    }

    private void UpdateMoveWindowEnabled()
    {
        var enabled = _displayId is not null;
        MoveWindowToggle.IsEnabled = enabled;
        MoveWindowRow.Opacity = enabled ? 1.0 : 0.72;
    }

    private void OnFieldChanged(object sender, TextChangedEventArgs e)
    {
        if (_initializing) return;
        _name = NameBox.Text;
        UpdateValidity();
    }

    private void UpdateValidity()
    {
        var nameOk = _name.Trim().Length > 0;
        var exeOk = _exeName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        if (SaveButton is not null) SaveButton.IsEnabled = nameOk && exeOk && !_saving;
        if (ValidationHint is null) return;
        ValidationHint.Text = _saving
            ? "Saving the profile…"
            : !nameOk
                ? "Enter a name for the profile."
                : !exeOk
                    ? "Choose the game executable (.exe) with Browse."
                    : "";
        ValidationHint.Visibility = ValidationHint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetError(string? message)
    {
        ErrorTextBlock.Text = message ?? "";
        ErrorPanel.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetExecutable(string exeName, string? exePath, bool fillName)
    {
        _exeName = exeName;
        _exePath = exePath;
        ExeNameText.Text = _exeName.Length > 0 ? _exeName : "—";
        ExePathText.Text = _exePath ?? "";
        ExePathText.Visibility = string.IsNullOrEmpty(_exePath) ? Visibility.Collapsed : Visibility.Visible;
        if (fillName && NameBox.Text.Trim().Length == 0)
            NameBox.Text = Path.GetFileNameWithoutExtension(exeName);
        SetError(null);
        UpdateValidity();
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose the game executable",
            Filter = "Game executable (*.exe)|*.exe|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) == true)
            SetExecutable(Path.GetFileName(dialog.FileName), dialog.FileName, fillName: true);
    }

    private void OnUseSelectedClick(object sender, RoutedEventArgs e)
    {
        if (_selectedGame is null) return;
        SetExecutable(_selectedGame.ExeName, _selectedGame.ExePath, fillName: true);
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (_saving) return;
        SetError(null);

        var name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            SetError("Enter a name for the profile.");
            return;
        }
        if (!_exeName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            SetError(FeatureCatalog.ErrorText("invalidExecutable"));
            return;
        }
        if (_host.Profiles.Profiles.Any(p => p.Id != _profile?.Id && string.Equals(p.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)))
        {
            SetError(FeatureCatalog.ErrorText("profileNameTaken"));
            return;
        }

        var record = _profile?.Clone() ?? new ProfileRecord();
        record.Name = name;
        record.ExeName = _exeName.Trim();
        record.ExePath = string.IsNullOrWhiteSpace(_exePath) ? null : _exePath;
        record.ControllerSlot = _controllerSlot;
        record.DisplayId = _displayId;
        record.DisplayName = _displays.FirstOrDefault(d => d.Id == _displayId)?.Name
                             ?? (_profile is not null && _profile.DisplayId == _displayId ? _profile.DisplayName : null);
        record.MoveWindow = MoveWindowToggle.IsChecked == true;
        record.RestoreOnExit = RestoreToggle.IsChecked == true;
        record.AutoStart = AutoStartToggle.IsChecked == true;
        var flags = new FeatureFlags();
        foreach (var feature in _features) flags.Set(feature.Name, feature.Enabled);
        record.Features = flags;

        _saving = true;
        SaveButton.Content = "Saving…";
        CancelButton.IsEnabled = false;
        UpdateValidity();
        try
        {
            SavedProfile = await _host.Profiles.SaveAsync(record);
            DialogResult = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException)
        {
            SetError($"Could not save the profile: {ex.Message}");
        }
        finally
        {
            _saving = false;
            SaveButton.Content = "Save";
            CancelButton.IsEnabled = true;
            UpdateValidity();
        }
    }
}
