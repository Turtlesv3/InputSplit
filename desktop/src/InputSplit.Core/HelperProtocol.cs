// Protocol model for inputsplit-helper.exe (NDJSON over stdio).
//
// The helper is the same native process the Electron build used. Keeping the wire format
// identical means the C++ layer, the hook DLL and the docs do not fork with the shell.
using System.Text.Json;
using System.Text.Json.Serialization;

namespace InputSplit.Core;

public static class FeatureNames
{
    public const string ActivationShield = "activationShield";
    public const string FocusSpoof = "focusSpoof";
    public const string XInputBackground = "xinputBackground";
    public const string XInputSlotLock = "xinputSlotLock";
    public const string BlockKeyboard = "blockKeyboard";
    public const string BlockMouse = "blockMouse";
    public const string CursorGuard = "cursorGuard";

    public static readonly string[] All =
    [
        ActivationShield,
        FocusSpoof,
        XInputBackground,
        XInputSlotLock,
        BlockKeyboard,
        BlockMouse,
        CursorGuard,
    ];
}

public static class BackendStatus
{
    public const string Starting = "starting";
    public const string Ready = "ready";
    public const string Restarting = "restarting";
    public const string Crashed = "crashed";
    public const string Unavailable = "unavailable";
}

public static class SessionEndReasons
{
    public const string Stopped = "stopped";
    public const string ProcessExited = "processExited";
    public const string HookDisconnected = "hookDisconnected";
    public const string EmergencyStop = "emergencyStop";
    public const string HelperShutdown = "helperShutdown";
    public const string HelperCrashed = "helperCrashed";
    public const string Error = "error";
}

public static class JsonDefaults
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
    };
}

public sealed class PixelRect
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
}

public sealed class WindowInfo
{
    public long Hwnd { get; set; }
    public string Title { get; set; } = "";
    public string ClassName { get; set; } = "";
    public int Pid { get; set; }
    public string? ExePath { get; set; }
    public string ExeName { get; set; } = "";
    public string Architecture { get; set; } = "unknown";
    public bool Accessible { get; set; }
    public bool Elevated { get; set; }
    public bool IsMinimized { get; set; }
    public bool IsForeground { get; set; }
    public PixelRect Rect { get; set; } = new();
    public string Monitor { get; set; } = "";
    public int GameScore { get; set; }
    public bool IsLikelyGame { get; set; }
    public List<string> Hints { get; set; } = [];
}

public sealed class WindowList
{
    public List<WindowInfo> Windows { get; set; } = [];
}

public sealed record TargetRef(int Pid, long Hwnd, string Title, string ExeName, string? ExePath);

public sealed class Finding
{
    public string Code { get; set; } = "";
    public string Message { get; set; } = "";
}

public sealed class TargetCheck
{
    public int Pid { get; set; }
    public string? ExePath { get; set; }
    public string Architecture { get; set; } = "unknown";
    public List<Finding> Blockers { get; set; } = [];
    public List<Finding> Warnings { get; set; } = [];
    public string? AntiCheat { get; set; }
}

public sealed class BatteryInfo
{
    public string Type { get; set; } = "unknown";
    public string Level { get; set; } = "unknown";
}

public sealed class TouchContact
{
    public int Id { get; set; }
    public bool Active { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
}

public sealed class TouchpadState
{
    public bool Click { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public List<TouchContact> Contacts { get; set; } = [];
}

public sealed class ControllerInfo
{
    public int Slot { get; set; }
    public bool Connected { get; set; }
    public string Kind { get; set; } = "";
    public bool? Wireless { get; set; }
    public BatteryInfo? Battery { get; set; }
    public int? VendorId { get; set; }
    public int? ProductId { get; set; }
    public bool? Bridged { get; set; }
    public bool? Virtual { get; set; }
    public bool? Touchpad { get; set; }
    public string? Name { get; set; }
    public int? OwnerPid { get; set; }
}

public sealed class HidGamepad
{
    public int VendorId { get; set; }
    public int ProductId { get; set; }
}

public sealed class BridgedPad
{
    public int Slot { get; set; }
    public int VendorId { get; set; }
    public int ProductId { get; set; }
    public bool? Wireless { get; set; }
    public BatteryInfo? Battery { get; set; }
    public bool? Virtual { get; set; }
    public bool? Connected { get; set; }
    public bool? Touchpad { get; set; }
    public string? Name { get; set; }
    public int? OwnerPid { get; set; }
    public PadState? State { get; set; }
}

public sealed class PadState
{
    public int Buttons { get; set; }
    public int LeftTrigger { get; set; }
    public int RightTrigger { get; set; }
    public int ThumbLX { get; set; }
    public int ThumbLY { get; set; }
    public int ThumbRX { get; set; }
    public int ThumbRY { get; set; }
    public int Packet { get; set; }
    public TouchpadState? Touchpad { get; set; }
}

public sealed class PadRumble
{
    public int Left { get; set; }
    public int Right { get; set; }
    public int Sequence { get; set; }
}

public sealed class VirtualPad
{
    public int Slot { get; set; }
    public int VendorId { get; set; }
    public int ProductId { get; set; }
    public string Name { get; set; } = "";
    public int OwnerPid { get; set; }
    public bool Connected { get; set; }
    public bool Virtual { get; set; }
    public bool Wireless { get; set; }
    public bool? Touchpad { get; set; }
    public BatteryInfo? Battery { get; set; }
    public PadState? State { get; set; }
    public PadRumble? Rumble { get; set; }
}

public sealed class VirtualPadList
{
    public List<VirtualPad> VirtualPads { get; set; } = [];
}

public sealed class DestroyVirtualPadResult
{
    public int Slot { get; set; }
    public bool Destroyed { get; set; }
}

public sealed class ControllerList
{
    public List<ControllerInfo> Controllers { get; set; } = [];
    public List<HidGamepad>? HidGamepads { get; set; }
    public List<BridgedPad>? Bridged { get; set; }
}

public sealed class ControllerState
{
    public int Slot { get; set; }
    public bool Connected { get; set; }
    public int? Packet { get; set; }
    public int? Buttons { get; set; }
    public bool? Guide { get; set; }
    public int? LeftTrigger { get; set; }
    public int? RightTrigger { get; set; }
    public int? ThumbLX { get; set; }
    public int? ThumbLY { get; set; }
    public int? ThumbRX { get; set; }
    public int? ThumbRY { get; set; }
    public TouchpadState? Touchpad { get; set; }
}

public sealed class PollingRate
{
    public int Slot { get; set; }
    public int? UpdatesPerSecond { get; set; }
}

public sealed class DisplayInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsPrimary { get; set; }
    public PixelRect Bounds { get; set; } = new();
    public PixelRect WorkArea { get; set; } = new();
    public int Dpi { get; set; }
    public double Scale { get; set; }
    public int RefreshRate { get; set; }
    public string Connection { get; set; } = "";
    public bool IsLikelyTv { get; set; }
}

public sealed class DisplayList
{
    public List<DisplayInfo> Displays { get; set; } = [];
}

public sealed class SessionCounters
{
    public long XinputReads { get; set; }
    public long BlockedKeyboard { get; set; }
    public long BlockedMouse { get; set; }
    public long SwallowedFocusEvents { get; set; }
    public long BlockedCursorCalls { get; set; }
    public long XinputEnableBlocked { get; set; }
    public long DirectInputReads { get; set; }
    public long RawGamepadReads { get; set; }
}

public sealed class FrameStats
{
    public bool Enabled { get; set; }
    public long TimeUs { get; set; }
    public long Frames { get; set; }
    public long InputLatencySumUs { get; set; }
    public long InputLatencySamples { get; set; }
    public long WorstFrameUs { get; set; }
    public long WorstInputLatencyUs { get; set; }
    public List<string> Apis { get; set; } = [];
}

public sealed class SessionStatus
{
    public long SessionId { get; set; }
    public int Pid { get; set; }
    public int ArchitectureBits { get; set; }
    public List<string> Requested { get; set; } = [];
    public List<string> Active { get; set; } = [];
    public List<string> Failed { get; set; } = [];
    public List<string> DetectedApis { get; set; } = [];
    public long GameWindow { get; set; }
    public int SubclassedWindows { get; set; }
    public int? XinputSlot { get; set; }
    public SessionCounters Counters { get; set; } = new();
    public FrameStats? FrameStats { get; set; }
    public long UpdatedAt { get; set; }
}

public sealed class HelloResult
{
    public string HelperVersion { get; set; } = "";
    public int ProtocolVersion { get; set; }
    public int HookProtocolVersion { get; set; }
    public string Architecture { get; set; } = "";
    public int WindowsBuild { get; set; }
    public bool IsElevated { get; set; }
    public int Pid { get; set; }
    public bool HookDllFound { get; set; }
    public string EmergencyHotkey { get; set; } = "";
}

public sealed class PingResult
{
    public double UptimeMs { get; set; }
}

public sealed class MoveWindowResult
{
    public PixelRect Previous { get; set; } = new();
    public PixelRect Current { get; set; } = new();
}

public sealed class WindowMonitorResult
{
    public PixelRect Bounds { get; set; } = new();
}

public sealed class AudioRouteResult
{
    public bool Routed { get; set; }
    public string? Device { get; set; }
    public string? Reason { get; set; }
}

public sealed class SessionEnded
{
    public long SessionId { get; set; }
    public int Pid { get; set; }
    public string Reason { get; set; } = "";
    public string? Message { get; set; }
}

public sealed class EmergencyStop
{
    public int StoppedSessions { get; set; }
}

public sealed class GamepadHotkey
{
    public int Slot { get; set; }
}

public sealed class LogEvent
{
    public string Level { get; set; } = "info";
    public string Source { get; set; } = "helper";
    public string Message { get; set; } = "";
    public int? Pid { get; set; }
}

public sealed record HelperEvent(string Name, JsonElement Data);

public sealed class HelperException : Exception
{
    public HelperException(string code, string message) : base(message)
    {
        Code = code;
    }

    public string Code { get; }
}

public sealed class HelperRequest
{
    [JsonPropertyName("id")]
    public long Id { get; set; }

    [JsonPropertyName("method")]
    public string Method { get; set; } = "";

    [JsonPropertyName("params")]
    public object? Params { get; set; }
}

public sealed record BackendState(
    string Status,
    string? Reason,
    string? HelperVersion,
    int? WindowsBuild,
    bool IsElevated,
    bool HookDllFound,
    string? EmergencyHotkey,
    bool EmergencyHotkeyRegistered)
{
    public static BackendState Initial { get; } =
        new(BackendStatus.Starting, null, null, null, false, false, null, false);
}

public sealed class FeatureFlags
{
    [JsonPropertyName("activationShield")]
    public bool ActivationShield { get; set; } = true;

    [JsonPropertyName("focusSpoof")]
    public bool FocusSpoof { get; set; } = true;

    [JsonPropertyName("xinputBackground")]
    public bool XInputBackground { get; set; } = true;

    [JsonPropertyName("xinputSlotLock")]
    public bool XInputSlotLock { get; set; } = true;

    [JsonPropertyName("blockKeyboard")]
    public bool BlockKeyboard { get; set; } = true;

    [JsonPropertyName("blockMouse")]
    public bool BlockMouse { get; set; } = true;

    [JsonPropertyName("cursorGuard")]
    public bool CursorGuard { get; set; } = true;

    public bool Get(string name) => name switch
    {
        FeatureNames.ActivationShield => ActivationShield,
        FeatureNames.FocusSpoof => FocusSpoof,
        FeatureNames.XInputBackground => XInputBackground,
        FeatureNames.XInputSlotLock => XInputSlotLock,
        FeatureNames.BlockKeyboard => BlockKeyboard,
        FeatureNames.BlockMouse => BlockMouse,
        FeatureNames.CursorGuard => CursorGuard,
        _ => false,
    };

    public void Set(string name, bool value)
    {
        switch (name)
        {
            case FeatureNames.ActivationShield: ActivationShield = value; break;
            case FeatureNames.FocusSpoof: FocusSpoof = value; break;
            case FeatureNames.XInputBackground: XInputBackground = value; break;
            case FeatureNames.XInputSlotLock: XInputSlotLock = value; break;
            case FeatureNames.BlockKeyboard: BlockKeyboard = value; break;
            case FeatureNames.BlockMouse: BlockMouse = value; break;
            case FeatureNames.CursorGuard: CursorGuard = value; break;
        }
    }

    public Dictionary<string, bool> ToDictionary() =>
        FeatureNames.All.ToDictionary(name => name, Get);

    public FeatureFlags Clone() => new()
    {
        ActivationShield = ActivationShield,
        FocusSpoof = FocusSpoof,
        XInputBackground = XInputBackground,
        XInputSlotLock = XInputSlotLock,
        BlockKeyboard = BlockKeyboard,
        BlockMouse = BlockMouse,
        CursorGuard = CursorGuard,
    };
}

public enum IsolationPhase
{
    Idle,
    Checking,
    Starting,
    Running,
    Stopping,
    Ended,
    Failed,
}

public sealed record RiskInfo(string Game, string? AntiCheat);

public sealed record StartRequest(
    TargetRef Target,
    int? ControllerSlot,
    string? DisplayId,
    bool MoveWindow,
    bool RestoreOnExit,
    bool AudioToDisplay,
    bool AllowAntiCheat,
    FeatureFlags Features);

public sealed record FeatureReport(string Name, string State, string? Reason);

public static class SessionEvaluator
{
    public const int XInputGraceMs = 6000;

    public static long ControllerReads(SessionCounters? counters)
    {
        if (counters is null) return 0;
        return counters.XinputReads + counters.DirectInputReads + counters.RawGamepadReads;
    }

    public static IReadOnlyList<FeatureReport> Evaluate(
        SessionStatus status,
        DateTimeOffset startedAt,
        DateTimeOffset now)
    {
        var requested = status.Requested.ToHashSet(StringComparer.Ordinal);
        var active = status.Active.ToHashSet(StringComparer.Ordinal);
        var failed = status.Failed.ToHashSet(StringComparer.Ordinal);
        var reads = ControllerReads(status.Counters);
        var graceOver = (now - startedAt).TotalMilliseconds >= XInputGraceMs;

        var reports = new List<FeatureReport>(FeatureNames.All.Length);
        foreach (var name in FeatureNames.All)
        {
            if (!requested.Contains(name))
            {
                reports.Add(new FeatureReport(name, "off", null));
                continue;
            }
            if (failed.Contains(name))
            {
                reports.Add(new FeatureReport(name, "failed", "hookFailed"));
                continue;
            }
            if (!active.Contains(name))
            {
                reports.Add(new FeatureReport(name, "pending", null));
                continue;
            }
            if (name == FeatureNames.XInputBackground && reads == 0)
            {
                reports.Add(graceOver
                    ? new FeatureReport(name, "unsupported", ControllerReason(status.DetectedApis))
                    : new FeatureReport(name, "pending", "waitingForReads"));
                continue;
            }
            reports.Add(new FeatureReport(name, "active", null));
        }
        return reports;
    }

    public static IReadOnlyList<string> Limitations(SessionStatus status, bool graceOver)
    {
        var list = new List<string>();
        var reads = ControllerReads(status.Counters);
        if (status.DetectedApis.Contains("windowsGamingInput")) list.Add("windowsGamingInput");
        if (status.DetectedApis.Contains("gameInput")) list.Add("gameInput");
        if (status.DetectedApis.Contains("directInput8") && reads == 0 && graceOver)
            list.Add("directInput");
        if (status.SubclassedWindows == 0 && status.Requested.Contains(FeatureNames.ActivationShield))
            list.Add("noWindowProtected");
        return list;
    }

    private static string ControllerReason(IReadOnlyCollection<string> apis)
    {
        if (apis.Contains("windowsGamingInput")) return "usesWindowsGamingInput";
        if (apis.Contains("gameInput")) return "usesGameInput";
        if (apis.Contains("directInput8")) return "usesDirectInput";
        return "noControllerReads";
    }
}
