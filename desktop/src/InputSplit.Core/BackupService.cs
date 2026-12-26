// Backup files: profiles, person-level settings and play time, compatible with the
// Electron build's "inputsplit-backup" version 1 format.
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace InputSplit.Core;

public sealed class BackupFormatException(string message) : Exception(message);

public sealed record BackupImportResult(int Added, int Updated, int Skipped);

public sealed record BackupDocument(
    IReadOnlyList<ProfileRecord> Profiles,
    JsonObject? Settings,
    IReadOnlyDictionary<string, PlaytimeRecord>? Playtime);

public static class BackupService
{
    public const int MaxBytes = 5 * 1024 * 1024;
    public const int MaxProfiles = 1000;
    public const string Format = "inputsplit-backup";

    /// <summary>Settings that belong to the person, not to this PC.</summary>
    public static readonly string[] SettingsKeys =
    [
        "closeToTray",
        "startMinimized",
        "launchAtLogin",
        "notifications",
        "emergencyHotkeyEnabled",
        "gamepadHotkeyEnabled",
        "overlayHotkeyEnabled",
        "rumbleFeedback",
        "checkForUpdates",
        "twoPlayers",
        "defaultFeatures",
        "moveWindowByDefault",
        "restoreOnExit",
        "gameAudioToDisplay",
        "gamepadTuning",
        "blockGameBarButton",
        "controllerAlerts",
        "padBridge",
        "showAllWindows",
        "verboseLogging",
        "theme",
    ];

    private static readonly Regex ExeName = new(@"^[^\\/:*?""<>|]+\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex AbsoluteExe = new(@"^[a-zA-Z]:\\[^\0<>""|?*]+\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool IsValidExecutable(string? exeName, string? exePath)
    {
        if (string.IsNullOrEmpty(exeName) || !ExeName.IsMatch(exeName)) return false;
        if (exePath is null) return true;
        if (!AbsoluteExe.IsMatch(exePath)) return false;
        var fileName = exePath.Split('\\').LastOrDefault() ?? "";
        return string.Equals(fileName, exeName, StringComparison.OrdinalIgnoreCase);
    }

    public static string Build(
        IReadOnlyList<ProfileRecord> profiles,
        AppSettings settings,
        IReadOnlyDictionary<string, PlaytimeRecord> playtime,
        string appVersion,
        DateTimeOffset? now = null)
    {
        var profilesArray = new JsonArray();
        foreach (var profile in profiles)
            profilesArray.Add(JsonSerializer.SerializeToNode(profile, JsonDefaults.Options));
        var settingsObject = new JsonObject
        {
            ["closeToTray"] = settings.CloseToTray,
            ["startMinimized"] = settings.StartMinimized,
            ["launchAtLogin"] = settings.LaunchAtLogin,
            ["notifications"] = settings.Notifications,
            ["emergencyHotkeyEnabled"] = settings.EmergencyHotkeyEnabled,
            ["gamepadHotkeyEnabled"] = settings.GamepadHotkeyEnabled,
            ["overlayHotkeyEnabled"] = settings.OverlayHotkeyEnabled,
            ["rumbleFeedback"] = settings.RumbleFeedback,
            ["checkForUpdates"] = settings.CheckForUpdates,
            ["twoPlayers"] = settings.TwoPlayers,
            ["defaultFeatures"] = JsonSerializer.SerializeToNode(settings.DefaultFeatures, JsonDefaults.Options),
            ["moveWindowByDefault"] = settings.MoveWindowByDefault,
            ["restoreOnExit"] = settings.RestoreOnExit,
            ["gameAudioToDisplay"] = settings.GameAudioToDisplay,
            ["blockGameBarButton"] = settings.BlockGameBarButton,
            ["controllerAlerts"] = settings.ControllerAlerts,
            ["padBridge"] = settings.PadBridge,
            ["showAllWindows"] = settings.ShowAllWindows,
            ["verboseLogging"] = settings.VerboseLogging,
            ["theme"] = settings.Theme,
        };
        if (settings.GamepadTuning is not null) settingsObject["gamepadTuning"] = settings.GamepadTuning.DeepClone();

        var playtimeObject = new JsonObject();
        foreach (var (exe, record) in playtime)
            playtimeObject[exe] = JsonSerializer.SerializeToNode(record, JsonDefaults.Options);

        var root = new JsonObject
        {
            ["format"] = Format,
            ["version"] = 1,
            ["exportedAt"] = (now ?? DateTimeOffset.UtcNow).ToString("O"),
            ["appVersion"] = appVersion,
            ["profiles"] = profilesArray,
            ["settings"] = settingsObject,
            ["playtime"] = playtimeObject,
        };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    public static BackupDocument Parse(string json)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            throw new BackupFormatException("The file is not an InputSplit backup.");
        }
        if (root is not JsonObject obj) throw new BackupFormatException("The file is not an InputSplit backup.");
        if (GetString(obj, "format") != Format) throw new BackupFormatException("The file is not an InputSplit backup.");
        if (!TryGetInt(obj, "version", out var version) || version != 1)
            throw new BackupFormatException("The file is not an InputSplit backup.");
        if (GetString(obj, "exportedAt") is null || GetString(obj, "appVersion") is null)
            throw new BackupFormatException("The file is not an InputSplit backup.");
        if (obj["profiles"] is not JsonArray profilesArray || profilesArray.Count > MaxProfiles)
            throw new BackupFormatException("The file is not an InputSplit backup.");

        var profiles = new List<ProfileRecord>();
        foreach (var node in profilesArray)
        {
            if (node is not JsonObject profileObj) throw new BackupFormatException("The file is not an InputSplit backup.");
            var profile = ParseProfile(profileObj);
            if (profile is null) throw new BackupFormatException("The file is not an InputSplit backup.");
            profiles.Add(profile);
        }

        JsonObject? settings = null;
        if (obj.TryGetPropertyValue("settings", out var settingsNode) && settingsNode is not null)
        {
            if (settingsNode is not JsonObject settingsObj || !ValidateSettings(settingsObj))
                throw new BackupFormatException("The file is not an InputSplit backup.");
            settings = settingsObj;
        }

        Dictionary<string, PlaytimeRecord>? playtime = null;
        if (obj.TryGetPropertyValue("playtime", out var playtimeNode) && playtimeNode is not null)
        {
            if (playtimeNode is not JsonObject playtimeObj) throw new BackupFormatException("The file is not an InputSplit backup.");
            playtime = new Dictionary<string, PlaytimeRecord>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in playtimeObj)
            {
                if (key.Length == 0 || key.Length > 260 || value is not JsonObject recordObj)
                    throw new BackupFormatException("The file is not an InputSplit backup.");
                if (!TryGetDouble(recordObj, "totalMs", out var totalMs) || totalMs < 0)
                    throw new BackupFormatException("The file is not an InputSplit backup.");
                if (!TryGetInt(recordObj, "sessions", out var sessions) || sessions < 0)
                    throw new BackupFormatException("The file is not an InputSplit backup.");
                if (GetString(recordObj, "lastPlayedAt") is null)
                    throw new BackupFormatException("The file is not an InputSplit backup.");
                playtime[key.ToLowerInvariant()] = new PlaytimeRecord
                {
                    TotalMs = (long)totalMs,
                    Sessions = sessions,
                    LastPlayedAt = GetString(recordObj, "lastPlayedAt"),
                };
            }
        }

        return new BackupDocument(profiles, settings, playtime);
    }

    public static async Task<BackupImportResult> ImportAsync(
        BackupDocument document,
        ProfilesStore profiles,
        PlaytimeStore playtime,
        SettingsStore settingsStore,
        bool includeSettings,
        AppLog? log = null)
    {
        var result = await profiles.ImportManyAsync(document.Profiles, log).ConfigureAwait(false);
        if (document.Playtime is not null) await playtime.MergeAsync(document.Playtime, log).ConfigureAwait(false);
        if (includeSettings && document.Settings is not null)
            ApplySettings(settingsStore.Settings, document.Settings);
        return result;
    }

    /// <summary>Applies only the settings a backup is meant to carry, whatever else the file has.</summary>
    public static void ApplySettings(AppSettings settings, JsonObject patch)
    {
        settings.CloseToTray = GetBool(patch, "closeToTray") ?? settings.CloseToTray;
        settings.StartMinimized = GetBool(patch, "startMinimized") ?? settings.StartMinimized;
        settings.LaunchAtLogin = GetBool(patch, "launchAtLogin") ?? settings.LaunchAtLogin;
        settings.Notifications = GetBool(patch, "notifications") ?? settings.Notifications;
        settings.EmergencyHotkeyEnabled = GetBool(patch, "emergencyHotkeyEnabled") ?? settings.EmergencyHotkeyEnabled;
        settings.GamepadHotkeyEnabled = GetBool(patch, "gamepadHotkeyEnabled") ?? settings.GamepadHotkeyEnabled;
        settings.OverlayHotkeyEnabled = GetBool(patch, "overlayHotkeyEnabled") ?? settings.OverlayHotkeyEnabled;
        settings.RumbleFeedback = GetBool(patch, "rumbleFeedback") ?? settings.RumbleFeedback;
        settings.CheckForUpdates = GetBool(patch, "checkForUpdates") ?? settings.CheckForUpdates;
        settings.TwoPlayers = GetBool(patch, "twoPlayers") ?? settings.TwoPlayers;
        settings.MoveWindowByDefault = GetBool(patch, "moveWindowByDefault") ?? settings.MoveWindowByDefault;
        settings.RestoreOnExit = GetBool(patch, "restoreOnExit") ?? settings.RestoreOnExit;
        settings.GameAudioToDisplay = GetBool(patch, "gameAudioToDisplay") ?? settings.GameAudioToDisplay;
        settings.BlockGameBarButton = GetBool(patch, "blockGameBarButton") ?? settings.BlockGameBarButton;
        settings.ControllerAlerts = GetBool(patch, "controllerAlerts") ?? settings.ControllerAlerts;
        settings.PadBridge = GetBool(patch, "padBridge") ?? settings.PadBridge;
        settings.ShowAllWindows = GetBool(patch, "showAllWindows") ?? settings.ShowAllWindows;
        settings.VerboseLogging = GetBool(patch, "verboseLogging") ?? settings.VerboseLogging;
        var theme = GetString(patch, "theme");
        if (theme is "dark" or "light" or "system") settings.Theme = theme;
        if (patch["defaultFeatures"] is JsonObject features)
        {
            var merged = settings.DefaultFeatures.Clone();
            foreach (var name in FeatureNames.All)
            {
                if (features.TryGetPropertyValue(name, out var value) && value is JsonValue v && v.TryGetValue<bool>(out var enabled))
                    merged.Set(name, enabled);
            }
            settings.DefaultFeatures = merged;
        }
        if (patch.TryGetPropertyValue("gamepadTuning", out var tuning) && tuning is not null)
            settings.GamepadTuning = tuning.DeepClone();
    }

    private static ProfileRecord? ParseProfile(JsonObject raw)
    {
        var id = GetString(raw, "id");
        var name = GetString(raw, "name");
        var exeName = GetString(raw, "exeName");
        if (id is null || id.Length is < 1 or > 64) return null;
        if (name is null || name.Trim().Length is < 1 or > 80) return null;
        if (exeName is null || exeName.Trim().Length is < 1 or > 260) return null;
        var exePath = raw.TryGetPropertyValue("exePath", out var pathNode) && pathNode is not null
            ? GetString(raw, "exePath")
            : null;
        if (exePath is not null && exePath.Length > 1024) return null;
        if (!TryGetNullableSlot(raw, "controllerSlot", out var controllerSlot)) return null;
        var displayId = raw.TryGetPropertyValue("displayId", out var displayNode) && displayNode is not null ? GetString(raw, "displayId") : null;
        if (displayId is not null && displayId.Length > 64) return null;
        var displayName = raw.TryGetPropertyValue("displayName", out var displayNameNode) && displayNameNode is not null ? GetString(raw, "displayName") : null;
        if (displayName is not null && displayName.Length > 120) return null;
        var moveWindow = GetBool(raw, "moveWindow");
        var restoreOnExit = GetBool(raw, "restoreOnExit");
        var autoStart = GetBool(raw, "autoStart") ?? false;
        if (moveWindow is null || restoreOnExit is null) return null;
        var features = ParseFeatures(raw["features"]);
        if (features is null) return null;
        var createdAt = GetString(raw, "createdAt");
        var updatedAt = GetString(raw, "updatedAt");
        if (createdAt is null || updatedAt is null) return null;
        var lastUsedAt = raw.TryGetPropertyValue("lastUsedAt", out var lastNode) && lastNode is not null
            ? GetString(raw, "lastUsedAt")
            : null;
        return new ProfileRecord
        {
            Id = id,
            Name = name.Trim(),
            ExeName = exeName.Trim(),
            ExePath = exePath,
            ControllerSlot = controllerSlot,
            DisplayId = displayId,
            DisplayName = displayName,
            MoveWindow = moveWindow.Value,
            RestoreOnExit = restoreOnExit.Value,
            Features = features,
            AutoStart = autoStart,
            CreatedAt = createdAt,
            UpdatedAt = updatedAt,
            LastUsedAt = lastUsedAt,
        };
    }

    private static FeatureFlags? ParseFeatures(JsonNode? node)
    {
        if (node is not JsonObject obj) return null;
        var flags = new FeatureFlags();
        foreach (var name in FeatureNames.All)
        {
            if (!obj.TryGetPropertyValue(name, out var value) || value is not JsonValue v || !v.TryGetValue<bool>(out var enabled))
                return null;
            flags.Set(name, enabled);
        }
        return flags;
    }

    private static bool ValidateSettings(JsonObject obj)
    {
        foreach (var key in SettingsKeys)
        {
            if (!obj.TryGetPropertyValue(key, out var node) || node is null) continue;
            if (key == "theme")
            {
                var theme = GetString(obj, "theme");
                if (theme is not ("dark" or "light" or "system")) return false;
            }
            else if (key == "defaultFeatures")
            {
                if (node is not JsonObject features) return false;
                foreach (var name in FeatureNames.All)
                    if (!features.TryGetPropertyValue(name, out var value) || value is not JsonValue v || !v.TryGetValue<bool>(out _))
                        return false;
            }
            else if (key == "gamepadTuning")
            {
                if (node is not JsonObject) return false;
            }
            else
            {
                if (node is not JsonValue value || !value.TryGetValue<bool>(out _)) return false;
            }
        }
        return true;
    }

    private static bool TryGetNullableSlot(JsonObject obj, string key, out int? slot)
    {
        slot = null;
        if (!obj.TryGetPropertyValue(key, out var node) || node is null) return true;
        if (!TryGetInt(obj, key, out var value)) return false;
        if (value is < 0 or > 3) return false;
        slot = value;
        return true;
    }

    private static string? GetString(JsonObject obj, string key)
    {
        if (obj.TryGetPropertyValue(key, out var node) && node is JsonValue value && value.TryGetValue<string>(out var text))
            return text;
        return null;
    }

    private static bool? GetBool(JsonObject obj, string key)
    {
        if (obj.TryGetPropertyValue(key, out var node) && node is JsonValue value && value.TryGetValue<bool>(out var result))
            return result;
        return null;
    }

    private static bool TryGetInt(JsonObject obj, string key, out int result)
    {
        result = 0;
        if (!obj.TryGetPropertyValue(key, out var node) || node is not JsonValue value) return false;
        if (value.TryGetValue<int>(out var i)) { result = i; return true; }
        if (value.TryGetValue<long>(out var l) && l is >= int.MinValue and <= int.MaxValue) { result = (int)l; return true; }
        return false;
    }

    private static bool TryGetDouble(JsonObject obj, string key, out double result)
    {
        result = 0;
        if (!obj.TryGetPropertyValue(key, out var node) || node is not JsonValue value) return false;
        return value.TryGetValue(out result) && double.IsFinite(result);
    }
}
