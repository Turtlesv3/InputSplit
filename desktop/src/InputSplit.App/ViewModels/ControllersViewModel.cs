using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using InputSplit.App.Infrastructure;
using InputSplit.App.Services;
using InputSplit.Core;

namespace InputSplit.App.ViewModels;

public sealed class ControllerCard : ObservableObject
{
    private bool _isSelected;
    private bool _isTesting;

    public int Slot { get; init; }
    public bool Connected { get; init; }
    public GamepadModel Model { get; init; } = GamepadModel.Generic;
    public string Title => $"Controller {Slot + 1}";
    public string Subtitle { get; init; } = "";
    public string Badge { get; init; } = "";
    public bool HasBadge => Badge.Length > 0;
    public bool ShowTestButton => Connected;
    public string AutomationName => Connected ? $"{Title}: {Subtitle}" : $"{Title}: not connected";

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (!SetProperty(ref _isSelected, value)) return;
            OnPropertyChanged(nameof(SelectLabel));
            OnPropertyChanged(nameof(SelectGlyph));
        }
    }

    public bool IsTesting
    {
        get => _isTesting;
        set
        {
            if (!SetProperty(ref _isTesting, value)) return;
            OnPropertyChanged(nameof(TestLabel));
        }
    }

    public string SelectLabel => _isSelected ? "Selected" : "Use for game";
    public string SelectGlyph => _isSelected ? "\uE73E" : "\uE710";
    public string TestLabel => _isTesting ? "Stop test" : "Test";
}

public sealed class HidCard
{
    public string Title { get; init; } = "";
    public string Subtitle { get; init; } = "";
}

public sealed class RemapOption
{
    public string Value { get; init; } = "";
    public string Label { get; init; } = "";
    public override string ToString() => Label;
}

public sealed class RemapRow : ObservableObject
{
    private readonly Action<RemapRow, string> _changed;
    private string _target;

    public RemapRow(string button, string label, IReadOnlyList<RemapOption> options, Action<RemapRow, string> changed)
    {
        Button = button;
        Label = label;
        Options = options;
        _target = button;
        _changed = changed;
    }

    public string Button { get; }
    public string Label { get; }
    public IReadOnlyList<RemapOption> Options { get; }

    public string Target
    {
        get => _target;
        set
        {
            if (value is null || !SetProperty(ref _target, value)) return;
            _changed(this, value);
        }
    }

    public void SetSilently(string value)
    {
        if (_target == value) return;
        _target = value;
        OnPropertyChanged(nameof(Target));
    }
}

public sealed class SlotOption
{
    public int Value { get; init; }
    public string Label { get; init; } = "";
    public override string ToString() => Label;
}

public sealed class PlayerOrderRow : ObservableObject
{
    private readonly Action<PlayerOrderRow, int> _changed;
    private int _selectedSlot;

    public PlayerOrderRow(int player, IReadOnlyList<SlotOption> options, Action<PlayerOrderRow, int> changed)
    {
        Player = player;
        Label = $"Player {player + 1}";
        Options = options;
        _changed = changed;
    }

    public int Player { get; }
    public string Label { get; }
    public IReadOnlyList<SlotOption> Options { get; }

    public int SelectedSlot
    {
        get => _selectedSlot;
        set
        {
            if (!SetProperty(ref _selectedSlot, value)) return;
            _changed(this, value);
        }
    }

    public void SetSilently(int value)
    {
        if (_selectedSlot == value) return;
        _selectedSlot = value;
        OnPropertyChanged(nameof(SelectedSlot));
    }
}

public sealed class KeyBindingRow : ObservableObject
{
    private int _vk;
    private bool _isCapturing;

    public string Binding { get; init; } = "";
    public string Label { get; init; } = "";

    public int Vk
    {
        get => _vk;
        set
        {
            if (!SetProperty(ref _vk, value)) return;
            OnPropertyChanged(nameof(HasKey));
            OnPropertyChanged(nameof(DisplayText));
            OnPropertyChanged(nameof(ClearGlyph));
        }
    }

    public bool IsCapturing
    {
        get => _isCapturing;
        set
        {
            if (!SetProperty(ref _isCapturing, value)) return;
            OnPropertyChanged(nameof(DisplayText));
            OnPropertyChanged(nameof(ShowClear));
        }
    }

    public bool HasKey => _vk > 0;
    public bool ShowClear => HasKey && !IsCapturing;
    public string ClearGlyph => "\uE711";
    public string DisplayText => IsCapturing
        ? "Press a key…"
        : HasKey
            ? GamepadTuningData.KeyName(_vk)
            : "—";
}

public sealed class ControllersViewModel : ObservableObject
{
    private static readonly Dictionary<string, string> RemapLabels = new(StringComparer.Ordinal)
    {
        ["a"] = "A",
        ["b"] = "B",
        ["x"] = "X",
        ["y"] = "Y",
        ["leftShoulder"] = "LB",
        ["rightShoulder"] = "RB",
        ["back"] = "View",
        ["start"] = "Menu",
        ["leftThumb"] = "LS",
        ["rightThumb"] = "RS",
        ["dpadUp"] = "D-pad ↑",
        ["dpadDown"] = "D-pad ↓",
        ["dpadLeft"] = "D-pad ←",
        ["dpadRight"] = "D-pad →",
    };

    private static readonly Dictionary<string, string> ArrowSuffix = new(StringComparer.Ordinal)
    {
        ["Up"] = "↑",
        ["Down"] = "↓",
        ["Left"] = "←",
        ["Right"] = "→",
    };

    private readonly AppHost _host;
    private readonly Dispatcher _dispatcher;
    private readonly GamepadTuningData _tuning;
    private readonly List<RemapOption> _remapOptions;
    private readonly List<SlotOption> _slotOptions;
    private List<ControllerInfo> _controllers = [];
    private List<ResolvedController> _resolved = [];
    private List<HidGamepad> _hidGamepads = [];
    private List<BridgedPad> _bridged = [];
    private bool _active;
    private bool _refreshing;
    private bool _loaded;
    private bool _autoTest;
    private bool _refreshingTuning;
    private readonly HashSet<long> _tunedSessionIds = [];
    private bool _tuningDirty;

    private int? _selectedSlot;
    private bool _testing;
    private bool _testConnected;
    private string _testTitle = "Controller test";
    private string _testStatus = "Press buttons and move the sticks. Everything you do appears here.";
    private DiagControllerItem? _testInfo;
    private string _pollingText = "";
    private string _packetText = "";
    private bool _measuring;
    private int? _measureSlot;
    private int _buttons;
    private double _leftStickX;
    private double _leftStickY;
    private double _rightStickX;
    private double _rightStickY;
    private int _leftTrigger;
    private int _rightTrigger;
    private bool _guidePressed;
    private const double TouchpadCanvasWidth = 300;
    private const double TouchpadCanvasHeight = 130;
    private bool _hasTouchpad;
    private bool _touchpadClick;
    private bool _touch0Active;
    private bool _touch1Active;
    private double _touch0X;
    private double _touch0Y;
    private double _touch1X;
    private double _touch1Y;
    private double _padTouch0X;
    private double _padTouch0Y;
    private double _padTouch1X;
    private double _padTouch1Y;
    private string _touchpadNow = "";
    private string _leftNow = "";
    private string _rightNow = "";
    private string _triggerNow = "";
    private KeyBindingRow? _capturing;
    private ControllerState? _pendingState;
    private int _stateScheduled;
    private long _packetTick;

    public ControllersViewModel(AppHost host)
    {
        _host = host;
        _dispatcher = Application.Current.Dispatcher;
        _tuning = GamepadTuningData.FromJson(host.Settings.GamepadTuning);

        _remapOptions = [.. GamepadTuningData.Buttons.Select(b => new RemapOption { Value = b, Label = RemapLabels[b] })];
        _remapOptions.Add(new RemapOption { Value = "off", Label = "Off" });
        _slotOptions = [.. Enumerable.Range(0, 4).Select(s => new SlotOption { Value = s, Label = $"Slot {s + 1}" })];

        foreach (var button in GamepadTuningData.Buttons)
        {
            var row = new RemapRow(button, RemapLabels[button], _remapOptions, OnRemapChanged);
            RemapRows.Add(row);
        }
        for (var player = 0; player < 4; player++)
        {
            var row = new PlayerOrderRow(player, _slotOptions, OnPlayerOrderChanged);
            PlayerOrderRows.Add(row);
        }
        foreach (var binding in GamepadTuningData.Bindings)
        {
            KeyRows.Add(new KeyBindingRow { Binding = binding, Label = KeyLabel(binding) });
        }
        RefreshTuningRows();

        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync(), () => _host.Helper.State.Status == BackendStatus.Ready, ReportError);
        ToggleTestCommand = new AsyncRelayCommand(ToggleTestAsync, p => _host.Helper.State.Status == BackendStatus.Ready && TryReadSlot(p, out _), ReportError);
        StartTestCommand = new AsyncRelayCommand(StartTestAsync, p => _host.Helper.State.Status == BackendStatus.Ready && TryReadSlot(p, out _), ReportError);
        StopTestCommand = new RelayCommand(() => _ = StopTestAsync());
        SelectSlotCommand = new RelayCommand(p => SelectSlot(p));
        MeasurePollingRateCommand = new RelayCommand(() => _ = MeasurePollingAsync(), () => CanMeasure);
        ResetTuningCommand = new RelayCommand(ResetTuning, () => CanResetTuning);
        SwapABCommand = new RelayCommand(SwapAB);
        PresetKeysCommand = new RelayCommand(ApplyPresetKeys);
        ClearKeysCommand = new RelayCommand(ClearAllKeys, () => _tuning.Keys.Count > 0);
        ToggleCaptureCommand = new RelayCommand(p => { if (p is KeyBindingRow row) ToggleCapture(row); });
        ClearKeyCommand = new RelayCommand(p => { if (p is KeyBindingRow row) ClearKey(row); });
        OpenDiagnosticsCommand = new RelayCommand(() => OpenDiagnosticsRequested?.Invoke());

        host.Helper.EventReceived += OnHelperEvent;
        host.Helper.StateChanged += state => _dispatcher.BeginInvoke(() =>
        {
            RefreshCommand.RaiseCanExecuteChanged();
            ToggleTestCommand.RaiseCanExecuteChanged();
            MeasurePollingRateCommand.RaiseCanExecuteChanged();
            RaiseWaitingState();
            if (state.Status == BackendStatus.Ready && _active) _ = RefreshAsync();
        });
        host.SettingsChanged += () => _dispatcher.BeginInvoke(OnSettingsChanged);
        host.Seats.Changed += _ => _dispatcher.BeginInvoke(SendTuningIfNeeded);
    }

    public ObservableCollection<ControllerCard> Controllers { get; } = [];
    public ObservableCollection<HidCard> HidGamepads { get; } = [];
    public ObservableCollection<RemapRow> RemapRows { get; } = [];
    public ObservableCollection<PlayerOrderRow> PlayerOrderRows { get; } = [];
    public ObservableCollection<KeyBindingRow> KeyRows { get; } = [];
    public ObservableCollection<InputTool> DetectedInputTools { get; } = [];
    public bool HasInputTools => DetectedInputTools.Count > 0;

    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand ToggleTestCommand { get; }
    public AsyncRelayCommand StartTestCommand { get; }
    public RelayCommand StopTestCommand { get; }
    public RelayCommand SelectSlotCommand { get; }
    public RelayCommand MeasurePollingRateCommand { get; }
    public RelayCommand ResetTuningCommand { get; }
    public RelayCommand SwapABCommand { get; }
    public RelayCommand PresetKeysCommand { get; }
    public RelayCommand ClearKeysCommand { get; }
    public RelayCommand ToggleCaptureCommand { get; }
    public RelayCommand ClearKeyCommand { get; }
    public RelayCommand OpenDiagnosticsCommand { get; }

    public event Action? OpenDiagnosticsRequested;

    public bool HasControllers => Controllers.Count > 0;
    public bool HasConnectedControllers => Controllers.Any(c => c.Connected);
    public bool ShowEmptyState => _loaded && !HasConnectedControllers;
    public bool ShowWaitingState => _active && !_loaded;
    public bool HelperReady => _host.Helper.State.Status == BackendStatus.Ready;
    public string WaitingTitle => HelperReady ? "Checking controllers…" : "Waiting for the InputSplit service";
    public string WaitingBody => HelperReady
        ? "Looking for connected controllers."
        : "The native helper is not ready yet. Controller details appear here as soon as it starts.";
    public bool HasHidGamepads => HidGamepads.Count > 0;
    public bool HasBridged => _bridged.Count > 0;
    public string BridgedText => string.Join(", ", _bridged.Select(b =>
    {
        var label = string.IsNullOrWhiteSpace(b.Name) ? "" : $"{b.Name} ";
        var owner = b.Virtual == true && b.OwnerPid is int pid ? $" (owner PID {pid})" : "";
        return $"slot {b.Slot + 1}: {label}{b.VendorId:X4}:{b.ProductId:X4}{owner}";
    }));

    // ----- controller behaviour toggles ------------------------------------------------

    public bool PadBridge
    {
        get => _host.Settings.PadBridge;
        set
        {
            if (_host.Settings.PadBridge == value) return;
            _host.Settings.PadBridge = value;
            _host.Save();
            OnPropertyChanged();
        }
    }

    public bool ControllerAlerts
    {
        get => _host.Settings.ControllerAlerts;
        set
        {
            if (_host.Settings.ControllerAlerts == value) return;
            _host.Settings.ControllerAlerts = value;
            _host.Save();
            OnPropertyChanged();
        }
    }

    public bool BlockGameBarButton
    {
        get => _host.Settings.BlockGameBarButton;
        set
        {
            if (_host.Settings.BlockGameBarButton == value) return;
            _host.Settings.BlockGameBarButton = value;
            _host.Save();
            OnPropertyChanged();
        }
    }

    public bool GamepadHotkeyEnabled
    {
        get => _host.Settings.GamepadHotkeyEnabled;
        set
        {
            if (_host.Settings.GamepadHotkeyEnabled == value) return;
            _host.Settings.GamepadHotkeyEnabled = value;
            _host.Save();
            OnPropertyChanged();
        }
    }

    public bool RumbleFeedback
    {
        get => _host.Settings.RumbleFeedback;
        set
        {
            if (_host.Settings.RumbleFeedback == value) return;
            _host.Settings.RumbleFeedback = value;
            _host.Save();
            OnPropertyChanged();
        }
    }

    // ----- live test -------------------------------------------------------------------

    public bool Testing
    {
        get => _testing;
        private set
        {
            if (!SetProperty(ref _testing, value)) return;
            OnPropertyChanged(nameof(ShowTestPanel));
            OnPropertyChanged(nameof(CanMeasure));
            MeasurePollingRateCommand.RaiseCanExecuteChanged();
            OnPropertyChanged(nameof(TestConnected));
            foreach (var card in Controllers) card.IsTesting = value && card.Slot == _selectedSlot;
        }
    }

    public bool ShowTestPanel => _testing && _selectedSlot is not null;
    public bool TestConnected { get => _testConnected; private set => SetProperty(ref _testConnected, value); }
    public string TestTitle { get => _testTitle; private set => SetProperty(ref _testTitle, value); }
    public string TestStatus { get => _testStatus; private set => SetProperty(ref _testStatus, value); }
    public string PollingText { get => _pollingText; private set { if (SetProperty(ref _pollingText, value)) OnPropertyChanged(nameof(HasPollingText)); } }
    public bool HasPollingText => _pollingText.Length > 0;
    public string PacketText { get => _packetText; private set { if (SetProperty(ref _packetText, value)) OnPropertyChanged(nameof(HasPacketText)); } }
    public bool HasPacketText => _packetText.Length > 0;
    public DiagControllerItem? TestInfo { get => _testInfo; private set { if (SetProperty(ref _testInfo, value)) OnPropertyChanged(nameof(TestModel)); } }
    public GamepadModel TestModel => _testInfo?.Model ?? GamepadModel.Generic;
    public int Buttons { get => _buttons; private set => SetProperty(ref _buttons, value); }
    public double LeftStickX { get => _leftStickX; private set => SetProperty(ref _leftStickX, value); }
    public double LeftStickY { get => _leftStickY; private set => SetProperty(ref _leftStickY, value); }
    public double RightStickX { get => _rightStickX; private set => SetProperty(ref _rightStickX, value); }
    public double RightStickY { get => _rightStickY; private set => SetProperty(ref _rightStickY, value); }
    public int LeftTrigger { get => _leftTrigger; private set => SetProperty(ref _leftTrigger, value); }
    public int RightTrigger { get => _rightTrigger; private set => SetProperty(ref _rightTrigger, value); }
    public bool GuidePressed { get => _guidePressed; private set => SetProperty(ref _guidePressed, value); }
    public bool HasTouchpad { get => _hasTouchpad; private set => SetProperty(ref _hasTouchpad, value); }
    public bool TouchpadClick { get => _touchpadClick; private set => SetProperty(ref _touchpadClick, value); }
    public bool Touch0Active { get => _touch0Active; private set => SetProperty(ref _touch0Active, value); }
    public bool Touch1Active { get => _touch1Active; private set => SetProperty(ref _touch1Active, value); }
    public double Touch0X { get => _touch0X; private set => SetProperty(ref _touch0X, value); }
    public double Touch0Y { get => _touch0Y; private set => SetProperty(ref _touch0Y, value); }
    public double Touch1X { get => _touch1X; private set => SetProperty(ref _touch1X, value); }
    public double Touch1Y { get => _touch1Y; private set => SetProperty(ref _touch1Y, value); }
    public double PadTouch0X { get => _padTouch0X; private set => SetProperty(ref _padTouch0X, value); }
    public double PadTouch0Y { get => _padTouch0Y; private set => SetProperty(ref _padTouch0Y, value); }
    public double PadTouch1X { get => _padTouch1X; private set => SetProperty(ref _padTouch1X, value); }
    public double PadTouch1Y { get => _padTouch1Y; private set => SetProperty(ref _padTouch1Y, value); }
    public string TouchpadNow { get => _touchpadNow; private set => SetProperty(ref _touchpadNow, value); }

    public bool CanMeasure => _testing && !_measuring;
    public string MeasureLabel => _measuring ? "Measuring…" : "Measure polling rate";

    // ----- tuning ----------------------------------------------------------------------

    public int LeftDeadzone
    {
        get => _tuning.LeftDeadzone;
        set
        {
            var clamped = Math.Clamp(value, 0, GamepadTuningData.MaxDeadzonePercent);
            if (_tuning.LeftDeadzone == clamped) return;
            _tuning.LeftDeadzone = clamped;
            OnPropertyChanged();
            OnTuningEdited();
        }
    }

    public int RightDeadzone
    {
        get => _tuning.RightDeadzone;
        set
        {
            var clamped = Math.Clamp(value, 0, GamepadTuningData.MaxDeadzonePercent);
            if (_tuning.RightDeadzone == clamped) return;
            _tuning.RightDeadzone = clamped;
            OnPropertyChanged();
            OnTuningEdited();
        }
    }

    public int TriggerDeadzone
    {
        get => _tuning.TriggerDeadzone;
        set
        {
            var clamped = Math.Clamp(value, 0, GamepadTuningData.MaxDeadzonePercent);
            if (_tuning.TriggerDeadzone == clamped) return;
            _tuning.TriggerDeadzone = clamped;
            OnPropertyChanged();
            OnTuningEdited();
        }
    }

    public string LeftNow { get => _leftNow; private set => SetProperty(ref _leftNow, value); }
    public string RightNow { get => _rightNow; private set => SetProperty(ref _rightNow, value); }
    public string TriggerNow { get => _triggerNow; private set => SetProperty(ref _triggerNow, value); }
    public bool CanResetTuning => !_tuning.IsDefault;
    public bool HasAnyKeys => _tuning.Keys.Count > 0;
    public bool CapturingKey => _capturing is not null;

    // ----- lifecycle -------------------------------------------------------------------

    public void OnActivated()
    {
        _active = true;
        _autoTest = true;
        RefreshInputTools();
        RaiseWaitingState();
        if (_host.Helper.State.Status == BackendStatus.Ready) _ = RefreshAsync();
    }

    public void RefreshInputTools()
    {
        var running = InputSplit.Core.InputTools.DetectRunning();
        DetectedInputTools.Clear();
        foreach (var tool in running) DetectedInputTools.Add(tool);
        OnPropertyChanged(nameof(DetectedInputTools));
        OnPropertyChanged(nameof(HasInputTools));
    }

    public void OnDeactivated()
    {
        _active = false;
        _autoTest = false;
        StopCapture();
        RaiseWaitingState();
        if (_testing) _ = StopTestAsync();
    }

    private async Task RefreshAsync()
    {
        if (_host.Helper.State.Status != BackendStatus.Ready || _refreshing) return;
        _refreshing = true;
        try
        {
            var list = await _host.Helper.RequestAsync<ControllerList>("listControllers");
            ApplyList(list);
            RefreshCommand.RaiseCanExecuteChanged();
        }
        catch (HelperException ex)
        {
            if (ex.Code is not ("backendUnavailable" or "helperExited")) ReportError(ex);
        }
        finally
        {
            _refreshing = false;
        }
        if (_autoTest && !_testing)
        {
            _autoTest = false;
            var preferred = _host.Settings.LastControllerSlot is int saved && IsConnected(saved)
                ? saved
                : Controllers.FirstOrDefault(c => c.Connected)?.Slot;
            if (preferred is int slot && _host.Helper.State.Status == BackendStatus.Ready)
                await StartTestAsync(slot).ConfigureAwait(true);
        }
    }

    private bool IsConnected(int slot) => _resolved.Any(c => c.Slot == slot && c.Connected);

    private void OnHelperEvent(HelperEvent helperEvent)
    {
        switch (helperEvent.Name)
        {
            case "controllersChanged":
                try
                {
                    var list = helperEvent.Data.Deserialize<ControllerList>(JsonDefaults.Options);
                    if (list is not null) _dispatcher.BeginInvoke(() => ApplyList(list));
                }
                catch (JsonException)
                {
                }
                break;
            case "controllerState":
                try
                {
                    var state = helperEvent.Data.Deserialize<ControllerState>(JsonDefaults.Options);
                    if (state is not null) QueueState(state);
                }
                catch (JsonException)
                {
                }
                break;
            case "pollingRate":
                try
                {
                    var rate = helperEvent.Data.Deserialize<PollingRate>(JsonDefaults.Options);
                    if (rate is not null) _dispatcher.BeginInvoke(() => ApplyPolling(rate));
                }
                catch (JsonException)
                {
                }
                break;
        }
    }

    private void ApplyList(ControllerList list)
    {
        _controllers = list.Controllers ?? [];
        _hidGamepads = list.HidGamepads ?? [];
        _bridged = list.Bridged ?? [];
        _resolved = GamepadModels.Resolve(list);
        _loaded = true;

        var currentSlot = _host.Settings.LastControllerSlot;
        Controllers.Clear();
        for (var slot = 0; slot < 4; slot++)
        {
            var resolved = _resolved.FirstOrDefault(c => c.Slot == slot);
            var connected = resolved?.Connected ?? false;
            var badges = new List<string>();
            string subtitle;
            if (connected && resolved is { Virtual: true })
            {
                var name = string.IsNullOrWhiteSpace(resolved.Name) ? "Virtual controller" : resolved.Name;
                var owner = resolved.OwnerPid is int pid ? $" · owner PID {pid}" : "";
                subtitle = $"{name} · Virtual controller{owner}";
                badges.Add("Virtual");
            }
            else if (connected && resolved is not null)
            {
                subtitle = ControllerLabels.Summary(resolved);
                if (resolved.Bridged == true) badges.Add("Bridged");
                else if (resolved.Doubled == true) badges.Add("Translated");
            }
            else
            {
                subtitle = "Not connected";
            }
            if (connected && resolved?.Touchpad == true) badges.Add("Touchpad");
            Controllers.Add(new ControllerCard
            {
                Slot = slot,
                Connected = connected,
                Model = connected ? resolved?.Model ?? GamepadModel.Generic : GamepadModel.Generic,
                Subtitle = subtitle,
                Badge = string.Join(" · ", badges),
                IsSelected = currentSlot == slot,
                IsTesting = _testing && _selectedSlot == slot,
            });
        }

        HidGamepads.Clear();
        foreach (var pad in _hidGamepads)
        {
            HidGamepads.Add(new HidCard
            {
                Title = $"{pad.VendorId:X4}:{pad.ProductId:X4}",
                Subtitle = "HID controller (PlayStation, Switch or other non-XInput pad) — turn on Pad bridge to expose it to isolated games as an Xbox controller.",
            });
        }

        if (_testing && _selectedSlot is not null) RefreshTestInfo();

        OnPropertyChanged(nameof(HasControllers));
        OnPropertyChanged(nameof(HasConnectedControllers));
        OnPropertyChanged(nameof(ShowEmptyState));
        RaiseWaitingState();
        OnPropertyChanged(nameof(HasHidGamepads));
        OnPropertyChanged(nameof(HasBridged));
        OnPropertyChanged(nameof(BridgedText));
        RefreshCommand.RaiseCanExecuteChanged();
    }

    private void SelectSlot(object? parameter)
    {
        if (!TryReadSlot(parameter, out var slot)) return;
        if (_host.Settings.LastControllerSlot != slot)
        {
            _host.Settings.LastControllerSlot = slot;
            _host.SaveQuiet();
        }
        foreach (var card in Controllers) card.IsSelected = card.Slot == slot;
        if (_host.Helper.State.Status == BackendStatus.Ready && IsConnected(slot))
            _ = StartTestAsync(slot);
        else if (_testing)
            _ = StopTestAsync();
    }

    private async Task ToggleTestAsync(object? parameter)
    {
        if (!TryReadSlot(parameter, out var slot)) return;
        if (_testing && _selectedSlot == slot)
            await StopTestAsync().ConfigureAwait(true);
        else
            await StartTestAsync(slot).ConfigureAwait(true);
    }

    private async Task StartTestAsync(object? parameter)
    {
        if (!TryReadSlot(parameter, out var slot)) return;
        if (_host.Helper.State.Status != BackendStatus.Ready) return;
        try
        {
            if (_testing) await StopTestAsync(keepPanel: true).ConfigureAwait(true);
            await _host.Helper.RequestAsync<JsonElement>("startControllerTest", new { slot }).ConfigureAwait(true);
            _selectedSlot = slot;
            _testing = true;
            _testConnected = true;
            _testTitle = "Controller test";
            _testStatus = "Press buttons and move the sticks. Everything you do appears here.";
            _pollingText = "";
            _packetText = "";
            _measuring = false;
            _measureSlot = null;
            _leftNow = "";
            _rightNow = "";
            _triggerNow = "";
            Interlocked.Exchange(ref _pendingState, null);
            _packetTick = 0;
            ResetVisuals();
            RefreshTestInfo();
            OnPropertyChanged(nameof(Testing));
            OnPropertyChanged(nameof(ShowTestPanel));
            OnPropertyChanged(nameof(TestConnected));
            OnPropertyChanged(nameof(TestTitle));
            OnPropertyChanged(nameof(TestStatus));
            OnPropertyChanged(nameof(PollingText));
            OnPropertyChanged(nameof(HasPollingText));
            OnPropertyChanged(nameof(PacketText));
            OnPropertyChanged(nameof(HasPacketText));
            OnPropertyChanged(nameof(LeftNow));
            OnPropertyChanged(nameof(RightNow));
            OnPropertyChanged(nameof(TriggerNow));
            OnPropertyChanged(nameof(CanMeasure));
            OnPropertyChanged(nameof(MeasureLabel));
            foreach (var card in Controllers) card.IsTesting = card.Slot == slot;
            ToggleTestCommand.RaiseCanExecuteChanged();
            MeasurePollingRateCommand.RaiseCanExecuteChanged();
        }
        catch (HelperException ex)
        {
            ReportError(ex);
        }
    }

    private async Task StopTestAsync(bool keepPanel = false)
    {
        if (!_testing) return;
        _testing = false;
        try
        {
            if (_host.Helper.State.Status == BackendStatus.Ready)
                await _host.Helper.RequestAsync<JsonElement>("stopControllerTest", new { }).ConfigureAwait(true);
        }
        catch (HelperException)
        {
        }
        _testConnected = false;
        _testTitle = "Controller test";
        TestInfo = null;
        _testStatus = "Press buttons and move the sticks. Everything you do appears here.";
        _pollingText = "";
        _packetText = "";
        _measuring = false;
        _measureSlot = null;
        _leftNow = "";
        _rightNow = "";
        _triggerNow = "";
        ResetVisuals();
        OnPropertyChanged(nameof(Testing));
        OnPropertyChanged(nameof(TestConnected));
        OnPropertyChanged(nameof(TestTitle));
        OnPropertyChanged(nameof(TestStatus));
        OnPropertyChanged(nameof(PollingText));
        OnPropertyChanged(nameof(HasPollingText));
        OnPropertyChanged(nameof(PacketText));
        OnPropertyChanged(nameof(HasPacketText));
        OnPropertyChanged(nameof(LeftNow));
        OnPropertyChanged(nameof(RightNow));
        OnPropertyChanged(nameof(TriggerNow));
        if (!keepPanel) _selectedSlot = null;
        OnPropertyChanged(nameof(ShowTestPanel));
        OnPropertyChanged(nameof(CanMeasure));
        OnPropertyChanged(nameof(MeasureLabel));
        foreach (var card in Controllers) card.IsTesting = false;
        ToggleTestCommand.RaiseCanExecuteChanged();
        MeasurePollingRateCommand.RaiseCanExecuteChanged();
    }

    private ResolvedController? ResolveController(int slot)
    {
        if (_resolved.Count == 0 && (_controllers.Count > 0 || _bridged.Count > 0))
        {
            _resolved = GamepadModels.Resolve(new ControllerList
            {
                Controllers = _controllers,
                HidGamepads = [.. _hidGamepads],
                Bridged = [.. _bridged],
            });
        }
        return _resolved.FirstOrDefault(c => c.Slot == slot && c.Connected);
    }

    private void RefreshTestInfo()
    {
        if (_selectedSlot is not int slot)
        {
            TestInfo = null;
            return;
        }
        var resolved = ResolveController(slot);
        if (resolved is null)
        {
            TestInfo = new DiagControllerItem
            {
                Slot = slot,
                Model = GamepadModel.Generic,
                Title = "Controller test",
                Subtitle = "",
                Badges = [],
                TransportLabel = "",
                HasTransport = false,
            };
            TestTitle = "Controller test";
            return;
        }
        var info = DiagControllerItem.From(resolved);
        TestInfo = info;
        TestTitle = info.Title;
    }

    private void ApplyState(ControllerState state)
    {
        if (!_testing || state.Slot != _selectedSlot) return;
        TestConnected = state.Connected;
        if (!state.Connected)
        {
            TestStatus = "Controller disconnected.";
            LeftNow = "";
            RightNow = "";
            TriggerNow = "";
            ResetVisuals();
            return;
        }
        TestStatus = "Live";
        var visual = ControllerVisualState.From(state);
        LeftTrigger = visual.LeftTrigger;
        RightTrigger = visual.RightTrigger;
        LeftStickX = visual.LeftStickX;
        LeftStickY = visual.LeftStickY;
        RightStickX = visual.RightStickX;
        RightStickY = visual.RightStickY;
        Buttons = visual.Buttons;
        GuidePressed = visual.Guide;
        ApplyTouchpad(state.Touchpad, visual);
        var lx = Math.Clamp(state.ThumbLX ?? 0, -32768, 32767);
        var ly = Math.Clamp(state.ThumbLY ?? 0, -32768, 32767);
        var rx = Math.Clamp(state.ThumbRX ?? 0, -32768, 32767);
        var ry = Math.Clamp(state.ThumbRY ?? 0, -32768, 32767);
        if (state.Packet is int packet)
        {
            var now = Environment.TickCount64;
            if (_packetText.Length == 0 || now - _packetTick >= 150)
            {
                _packetTick = now;
                PacketText = $"Updates: {packet}";
            }
        }
        else if (_packetText.Length > 0)
        {
            PacketText = "";
        }
        LeftNow = $"Now: {GamepadTuningData.StickPercent(lx, ly)}%";
        RightNow = $"Now: {GamepadTuningData.StickPercent(rx, ry)}%";
        TriggerNow = $"Now: {(int)Math.Round(Math.Max(visual.LeftTrigger, visual.RightTrigger) / 255.0 * 100)}%";
    }

    private async Task MeasurePollingAsync()
    {
        if (_measuring || _selectedSlot is not int slot) return;
        if (_host.Helper.State.Status != BackendStatus.Ready) return;
        _measuring = true;
        _measureSlot = slot;
        PollingText = "Move a stick in circles for 2 seconds…";
        OnPropertyChanged(nameof(CanMeasure));
        OnPropertyChanged(nameof(MeasureLabel));
        MeasurePollingRateCommand.RaiseCanExecuteChanged();
        try
        {
            await _host.Helper.RequestAsync<JsonElement>("measurePollingRate", new { slot }).ConfigureAwait(true);
        }
        catch (HelperException ex)
        {
            _measuring = false;
            _measureSlot = null;
            PollingText = "";
            OnPropertyChanged(nameof(CanMeasure));
            OnPropertyChanged(nameof(MeasureLabel));
            MeasurePollingRateCommand.RaiseCanExecuteChanged();
            ReportError(ex);
        }
    }

    private void ApplyPolling(PollingRate rate)
    {
        if (!_measuring || rate.Slot != _measureSlot) return;
        _measuring = false;
        var updates = rate.UpdatesPerSecond;
        PollingText = updates switch
        {
            null => "The controller disconnected during the measurement",
            < 20 => "Too few updates: move a stick in circles while measuring",
            < 100 => $"About {updates} updates per second: slow, a cable or a better receiver will feel more responsive",
            _ => $"About {updates} updates per second",
        };
        OnPropertyChanged(nameof(CanMeasure));
        OnPropertyChanged(nameof(MeasureLabel));
        MeasurePollingRateCommand.RaiseCanExecuteChanged();
    }

    private void ApplyTouchpad(TouchpadState? touchpad, ControllerVisualState visual)
    {
        if (touchpad is null)
        {
            ResetTouchpad();
            return;
        }
        var width = Math.Max(1, touchpad.Width);
        var height = Math.Max(1, touchpad.Height);
        var contacts = touchpad.Contacts ?? [];
        var first = contacts.Count > 0 ? contacts[0] : null;
        var second = contacts.Count > 1 ? contacts[1] : null;
        HasTouchpad = visual.HasTouchpad;
        TouchpadClick = visual.TouchpadClick;
        Touch0Active = visual.Touch0Active;
        Touch1Active = visual.Touch1Active;
        Touch0X = visual.Touch0X * TouchpadCanvasWidth;
        Touch0Y = visual.Touch0Y * TouchpadCanvasHeight;
        Touch1X = visual.Touch1X * TouchpadCanvasWidth;
        Touch1Y = visual.Touch1Y * TouchpadCanvasHeight;
        PadTouch0X = visual.Touch0X;
        PadTouch0Y = visual.Touch0Y;
        PadTouch1X = visual.Touch1X;
        PadTouch1Y = visual.Touch1Y;
        var parts = new List<string>(2);
        if (first?.Active == true) parts.Add($"Contact {first.Id + 1}: {first.X}, {first.Y}");
        if (second?.Active == true) parts.Add($"Contact {second.Id + 1}: {second.X}, {second.Y}");
        var summary = parts.Count == 0 ? "No contact" : string.Join("   ", parts);
        TouchpadNow = $"{summary}  ({width}x{height})";
    }

    private void ResetTouchpad()
    {
        HasTouchpad = false;
        TouchpadClick = false;
        Touch0Active = false;
        Touch1Active = false;
        Touch0X = 0;
        Touch0Y = 0;
        Touch1X = 0;
        Touch1Y = 0;
        PadTouch0X = 0;
        PadTouch0Y = 0;
        PadTouch1X = 0;
        PadTouch1Y = 0;
        TouchpadNow = "";
    }

    private void ResetVisuals()
    {
        Buttons = 0;
        LeftTrigger = 0;
        RightTrigger = 0;
        LeftStickX = 0;
        LeftStickY = 0;
        RightStickX = 0;
        RightStickY = 0;
        GuidePressed = false;
        ResetTouchpad();
    }

    // ----- tuning handlers -------------------------------------------------------------

    private void OnTuningEdited()
    {
        OnPropertyChanged(nameof(CanResetTuning));
        ResetTuningCommand.RaiseCanExecuteChanged();
        PersistTuning();
    }

    private void PersistTuning()
    {
        _tuningDirty = true;
        _host.Settings.GamepadTuning = _tuning.ToJson();
        _host.SaveQuiet();
        SendTuningIfNeeded();
    }

    private void OnRemapChanged(RemapRow row, string target)
    {
        if (_refreshingTuning) return;
        if (target == row.Button) _tuning.Remap.Remove(row.Button);
        else _tuning.Remap[row.Button] = target;
        OnTuningEdited();
    }

    private void OnPlayerOrderChanged(PlayerOrderRow row, int slot)
    {
        if (_refreshingTuning) return;
        _tuning.PlayerOrder = GamepadTuningData.WithPlayerSlot(_tuning.PlayerOrder, row.Player, slot);
        RefreshTuningRows();
        OnTuningEdited();
    }

    private void ResetTuning()
    {
        _tuning.LeftDeadzone = 0;
        _tuning.RightDeadzone = 0;
        _tuning.TriggerDeadzone = 0;
        _tuning.Remap.Clear();
        _tuning.PlayerOrder = [0, 1, 2, 3];
        OnPropertyChanged(nameof(LeftDeadzone));
        OnPropertyChanged(nameof(RightDeadzone));
        OnPropertyChanged(nameof(TriggerDeadzone));
        RefreshTuningRows();
        OnTuningEdited();
    }

    private void SwapAB()
    {
        var swapped = _tuning.Remap.TryGetValue("a", out var a) && a == "b" &&
                      _tuning.Remap.TryGetValue("b", out var b) && b == "a";
        if (swapped)
        {
            _tuning.Remap.Remove("a");
            _tuning.Remap.Remove("b");
        }
        else
        {
            _tuning.Remap["a"] = "b";
            _tuning.Remap["b"] = "a";
        }
        RefreshTuningRows();
        OnTuningEdited();
    }

    private void RefreshTuningRows()
    {
        _refreshingTuning = true;
        try
        {
            foreach (var row in RemapRows)
                row.SetSilently(_tuning.Remap.TryGetValue(row.Button, out var to) ? to : row.Button);
            foreach (var row in PlayerOrderRows)
                row.SetSilently(_tuning.PlayerOrder[row.Player]);
            foreach (var row in KeyRows)
                row.Vk = _tuning.Keys.TryGetValue(row.Binding, out var vk) ? vk : 0;
        }
        finally
        {
            _refreshingTuning = false;
        }
    }

    // ----- keyboard bindings -----------------------------------------------------------

    private void ApplyPresetKeys()
    {
        _tuning.Keys = GamepadTuningData.WasdPreset();
        RefreshTuningRows();
        OnKeysChanged();
    }

    private void ClearAllKeys()
    {
        StopCapture();
        _tuning.Keys.Clear();
        RefreshTuningRows();
        OnKeysChanged();
    }

    private void ClearKey(KeyBindingRow row)
    {
        if (_capturing == row) StopCapture();
        if (_tuning.Keys.Remove(row.Binding))
        {
            RefreshTuningRows();
            OnKeysChanged();
        }
    }

    private void ToggleCapture(KeyBindingRow row)
    {
        if (_capturing == row)
        {
            StopCapture();
            return;
        }
        StopCapture();
        _capturing = row;
        row.IsCapturing = true;
        OnPropertyChanged(nameof(CapturingKey));
    }

    private void StopCapture()
    {
        if (_capturing is null) return;
        _capturing.IsCapturing = false;
        _capturing = null;
        OnPropertyChanged(nameof(CapturingKey));
    }

    /// <summary>Called by the page while a key binding row is waiting for a key. Returns true when consumed.</summary>
    public bool HandleCapturedKey(Key key)
    {
        if (_capturing is null) return false;
        if (key is Key.None or Key.ImeProcessed or Key.DeadCharProcessed) return true;
        var vk = key switch
        {
            Key.LeftShift or Key.RightShift => 0x10,
            Key.LeftCtrl or Key.RightCtrl => 0x11,
            Key.LeftAlt or Key.RightAlt => 0x12,
            _ => KeyInterop.VirtualKeyFromKey(key),
        };
        var row = _capturing;
        StopCapture();
        if (vk is > 0 and < 255)
        {
            _tuning.Keys[row.Binding] = vk;
            RefreshTuningRows();
            OnKeysChanged();
        }
        return true;
    }

    private void OnKeysChanged()
    {
        OnPropertyChanged(nameof(HasAnyKeys));
        ClearKeysCommand.RaiseCanExecuteChanged();
        OnTuningEdited();
    }

    private void OnSettingsChanged()
    {
        OnPropertyChanged(nameof(PadBridge));
        OnPropertyChanged(nameof(ControllerAlerts));
        OnPropertyChanged(nameof(BlockGameBarButton));
        OnPropertyChanged(nameof(GamepadHotkeyEnabled));
        OnPropertyChanged(nameof(RumbleFeedback));
        if (_host.Settings.LastControllerSlot is int slot)
        {
            foreach (var card in Controllers) card.IsSelected = card.Slot == slot;
        }
    }

    private void SendTuningIfNeeded()
    {
        if (_host.Helper.State.Status != BackendStatus.Ready) return;
        var running = _host.Seats.All()
            .Where(s => s.Phase == IsolationPhase.Running && s.SessionId is not null)
            .Select(s => s.SessionId!.Value)
            .Distinct()
            .ToList();
        _tunedSessionIds.RemoveWhere(id => !running.Contains(id));
        if (running.Count == 0) return;
        var sent = false;
        foreach (var sessionId in running)
        {
            if (!_tuningDirty && _tunedSessionIds.Contains(sessionId)) continue;
            _tunedSessionIds.Add(sessionId);
            sent = true;
            var payload = _tuning.ToHelperPayload(sessionId);
            _ = _host.Helper.RequestAsync<JsonElement>("setTuning", payload)
                .ContinueWith(t =>
                {
                    if (t.Exception is not null)
                        _host.Log.Warn($"Controller tuning: {t.Exception.GetBaseException().Message}");
                }, TaskScheduler.Default);
        }
        if (sent) _tuningDirty = false;
    }

    // The helper streams controllerState at the pad's polling rate (up to 1000 Hz). Keep only the
    // newest snapshot and apply it once per dispatcher pass so bindings and rendering stay smooth.
    private void QueueState(ControllerState state)
    {
        Volatile.Write(ref _pendingState, state);
        if (Interlocked.Exchange(ref _stateScheduled, 1) == 1) return;
        _dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(FlushState));
    }

    private void FlushState()
    {
        Interlocked.Exchange(ref _stateScheduled, 0);
        var state = Interlocked.Exchange(ref _pendingState, null);
        if (state is not null) ApplyState(state);
    }

    private void RaiseWaitingState()
    {
        OnPropertyChanged(nameof(ShowWaitingState));
        OnPropertyChanged(nameof(HelperReady));
        OnPropertyChanged(nameof(WaitingTitle));
        OnPropertyChanged(nameof(WaitingBody));
    }

    private void ReportError(Exception ex)
    {
        _host.Log.Warn($"Controller page: {ex.Message}");
    }

    private static bool TryReadSlot(object? parameter, out int slot)
    {
        switch (parameter)
        {
            case int value: slot = value; return true;
            case ControllerCard card: slot = card.Slot; return true;
            case string text when int.TryParse(text, out var parsed): slot = parsed; return true;
            default: slot = -1; return false;
        }
    }

    private static string KeyLabel(string binding)
    {
        if (RemapLabels.TryGetValue(binding, out var label)) return label;
        if (binding == "leftTrigger") return "LT";
        if (binding == "rightTrigger") return "RT";
        if (binding.StartsWith("dpad", StringComparison.Ordinal))
            return "D-pad " + ArrowSuffix[binding[4..]];
        if (binding.StartsWith("stick", StringComparison.Ordinal))
            return "Stick " + ArrowSuffix[binding[5..]];
        return binding;
    }

}
