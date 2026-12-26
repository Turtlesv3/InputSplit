using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using InputSplit.Core;

namespace InputSplit.Tests;

internal static class StoreTests
{
    public static void Register(TestRunner runner)
    {
        runner.Add("SettingsStore defaults", Defaults);
        runner.AddAsync("SettingsStore round-trip, unknown keys and tuning", RoundTrip);
        runner.Add("SettingsStore invalid values and malformed JSON", InvalidAndCorrupt);
        runner.AddAsync("SettingsStore concurrent saves stay valid", ConcurrentSaves);
        runner.Add("ProfilesStore parsing and malformed entries", ProfilesParse);
        runner.AddAsync("ProfilesStore save, update, mark used, delete", ProfilesMutation);
        runner.AddAsync("PlaytimeStore parsing and recording", Playtime);
        runner.AddAsync("CompatHistoryStore outcomes and malformed input", CompatHistory);
        runner.Add("AppLog ring buffer, levels, verbose and file", AppLogBehavior);
    }

    private static void Defaults(TestContext t)
    {
        var dir = t.TempDir();
        var path = Path.Combine(dir, "settings.json");
        var store = new SettingsStore(path);
        var s = store.Load();
        t.Check(ReferenceEquals(s, store.Settings), "Settings returns the loaded instance");
        t.Eq(s.Theme, "dark", "default theme is dark");
        t.Eq(s.CloseToTray, true, "closeToTray defaults true");
        t.Eq(s.StartMinimized, false, "startMinimized defaults false");
        t.Eq(s.LaunchAtLogin, false, "launchAtLogin defaults false");
        t.Eq(s.Notifications, true, "notifications default true");
        t.Eq(s.CheckForUpdates, true, "checkForUpdates defaults true");
        t.Eq(s.VerboseLogging, false, "verboseLogging defaults false");
        t.Eq(s.ShowAllWindows, false, "showAllWindows defaults false");
        t.Eq(s.EmergencyHotkeyEnabled, true, "emergencyHotkeyEnabled defaults true");
        t.Eq(s.GamepadHotkeyEnabled, true, "gamepadHotkeyEnabled defaults true");
        t.Eq(s.OverlayHotkeyEnabled, true, "overlayHotkeyEnabled defaults true");
        t.Eq(s.RumbleFeedback, true, "rumbleFeedback defaults true");
        t.Eq(s.PadBridge, false, "padBridge defaults false");
        t.Eq(s.ControllerAlerts, true, "controllerAlerts defaults true");
        t.Eq(s.BlockGameBarButton, true, "blockGameBarButton defaults true");
        t.Eq(s.AntiCheatProtection, true, "antiCheatProtection defaults true");
        t.Eq(s.MoveWindowByDefault, true, "moveWindowByDefault defaults true");
        t.Eq(s.RestoreOnExit, true, "restoreOnExit defaults true");
        t.Eq(s.GameAudioToDisplay, true, "gameAudioToDisplay defaults true");
        t.Eq(s.TwoPlayers, false, "twoPlayers defaults false");
        t.Eq(s.OnboardingCompleted, false, "onboardingCompleted defaults false");
        t.Eq(s.RiskAcknowledgedAt, null, "riskAcknowledgedAt defaults null");
        t.Eq(s.LastControllerSlot, null, "lastControllerSlot defaults null");
        t.Eq(s.LastDisplayId, null, "lastDisplayId defaults null");
        t.Eq(s.GamepadTuning, null, "gamepadTuning defaults null");
        foreach (var name in FeatureNames.All)
            t.Eq(s.DefaultFeatures.Get(name), true, $"default feature {name} defaults true");
    }

    private static async Task RoundTrip(TestContext t)
    {
        var dir = t.TempDir();
        var path = Path.Combine(dir, "settings.json");
        await File.WriteAllTextAsync(path,
            """
            {
              "version": 1,
              "theme": "light",
              "closeToTray": false,
              "twoPlayers": true,
              "lastControllerSlot": 3,
              "lastDisplayId": "DISPLAY3",
              "riskAcknowledgedAt": "2026-01-02T03:04:05.000Z",
              "onboardingCompleted": true,
              "defaultFeatures": { "blockMouse": false, "blockKeyboard": true },
              "unknownKey": { "a": 1, "nested": [true, "x"] },
              "gamepadTuning": { "leftDeadzone": 7, "remap": { "a": "b" } }
            }
            """);
        var store = new SettingsStore(path);
        var loaded = store.Load();
        t.Eq(loaded.Theme, "light", "theme loaded");
        t.Eq(loaded.CloseToTray, false, "closeToTray loaded");
        t.Eq(loaded.TwoPlayers, true, "twoPlayers loaded");
        t.Eq(loaded.LastControllerSlot, 3, "lastControllerSlot loaded");
        t.Eq(loaded.LastDisplayId, "DISPLAY3", "lastDisplayId loaded");
        t.Eq(loaded.RiskAcknowledgedAt, "2026-01-02T03:04:05.000Z", "riskAcknowledgedAt loaded");
        t.Eq(loaded.OnboardingCompleted, true, "onboardingCompleted loaded");
        t.Eq(loaded.DefaultFeatures.BlockMouse, false, "defaultFeatures.blockMouse=false loaded");
        t.Eq(loaded.DefaultFeatures.BlockKeyboard, true, "defaultFeatures.blockKeyboard=true loaded");
        t.Eq(loaded.DefaultFeatures.CursorGuard, true, "missing default feature stays true");
        t.Check(loaded.Raw["unknownKey"] is JsonObject, "unknown key kept in Raw");
        t.Check(loaded.GamepadTuning is JsonObject tuning && tuning["leftDeadzone"]!.GetValue<int>() == 7,
            "gamepadTuning node loaded");

        loaded.Theme = "system";
        loaded.CloseToTray = true;
        loaded.TwoPlayers = false;
        loaded.VerboseLogging = true;
        loaded.ShowAllWindows = true;
        loaded.StartMinimized = true;
        loaded.LaunchAtLogin = true;
        loaded.LastControllerSlot = 2;
        loaded.LastDisplayId = "DISPLAY2";
        loaded.DefaultFeatures.BlockMouse = false;
        loaded.DefaultFeatures.XInputSlotLock = false;
        await store.SaveAsync();

        var rawText = await File.ReadAllTextAsync(path);
        using (var doc = JsonDocument.Parse(rawText))
        {
            var root = doc.RootElement;
            t.Eq(root.GetProperty("version").GetInt32(), 1, "version written");
            t.Eq(root.GetProperty("theme").GetString(), "system", "theme written");
            t.Eq(root.GetProperty("twoPlayers").GetBoolean(), false, "twoPlayers written");
            t.Eq(root.GetProperty("verboseLogging").GetBoolean(), true, "verboseLogging written");
            t.Eq(root.GetProperty("lastControllerSlot").GetInt32(), 2, "lastControllerSlot written");
            t.Check(root.TryGetProperty("unknownKey", out var unknown) && unknown.GetProperty("a").GetInt32() == 1,
                "unknown keys survive save");
            t.Eq(root.GetProperty("gamepadTuning").GetProperty("leftDeadzone").GetInt32(), 7,
                "gamepadTuning survives save");
            t.Eq(root.GetProperty("gamepadTuning").GetProperty("remap").GetProperty("a").GetString(), "b",
                "nested gamepadTuning survives save");
            t.Eq(root.GetProperty("defaultFeatures").GetProperty("xinputSlotLock").GetBoolean(), false,
                "defaultFeatures serialized camelCase");
        }

        var reread = new SettingsStore(path).Load();
        t.Eq(reread.Theme, "system", "theme persists");
        t.Eq(reread.CloseToTray, true, "typed mutation closeToTray persists");
        t.Eq(reread.TwoPlayers, false, "twoPlayers persists");
        t.Eq(reread.VerboseLogging, true, "verboseLogging persists");
        t.Eq(reread.ShowAllWindows, true, "showAllWindows persists");
        t.Eq(reread.LaunchAtLogin, true, "launchAtLogin persists");
        t.Eq(reread.LastControllerSlot, 2, "lastControllerSlot persists");
        t.Eq(reread.LastDisplayId, "DISPLAY2", "lastDisplayId persists");
        t.Eq(reread.RiskAcknowledgedAt, "2026-01-02T03:04:05.000Z", "riskAcknowledgedAt persists");
        t.Eq(reread.DefaultFeatures.BlockMouse, false, "blockMouse persists false");
        t.Eq(reread.DefaultFeatures.XInputSlotLock, false, "xinputSlotLock persists false");
        t.Eq(reread.DefaultFeatures.ActivationShield, true, "untouched feature stays true");
        t.Check(reread.Raw["unknownKey"] is JsonObject, "unknownKey survives reload");

        // Save the loaded instance through its own store to verify null fields persist as null.
        var store2 = new SettingsStore(path);
        var reloaded2 = store2.Load();
        reloaded2.LastControllerSlot = null;
        reloaded2.LastDisplayId = null;
        reloaded2.GamepadTuning = null;
        await store2.SaveAsync();
        var third = new SettingsStore(path).Load();
        t.Eq(third.LastControllerSlot, null, "null controller slot round-trips");
        t.Eq(third.LastDisplayId, null, "null display id round-trips");
        t.Check(third.GamepadTuning is JsonObject gt && gt["leftDeadzone"]!.GetValue<int>() == 7,
            "clearing GamepadTuning on the model does not wipe the raw node");
    }

    private static void InvalidAndCorrupt(TestContext t)
    {
        var dir = t.TempDir();
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path,
            """
            {
              "theme": "neon",
              "closeToTray": "yes",
              "lastControllerSlot": 9,
              "lastDisplayId": 42,
              "defaultFeatures": { "blockMouse": false, "blockKeyboard": "no" },
              "gamepadTuning": "not-an-object"
            }
            """);
        var log = new AppLog(null);
        var loaded = new SettingsStore(path, log).Load();
        t.Eq(loaded.Theme, "dark", "invalid theme falls back to dark");
        t.Eq(loaded.CloseToTray, true, "non-boolean closeToTray falls back to default");
        t.Eq(loaded.LastControllerSlot, null, "out-of-range controller slot becomes null");
        t.Eq(loaded.LastDisplayId, null, "non-string display id becomes null");
        t.Eq(loaded.DefaultFeatures.BlockMouse, false, "valid feature bool kept");
        t.Eq(loaded.DefaultFeatures.BlockKeyboard, true, "invalid feature bool falls back to true");
        t.Eq(loaded.GamepadTuning?.GetValue<string>(), "not-an-object", "non-object tuning kept raw");

        var bad = Path.Combine(dir, "bad.json");
        File.WriteAllText(bad, "{ this is not json");
        var badStore = new SettingsStore(bad, log);
        var defaults = badStore.Load();
        t.Eq(defaults.Theme, "dark", "malformed JSON falls back to defaults");
        t.Check(!File.Exists(bad), "malformed settings file is moved aside");
        t.Check(Directory.GetFiles(dir, "bad.json.corrupt-*").Length == 1, "corrupt backup created");
        t.Check(log.All().Any(e => e.Level == "warn" && e.Message.Contains("settings.json")),
            "corrupt settings logged as warning");

        var invalidChoice = Path.Combine(dir, "choice.json");
        File.WriteAllText(invalidChoice, """{ "theme": "Light", "lastControllerSlot": -1 }""");
        var choice = new SettingsStore(invalidChoice).Load();
        t.Eq(choice.Theme, "dark", "theme choice is case-sensitive");
        t.Eq(choice.LastControllerSlot, null, "negative controller slot rejected");

        var arrayRoot = Path.Combine(dir, "array.json");
        File.WriteAllText(arrayRoot, "[1, 2, 3]");
        var arrayStore = new SettingsStore(arrayRoot, log);
        t.Eq(arrayStore.Load().Theme, "dark", "non-object settings root falls back to defaults");
        t.Check(!File.Exists(arrayRoot) && Directory.GetFiles(dir, "array.json.corrupt-*").Length == 1,
            "non-object settings root is quarantined");

        var locked = Path.Combine(dir, "locked.json");
        File.WriteAllText(locked, """{ "theme": "light" }""");
        using (var hold = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var lockedStore = new SettingsStore(locked, log);
            t.Eq(lockedStore.Load().Theme, "dark", "unreadable settings file falls back to defaults");
            t.Check(File.Exists(locked) && Directory.GetFiles(dir, "locked.json.corrupt-*").Length == 0,
                "sharing failure does not quarantine the settings file");
        }
        t.Eq(new SettingsStore(locked).Load().Theme, "light", "locked settings file is intact once readable");
    }

    private static async Task ConcurrentSaves(TestContext t)
    {
        var dir = t.TempDir();
        var path = Path.Combine(dir, "settings.json");
        var store = new SettingsStore(path);
        store.Load();
        store.Settings.TwoPlayers = true;
        store.Settings.Theme = "light";
        var changed = 0;
        store.Changed += _ => Interlocked.Increment(ref changed);
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => store.SaveAsync()));
        t.Check(File.Exists(path), "settings file written");
        t.Check(!File.Exists(path + ".tmp"), "temp file moved away");
        var reread = new SettingsStore(path).Load();
        t.Eq(reread.TwoPlayers, true, "concurrent saves keep typed fields");
        t.Eq(reread.Theme, "light", "concurrent saves keep theme");
        t.Eq(changed, 6, "Changed raised once per save");
    }

    private static void ProfilesParse(TestContext t)
    {
        var dir = t.TempDir();
        var path = Path.Combine(dir, "profiles.json");
        File.WriteAllText(path,
            """
            {
              "version": 1,
              "profiles": [
                42,
                { "id": "p1", "name": "Game One", "exeName": "GameOne.exe", "exePath": "C:\\Games\\GameOne.exe",
                  "controllerSlot": 1, "displayId": "D1", "displayName": "Monitor", "moveWindow": false,
                  "restoreOnExit": false, "autoStart": true, "createdAt": "2026-01-01T00:00:00.000Z",
                  "features": { "blockMouse": false, "cursorGuard": false } },
                { "name": "No Id", "exeName": "NoId.exe" },
                { "id": "p2", "name": "No Exe" },
                { "id": null, "exeName": "NullId.exe" },
                { "id": "p3", "exeName": null },
                { "id": "p4", "name": null, "exeName": "NullName.exe" }
              ]
            }
            """);
        var log = new AppLog(null);
        var store = new ProfilesStore(path, log);
        var profiles = store.Load();
        t.Eq(profiles.Count, 2, "invalid profile entries are skipped individually");
        var p1 = store.Find("p1");
        t.Check(p1 is not null, "valid profile found by id");
        t.Eq(p1?.Name, "Game One", "profile name parsed");
        t.Eq(p1?.ExeName, "GameOne.exe", "profile exe parsed");
        t.Eq(p1?.ExePath, @"C:\Games\GameOne.exe", "profile exePath parsed");
        t.Eq(p1?.ControllerSlot, 1, "profile controllerSlot parsed");
        t.Eq(p1?.DisplayName, "Monitor", "profile displayName parsed");
        t.Eq(p1?.MoveWindow, false, "profile moveWindow parsed");
        t.Eq(p1?.RestoreOnExit, false, "profile restoreOnExit parsed");
        t.Eq(p1?.AutoStart, true, "profile autoStart parsed");
        t.Eq(p1?.Features.BlockMouse, false, "profile feature blockMouse parsed");
        t.Eq(p1?.Features.CursorGuard, false, "profile feature cursorGuard parsed");
        t.Eq(p1?.Features.ActivationShield, true, "missing profile feature defaults true");
        t.Check(ReferenceEquals(store.FindByExe("gameone.EXE"), p1), "FindByExe is case-insensitive");
        t.Eq(store.FindByExe("missing.exe"), null, "FindByExe returns null for unknown exe");
        t.Eq(store.Find("nope"), null, "Find returns null for unknown id");
        var p4 = store.Find("p4");
        t.Eq(p4?.Name, "", "null profile name normalized to empty");
        t.Check(p4?.Features is not null, "missing/null features object is repaired");
        t.Check(log.All().Count == 0, "skipped profile entries do not log warnings");

        var bad = Path.Combine(dir, "bad-profiles.json");
        File.WriteAllText(bad, "{");
        var badLog = new AppLog(null);
        t.Eq(new ProfilesStore(bad, badLog).Load().Count, 0, "malformed profiles.json loads empty");
        t.Check(!File.Exists(bad) && Directory.GetFiles(dir, "bad-profiles.json.corrupt-*").Length == 1,
            "malformed profiles.json is quarantined");
        t.Check(badLog.All().Any(e => e.Level == "warn" && e.Message.Contains("profiles.json")),
            "malformed profiles.json logs a warning");
        var wrongShape = Path.Combine(dir, "wrong.json");
        File.WriteAllText(wrongShape, """{ "profiles": { "a": 1 } }""");
        t.Eq(new ProfilesStore(wrongShape).Load().Count, 0, "object instead of array loads empty");
        t.Check(!File.Exists(wrongShape) && Directory.GetFiles(dir, "wrong.json.corrupt-*").Length == 1,
            "wrong-shaped profiles.json is quarantined");
        var arrayProfiles = Path.Combine(dir, "array-profiles.json");
        File.WriteAllText(arrayProfiles, "[1, 2]");
        t.Eq(new ProfilesStore(arrayProfiles).Load().Count, 0, "non-object profiles root loads empty");
        t.Check(!File.Exists(arrayProfiles), "non-object profiles root is quarantined");
        var lockedProfiles = Path.Combine(dir, "locked-profiles.json");
        File.WriteAllText(lockedProfiles, """{ "profiles": [] }""");
        using (var hold = new FileStream(lockedProfiles, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            t.Eq(new ProfilesStore(lockedProfiles, log).Load().Count, 0, "unreadable profiles.json loads empty");
            t.Check(File.Exists(lockedProfiles) && Directory.GetFiles(dir, "locked-profiles.json.corrupt-*").Length == 0,
                "profiles sharing failure does not quarantine");
        }
    }

    private static async Task ProfilesMutation(TestContext t)
    {
        var dir = t.TempDir();
        var path = Path.Combine(dir, "sub", "profiles.json");
        var store = new ProfilesStore(path);
        var changed = 0;
        store.Changed += () => changed++;
        t.Eq(store.Load().Count, 0, "missing profiles file loads empty");

        var saved = await store.SaveAsync(new ProfileRecord
        {
            Name = "Test Game",
            ExeName = "Test.exe",
            Features = new FeatureFlags { BlockMouse = false, ActivationShield = false },
        });
        t.Check(saved.Id.Length > 0, "new profile gets an id");
        t.Check(!string.IsNullOrEmpty(saved.CreatedAt) && !string.IsNullOrEmpty(saved.UpdatedAt), "timestamps set");
        t.Eq(saved.LastUsedAt, null, "new profile has no lastUsedAt");
        t.Eq(saved.Features.BlockMouse, false, "saved profile keeps feature flags");
        t.Eq(changed, 1, "Changed raised on save");
        t.Check(File.Exists(path), "profiles file created");
        var onDisk = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
        t.Eq(onDisk["version"]!.GetValue<int>(), 1, "profiles file version 1");
        t.Eq(onDisk["profiles"]!.AsArray().Count, 1, "profiles file has one entry");

        await Task.Delay(20);
        var updated = await store.SaveAsync(new ProfileRecord
        {
            Id = saved.Id,
            Name = "Renamed",
            ExeName = "Test.exe",
            AutoStart = true,
        });
        t.Eq(updated.Id, saved.Id, "update keeps id");
        t.Eq(updated.Name, "Renamed", "update changes name");
        t.Eq(updated.CreatedAt, saved.CreatedAt, "update keeps createdAt");
        t.Eq(store.Profiles.Count, 1, "update does not duplicate");
        t.Check(string.CompareOrdinal(updated.UpdatedAt, saved.UpdatedAt) >= 0, "update refreshes updatedAt");
        t.Eq(store.Profiles[0].AutoStart, true, "updated autoStart applied");

        await store.MarkUsedAsync(saved.Id);
        t.Check(!string.IsNullOrEmpty(store.Find(saved.Id)?.LastUsedAt), "MarkUsed sets lastUsedAt");
        await Task.Delay(20);
        var updatedAgain = await store.SaveAsync(new ProfileRecord { Id = saved.Id, Name = "Third", ExeName = "Test.exe" });
        t.Eq(updatedAgain.LastUsedAt, store.Find(saved.Id)?.LastUsedAt, "update preserves lastUsedAt");

        var reloaded = new ProfilesStore(path);
        reloaded.Load();
        t.Eq(reloaded.Profiles.Count, 1, "saved profile reloads");
        t.Eq(reloaded.Profiles[0].Name, "Third", "reloaded profile has latest values");

        t.Check(await store.DeleteAsync("missing-id") == false, "deleting unknown id returns false");
        t.Check(await store.DeleteAsync(saved.Id), "deleting existing id returns true");
        t.Eq(store.Profiles.Count, 0, "profile removed from memory");
        var reloadedEmpty = new ProfilesStore(path);
        t.Eq(reloadedEmpty.Load().Count, 0, "deletion persisted");
        t.Check(!File.Exists(path + ".tmp"), "profiles temp file cleaned up");
        t.Eq(changed, 5, "Changed raised for save, update, mark used, and delete");
    }

    private static async Task Playtime(TestContext t)
    {
        var dir = t.TempDir();
        var path = Path.Combine(dir, "playtime.json");
        var store = new PlaytimeStore(path);
        store.Load();
        t.Eq(store.Games.Count, 0, "missing playtime file is empty");

        File.WriteAllText(path,
            """
            { "version": 1, "games": {
                "GameOne.EXE": { "totalMs": 5000, "sessions": 2, "lastPlayedAt": "2026-01-01T00:00:00.000Z" },
                "NullRecord.exe": null
            } }
            """);
        var loaded = new PlaytimeStore(path);
        loaded.Load();
        t.Eq(loaded.Games.Count, 1, "null playtime records skipped");
        var rec = loaded.Get("gameone.exe");
        t.Eq(rec?.TotalMs, 5000L, "playtime totalMs parsed case-insensitively");
        t.Eq(rec?.Sessions, 2, "playtime sessions parsed");
        t.Eq(rec?.LastPlayedAt, "2026-01-01T00:00:00.000Z", "playtime lastPlayedAt parsed");
        t.Eq(loaded.Get("GAMEONE.EXE")?.TotalMs, 5000L, "Get is case-insensitive");
        t.Eq(loaded.Get("unknown.exe"), null, "unknown game returns null");

        var changed = 0;
        loaded.Changed += () => changed++;
        await loaded.RecordSessionAsync("GameOne.exe", 9_999);
        t.Eq(loaded.Get("gameone.exe")?.TotalMs, 5000L, "sessions under 10s are ignored");
        await loaded.RecordSessionAsync("GameOne.exe", 12_000);
        rec = loaded.Get("gameone.exe");
        t.Eq(rec?.TotalMs, 17_000L, "record adds duration");
        t.Eq(rec?.Sessions, 3, "record increments sessions");
        t.Check(!string.IsNullOrEmpty(rec?.LastPlayedAt) && rec?.LastPlayedAt != "2026-01-01T00:00:00.000Z",
            "record refreshes lastPlayedAt");
        t.Eq(changed, 1, "Changed raised after record");

        await loaded.RecordSessionAsync("Short.exe", 999);
        t.Eq(loaded.Get("short.exe"), null, "sessions shorter than 10s are ignored");
        await loaded.RecordSessionAsync("   ", 12_000);
        t.Eq(loaded.Games.Count, 1, "blank exe names are ignored");
        await loaded.RecordSessionAsync("NEWGAME.EXE", 12_500);
        var added = loaded.Get("newgame.exe");
        t.Eq(added?.TotalMs, 12_500L, "new game record created");
        t.Eq(added?.Sessions, 1, "new game session count 1");
        t.Check(!string.IsNullOrEmpty(added?.LastPlayedAt), "new record has lastPlayedAt");
        t.Eq(changed, 2, "ignored records do not raise Changed");

        var reread = new PlaytimeStore(path);
        reread.Load();
        t.Eq(reread.Get("gameone.exe")?.TotalMs, 17_000L, "playtime persisted");
        t.Eq(reread.Get("newgame.exe")?.Sessions, 1, "new game persisted");
        var keys = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject()["games"]!.AsObject();
        t.Check(keys.ContainsKey("gameone.exe") && !keys.ContainsKey("GameOne.EXE"), "playtime keys stored lower-case");
        t.Check(Directory.GetFiles(dir, "*.tmp").Length == 0, "no playtime temp files left behind");

        var bad = Path.Combine(dir, "bad-playtime.json");
        File.WriteAllText(bad, "{ nope");
        var badStore = new PlaytimeStore(bad, new AppLog(null));
        badStore.Load();
        t.Eq(badStore.Games.Count, 0, "malformed playtime loads empty");
        t.Check(!File.Exists(bad) && Directory.GetFiles(dir, "bad-playtime.json.corrupt-*").Length == 1,
            "malformed playtime is quarantined");
        var wrong = Path.Combine(dir, "wrong-playtime.json");
        File.WriteAllText(wrong, """{ "games": [1,2,3] }""");
        var wrongStore = new PlaytimeStore(wrong);
        wrongStore.Load();
        t.Eq(wrongStore.Games.Count, 0, "wrong-shaped playtime loads empty");
        t.Check(!File.Exists(wrong) && Directory.GetFiles(dir, "wrong-playtime.json.corrupt-*").Length == 1,
            "wrong-shaped playtime is quarantined");
        var locked = Path.Combine(dir, "locked-playtime.json");
        File.WriteAllText(locked, """{ "version": 1, "games": {} }""");
        using (var hold = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var lockedStore = new PlaytimeStore(locked, new AppLog(null));
            lockedStore.Load();
            t.Eq(lockedStore.Games.Count, 0, "unreadable playtime loads empty");
            t.Check(File.Exists(locked), "playtime sharing failure does not quarantine");
        }
    }

    private static async Task CompatHistory(TestContext t)
    {
        var dir = t.TempDir();
        var path = Path.Combine(dir, "compat-history.json");
        var store = new CompatHistoryStore(path);
        store.Load();
        t.Eq(store.Games.Count, 0, "missing compat-history is empty");
        t.Eq(store.Get("game.exe"), null, "unknown game has no compat record");

        var changed = 0;
        store.Changed += () => changed++;
        await store.RecordAsync("Game.exe", "works");
        t.Eq(store.Get("game.exe")?.Outcome, "works", "works recorded");
        t.Check(!string.IsNullOrEmpty(store.Get("game.exe")?.At), "timestamp recorded");
        await Task.Delay(15);
        await store.RecordAsync("GAME.EXE", "limited");
        t.Eq(store.Games.Count, 1, "compat keys are case-insensitive");
        t.Eq(store.Get("game.exe")?.Outcome, "limited", "outcome updated");
        await store.RecordAsync("game.exe", "banana");
        t.Eq(store.Get("game.exe")?.Outcome, "works", "unknown outcome coerced to works");
        await store.RecordAsync("Other.exe", "failed");
        t.Eq(store.Get("other.exe")?.Outcome, "failed", "failed outcome recorded");
        await store.RecordAsync("", "works");
        t.Eq(store.Games.Count, 2, "blank exe name ignored");
        t.Eq(changed, 4, "Changed raised for each accepted record");

        var reread = new CompatHistoryStore(path);
        reread.Load();
        t.Eq(reread.Games.Count, 2, "compat history persisted");
        t.Eq(reread.Get("other.exe")?.Outcome, "failed", "persisted outcome");
        var root = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
        t.Eq(root["version"]!.GetValue<int>(), 1, "compat file version 1");

        var bad = Path.Combine(dir, "bad-compat.json");
        File.WriteAllText(bad, "[broken");
        var badStore = new CompatHistoryStore(bad, new AppLog(null));
        badStore.Load();
        t.Eq(badStore.Games.Count, 0, "malformed compat history loads empty");
        t.Check(!File.Exists(bad) && Directory.GetFiles(dir, "bad-compat.json.corrupt-*").Length == 1,
            "malformed compat history is quarantined");
        var wrong = Path.Combine(dir, "wrong-compat.json");
        File.WriteAllText(wrong, """{ "games": "nope" }""");
        var wrongStore = new CompatHistoryStore(wrong);
        wrongStore.Load();
        t.Eq(wrongStore.Games.Count, 0, "wrong-shaped compat history loads empty");
        t.Check(!File.Exists(wrong) && Directory.GetFiles(dir, "wrong-compat.json.corrupt-*").Length == 1,
            "wrong-shaped compat history is quarantined");
        var locked = Path.Combine(dir, "locked-compat.json");
        File.WriteAllText(locked, """{ "version": 1, "games": {} }""");
        using (var hold = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var lockedStore = new CompatHistoryStore(locked, new AppLog(null));
            lockedStore.Load();
            t.Eq(lockedStore.Games.Count, 0, "unreadable compat history loads empty");
            t.Check(File.Exists(locked), "compat sharing failure does not quarantine");
        }
    }

    private static void AppLogBehavior(TestContext t)
    {
        var dir = Path.Combine(t.TempDir(), "logs");
        var log = new AppLog(dir);
        var events = new List<LogEntry>();
        log.EntryAdded += entry => events.Add(entry);
        log.Debug("dropped");
        t.Eq(log.All().Count, 0, "debug dropped when verbose off");
        log.Info("hello");
        log.Warn("careful");
        log.Error("broken");
        log.Log("warning", "somewhere", "normalized");
        log.Log("DEBUG", "helper", "secret");
        log.Verbose = true;
        log.Debug("kept");
        log.Log("debug", "hook", "hook debug");
        t.Eq(log.All().Count, 6, "verbose debug entries kept after enabling");
        t.Eq(events.Count, 6, "EntryAdded raised for stored entries only");
        t.Eq(log.All()[0].Level, "info", "info level kept");
        t.Eq(log.All()[1].Level, "warn", "warn level kept");
        t.Eq(log.All()[2].Level, "error", "error level kept");
        t.Eq(log.All()[3].Level, "warn", "warning normalized to warn");
        t.Eq(log.All()[3].Source, "app", "unknown source normalized to app");
        t.Eq(log.All()[4].Source, "app", "debug source normalized to app");
        t.Eq(log.All()[4].Level, "debug", "debug level stored when verbose");
        t.Check(log.All().Any(e => e.Message == "kept" && e.Source == "app"), "debug entry stored when verbose");
        t.Check(log.All().Any(e => e.Message == "hook debug" && e.Source == "hook" && e.Level == "debug"), "hook source kept");
        var file = Path.Combine(dir, "inputsplit.log");
        t.Check(File.Exists(file), "log file created");
        string text;
        using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var reader = new StreamReader(stream, Encoding.UTF8))
            text = reader.ReadToEnd();
        t.Check(text.Contains("hello") && text.Contains("hook debug"), "log file receives entries");
        log.Close();
        log.Info("after close");
        t.Eq(log.All()[^1].Message, "after close", "logging after Close keeps working in memory");
        log.Close();

        var ring = new AppLog(null);
        for (var i = 0; i < 1005; i++) ring.Warn($"m{i}");
        var all = ring.All();
        t.Eq(all.Count, 1000, "ring buffer caps at 1000 entries");
        t.Eq(all[0].Message, "m5", "oldest entries dropped");
        t.Eq(all[^1].Message, "m1004", "newest entry kept");

        var throwing = new AppLog(null);
        throwing.EntryAdded += _ => throw new InvalidOperationException("handler blew up");
        throwing.Info("still stored");
        t.Eq(throwing.All().Count, 1, "throwing EntryAdded handler does not break logging");
    }
}
