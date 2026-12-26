// %APPDATA%\inputsplit\settings.json, wire-compatible with the Electron build.
//
// Unknown keys and gamepadTuning stay in the raw JsonObject and are written back untouched:
// the user can move between the two shells without losing profiles, tuning or preferences.
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace InputSplit.Core;

public sealed class AppSettings
{
    public JsonObject Raw { get; set; } = new();

    public string Theme { get; set; } = "dark";
    public bool OnboardingCompleted { get; set; }
    public string? RiskAcknowledgedAt { get; set; }

    public bool CloseToTray { get; set; } = true;
    public bool StartMinimized { get; set; }
    public bool LaunchAtLogin { get; set; }
    public bool Notifications { get; set; } = true;
    public bool CheckForUpdates { get; set; } = true;
    public bool VerboseLogging { get; set; }
    public bool ShowAllWindows { get; set; }

    public bool EmergencyHotkeyEnabled { get; set; } = true;
    public bool GamepadHotkeyEnabled { get; set; } = true;
    public bool OverlayHotkeyEnabled { get; set; } = true;
    public bool RumbleFeedback { get; set; } = true;
    public bool PadBridge { get; set; }
    public bool ControllerAlerts { get; set; } = true;
    public bool BlockGameBarButton { get; set; } = true;

    public bool AntiCheatProtection { get; set; } = true;
    public bool MoveWindowByDefault { get; set; } = true;
    public bool RestoreOnExit { get; set; } = true;
    public bool GameAudioToDisplay { get; set; } = true;
    public bool TwoPlayers { get; set; }

    public int? LastControllerSlot { get; set; }
    public string? LastDisplayId { get; set; }

    public FeatureFlags DefaultFeatures { get; set; } = new();

    public JsonNode? GamepadTuning { get; set; }

    /// <summary>Last main-window placement, restored on the next launch.</summary>
    public WindowBounds? WindowBounds { get; set; }
}

public sealed class SettingsStore
{
    private readonly string _path;
    private readonly AppLog? _log;
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private AppSettings _settings = new();

    public SettingsStore(string path, AppLog? log = null)
    {
        _path = path;
        _log = log;
    }

    public AppSettings Settings => _settings;

    public event Action<AppSettings>? Changed;

    public AppSettings Load()
    {
        var root = new JsonObject();
        var quarantine = false;
        try
        {
            if (File.Exists(_path))
            {
                var text = File.ReadAllText(_path, Encoding.UTF8);
                if (JsonNode.Parse(text) is JsonObject parsed)
                {
                    root = parsed;
                }
                else
                {
                    quarantine = true;
                    _log?.Warn("settings.json is not a JSON object; using defaults");
                }
            }
        }
        catch (JsonException ex)
        {
            quarantine = true;
            _log?.Warn($"settings.json is not valid JSON ({ex.Message}); using defaults");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // A sharing/access error is transient (often the other shell writing): keep the file.
            _log?.Warn($"settings.json could not be read ({ex.Message}); using defaults");
        }
        if (quarantine) StoreFiles.Quarantine(_path);

        var s = new AppSettings { Raw = root };
        s.Theme = GetChoice(root, "theme", ["dark", "light", "system"], "dark");
        s.OnboardingCompleted = GetBool(root, "onboardingCompleted", false);
        s.RiskAcknowledgedAt = GetStringOrNull(root, "riskAcknowledgedAt");

        s.CloseToTray = GetBool(root, "closeToTray", true);
        s.StartMinimized = GetBool(root, "startMinimized", false);
        s.LaunchAtLogin = GetBool(root, "launchAtLogin", false);
        s.Notifications = GetBool(root, "notifications", true);
        s.CheckForUpdates = GetBool(root, "checkForUpdates", true);
        s.VerboseLogging = GetBool(root, "verboseLogging", false);
        s.ShowAllWindows = GetBool(root, "showAllWindows", false);

        s.EmergencyHotkeyEnabled = GetBool(root, "emergencyHotkeyEnabled", true);
        s.GamepadHotkeyEnabled = GetBool(root, "gamepadHotkeyEnabled", true);
        s.OverlayHotkeyEnabled = GetBool(root, "overlayHotkeyEnabled", true);
        s.RumbleFeedback = GetBool(root, "rumbleFeedback", true);
        s.PadBridge = GetBool(root, "padBridge", false);
        s.ControllerAlerts = GetBool(root, "controllerAlerts", true);
        s.BlockGameBarButton = GetBool(root, "blockGameBarButton", true);

        s.AntiCheatProtection = GetBool(root, "antiCheatProtection", true);
        s.MoveWindowByDefault = GetBool(root, "moveWindowByDefault", true);
        s.RestoreOnExit = GetBool(root, "restoreOnExit", true);
        s.GameAudioToDisplay = GetBool(root, "gameAudioToDisplay", true);
        s.TwoPlayers = GetBool(root, "twoPlayers", false);

        s.LastControllerSlot = GetIntOrNull(root, "lastControllerSlot") is int slot and >= 0 and <= 3 ? slot : null;
        s.LastDisplayId = GetStringOrNull(root, "lastDisplayId");
        s.DefaultFeatures = ReadFeatures(root["defaultFeatures"] as JsonObject);
        s.GamepadTuning = root["gamepadTuning"]?.DeepClone();
        s.WindowBounds = ReadWindowBounds(root["windowBounds"] as JsonObject);

        _settings = s;
        return s;
    }

    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        await _saveLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var s = _settings;
            var root = s.Raw.DeepClone() as JsonObject ?? new JsonObject();
            root["version"] = 1;
            root["theme"] = s.Theme;
            root["onboardingCompleted"] = s.OnboardingCompleted;
            root["riskAcknowledgedAt"] = s.RiskAcknowledgedAt;

            root["closeToTray"] = s.CloseToTray;
            root["startMinimized"] = s.StartMinimized;
            root["launchAtLogin"] = s.LaunchAtLogin;
            root["notifications"] = s.Notifications;
            root["checkForUpdates"] = s.CheckForUpdates;
            root["verboseLogging"] = s.VerboseLogging;
            root["showAllWindows"] = s.ShowAllWindows;

            root["emergencyHotkeyEnabled"] = s.EmergencyHotkeyEnabled;
            root["gamepadHotkeyEnabled"] = s.GamepadHotkeyEnabled;
            root["overlayHotkeyEnabled"] = s.OverlayHotkeyEnabled;
            root["rumbleFeedback"] = s.RumbleFeedback;
            root["padBridge"] = s.PadBridge;
            root["controllerAlerts"] = s.ControllerAlerts;
            root["blockGameBarButton"] = s.BlockGameBarButton;

            root["antiCheatProtection"] = s.AntiCheatProtection;
            root["moveWindowByDefault"] = s.MoveWindowByDefault;
            root["restoreOnExit"] = s.RestoreOnExit;
            root["gameAudioToDisplay"] = s.GameAudioToDisplay;
            root["twoPlayers"] = s.TwoPlayers;

            root["lastControllerSlot"] = s.LastControllerSlot;
            root["lastDisplayId"] = s.LastDisplayId;
            root["defaultFeatures"] = JsonSerializer.SerializeToNode(s.DefaultFeatures, JsonDefaults.Options);
            if (s.GamepadTuning is not null)
            {
                root["gamepadTuning"] = s.GamepadTuning.DeepClone();
            }
            else if (!root.ContainsKey("gamepadTuning"))
            {
                root["gamepadTuning"] = new JsonObject
                {
                    ["leftDeadzone"] = 0,
                    ["rightDeadzone"] = 0,
                    ["triggerDeadzone"] = 0,
                    ["remap"] = new JsonObject(),
                    ["playerOrder"] = new JsonArray(0, 1, 2, 3),
                    ["keys"] = new JsonObject(),
                };
            }
            if (s.WindowBounds is { } bounds && IsValidWindowBounds(bounds))
            {
                root["windowBounds"] = new JsonObject
                {
                    ["left"] = bounds.Left,
                    ["top"] = bounds.Top,
                    ["width"] = bounds.Width,
                    ["height"] = bounds.Height,
                    ["maximized"] = bounds.Maximized,
                };
            }
            else
            {
                root.Remove("windowBounds");
            }

            s.Raw = root;
            var json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            await StoreFiles.WriteAtomicAsync(_path, json, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.Warn($"settings.json could not be saved ({ex.Message})");
        }
        finally
        {
            _saveLock.Release();
        }

        try
        {
            Changed?.Invoke(_settings);
        }
        catch (Exception)
        {
        }
    }

    private static FeatureFlags ReadFeatures(JsonObject? raw)
    {
        var flags = new FeatureFlags();
        if (raw is null) return flags;
        foreach (var name in FeatureNames.All) flags.Set(name, GetBool(raw, name, true));
        return flags;
    }

    private static bool GetBool(JsonObject obj, string key, bool fallback)
    {
        if (obj.TryGetPropertyValue(key, out var node) && node is JsonValue value && value.TryGetValue<bool>(out var result))
            return result;
        return fallback;
    }

    private static int? GetIntOrNull(JsonObject obj, string key)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is not JsonValue value) return null;
        if (value.TryGetValue<int>(out var i)) return i;
        if (value.TryGetValue<long>(out var l) && l is >= int.MinValue and <= int.MaxValue) return (int)l;
        return null;
    }

    private static WindowBounds? ReadWindowBounds(JsonObject? raw)
    {
        if (raw is null) return null;
        if (GetDoubleOrNull(raw, "left") is not double left ||
            GetDoubleOrNull(raw, "top") is not double top ||
            GetDoubleOrNull(raw, "width") is not double width ||
            GetDoubleOrNull(raw, "height") is not double height) return null;
        var bounds = new WindowBounds
        {
            Left = left,
            Top = top,
            Width = width,
            Height = height,
            Maximized = GetBool(raw, "maximized", false),
        };
        return IsValidWindowBounds(bounds) ? bounds : null;
    }

    private static bool IsValidWindowBounds(WindowBounds bounds) =>
        double.IsFinite(bounds.Left) && double.IsFinite(bounds.Top) &&
        double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height) &&
        bounds.Width > 0 && bounds.Height > 0;

    private static double? GetDoubleOrNull(JsonObject obj, string key)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is not JsonValue value) return null;
        if (value.TryGetValue<double>(out var d)) return d;
        if (value.TryGetValue<long>(out var l)) return l;
        if (value.TryGetValue<int>(out var i)) return i;
        return null;
    }

    private static string? GetStringOrNull(JsonObject obj, string key)
    {
        if (obj.TryGetPropertyValue(key, out var node) && node is JsonValue value && value.TryGetValue<string>(out var text))
            return text;
        return null;
    }

    private static string GetString(JsonObject obj, string key, string fallback) =>
        GetStringOrNull(obj, key) ?? fallback;

    private static string GetChoice(JsonObject obj, string key, string[] choices, string fallback)
    {
        var value = GetString(obj, key, fallback);
        return choices.Contains(value) ? value : fallback;
    }
}
