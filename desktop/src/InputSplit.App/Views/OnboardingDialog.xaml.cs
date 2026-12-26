using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using InputSplit.App.Infrastructure;
using InputSplit.App.Services;
using InputSplit.App.ViewModels;
using InputSplit.Core;

namespace InputSplit.App.Views;

public partial class OnboardingDialog : Window
{
    private const int TotalSteps = 5;
    private const int TipsStep = TotalSteps - 1;
    private const int StickDeadzone = 12000;
    private const int TriggerThreshold = 60;
    private static readonly string[] StepTitles =
    [
        "Welcome to InputSplit",
        "Before you start",
        "Check the controller",
        "Choose the TV",
        "For the best results",
    ];

    private readonly AppHost _host;
    private readonly ObservableCollection<ProfileChoice> _displayChoices = [];
    private readonly Border[] _dots;
    private readonly SemaphoreSlim _testGate = new(1, 1);
    private int _testVersion;
    private int _step;
    private bool _finished;
    private bool _buildingDisplays;
    private List<ResolvedController> _controllers = [];
    private List<DisplayInfo> _displays = [];
    private int? _testedSlot;
    private int? _confirmedSlot;
    private bool _testing;
    private int _lastStep = -1;
    private FrameworkElement? _shownPanel;
    private bool _wasConfirmed;

    public OnboardingDialog(AppHost host)
    {
        _host = host;
        InitializeComponent();
        _dots = [Dot0, Dot1, Dot2, Dot3, Dot4];
        if (host.Settings.RiskAcknowledgedAt is not null) AckCheck.IsChecked = true;
        DisplayList.ItemsSource = _displayChoices;
        host.Helper.EventReceived += OnHelperEvent;
        Closed += (_, _) =>
        {
            _testVersion++;
            host.Helper.EventReceived -= OnHelperEvent;
            StopTestRequest();
        };
        Loaded += (_, _) =>
        {
            if (_shownPanel is not null)
                Motion.Reveal(_shownPanel, fromX: 0, fromY: 10, fromScale: 1, fade: true, durationMs: 250);
        };
        EnterStep();
    }

    private void EnterStep()
    {
        FrameworkElement[] panels = [WelcomePanel, RisksPanel, ControllerPanel, DisplayPanel, TipsPanel];
        for (var i = 0; i < panels.Length; i++)
            panels[i].Visibility = i == _step ? Visibility.Visible : Visibility.Collapsed;
        _shownPanel = panels[_step];

        StepTitle.Text = StepTitles[_step];
        StepSubtitle.Text = $"Step {_step + 1} of {TotalSteps}";
        BackButton.Visibility = _step > 0 ? Visibility.Visible : Visibility.Collapsed;
        SkipButton.Visibility = _step is 2 or 3 ? Visibility.Visible : Visibility.Collapsed;
        NextButton.Content = _step == TipsStep ? "Get started" : "Next";
        UpdateNextEnabled();

        var accent = (Brush)FindResource("AccentBrush");
        var idle = (Brush)FindResource("Surface3Brush");
        for (var i = 0; i < _dots.Length; i++)
        {
            var target = i == _step ? 20d : 6d;
            var current = _dots[i].Width;
            _dots[i].Width = target;
            _dots[i].Background = i == _step ? accent : idle;
            if (IsLoaded && Motion.Enabled && current > 0 && Math.Abs(current - target) > 0.1)
            {
                _dots[i].BeginAnimation(WidthProperty, new DoubleAnimation(current, target, TimeSpan.FromMilliseconds(180))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop,
                });
            }
        }

        if (IsLoaded && _lastStep >= 0)
        {
            var fromX = _step >= _lastStep ? 20 : -20;
            Motion.Reveal(_shownPanel, fromX: fromX, fromY: 0, fromScale: 1, fade: true, durationMs: 230);
        }
        _lastStep = _step;

        if (_step == 2) _ = EnterControllerStepAsync();
        else if (_step == 3) _ = EnterDisplayStepAsync();
    }

    private void UpdateNextEnabled()
    {
        NextButton.IsEnabled = !(_step == 1 && AckCheck.IsChecked != true);
    }

    private void OnAckChanged(object sender, RoutedEventArgs e)
    {
        var checkedNow = AckCheck.IsChecked == true;
        AckBorder.Background = (Brush)FindResource(checkedNow ? "AccentSoftBrush" : "Surface2Brush");
        AckBorder.BorderBrush = (Brush)FindResource(checkedNow ? "AccentBrush" : "LineStrongBrush");
        if (checkedNow && IsLoaded) Motion.Pulse(AckBorder, 0.985, 200);
        UpdateNextEnabled();
    }

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        if (_step == 1 && AckCheck.IsChecked != true) return;
        if (_step == TipsStep)
        {
            _ = FinishAsync();
            return;
        }
        if (_step == 2) LeaveControllerStep();
        _step++;
        EnterStep();
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (_step <= 0) return;
        if (_step == 2) LeaveControllerStep();
        _step--;
        EnterStep();
    }

    private void OnSkipClick(object sender, RoutedEventArgs e)
    {
        if (_step is not (2 or 3)) return;
        if (_step == 2) LeaveControllerStep();
        _step = TipsStep;
        EnterStep();
    }

    private async Task FinishAsync()
    {
        if (_finished) return;
        _finished = true;
        var settings = _host.Settings;
        settings.OnboardingCompleted = true;
        settings.RiskAcknowledgedAt ??= DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        try
        {
            await _host.SaveAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _host.Log.Warn($"Could not save onboarding: {ex.Message}");
        }
        DialogResult = true;
    }

    // ----- closing ---------------------------------------------------------------------

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Services.WindowChrome.Attach(this);
        Motion.AnimateDialogWindow(this);
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_finished && _host.Settings.RiskAcknowledgedAt is null) e.Cancel = true;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (_finished || _host.Settings.RiskAcknowledgedAt is not null) Close();
    }

    // ----- controller step -------------------------------------------------------------

    private async Task EnterControllerStepAsync()
    {
        await LoadControllersAsync();
        if (_step != 2) return;
        if (ChooseSlot() is int slot) await StartTestAsync(slot);
        UpdateControllerUi();
    }

    private int? ChooseSlot()
    {
        var preferred = _host.Settings.LastControllerSlot;
        if (preferred is int slot && _controllers.Any(c => c.Slot == slot && c.Connected)) return slot;
        return _controllers.FirstOrDefault(c => c.Connected)?.Slot;
    }

    private async Task LoadControllersAsync()
    {
        if (_host.Helper.State.Status != BackendStatus.Ready) return;
        try
        {
            var list = await _host.Helper.RequestAsync<ControllerList>("listControllers");
            _controllers = GamepadModels.Resolve(list);
        }
        catch (HelperException)
        {
            return;
        }
        if (_step == 2) BuildControllerButtons();
    }

    private void BuildControllerButtons()
    {
        ControllerSlotPanel.Children.Clear();
        var accent = (Brush)FindResource("AccentBrush");
        var surface = (Brush)FindResource("Surface2Brush");
        var line = (Brush)FindResource("LineStrongBrush");
        var muted = (Brush)FindResource("TextMutedBrush");
        foreach (var controller in _controllers.Where(c => c.Connected).OrderBy(c => c.Slot))
        {
            var selected = _testedSlot == controller.Slot;
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new TextBlock
            {
                Text = "\uE7FC",
                FontFamily = (FontFamily)FindResource("IconFont"),
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0),
                Foreground = selected ? accent : muted,
            });
            content.Children.Add(new TextBlock
            {
                Text = $"Slot {controller.Slot + 1} · {ControllerLabels.Name(controller)}",
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = selected ? accent : (Brush)FindResource("TextBrush"),
            });
            var button = new Button
            {
                Style = (Style)FindResource("BaseButton"),
                Content = content,
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 6, 6),
                FontSize = 12.5,
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
                Background = selected ? (Brush)FindResource("AccentSoftBrush") : surface,
                BorderBrush = selected ? accent : line,
            };
            var slot = controller.Slot;
            button.Click += (_, _) => _ = StartTestAsync(slot);
            ControllerSlotPanel.Children.Add(button);
        }
    }

    private async Task StartTestAsync(int slot)
    {
        var version = ++_testVersion;
        _testedSlot = slot;
        _confirmedSlot = null;
        _testing = false;
        UpdateControllerUi();
        if (_step == 2) BuildControllerButtons();
        if (_host.Helper.State.Status != BackendStatus.Ready) return;
        await _testGate.WaitAsync();
        try
        {
            // A newer click, leaving the step, or closing the dialog owns the test now.
            if (version != _testVersion || _step != 2) return;
            if (_host.Helper.State.Status != BackendStatus.Ready) return;
            await _host.Helper.RequestAsync<JsonElement>("startControllerTest", new { slot });
            if (version == _testVersion && _step == 2) _testing = true;
        }
        catch (HelperException ex)
        {
            _host.Log.Warn($"Onboarding controller test: {ex.Message}");
        }
        finally
        {
            _testGate.Release();
        }
    }

    private async Task StopTestRequestAsync()
    {
        await _testGate.WaitAsync();
        try
        {
            if (_host.Helper.State.Status != BackendStatus.Ready) return;
            await _host.Helper.RequestAsync<JsonElement>("stopControllerTest", new { });
        }
        catch (HelperException)
        {
        }
        finally
        {
            _testGate.Release();
        }
    }

    private void StopTestRequest() => _ = StopTestRequestAsync();

    private void LeaveControllerStep()
    {
        _testVersion++;
        _testing = false;
        _testedSlot = null;
        _confirmedSlot = null;
        StopTestRequest();
    }

    private void UpdateControllerUi()
    {
        var hasConnected = _controllers.Any(c => c.Connected);
        NoControllerBorder.Visibility = hasConnected ? Visibility.Collapsed : Visibility.Visible;
        ControllerSlotPanel.Visibility = hasConnected ? Visibility.Visible : Visibility.Collapsed;
        ControllerStatusBorder.Visibility = hasConnected ? Visibility.Visible : Visibility.Collapsed;

        var confirmed = _confirmedSlot is not null;
        if (confirmed && !_wasConfirmed && IsLoaded) Motion.Pulse(ControllerStatusBorder, 0.965, 260);
        _wasConfirmed = confirmed;
        ControllerStatusText.Text = confirmed
            ? "It works! This controller will be used for games."
            : "Waiting for a button press…";
        ControllerStatusGlyph.Text = confirmed ? "\uE73E" : "\uE895";
        ControllerStatusGlyph.Foreground = (Brush)FindResource(confirmed ? "SuccessBrush" : "TextMutedBrush");
        ControllerStatusBorder.Background = (Brush)FindResource(confirmed ? "SuccessSoftBrush" : "Surface2Brush");
        ControllerStatusBorder.BorderBrush = (Brush)FindResource(confirmed ? "SuccessBrush" : "LineBrush");
        if (!confirmed)
        {
            ControllerStatusText.Foreground = (Brush)FindResource("TextMutedBrush");
        }
        else
        {
            ControllerStatusText.Foreground = (Brush)FindResource("TextBrush");
        }
    }

    private void OnHelperEvent(HelperEvent helperEvent)
    {
        switch (helperEvent.Name)
        {
            case "controllerState":
                try
                {
                    var state = helperEvent.Data.Deserialize<ControllerState>(JsonDefaults.Options);
                    if (state is not null) Dispatcher.BeginInvoke(() => HandleControllerState(state));
                }
                catch (JsonException)
                {
                }
                break;
            case "controllersChanged":
                try
                {
                    var list = helperEvent.Data.Deserialize<ControllerList>(JsonDefaults.Options);
                    if (list is not null) Dispatcher.BeginInvoke(() => _ = HandleControllersChangedAsync(list));
                }
                catch (JsonException)
                {
                }
                break;
        }
    }

    private async Task HandleControllersChangedAsync(ControllerList list)
    {
        if (_step != 2) return;
        _controllers = GamepadModels.Resolve(list);
        BuildControllerButtons();
        UpdateControllerUi();
        if (_testedSlot is null || _controllers.All(c => c.Slot != _testedSlot || !c.Connected))
        {
            _confirmedSlot = null;
            var slot = ChooseSlot();
            if (slot is not null) await StartTestAsync(slot.Value);
            else
            {
                _testedSlot = null;
                _testing = false;
                UpdateControllerUi();
            }
        }
    }

    private void HandleControllerState(ControllerState state)
    {
        if (_step != 2 || !_testing || state.Slot != _testedSlot || _confirmedSlot is not null) return;
        if (!state.Connected) return;
        var pressed =
            (state.Buttons ?? 0) != 0 ||
            state.Guide == true ||
            (state.LeftTrigger ?? 0) > TriggerThreshold ||
            (state.RightTrigger ?? 0) > TriggerThreshold ||
            Math.Abs(state.ThumbLX ?? 0) > StickDeadzone ||
            Math.Abs(state.ThumbLY ?? 0) > StickDeadzone ||
            Math.Abs(state.ThumbRX ?? 0) > StickDeadzone ||
            Math.Abs(state.ThumbRY ?? 0) > StickDeadzone;
        if (!pressed) return;
        _confirmedSlot = state.Slot;
        _host.Settings.LastControllerSlot = state.Slot;
        _host.SaveQuiet();
        _testing = false;
        StopTestRequest();
        UpdateControllerUi();
        BuildControllerButtons();
    }

    // ----- display step ----------------------------------------------------------------

    private async Task EnterDisplayStepAsync()
    {
        var displays = new List<DisplayInfo>();
        if (_host.Helper.State.Status == BackendStatus.Ready)
        {
            try
            {
                var list = await _host.Helper.RequestAsync<DisplayList>("listDisplays");
                displays = list.Displays;
            }
            catch (HelperException)
            {
            }
        }
        _displays = displays;
        if (_step != 3) return;
        if (_host.Settings.LastDisplayId is null)
        {
            var tv = _displays.FirstOrDefault(d => d.IsLikelyTv);
            if (tv is not null)
            {
                _host.Settings.LastDisplayId = tv.Id;
                _host.SaveQuiet();
            }
        }
        BuildDisplayChoices();
    }

    private void BuildDisplayChoices()
    {
        _buildingDisplays = true;
        try
        {
            _displayChoices.Clear();
            _displayChoices.Add(new ProfileChoice
            {
                Key = null,
                Title = "Keep the game where it is",
                Subtitle = "Do not move the game window.",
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
            var selected = _host.Settings.LastDisplayId;
            DisplayList.SelectedItem = _displayChoices.FirstOrDefault(d => Equals(d.Key, selected) && selected is not null)
                                       ?? _displayChoices[0];
        }
        finally
        {
            _buildingDisplays = false;
        }
    }

    private void OnDisplayChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_buildingDisplays) return;
        if (DisplayList.SelectedItem is not ProfileChoice choice) return;
        _host.Settings.LastDisplayId = choice.Key as string;
        _host.SaveQuiet();
    }
}
