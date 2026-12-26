using InputSplit.App.Infrastructure;
using InputSplit.Core;

namespace InputSplit.App.ViewModels;

public sealed class FeatureOption : ObservableObject
{
    private readonly Action<FeatureOption>? _changed;
    private bool _enabled;
    private string _disabledReason = "";

    public FeatureOption(string name, bool enabled, Action<FeatureOption>? changed = null)
    {
        Name = name;
        Label = FeatureCatalog.Label(name);
        Description = FeatureCatalog.Description(name);
        _enabled = enabled;
        _changed = changed;
    }

    public string Name { get; }
    public string Label { get; }
    public string Description { get; }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_disabledReason.Length > 0 && value) return;
            if (!SetProperty(ref _enabled, value)) return;
            OnPropertyChanged(nameof(EffectiveEnabled));
            OnPropertyChanged(nameof(IsChecked));
            _changed?.Invoke(this);
        }
    }

    /// <summary>When set, the switch is locked off and this text replaces the description.</summary>
    public string DisabledReason
    {
        get => _disabledReason;
        set
        {
            if (!SetProperty(ref _disabledReason, value)) return;
            OnPropertyChanged(nameof(IsLocked));
            OnPropertyChanged(nameof(IsEditable));
            OnPropertyChanged(nameof(ShownDescription));
            OnPropertyChanged(nameof(EffectiveEnabled));
            OnPropertyChanged(nameof(IsChecked));
        }
    }

    public bool IsLocked => _disabledReason.Length > 0;
    public bool IsEditable => _disabledReason.Length == 0;
    public bool EffectiveEnabled => _enabled && _disabledReason.Length == 0;

    /// <summary>Switch position: shows off while locked, even if the stored preference is on.</summary>
    public bool IsChecked
    {
        get => EffectiveEnabled;
        set
        {
            if (_disabledReason.Length > 0)
            {
                OnPropertyChanged(nameof(IsChecked));
                return;
            }
            Enabled = value;
        }
    }
    public string ShownDescription => _disabledReason.Length > 0 ? _disabledReason : Description;

    public void SetEnabledSilently(bool value)
    {
        if (_enabled == value) return;
        _enabled = value;
        OnPropertyChanged(nameof(Enabled));
        OnPropertyChanged(nameof(EffectiveEnabled));
        OnPropertyChanged(nameof(IsChecked));
    }

    public void SetLocked(string reason)
    {
        if (_disabledReason == reason) return;
        _disabledReason = reason;
        OnPropertyChanged(nameof(DisabledReason));
        OnPropertyChanged(nameof(IsLocked));
        OnPropertyChanged(nameof(IsEditable));
        OnPropertyChanged(nameof(ShownDescription));
        OnPropertyChanged(nameof(EffectiveEnabled));
        OnPropertyChanged(nameof(IsChecked));
    }
}

public sealed class FeatureStatusRow
{
    public string Name { get; init; } = "";
    public string Label { get; init; } = "";
    public string State { get; init; } = "off";
    public string StateText { get; init; } = "";
    public string Detail { get; init; } = "";
    public bool HasDetail => Detail.Length > 0;
}

public sealed class CounterRow
{
    public string Label { get; init; } = "";
    public string Value { get; init; } = "0";
}

public sealed class WarningRow
{
    public string Code { get; init; } = "";
    public string Message { get; init; } = "";
}

public sealed class BadgeItem
{
    public string Text { get; init; } = "";
    public string Tone { get; init; } = "neutral";
}

public sealed class PickerItem
{
    public object? Key { get; init; }
    public string Title { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public string Badge { get; init; } = "";
    public string Glyph { get; init; } = "\uE7FC";
    public bool Enabled { get; init; } = true;

    // Gives list items a readable UI Automation name (Title instead of the type name).
    public override string ToString() => Title;
}

public static class FeatureCatalog
{
    public static string Label(string name) => name switch
    {
        FeatureNames.ActivationShield => "Ignore focus loss",
        FeatureNames.FocusSpoof => "Stay in foreground mode",
        FeatureNames.XInputBackground => "Controller in background",
        FeatureNames.XInputSlotLock => "Only the selected controller",
        FeatureNames.BlockKeyboard => "Hide the keyboard",
        FeatureNames.BlockMouse => "Hide the mouse",
        FeatureNames.CursorGuard => "Protect the cursor",
        _ => name,
    };

    public static string Description(string name) => name switch
    {
        FeatureNames.ActivationShield => "The game is not told when you click into another window.",
        FeatureNames.FocusSpoof => "\"Am I the active window?\" checks inside the game always say yes.",
        FeatureNames.XInputBackground => "The game keeps reading its controller without focus.",
        FeatureNames.XInputSlotLock => "The game sees the chosen controller as player 1. Other connected controllers also drive player 1 and are hidden as extra players.",
        FeatureNames.BlockKeyboard => "Typing in other apps never reaches the game.",
        FeatureNames.BlockMouse => "Mouse movement and clicks on the game screen are ignored and do not steal focus.",
        FeatureNames.CursorGuard => "The game cannot move or trap the shared mouse pointer.",
        _ => "",
    };

    public static string ReasonText(string? reason) => reason switch
    {
        "hookFailed" => "InputSplit could not apply this protection inside the game.",
        "waitingForReads" => "Move a stick or press a button in the game.",
        "usesWindowsGamingInput" => "The game reads controllers with Windows.Gaming.Input, which only works for the focused window.",
        "usesGameInput" => "The game uses GameInput, which does not deliver input to background windows by default.",
        "usesDirectInput" => "The game uses DirectInput but has not read a controller through it yet. Check that the controller is connected and move a stick.",
        "noControllerReads" => "The game has not read a controller since isolation started. It may use another input method.",
        "controllerDisconnected" => "The selected controller is not connected.",
        _ => reason ?? "",
    };

    public static string LimitationText(string key) => key switch
    {
        "windowsGamingInput" => "The game also uses Windows.Gaming.Input; controller input from it stops in background.",
        "gameInput" => "The game also uses GameInput, which has no background input by default.",
        "directInput" => "The game uses DirectInput but has not read a controller through it.",
        "noWindowProtected" => "No game window could be protected. Is the game window open?",
        "windowMoveFailed" => "The game window could not be moved to the selected screen.",
        "controllerDisconnected" => "The selected controller is not connected.",
        _ => key,
    };

    public static string WarningText(string code) => code switch
    {
        "steamInput" => "Steam is running. If Steam Input is on for this game, the controller may move the mouse while the game is in the background. Turn off Steam Input in the game's Steam properties.",
        "windowsGamingInput" => "This game uses Windows.Gaming.Input. Its controller input may stop when it is not focused.",
        "gameInput" => "This game uses GameInput. Its controller input may stop when it is not focused.",
        "antiCheat" => "This game uses anti-cheat. Anti-cheat protection is off, so InputSplit will ask you to accept the ban risk before it starts.",
        "antiCheatService" => "An anti-cheat driver is running on this PC. If this game is protected by it, InputSplit may not be able to isolate it safely.",
        _ => code,
    };

    public static string ErrorText(string? code, string? fallbackMessage = null) => code switch
    {
        "invalidBackup" => "This file is not an InputSplit backup.",
        "processNotFound" => "The game is no longer running. Start it again and choose its window.",
        "selfProcess" => "InputSplit cannot isolate itself.",
        "elevated" => "The game runs as administrator. Start the game normally, or run InputSplit as administrator.",
        "accessDenied" => "Windows does not allow InputSplit to access this program. It may be protected.",
        "systemProcess" => "This is a part of Windows. InputSplit never modifies system programs.",
        "appContainer" => "This is a sandboxed Store app. InputSplit cannot work with it.",
        "unsupportedArchitecture" => "This game is built for ARM processors. InputSplit supports 64-bit and 32-bit games for Intel and AMD processors.",
        "antiCheat" => "This game is protected by an anti-cheat system. InputSplit refuses protected games, because changing them can get your account banned. You can turn off anti-cheat protection in Settings at your own risk.",
        "hookMissing" => "A part of InputSplit is missing. Please reinstall the app.",
        "hookInvalid" => "A part of InputSplit is damaged. Please reinstall the app.",
        "hookOutdated" => "The game still has an older InputSplit version loaded. Restart the game.",
        "hookTimeout" => "The game did not respond in time. Try again once the game has finished loading.",
        "hookDisconnected" => "The connection to the game was lost.",
        "injectionFailed" => "InputSplit could not connect to the game. Your antivirus may have blocked it.",
        "injectionTimeout" => "The game did not respond while InputSplit was connecting.",
        "attachFailed" => "InputSplit could not start inside the game.",
        "pipeFailed" => "InputSplit could not open its connection to the game.",
        "processExited" => "The game exited while InputSplit was starting.",
        "alreadyIsolated" => "This game is already isolated.",
        "riskDeclined" => "Isolation was cancelled because the ban risk was not accepted.",
        "alreadyRunning" => "Isolation is already running. Stop it first.",
        "targetChanged" => "The selected game was restarted. Choose its window again.",
        "backendUnavailable" => "The InputSplit service is not running.",
        "helperTimeout" => "The InputSplit service did not respond in time.",
        "helperExited" => "The InputSplit service stopped.",
        "helperCrashed" => "The InputSplit service stopped unexpectedly. The game was returned to normal.",
        "protocolMismatch" => "InputSplit components do not match. Please reinstall the app.",
        "noFeatures" => "Turn on at least one protection.",
        "invalidExecutable" => "Please choose a valid .exe file.",
        "profileNameTaken" => "A profile with this name already exists.",
        "profileNotFound" => "This profile no longer exists.",
        "windowNotFound" => "The game window is no longer open.",
        "displayNotFound" => "The selected screen is not connected.",
        "moveFailed" => "The game window could not be moved.",
        "sessionNotFound" => "This isolation session has already ended.",
        "forbidden" => "This action is not allowed.",
        "invalidInput" => "The request was not valid.",
        "gameNotRunning" => "The game is not running.",
        "noExePath" => "This profile does not know where the game is. Choose the game file in the profile.",
        "launchFailed" => "The game could not be started. Check the game file in the profile.",
        "launchTimeout" => "The game window did not appear in time.",
        "secondCopyTimeout" => "The game did not open a second copy. Some games allow only one copy at a time.",
        "noFreeController" => "No free controller for the second player. Connect another controller.",
        "updateUnavailable" => "No update is ready to install.",
        "updateDevBuild" => "Updates install only in the installed app.",
        "updateFailed" => "The update could not be downloaded. Try again later.",
        "sameGame" => "The other player is already playing this game.",
        "controllerShared" => "Both games would read every controller. Choose a specific controller for each player.",
        "controllerInUse" => "The other player already uses this controller. Choose another one.",
        _ => string.IsNullOrWhiteSpace(fallbackMessage) ? "An unexpected error occurred." : fallbackMessage!,
    };

    public static string StateText(FeatureReport report) => StateText(report.State);

    public static string StateText(string state) => state switch
    {
        "active" => "Active",
        "pending" => "Waiting",
        "failed" => "Failed",
        "unsupported" => "Not supported",
        _ => "Off",
    };

    public static string Detail(FeatureReport report) =>
        report.Reason is { Length: > 0 } reason ? ReasonText(reason) : Description(report.Name);

    public static string EndReasonText(string? reason) => reason switch
    {
        SessionEndReasons.Stopped => "Isolation stopped. The game is back to normal.",
        SessionEndReasons.ProcessExited => "The game was closed, so isolation ended.",
        SessionEndReasons.HookDisconnected => "The connection to the game was lost. The game is back to normal.",
        SessionEndReasons.EmergencyStop => "Stopped with the emergency shortcut. The game is back to normal.",
        SessionEndReasons.HelperShutdown => "Isolation ended because the InputSplit service stopped.",
        SessionEndReasons.HelperCrashed => "The InputSplit service stopped unexpectedly. Safety measures returned the game to normal.",
        SessionEndReasons.Error => "Isolation ended because of an error.",
        _ => "Isolation stopped. The game is back to normal.",
    };

    public static string BackendStatusText(string? status) => status switch
    {
        BackendStatus.Ready => "Service running",
        BackendStatus.Restarting => "Restarting service…",
        BackendStatus.Crashed => "Service stopped",
        BackendStatus.Unavailable => "Service unavailable",
        _ => "Starting service…",
    };

    public static string BackendReasonText(string? reason) => reason switch
    {
        "unsupportedPlatform" => "InputSplit works on Windows 10 and 11 only. The interface is shown for development.",
        "helperMissing" => "The native helper is missing. Reinstall InputSplit (developers: build the native layer first).",
        "hookMissing" => $"{ProductInfo.HookDll64Name} is missing next to the helper. Reinstall {ProductInfo.Name}.",
        "helperCrashLoop" => "The native helper crashed several times in a row.",
        "helperExited" => "The native helper stopped unexpectedly and is restarting.",
        "protocolMismatch" => "The native helper belongs to a different InputSplit version. Reinstall InputSplit.",
        "helperStartFailed" => "The native helper did not start correctly.",
        "stopped" => "The native helper was stopped.",
        _ => reason ?? "",
    };

    public static string KindLabel(string? kind) => kind switch
    {
        "gamepad" => "Xbox controller",
        "wheel" => "Racing wheel",
        "arcadeStick" => "Arcade stick",
        "flightStick" => "Flight stick",
        "dancePad" => "Dance pad",
        "guitar" => "Guitar",
        "drumKit" => "Drum kit",
        "arcadePad" => "Arcade pad",
        "unknown" => "Controller",
        _ => string.IsNullOrEmpty(kind) ? "Controller" : kind!,
    };

    public static string HintLabel(string hint) => hint switch
    {
        "steam" => "Steam",
        "epic" => "Epic",
        "gog" => "GOG",
        "xbox" => "Xbox",
        "ea" => "EA",
        "ubisoft" => "Ubisoft",
        "unity" => "Unity",
        "unreal" => "Unreal",
        "steamworks" => "Steamworks",
        "epicOnlineServices" => "Epic Online",
        "xinput" => "XInput",
        "gpu" => "3D",
        "directInput" => "DirectInput",
        "windowsGamingInput" => "Gaming.Input",
        "gameInput" => "GameInput",
        "sdl" => "SDL",
        "fullscreenWindow" => "Borderless",
        _ => hint,
    };
}
