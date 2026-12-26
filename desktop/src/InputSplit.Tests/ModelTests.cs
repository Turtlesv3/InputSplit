using System.Text.Json;
using System.Text.Json.Nodes;
using InputSplit.Core;

namespace InputSplit.Tests;

internal static class ModelTests
{
    public static void Register(TestRunner runner)
    {
        runner.Add("HelperProtocol JSON shapes and feature flags", ProtocolModel);
        runner.Add("SessionEvaluator feature states and limitations", SessionEvaluatorTests);
        runner.Add("CompatCatalog lookups and badge text", CompatCatalogTests);
        runner.Add("FrameStats readout and overlay text", FrameStatsTests);
        runner.Add("Tuning FromJson validation and round-trip", TuningParsing);
        runner.Add("Tuning helper payload and JS rounding parity", TuningPayload);
        runner.Add("Tuning helpers: slots, stick, key names, WASD preset", TuningHelpers);
        runner.Add("LibraryScanner steam and epic fixtures", LibraryScannerFixtures);
        runner.Add("LibraryScanner PickExecutable heuristics", LibraryScannerPickExecutable);
        runner.Add("NativePaths helper override and version", NativePathsTests);
    }

    private static void ProtocolModel(TestContext t)
    {
        var request = new HelperRequest { Id = 9, Method = "startIsolation", Params = new { pid = 42 } };
        using (var doc = JsonDocument.Parse(JsonSerializer.Serialize(request, JsonDefaults.Options)))
        {
            t.Eq(doc.RootElement.GetProperty("id").GetInt64(), 9L, "HelperRequest id serialized");
            t.Eq(doc.RootElement.GetProperty("method").GetString(), "startIsolation", "HelperRequest method serialized");
            t.Eq(doc.RootElement.GetProperty("params").GetProperty("pid").GetInt32(), 42, "params serialized camelCase");
        }

        var status = JsonSerializer.Deserialize<SessionStatus>(
            """
            { "sessionId": 7, "pid": 123, "architectureBits": 64, "requested": ["activationShield"],
              "active": ["activationShield"], "failed": [], "detectedApis": ["directInput8"],
              "gameWindow": 99, "subclassedWindows": 2, "xinputSlot": 1,
              "counters": { "xinputReads": 4, "directInputReads": 3, "rawGamepadReads": 2, "blockedKeyboard": 1 },
              "frameStats": { "enabled": true, "timeUs": 100, "frames": 20, "apis": ["d3d11"] },
              "updatedAt": 1234, "extraUnknown": true }
            """, JsonDefaults.Options);
        t.Check(status is not null, "SessionStatus deserializes");
        t.Eq(status!.SessionId, 7L, "SessionStatus.sessionId");
        t.Eq(status.Pid, 123, "SessionStatus.pid");
        t.Eq(status.Requested.Count, 1, "SessionStatus.requested");
        t.Eq(status.DetectedApis[0], "directInput8", "SessionStatus.detectedApis");
        t.Eq(status.XinputSlot, 1, "SessionStatus.xinputSlot");
        t.Eq(status.Counters.XinputReads, 4L, "SessionStatus.counters.xinputReads");
        t.Eq(status.Counters.BlockedKeyboard, 1L, "SessionStatus.counters.blockedKeyboard");
        t.Eq(status.FrameStats?.Enabled, true, "SessionStatus.frameStats.enabled");
        t.Eq(status.FrameStats?.Apis[0], "d3d11", "SessionStatus.frameStats.apis");

        var caseInsensitive = JsonSerializer.Deserialize<SessionStatus>("""{ "SESSIONID": 5, "PID": 8 }""", JsonDefaults.Options);
        t.Eq(caseInsensitive?.SessionId, 5L, "JsonDefaults is case-insensitive (sessionId)");
        t.Eq(caseInsensitive?.Pid, 8, "JsonDefaults is case-insensitive (pid)");
        t.Check(caseInsensitive?.Counters is not null, "missing counters keeps default instance");

        var window = JsonSerializer.Deserialize<WindowInfo>(
            """
            { "hwnd": 77, "title": "Game", "className": "UnityWndClass", "pid": 5, "exeName": "game.exe",
              "architecture": "x64", "accessible": true, "elevated": false, "isMinimized": false,
              "isForeground": true, "rect": { "x": 1, "y": 2, "width": 3, "height": 4 },
              "monitor": "DISPLAY1", "gameScore": 50, "isLikelyGame": true, "hints": ["unity"] }
            """, JsonDefaults.Options);
        t.Check(window is not null, "WindowInfo deserializes");
        t.Eq(window!.Hwnd, 77L, "WindowInfo.hwnd");
        t.Eq(window.Rect.Width, 3, "WindowInfo.rect.width");
        t.Eq(window.Hints.Count, 1, "WindowInfo.hints");

        var ended = JsonSerializer.Deserialize<SessionEnded>("""{ "sessionId": 3, "pid": 1, "reason": "hookDisconnected", "message": "pipe" }""", JsonDefaults.Options);
        t.Eq(ended?.Reason, "hookDisconnected", "SessionEnded.reason");
        t.Eq(ended?.Message, "pipe", "SessionEnded.message");

        t.Eq(FeatureNames.All.Length, 7, "seven features");
        t.Eq(FeatureNames.All.Distinct().Count(), 7, "feature names distinct");
        t.Check(FeatureNames.All.SequenceEqual(
            ["activationShield", "focusSpoof", "xinputBackground", "xinputSlotLock", "blockKeyboard", "blockMouse", "cursorGuard"]),
            "feature names match the Electron order");

        var flags = new FeatureFlags();
        t.Eq(flags.ToDictionary().Count, 7, "feature dictionary has 7 entries");
        foreach (var name in FeatureNames.All)
        {
            t.Eq(flags.Get(name), true, $"feature {name} defaults true");
            flags.Set(name, false);
            t.Eq(flags.Get(name), false, $"feature {name} can be cleared");
            t.Eq(flags.ToDictionary()[name], false, $"feature dictionary reflects {name}");
        }
        flags.Set("notAFeature", true);
        t.Eq(flags.Get("notAFeature"), false, "unknown feature Get returns false");
        var clone = flags.Clone();
        clone.ActivationShield = true;
        t.Eq(flags.ActivationShield, false, "Clone is independent");

        t.Eq(SessionEndReasons.Stopped, "stopped", "SessionEndReasons.stopped");
        t.Eq(SessionEndReasons.ProcessExited, "processExited", "SessionEndReasons.processExited");
        t.Eq(SessionEndReasons.HookDisconnected, "hookDisconnected", "SessionEndReasons.hookDisconnected");
        t.Eq(SessionEndReasons.EmergencyStop, "emergencyStop", "SessionEndReasons.emergencyStop");
        t.Eq(SessionEndReasons.HelperShutdown, "helperShutdown", "SessionEndReasons.helperShutdown");
        t.Eq(SessionEndReasons.HelperCrashed, "helperCrashed", "SessionEndReasons.helperCrashed");
        t.Eq(SessionEndReasons.Error, "error", "SessionEndReasons.error");
        t.Eq(BackendStatus.Starting, "starting", "BackendStatus.starting");
        t.Eq(BackendStatus.Restarting, "restarting", "BackendStatus.restarting");
        t.Eq(BackendStatus.Crashed, "crashed", "BackendStatus.crashed");
        t.Eq(BackendStatus.Unavailable, "unavailable", "BackendStatus.unavailable");
        t.Eq(BackendState.Initial.Status, BackendStatus.Starting, "BackendState.Initial is starting");
        t.Eq(BackendState.Initial.Reason, null, "BackendState.Initial has no reason");
        t.Eq(SessionSnapshot.Idle.Phase, IsolationPhase.Idle, "Idle snapshot phase");
        t.Eq(SessionSnapshot.Idle.IsLive, false, "Idle snapshot not live");
        t.Eq(SessionSnapshot.Idle.IsBusy, false, "Idle snapshot not busy");
        t.Eq(SessionSnapshot.Idle.Features.Count, 0, "Idle snapshot no features");
    }

    private static void SessionEvaluatorTests(TestContext t)
    {
        t.Eq(SessionEvaluator.ControllerReads(null), 0L, "null counters read 0");
        t.Eq(SessionEvaluator.ControllerReads(new SessionCounters { XinputReads = 2, DirectInputReads = 3, RawGamepadReads = 4, BlockedKeyboard = 9 }), 9L,
            "controller reads sum XInput, DirectInput and Raw Input");
        t.Eq(SessionEvaluator.XInputGraceMs, 6000, "grace period 6000 ms");

        var started = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var status = new SessionStatus
        {
            Requested = [FeatureNames.ActivationShield, FeatureNames.XInputBackground, FeatureNames.XInputSlotLock, FeatureNames.BlockMouse],
            Active = [FeatureNames.ActivationShield, FeatureNames.XInputSlotLock, FeatureNames.BlockMouse, FeatureNames.XInputBackground],
            Failed = [],
            SubclassedWindows = 1,
            Counters = new SessionCounters(),
        };
        var reports = SessionEvaluator.Evaluate(status, started, started.AddMilliseconds(100));
        t.Eq(reports.Count, 7, "evaluates all seven features");
        t.Eq(reports.First(r => r.Name == FeatureNames.ActivationShield).State, "active", "active requested feature is active");
        t.Eq(reports.First(r => r.Name == FeatureNames.FocusSpoof).State, "off", "unrequested feature is off");
        var xinput = reports.First(r => r.Name == FeatureNames.XInputBackground);
        t.Eq(xinput.State, "pending", "xinputBackground pending before first controller read");
        t.Eq(xinput.Reason, "waitingForReads", "pending reason waitingForReads");

        var afterGrace = started.AddMilliseconds(SessionEvaluator.XInputGraceMs);
        status.DetectedApis = ["windowsGamingInput"];
        var reportsGrace = SessionEvaluator.Evaluate(status, started, afterGrace);
        var xinputGrace = reportsGrace.First(r => r.Name == FeatureNames.XInputBackground);
        t.Eq(xinputGrace.State, "unsupported", "xinputBackground unsupported after grace without reads");
        t.Eq(xinputGrace.Reason, "usesWindowsGamingInput", "unsupported reason names WGI first");
        var limits = SessionEvaluator.Limitations(status, graceOver: true);
        t.Check(limits.Contains("windowsGamingInput"), "windowsGamingInput limitation reported");

        status.DetectedApis = ["gameInput", "directInput8"];
        t.Eq(SessionEvaluator.Evaluate(status, started, afterGrace).First(r => r.Name == FeatureNames.XInputBackground).Reason,
            "usesGameInput", "gameInput beats directInput reason");
        var directLimits = SessionEvaluator.Limitations(status, graceOver: true);
        t.Check(directLimits.Contains("gameInput") && directLimits.Contains("directInput"),
            "gameInput and directInput limitations reported");
        t.Check(!SessionEvaluator.Limitations(status, graceOver: false).Contains("directInput"),
            "directInput limitation waits for grace period");
        status.DetectedApis = ["directInput8"];
        t.Eq(SessionEvaluator.Evaluate(status, started, afterGrace).First(r => r.Name == FeatureNames.XInputBackground).Reason,
            "usesDirectInput", "directInput reason");
        status.DetectedApis = [];
        t.Eq(SessionEvaluator.Evaluate(status, started, afterGrace).First(r => r.Name == FeatureNames.XInputBackground).Reason,
            "noControllerReads", "fallback reason");

        status.Counters.XinputReads = 1;
        t.Eq(SessionEvaluator.Evaluate(status, started, started).First(r => r.Name == FeatureNames.XInputBackground).State,
            "active", "xinputBackground active once reads exist");
        t.Check(!SessionEvaluator.Evaluate(status, started, started).Any(r => r.State == "unsupported"),
            "no unsupported features when reads exist");

        status.Counters.XinputReads = 0;
        status.Failed = [FeatureNames.XInputBackground];
        var failed = SessionEvaluator.Evaluate(status, started, started).First(r => r.Name == FeatureNames.XInputBackground);
        t.Eq(failed.State, "failed", "failed feature reported failed");
        t.Eq(failed.Reason, "hookFailed", "failed reason hookFailed");

        var noProtect = new SessionStatus
        {
            Requested = [FeatureNames.ActivationShield],
            Active = [FeatureNames.ActivationShield],
            SubclassedWindows = 0,
            DetectedApis = ["gameInput"],
        };
        var noProtectLimits = SessionEvaluator.Limitations(noProtect, graceOver: true);
        t.Check(noProtectLimits.Contains("noWindowProtected"), "zero subclassed windows reports noWindowProtected");
        t.Check(noProtectLimits.Contains("gameInput"), "gameInput limitation even without directInput");
        var noShield = new SessionStatus { Requested = [FeatureNames.BlockMouse], Active = [FeatureNames.BlockMouse], SubclassedWindows = 0 };
        t.Check(!SessionEvaluator.Limitations(noShield, true).Contains("noWindowProtected"),
            "noWindowProtected only when activationShield requested");
    }

    private static void CompatCatalogTests(TestContext t)
    {
        t.Eq(CompatCatalog.Lookup(null), null, "null exe has no compat entry");
        t.Eq(CompatCatalog.Lookup(""), null, "empty exe has no compat entry");
        t.Eq(CompatCatalog.Lookup("unknown.exe"), null, "unknown exe has no compat entry");
        var steam = CompatCatalog.Lookup("Steam.EXE");
        t.Eq(steam?.Kind, "launcher", "lookup is case-insensitive");
        t.Eq(steam?.AntiCheat, null, "launcher has no anti-cheat");
        var roblox = CompatCatalog.Lookup("robloxplayerbeta.exe");
        t.Eq(roblox?.Kind, "blocked", "roblox blocked");
        t.Eq(roblox?.AntiCheat, "Hyperion", "roblox anti-cheat");
        t.Eq(CompatCatalog.Lookup("cs2.exe")?.AntiCheat, "Valve Anti-Cheat (VAC)", "VAC anti-cheat");
        t.Eq(CompatCatalog.Lookup("dota2.exe")?.Kind, "blocked", "dota2 blocked");
        t.Eq(CompatCatalog.Lookup("left4dead2.exe")?.Kind, "online", "left4dead2 online");
        t.Eq(CompatCatalog.Lookup("among us.exe")?.Kind, "online", "among us online");
        t.Eq(CompatCatalog.Lookup("playnite.desktopapp.exe")?.Kind, "launcher", "playnite launcher");

        t.Eq(CompatCatalog.BadgeText("launcher"), "Launcher", "badge text launcher");
        t.Eq(CompatCatalog.BadgeText("online"), "Online", "badge text online");
        t.Eq(CompatCatalog.BadgeText("blocked"), "Protected", "badge text blocked");
        t.Eq(CompatCatalog.BadgeText("other"), "", "badge text unknown");
        t.Eq(CompatCatalog.BadgeTone("blocked"), "danger", "badge tone blocked");
        t.Eq(CompatCatalog.BadgeTone("online"), "warning", "badge tone online");
        t.Eq(CompatCatalog.BadgeTone("launcher"), "warning", "badge tone launcher");
        t.Eq(CompatCatalog.BadgeTone(null), "neutral", "badge tone null");
        t.Eq(CompatCatalog.HistoryBadgeText("works"), "Worked before", "history text works");
        t.Eq(CompatCatalog.HistoryBadgeText("limited"), "Limited before", "history text limited");
        t.Eq(CompatCatalog.HistoryBadgeText("failed"), "Failed before", "history text failed");
        t.Eq(CompatCatalog.HistoryBadgeText("nope"), "", "history text unknown");
        t.Eq(CompatCatalog.HistoryBadgeTone("works"), "success", "history tone works");
        t.Eq(CompatCatalog.HistoryBadgeTone("limited"), "info", "history tone limited");
        t.Eq(CompatCatalog.HistoryBadgeTone("failed"), "warning", "history tone failed");
        t.Eq(CompatCatalog.HistoryBadgeTone("nope"), "neutral", "history tone unknown");
    }

    private static FrameStats Sample(long timeUs, long frames, long latencySum = 0, long latencySamples = 0, long worstFrameUs = 0, long worstLatencyUs = 0, bool enabled = true, string[]? apis = null) => new()
    {
        Enabled = enabled,
        TimeUs = timeUs,
        Frames = frames,
        InputLatencySumUs = latencySum,
        InputLatencySamples = latencySamples,
        WorstFrameUs = worstFrameUs,
        WorstInputLatencyUs = worstLatencyUs,
        Apis = apis is null ? ["d3d11"] : [.. apis],
    };

    private static void FrameStatsTests(TestContext t)
    {
        t.Eq(FrameStatsMath.Readout(null, Sample(0, 0, apis: [])).State, "noRenderer", "no APIs means noRenderer");
        t.Eq(FrameStatsMath.Readout(null, Sample(0, 0)).State, "measuring", "first sample is measuring");
        t.Eq(FrameStatsMath.Readout(Sample(1000, 10, enabled: false), Sample(2000, 20)).State, "measuring",
            "previous disabled sample is measuring");
        t.Eq(FrameStatsMath.Readout(Sample(2000, 10), Sample(2000, 20)).State, "measuring", "non-increasing time is measuring");
        t.Eq(FrameStatsMath.Readout(Sample(1000, 30), Sample(2000, 20)).State, "measuring", "frame counter reset is measuring");
        t.Eq(FrameStatsMath.Readout(Sample(1000, 10, latencySamples: 5), Sample(2000, 20, latencySamples: 4)).State, "measuring",
            "latency sample reset is measuring");

        var previous = Sample(1_000_000, 100, 1_000, 10);
        var next = Sample(2_000_000, 220, 6_000, 12, 25_000, 4_000);
        var readout = FrameStatsMath.Readout(previous, next);
        t.Eq(readout.State, "ok", "valid delta is ok");
        t.Near(readout.Fps ?? -1, 120, 1e-9, "fps = frames / elapsed");
        t.Near(readout.FrameMs ?? -1, 8.333333, 1e-4, "frameMs = elapsed / frames");
        t.Near(readout.WorstFrameMs ?? -1, 25, 1e-9, "worst frame converted to ms");
        t.Near(readout.LatencyMs ?? -1, 2.5, 1e-9, "average input latency");
        t.Near(readout.WorstLatencyMs ?? -1, 4, 1e-9, "worst input latency");

        var noFrames = FrameStatsMath.Readout(Sample(1_000_000, 100), Sample(2_000_000, 100));
        t.Eq(noFrames.State, "ok", "same frame count still ok");
        t.Eq(noFrames.Fps ?? -1, 0, "zero frames gives 0 fps");
        t.Eq(noFrames.FrameMs, null, "zero frames leaves frameMs null");
        t.Eq(noFrames.WorstFrameMs, null, "zero frames leaves worstFrameMs null");
        t.Eq(noFrames.LatencyMs, null, "zero latency samples leaves latency null");
        t.Eq(noFrames.WorstLatencyMs, null, "zero latency samples leaves worst latency null");

        var halfUp = FrameStatsMath.Readout(
            Sample(0, 0),
            Sample(2_000_000, 121));
        t.Near(halfUp.Fps ?? -1, 60.5, 1e-9, "fps 60.5 computed");
        var halfOverlay = OverlayContentBuilder.Build(halfUp, null, null, 144);
        t.Eq(halfOverlay.Lines[0].Value, "61", "fps rounds halves up like JavaScript");
        t.Eq(halfOverlay.Lines[0].Tone, "bad", "60.5 fps against 144 Hz is bad");

        var content = OverlayContentBuilder.Build(readout, 2.5, 4.0, 144);
        t.Eq(content.Note, OverlayContentBuilder.NoteText, "overlay note text");
        t.Eq(content.Lines.Count, 4, "overlay has fps, frame, latency, screen rows");
        t.Eq(content.Lines[0].Label, "FPS", "fps label");
        t.Eq(content.Lines[0].Value, "120", "fps value rounded");
        t.Eq(content.Lines[0].Tone, "warn", "120 fps against 144 Hz is warn");
        t.Eq(content.Lines[1].Label, "Frame", "frame label");
        t.Eq(content.Lines[1].Value, "8.3 ms · worst 25", "frame value with worst");
        t.Eq(content.Lines[2].Label, "Input → frame", "latency label");
        t.Eq(content.Lines[2].Value, "2.5 ms · worst 4.0", "latency value with worst");
        t.Eq(content.Lines[3].Label, "Screen", "screen label");
        t.Eq(content.Lines[3].Value, "144 Hz", "screen value");

        var good = OverlayContentBuilder.Build(FrameStatsMath.Readout(Sample(0, 0), Sample(1_000_000, 140)), null, null, 144);
        t.Eq(good.Lines[0].Tone, "good", "140 fps against 144 Hz is good");
        t.Eq(good.Lines[2].Value, OverlayContentBuilder.PressButtonText, "missing latency shows press a button");
        var tiny = OverlayContentBuilder.Build(FrameStatsMath.Readout(Sample(0, 0), Sample(1_000_000, 5)), null, null, null);
        t.Eq(tiny.Lines[0].Value, "5.0", "fps under 10 keeps one decimal");
        t.Eq(tiny.Lines[0].Tone, null, "no refresh rate means no tone");
        t.Eq(tiny.Lines.Count, 3, "no screen row without refresh rate");

        var measuring = OverlayContentBuilder.Build(FrameStatsMath.Measuring, 3.2, null, 60);
        t.Eq(measuring.Lines[0].Value, OverlayContentBuilder.MeasuringText, "measuring value");
        t.Eq(measuring.Lines[1].Value, "3.2 ms", "last latency kept while measuring");
        t.Eq(measuring.Lines.Count, 3, "measuring overlay has fps, latency, screen");

        var noRenderer = OverlayContentBuilder.Build(FrameStatsMath.Readout(null, Sample(0, 0, apis: [])), 3.2, null, 60);
        t.Eq(noRenderer.Lines[0].Value, OverlayContentBuilder.NoRendererText, "noRenderer value");
        t.Eq(noRenderer.Lines.Count, 2, "noRenderer hides latency row");
        t.Eq(noRenderer.Lines[1].Value, "60 Hz", "screen row still shown");
    }

    private static void TuningParsing(TestContext t)
    {
        var defaults = GamepadTuningData.FromJson(null);
        t.Check(defaults.IsDefault, "missing tuning is default");
        t.Check(defaults.PlayerOrder.SequenceEqual([0, 1, 2, 3]), "default player order");
        t.Eq(defaults.Remap.Count, 0, "default remap empty");
        t.Eq(defaults.Keys.Count, 0, "default keys empty");

        var node = JsonNode.Parse(
            """
            {
              "leftDeadzone": 150, "rightDeadzone": -5, "triggerDeadzone": 30.4,
              "remap": { "a": "b", "b": "b", "c": "a", "leftShoulder": "off", "start": "nonsense", "dpadUp": 5 },
              "playerOrder": [3, 2, 1, 0],
              "keys": { "stickUp": 87, "a": 32, "rightTrigger": 17, "leftTrigger": 255, "bogus": 10, "dpadDown": 0, "start": "x" }
            }
            """);
        var parsed = GamepadTuningData.FromJson(node);
        t.Eq(parsed.LeftDeadzone, GamepadTuningData.MaxDeadzonePercent, "deadzone clamped to 60");
        t.Eq(parsed.RightDeadzone, 0, "negative deadzone clamped to 0");
        t.Eq(parsed.TriggerDeadzone, 30, "double deadzone rounded");
        t.Eq(parsed.Remap["a"], "b", "valid remap kept");
        t.Check(!parsed.Remap.ContainsKey("b"), "self-remap dropped");
        t.Check(!parsed.Remap.ContainsKey("c"), "unknown source button dropped");
        t.Eq(parsed.Remap["leftShoulder"], "off", "remap to off kept");
        t.Check(!parsed.Remap.ContainsKey("start"), "unknown target dropped");
        t.Check(!parsed.Remap.ContainsKey("dpadUp"), "non-string remap value dropped");
        t.Check(parsed.PlayerOrder.SequenceEqual([3, 2, 1, 0]), "valid player order parsed");
        t.Eq(parsed.Keys.GetValueOrDefault("stickUp"), 0x57, "valid key parsed");
        t.Eq(parsed.Keys.GetValueOrDefault("a"), 0x20, "button key parsed");
        t.Check(!parsed.Keys.ContainsKey("leftTrigger"), "vk 255 rejected");
        t.Check(!parsed.Keys.ContainsKey("bogus"), "unknown binding rejected");
        t.Check(!parsed.Keys.ContainsKey("dpadDown"), "vk 0 rejected");
        t.Check(!parsed.Keys.ContainsKey("start"), "non-int key rejected");

        var badOrder = GamepadTuningData.FromJson(JsonNode.Parse("""{ "playerOrder": [0, 0, 1, 2] }"""));
        t.Check(badOrder.PlayerOrder.SequenceEqual([0, 1, 2, 3]), "duplicate player slots fall back to default");
        var shortOrder = GamepadTuningData.FromJson(JsonNode.Parse("""{ "playerOrder": [1, 0, 2] }"""));
        t.Check(shortOrder.PlayerOrder.SequenceEqual([0, 1, 2, 3]), "short player order falls back to default");
        var rangeOrder = GamepadTuningData.FromJson(JsonNode.Parse("""{ "playerOrder": [0, 1, 2, 4] }"""));
        t.Check(rangeOrder.PlayerOrder.SequenceEqual([0, 1, 2, 3]), "out-of-range player slot falls back to default");

        var json = parsed.ToJson();
        t.Eq(json["leftDeadzone"]!.GetValue<int>(), 60, "ToJson leftDeadzone");
        t.Eq(json["triggerDeadzone"]!.GetValue<int>(), 30, "ToJson triggerDeadzone");
        t.Eq(json["remap"]!.AsObject().Count, 2, "ToJson filters invalid remaps");
        t.Check(!json["remap"]!.AsObject().ContainsKey("b"), "ToJson drops self-remap");
        t.Eq(json["keys"]!.AsObject().Count, 3, "ToJson keeps valid keys");
        t.Check(json["playerOrder"]!.AsArray().Select(n => n!.GetValue<int>()).SequenceEqual([3, 2, 1, 0]), "ToJson player order");
        var roundTrip = GamepadTuningData.FromJson(json);
        t.Check(roundTrip.LeftDeadzone == 60 && roundTrip.TriggerDeadzone == 30 &&
                roundTrip.Remap.Count == 2 && roundTrip.Keys.Count == 3 &&
                roundTrip.PlayerOrder.SequenceEqual([3, 2, 1, 0]), "ToJson/FromJson round-trips");

        t.Check(defaults.IsDefault, "fresh tuning is default");
        var selfMap = new GamepadTuningData();
        selfMap.Remap["a"] = "a";
        t.Check(selfMap.IsDefault, "self-mapped button does not break IsDefault");
        var changed = new GamepadTuningData { RightDeadzone = 5 };
        t.Check(!changed.IsDefault, "nonzero deadzone is not default");
        var orderChanged = new GamepadTuningData { PlayerOrder = [1, 0, 2, 3] };
        t.Check(!orderChanged.IsDefault, "changed player order is not default");
        var keyChanged = new GamepadTuningData();
        keyChanged.Keys["a"] = 0x20;
        t.Check(!keyChanged.IsDefault, "key binding is not default");
        var remapChanged = new GamepadTuningData();
        remapChanged.Remap["a"] = "b";
        t.Check(!remapChanged.IsDefault, "remap is not default");
        var mismatch = GamepadTuningData.FromJson(JsonNode.Parse("""{ "leftDeadzone": "50" }"""));
        t.Eq(mismatch.LeftDeadzone, 0, "string deadzone ignored");
    }

    private static void TuningPayload(TestContext t)
    {
        var tuning = new GamepadTuningData
        {
            LeftDeadzone = 10,
            RightDeadzone = 0,
            TriggerDeadzone = 20,
            PlayerOrder = [1, 0, 2, 3],
        };
        tuning.Remap["a"] = "b";
        tuning.Remap["b"] = "a";
        tuning.Remap["back"] = "off";
        tuning.Keys["stickUp"] = 0x57;
        tuning.Keys["a"] = 0x20;
        tuning.Keys["rightTrigger"] = 0x11;

        var payload = tuning.ToHelperPayload(42);
        t.Eq(payload["sessionId"], 42L, "payload carries sessionId");
        t.Eq((int)payload["leftDeadzone"]!, 3277, "leftDeadzone converted to XInput units");
        t.Eq((int)payload["rightDeadzone"]!, 0, "rightDeadzone zero");
        t.Eq((int)payload["triggerDeadzone"]!, 51, "triggerDeadzone converted to 0..255");
        var buttonMap = (int[])payload["buttonMap"]!;
        t.Eq(buttonMap.Length, 16, "buttonMap length 16");
        t.Eq(buttonMap[12], 13, "A remapped to B bit");
        t.Eq(buttonMap[13], 12, "B remapped to A bit");
        t.Eq(buttonMap[5], 255, "Back hidden");
        t.Eq(buttonMap[0], 0, "untouched dpad bit identity");
        t.Check(((int[])payload["playerSlots"]!).SequenceEqual([1, 0, 2, 3]), "playerSlots from order");
        var keyMap = (int[])payload["keyMap"]!;
        t.Eq(keyMap.Length, 22, "keyMap length 22");
        t.Eq(keyMap[18], 0x57, "stickUp -> W");
        t.Eq(keyMap[12], 0x20, "A -> Space");
        t.Eq(keyMap[17], 0x11, "rightTrigger -> Ctrl");
        t.Eq(keyMap[0], 0, "unbound key slot zero");

        var half = new GamepadTuningData { LeftDeadzone = 30, RightDeadzone = 10, TriggerDeadzone = 30 };
        var halfPayload = half.ToHelperPayload(1);
        t.Eq((int)halfPayload["triggerDeadzone"]!, 77, "triggerDeadzone 30% rounds 76.5 up to 77 like JS");
        t.Eq((int)halfPayload["leftDeadzone"]!, 9830, "leftDeadzone 30% rounds 9830.1 to 9830");
        t.Eq((int)halfPayload["rightDeadzone"]!, 3277, "rightDeadzone 10% rounds 3276.7 to 3277");
        var clamp = new GamepadTuningData { LeftDeadzone = 200, RightDeadzone = -3, TriggerDeadzone = 60 };
        clamp.Remap["a"] = "notABinding";
        clamp.Keys["unknown"] = 10;
        clamp.Keys["a"] = 300;
        var clampPayload = clamp.ToHelperPayload(7);
        t.Eq((int)clampPayload["triggerDeadzone"]!, 153, "triggerDeadzone 60% = 153");
        t.Eq(((int[])clampPayload["buttonMap"]!)[12], 12, "invalid remap target ignored in buttonMap");
        t.Eq(((int[])clampPayload["keyMap"]!)[12], 0, "out-of-range key ignored in keyMap");
        t.Eq(clampPayload["sessionId"], 7L, "clamp payload sessionId");
    }

    private static void TuningHelpers(TestContext t)
    {
        t.Check(GamepadTuningData.WithPlayerSlot([0, 1, 2, 3], 0, 2).SequenceEqual([2, 1, 0, 3]), "WithPlayerSlot swaps");
        t.Check(GamepadTuningData.WithPlayerSlot([2, 1, 0, 3], 0, 2).SequenceEqual([2, 1, 0, 3]), "WithPlayerSlot idempotent");
        t.Check(GamepadTuningData.WithPlayerSlot([0, 1, 2, 3], 9, 0).SequenceEqual([0, 1, 2, 3]), "WithPlayerSlot ignores bad player");
        t.Check(GamepadTuningData.WithPlayerSlot([0, 1, 2, 3], 0, 9).SequenceEqual([0, 1, 2, 3]), "WithPlayerSlot ignores bad slot");

        t.Eq(GamepadTuningData.StickPercent(0, 0), 0, "stick center 0%");
        t.Eq(GamepadTuningData.StickPercent(32767, 0), 100, "stick full 100%");
        t.Eq(GamepadTuningData.StickPercent(-32768, -32768), 100, "stick diagonal clamped to 100%");
        t.Eq(GamepadTuningData.StickPercent(16384, 0), 50, "stick half 50%");

        t.Eq(GamepadTuningData.KeyName(0x57), "W", "key name letter");
        t.Eq(GamepadTuningData.KeyName(0x31), "1", "key name digit");
        t.Eq(GamepadTuningData.KeyName(0x20), "Space", "key name space");
        t.Eq(GamepadTuningData.KeyName(0x70), "F1", "key name F1");
        t.Eq(GamepadTuningData.KeyName(0x7b), "F12", "key name F12");
        t.Eq(GamepadTuningData.KeyName(0x65), "Num 5", "key name numpad");
        t.Eq(GamepadTuningData.KeyName(0x26), "↑", "key name arrow");
        t.Eq(GamepadTuningData.KeyName(0xe2), "0xE2", "key name unknown is hex");

        var wasd = GamepadTuningData.WasdPreset();
        t.Eq(wasd.Count, 16, "WASD preset has 16 bindings");
        t.Eq(wasd["stickUp"], 0x57, "WASD stickUp W");
        t.Eq(wasd["stickLeft"], 0x41, "WASD stickLeft A");
        t.Eq(wasd["stickDown"], 0x53, "WASD stickDown S");
        t.Eq(wasd["stickRight"], 0x44, "WASD stickRight D");
        t.Eq(wasd["a"], 0x20, "WASD A -> Space");
        t.Eq(wasd["b"], 0x1b, "WASD B -> Esc");
        var preset = new GamepadTuningData { Keys = GamepadTuningData.WasdPreset() };
        var keyMap = preset.BuildKeyMap();
        t.Eq(keyMap[18], 0x57, "WASD preset maps stickUp slot 18");
        t.Eq(keyMap[12], 0x20, "WASD preset maps button A bit 12");
        t.Eq(keyMap[16], 0, "unbound trigger slot stays 0");
    }

    private static void LibraryScannerFixtures(TestContext t)
    {
        var root = t.TempDir();
        var root2 = Path.Combine(root, "Library2");
        var steamRoot = Path.Combine(root, "Steam");
        var steamApps = Path.Combine(steamRoot, "steamapps");
        var alphaDir = Path.Combine(steamApps, "common", "Alpha Game");
        Directory.CreateDirectory(alphaDir);
        Directory.CreateDirectory(Path.Combine(alphaDir, "redist"));
        Directory.CreateDirectory(Path.Combine(alphaDir, "bin"));
        File.WriteAllBytes(Path.Combine(alphaDir, "AlphaGame.exe"), new byte[1024]);
        File.WriteAllBytes(Path.Combine(alphaDir, "unins000.exe"), new byte[1024]);
        File.WriteAllBytes(Path.Combine(alphaDir, "redist", "vcredist_x64.exe"), new byte[1024]);
        File.WriteAllBytes(Path.Combine(alphaDir, "bin", "AlphaLauncher.exe"), new byte[1024]);
        File.WriteAllText(Path.Combine(steamApps, "appmanifest_111.acf"),
            """
            "AppState"
            {
              "appid"  "111"
              "name"   "Alpha Game"
              "installdir" "Alpha Game"
            }
            """);
        File.WriteAllText(Path.Combine(steamApps, "appmanifest_112.acf"),
            """
            "AppState"
            {
              "name" "Missing Folder"
              "installdir" "Does Not Exist"
            }
            """);
        File.WriteAllText(Path.Combine(steamApps, "appmanifest_113.acf"), "\"AppState\" { \"name\" \"No Install Dir\" }");
        var sharedDir = Path.Combine(steamApps, "common", "Steamworks Shared");
        Directory.CreateDirectory(sharedDir);
        File.WriteAllBytes(Path.Combine(sharedDir, "Steamworks.exe"), new byte[1024]);
        File.WriteAllText(Path.Combine(steamApps, "appmanifest_228980.acf"),
            "\"AppState\" { \"appid\" \"228980\" \"name\" \"Steamworks Common Redistributables\" \"installdir\" \"Steamworks Shared\" }");
        var partialDir = Path.Combine(steamApps, "common", "Partial Game");
        Directory.CreateDirectory(partialDir);
        File.WriteAllBytes(Path.Combine(partialDir, "Partial.exe"), new byte[1024]);
        File.WriteAllText(Path.Combine(steamApps, "appmanifest_114.acf"),
            "\"AppState\" { \"name\" \"Partial Game\" \"installdir\" \"Partial Game\" \"stateflags\" \"2\" }");

        var steamApps2 = Path.Combine(root2, "steamapps");
        var betaDir = Path.Combine(steamApps2, "common", "Beta Game");
        Directory.CreateDirectory(betaDir);
        File.WriteAllBytes(Path.Combine(betaDir, "BetaGame.exe"), new byte[2048]);
        File.WriteAllText(Path.Combine(steamApps2, "appmanifest_222.acf"),
            """
            "AppState"
            {
              "name" "Beta Game"
              "installdir" "Beta Game"
            }
            """);
        File.WriteAllText(Path.Combine(steamApps, "libraryfolders.vdf"),
            "\"libraryfolders\"\n{\n  \"1\"\n  {\n    \"path\" \"" + root2.Replace("\\", "\\\\") + "\"\n  }\n}\n");

        var epicDir = Path.Combine(root, "EpicManifests");
        Directory.CreateDirectory(epicDir);
        var gammaDir = Path.Combine(root, "GammaGame");
        Directory.CreateDirectory(Path.Combine(gammaDir, "bin"));
        File.WriteAllBytes(Path.Combine(gammaDir, "Gamma.exe"), new byte[512]);
        File.WriteAllBytes(Path.Combine(gammaDir, "bin", "GammaHelper.exe"), new byte[512]);
        File.WriteAllText(Path.Combine(epicDir, "Gamma.item"), JsonSerializer.Serialize(new
        {
            DisplayName = "Gamma Game",
            InstallLocation = gammaDir,
            LaunchExecutable = "Gamma.exe",
        }));
        var deltaDir = Path.Combine(root, "DeltaGame");
        Directory.CreateDirectory(deltaDir);
        File.WriteAllBytes(Path.Combine(deltaDir, "DeltaGame.exe"), new byte[512]);
        File.WriteAllText(Path.Combine(epicDir, "Delta.item"), JsonSerializer.Serialize(new
        {
            DisplayName = "Delta Game",
            InstallLocation = deltaDir,
            LaunchExecutable = "missing.exe",
        }));
        File.WriteAllText(Path.Combine(epicDir, "Broken.item"), "{ not json");
        File.WriteAllText(Path.Combine(epicDir, "NoName.item"), JsonSerializer.Serialize(new
        {
            DisplayName = "",
            InstallLocation = gammaDir,
        }));
        File.WriteAllText(Path.Combine(epicDir, "Tool.item"), JsonSerializer.Serialize(new
        {
            DisplayName = "Tool Only",
            InstallLocation = gammaDir,
            LaunchExecutable = "Gamma.exe",
            AppCategories = new[] { "tools" },
        }));
        File.WriteAllText(Path.Combine(epicDir, "Incomplete.item"), JsonSerializer.Serialize(new
        {
            DisplayName = "Incomplete Game",
            InstallLocation = gammaDir,
            LaunchExecutable = "Gamma.exe",
            bIsIncompleteInstall = true,
        }));

        var games = LibraryScanner.ScanWith([steamRoot], [epicDir], scanGog: false);
        t.Eq(games.Count, 4, "fixture scan finds 4 games");
        t.Check(games.Select(g => g.Name).SequenceEqual(["Alpha Game", "Beta Game", "Delta Game", "Gamma Game"]),
            "games sorted by name");
        var alpha = games.Single(g => g.Name == "Alpha Game");
        t.Eq(alpha.Store, "steam", "alpha from steam");
        t.Eq(alpha.Id, "steam:appmanifest_111", "steam id from manifest name");
        t.Eq(alpha.ExeName, "AlphaGame.exe", "steam exe picked by name over launcher");
        t.Eq(alpha.ExePath, Path.Combine(alphaDir, "AlphaGame.exe"), "steam exe path");
        var beta = games.Single(g => g.Name == "Beta Game");
        t.Eq(beta.Store, "steam", "beta from libraryfolders.vdf root");
        t.Eq(beta.Id, "steam:appmanifest_222", "beta id");
        var gamma = games.Single(g => g.Name == "Gamma Game");
        t.Eq(gamma.Store, "epic", "gamma from epic");
        t.Eq(gamma.Id, "epic:Gamma", "epic id from manifest filename");
        t.Eq(gamma.ExeName, "Gamma.exe", "epic LaunchExecutable used");
        var delta = games.Single(g => g.Name == "Delta Game");
        t.Eq(delta.ExeName, "DeltaGame.exe", "epic falls back to executable scan when launch target is missing");
        t.Check(games.All(g => File.Exists(g.ExePath)), "all returned games exist on disk");

        var empty = LibraryScanner.ScanWith([Path.Combine(root, "nope")], [Path.Combine(root, "nope")], false);
        t.Eq(empty.Count, 0, "missing roots produce no games");
    }

    private static void LibraryScannerPickExecutable(TestContext t)
    {
        var root = t.TempDir();
        var empty = Path.Combine(root, "Empty");
        Directory.CreateDirectory(empty);
        t.Eq(LibraryScanner.PickExecutable(empty, "Nothing"), null, "empty folder has no exe");

        var ignoredOnly = Path.Combine(root, "Ignored");
        Directory.CreateDirectory(ignoredOnly);
        File.WriteAllBytes(Path.Combine(ignoredOnly, "UnityCrashHandler64.exe"), new byte[1]);
        File.WriteAllBytes(Path.Combine(ignoredOnly, "setup.exe"), new byte[1]);
        File.WriteAllBytes(Path.Combine(ignoredOnly, "unins000.exe"), new byte[1]);
        File.WriteAllBytes(Path.Combine(ignoredOnly, "GameHelper.exe"), new byte[1]);
        File.WriteAllBytes(Path.Combine(ignoredOnly, "GameUpdater.exe"), new byte[1]);
        File.WriteAllBytes(Path.Combine(ignoredOnly, "GameBootstrap.exe"), new byte[1]);
        File.WriteAllBytes(Path.Combine(ignoredOnly, "GameCrashReporter.exe"), new byte[1]);
        t.Eq(LibraryScanner.PickExecutable(ignoredOnly, "Game"), null, "junk executables are ignored");

        var match = Path.Combine(root, "Match");
        Directory.CreateDirectory(Path.Combine(match, "bin"));
        File.WriteAllBytes(Path.Combine(match, "Launcher.exe"), new byte[1]);
        File.WriteAllBytes(Path.Combine(match, "My_Game.exe"), new byte[1]);
        File.WriteAllBytes(Path.Combine(match, "bin", "MyGame.exe"), new byte[1]);
        t.Eq(LibraryScanner.PickExecutable(match, "My Game"), Path.Combine(match, "My_Game.exe"),
            "top-level normalized name match beats subfolder and unrelated exe");

        var nested = Path.Combine(root, "Nested");
        Directory.CreateDirectory(Path.Combine(nested, "Binaries"));
        Directory.CreateDirectory(Path.Combine(nested, "Redist"));
        File.WriteAllBytes(Path.Combine(nested, "Redist", "Helper.exe"), new byte[1]);
        File.WriteAllBytes(Path.Combine(nested, "Binaries", "NestedGame.exe"), new byte[2]);
        t.Eq(LibraryScanner.PickExecutable(nested, "Nested Game"), Path.Combine(nested, "Binaries", "NestedGame.exe"),
            "one-level subfolder exe used when top level has none");

        var unreal = Path.Combine(root, "Unreal");
        Directory.CreateDirectory(Path.Combine(unreal, "Binaries", "Win64"));
        Directory.CreateDirectory(Path.Combine(unreal, "Engine", "Binaries", "Win64"));
        File.WriteAllBytes(Path.Combine(unreal, "Launcher.exe"), new byte[1]);
        File.WriteAllBytes(Path.Combine(unreal, "Binaries", "Win64", "UnrealGame-Win64-Shipping.exe"), new byte[2]);
        File.WriteAllBytes(Path.Combine(unreal, "Engine", "Binaries", "Win64", "UnrealEditor.exe"), new byte[2]);
        t.Eq(LibraryScanner.PickExecutable(unreal, "Unreal Game"),
            Path.Combine(unreal, "Binaries", "Win64", "UnrealGame-Win64-Shipping.exe"),
            "UE shipping exe deeper in Binaries\\Win64 beats top-level launcher and skips Engine");
    }

    private static void NativePathsTests(TestContext t)
    {
        t.Check(NativePaths.AppVersion.Length > 0, "AppVersion non-empty");
        t.Check(System.Text.RegularExpressions.Regex.IsMatch(NativePaths.AppVersion, @"^\d+\.\d+\.\d+"),
            $"AppVersion has major.minor.patch ({NativePaths.AppVersion})");
        t.Check(NativePaths.AppDataDirectory.EndsWith(ProductInfo.Id, StringComparison.OrdinalIgnoreCase), $"AppDataDirectory ends with {ProductInfo.Id}");
        t.Check(NativePaths.SettingsPath.EndsWith("settings.json", StringComparison.OrdinalIgnoreCase), "SettingsPath name");
        t.Check(NativePaths.ProfilesPath.EndsWith("profiles.json", StringComparison.OrdinalIgnoreCase), "ProfilesPath name");
        t.Check(NativePaths.PlaytimePath.EndsWith("playtime.json", StringComparison.OrdinalIgnoreCase), "PlaytimePath name");
        t.Check(NativePaths.CompatHistoryPath.EndsWith("compat-history.json", StringComparison.OrdinalIgnoreCase), "CompatHistoryPath name");
        t.Check(NativePaths.LogsDirectory.EndsWith("logs", StringComparison.OrdinalIgnoreCase), "LogsDirectory name");

        var dir = t.TempDir();
        var fakeHelper = Path.Combine(dir, "fake-helper.exe");
        File.WriteAllBytes(fakeHelper, []);
        var previous = Environment.GetEnvironmentVariable("INPUTSPLIT_HELPER_PATH");
        try
        {
            Environment.SetEnvironmentVariable("INPUTSPLIT_HELPER_PATH", fakeHelper);
            t.Eq(NativePaths.FindHelperExecutable(), fakeHelper, "INPUTSPLIT_HELPER_PATH override is honoured");
            var missing = Path.Combine(dir, "missing-helper.exe");
            Environment.SetEnvironmentVariable("INPUTSPLIT_HELPER_PATH", missing);
            var found = NativePaths.FindHelperExecutable();
            t.Check(found != missing, "missing override is ignored");
        }
        finally
        {
            Environment.SetEnvironmentVariable("INPUTSPLIT_HELPER_PATH", previous);
        }

        if (!NativePaths.HasEmbeddedNative())
        {
            t.Check(true, "no embedded native files in this build (skipped)");
            return;
        }
        var cache = t.TempDir();
        var extracted = NativePaths.ExtractEmbeddedNative(cache);
        t.Eq(extracted, cache, "embedded native extracts to the requested directory");
        foreach (var name in NativePaths.NativeFileNames)
        {
            var path = Path.Combine(cache, name);
            t.Check(File.Exists(path) && new FileInfo(path).Length > 0, $"embedded {name} extracted non-empty");
        }
        File.WriteAllBytes(Path.Combine(cache, NativePaths.HelperExeName), [1, 2, 3]);
        NativePaths.ExtractEmbeddedNative(cache);
        t.Check(new FileInfo(Path.Combine(cache, NativePaths.HelperExeName)).Length > 3, "changed native file is re-extracted");
        var resolved = NativePaths.FindHelperExecutable();
        t.Check(resolved is not null && File.Exists(resolved), "FindHelperExecutable yields an existing helper");
        if (resolved is not null)
        {
            var helperDir = Path.GetDirectoryName(resolved)!;
            t.Check(File.Exists(Path.Combine(helperDir, NativePaths.HookDll64Name)), "64-bit hook DLL sits next to the helper");
            t.Check(File.Exists(Path.Combine(helperDir, NativePaths.HookDll32Name)), "32-bit hook DLL sits next to the helper");
        }
    }
}
