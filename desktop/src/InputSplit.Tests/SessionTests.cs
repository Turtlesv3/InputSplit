using System.Collections.Concurrent;
using System.Text.Json;
using InputSplit.Core;

namespace InputSplit.Tests;

internal static class SessionTests
{
    public static void Register(TestRunner runner)
    {
        runner.AddAsync("IsolationSession validation, compat and risk rules", ValidationAndCompat);
        runner.AddAsync("IsolationSession lifecycle with helper events and window/audio", LifecycleEvents);
        runner.AddAsync("IsolationSession ignores other session ids", SessionEventIsolation);
        runner.AddAsync("Helper crash ends a live session and helper restarts", HelperCrashEndsSession);
        runner.AddAsync("HelperClient handshake, requests, errors and concurrency", HelperClientBasics);
        runner.AddAsync("HelperClient variants: hook missing, missing exe, protocol mismatch, crash loop", HelperClientVariants);
        runner.AddAsync("HelperClient unexpected exit restart and repeated StartAsync", HelperClientRestart);
        runner.AddAsync("HelperClient ping watchdog, throwing handlers and disposal", HelperClientPingAndDispose);
    }

    private static async Task ValidationAndCompat(TestContext t)
    {
        var log = new AppLog(null);
        await using var client = await TestSupport.StartFakeHelperAsync();
        var session = new IsolationSession(client, log);
        var outcomes = new ConcurrentQueue<SessionOutcome>();
        session.Outcome += o => outcomes.Enqueue(o);
        var risks = new ConcurrentQueue<RiskInfo>();
        var acceptRisk = false;
        Task<bool> RecordRisk(RiskInfo risk)
        {
            risks.Enqueue(risk);
            return Task.FromResult(acceptRisk);
        }

        t.Eq(session.Seat, 0, "default seat is 0");
        t.Eq(session.LastStart, null, "LastStart starts null");
        t.Eq(session.Snapshot().Phase, IsolationPhase.Idle, "session starts idle");
        t.Eq(session.IsLive, false, "idle session is not live");

        var noFeatures = await t.ThrowsAsync<HelperException>(
            () => session.StartAsync(TestSupport.Request(10, flags: TestSupport.Only(), slotLock: false), TestSupport.Accept),
            "start without features throws");
        t.Eq(noFeatures?.Code, "noFeatures", "noFeatures error code");
        t.Eq(noFeatures?.Message, "Select at least one protection.", "noFeatures message");
        t.Eq(session.Snapshot().Phase, IsolationPhase.Idle, "rejected start leaves session idle");
        t.Eq(session.LastStart, null, "rejected start does not set LastStart");

        var callsBefore = await TestSupport.CallsAsync(client);
        var blockedReq = TestSupport.Request(11, exe: "RobloxPlayerBeta.exe", title: "Roblox", flags: TestSupport.Only(FeatureNames.XInputSlotLock));
        await session.StartAsync(blockedReq, RecordRisk);
        var blockedSnap = session.Snapshot();
        t.Eq(blockedSnap.Phase, IsolationPhase.Failed, "blocked compat fails before checkTarget");
        t.Eq(blockedSnap.ErrorCode, "antiCheat", "blocked compat error code");
        t.Eq(blockedSnap.ErrorMessage, "Protected by Hyperion.", "blocked compat message");
        t.Eq(blockedSnap.Target?.Pid, 11, "failed snapshot keeps the target");
        t.Eq(blockedSnap.Features.First(f => f.Name == FeatureNames.XInputSlotLock).State, "pending", "failed start keeps pending report");
        t.Eq(blockedSnap.Features.First(f => f.Name == FeatureNames.BlockMouse).State, "off", "unrequested feature is off");
        t.Check(risks.IsEmpty, "blocked compat refuses before asking for risk confirmation");
        t.Check(outcomes.IsEmpty, "blocked compat emits no outcome");
        var callsAfterBlocked = await TestSupport.CallsAsync(client);
        t.Eq(TestSupport.CountCalls(callsAfterBlocked, "checkTarget"), TestSupport.CountCalls(callsBefore, "checkTarget"),
            "blocked compat does not call checkTarget");
        t.Check(ReferenceEquals(session.LastStart, blockedReq), "LastStart set for accepted validation");
        session.Dismiss();
        t.Eq(session.Snapshot().Phase, IsolationPhase.Idle, "Dismiss clears failed session");
        t.Eq(session.Snapshot().Target, null, "Dismiss clears target");

        // Protection off (AllowAntiCheat = true): blocked exe goes to risk confirmation.
        var blockedOffReq = TestSupport.Request(12, exe: "RobloxPlayerBeta.exe", title: "Roblox", allowAntiCheat: true,
            flags: TestSupport.Only(FeatureNames.XInputSlotLock));
        await session.StartAsync(blockedOffReq, RecordRisk);
        t.Check(risks.TryDequeue(out var blockedRisk), "blocked exe with protection off asks for confirmation");
        t.Eq(blockedRisk?.Game, "Roblox", "risk dialog names the window title");
        t.Eq(blockedRisk?.AntiCheat, "Hyperion", "risk dialog carries compat anti-cheat");
        t.Eq(session.Snapshot().Phase, IsolationPhase.Failed, "declined risk fails");
        t.Eq(session.Snapshot().ErrorCode, "riskDeclined", "declined risk error code");
        t.Eq(session.Snapshot().ErrorMessage, "The ban risk was not accepted.", "declined risk message");
        t.Check(outcomes.IsEmpty, "declined risk emits no outcome");
        session.Dismiss();

        acceptRisk = true;
        await session.StartAsync(blockedOffReq, RecordRisk);
        t.Check(risks.TryDequeue(out var acceptedRisk), "accepted flow still confirmed risk");
        t.Eq(acceptedRisk?.AntiCheat, "Hyperion", "accepted risk carries Hyperion");
        t.Eq(session.Snapshot().Phase, IsolationPhase.Running, "blocked exe runs when risk accepted");
        var callsAfterBlockedRun = await TestSupport.CallsAsync(client);
        var checkCall = TestSupport.LastCall(callsAfterBlockedRun, "checkTarget");
        t.Check(checkCall is not null && checkCall.Value.GetProperty("params").GetProperty("allowAntiCheat").GetBoolean(),
            "checkTarget sent allowAntiCheat=true");
        var startCall = TestSupport.LastCall(callsAfterBlockedRun, "startIsolation");
        t.Check(startCall is not null && startCall.Value.GetProperty("params").GetProperty("allowAntiCheat").GetBoolean(),
            "startIsolation sent allowAntiCheat=true");
        await session.StopAsync();
        t.Eq(session.Snapshot().Phase, IsolationPhase.Ended, "blocked-accepted session stops");
        await TestSupport.WaitUntilAsync(() => outcomes.Any(o => o.ExeName == "RobloxPlayerBeta.exe" && o.Outcome == "works"),
            "accepted blocked session emits works outcome");
        t.Check(outcomes.Any(o => o.ExeName == "RobloxPlayerBeta.exe" && o.Outcome == "works"), "works outcome recorded");
        session.Dismiss();

        // Online game with protection off (AllowAntiCheat=true) without a helper anti-cheat still asks.
        acceptRisk = false;
        var onlineOff = TestSupport.Request(13, exe: "Left4Dead2.exe", title: "L4D2", allowAntiCheat: true,
            flags: TestSupport.Only(FeatureNames.XInputSlotLock));
        await session.StartAsync(onlineOff, RecordRisk);
        t.Check(risks.TryDequeue(out var onlineRisk), "online game with protection off asks for confirmation");
        t.Eq(onlineRisk?.AntiCheat, null, "online game has no anti-cheat name");
        t.Eq(onlineRisk?.Game, "L4D2", "online risk names title");
        t.Eq(session.Snapshot().ErrorCode, "riskDeclined", "online decline code");
        session.Dismiss();

        // Online game with protection on (AllowAntiCheat=false) and no helper anti-cheat runs without confirmation.
        acceptRisk = false;
        var risksBeforeOnline = risks.Count;
        var onlineOn = TestSupport.Request(13, exe: "Left4Dead2.exe", title: "L4D2", allowAntiCheat: false,
            flags: TestSupport.Only(FeatureNames.XInputSlotLock));
        await session.StartAsync(onlineOn, RecordRisk);
        t.Eq(session.Snapshot().Phase, IsolationPhase.Running, "online game runs with protection on when helper sees no anti-cheat");
        t.Eq(risks.Count, risksBeforeOnline, "no risk confirmation with protection on");
        await session.StopAsync();
        session.Dismiss();

        // Plain game goes through checkTarget + startIsolation without confirmation.
        var risksBeforeNormal = risks.Count;
        var normal = TestSupport.Request(14, exe: "NormalGame.exe", title: "", flags: TestSupport.Only(FeatureNames.XInputSlotLock));
        await session.StartAsync(normal, RecordRisk);
        t.Eq(session.Snapshot().Phase, IsolationPhase.Running, "normal game starts");
        t.Eq(risks.Count, risksBeforeNormal, "normal game never asks for risk confirmation");
        await session.StopAsync();
        session.Dismiss();

        // checkTarget blocker.
        await client.RequestRawAsync("test:setCheck", new
        {
            blockers = new[] { new { code = "protectedProcess", message = "Access denied." } },
        });
        await session.StartAsync(TestSupport.Request(15, flags: TestSupport.Only(FeatureNames.XInputSlotLock)), TestSupport.Accept);
        t.Eq(session.Snapshot().Phase, IsolationPhase.Failed, "blocker fails the start");
        t.Eq(session.Snapshot().ErrorCode, "protectedProcess", "blocker code preserved");
        t.Eq(session.Snapshot().ErrorMessage, "Access denied.", "blocker message preserved");
        t.Check(outcomes.All(o => o.ExeName != "game.exe" || o.Outcome != "failed") || outcomes.Count(o => o.Outcome == "failed") == 0,
            "blocker during checking emits no failed outcome");
        session.Dismiss();

        // targetChanged: exe path differs, then matches case-insensitively.
        await client.RequestRawAsync("test:setCheck", new { exePath = @"C:\Other\game.exe" });
        var pathReq = TestSupport.Request(16, exePath: @"C:\Games\game.exe", flags: TestSupport.Only(FeatureNames.XInputSlotLock));
        await session.StartAsync(pathReq, TestSupport.Accept);
        t.Eq(session.Snapshot().Phase, IsolationPhase.Failed, "changed exe path fails");
        t.Eq(session.Snapshot().ErrorCode, "targetChanged", "targetChanged code");
        session.Dismiss();
        await client.RequestRawAsync("test:setCheck", new { exePath = @"C:\Games\GAME.EXE" });
        await session.StartAsync(pathReq, TestSupport.Accept);
        t.Eq(session.Snapshot().Phase, IsolationPhase.Running, "exe path comparison is case-insensitive");
        await session.StopAsync();
        session.Dismiss();
        await client.RequestRawAsync("test:setCheck", new { });

        // startIsolation failure emits a failed outcome.
        await client.RequestRawAsync("test:failStart", new { code = "hookInjectionFailed", message = "Injection failed." });
        var failedCountBefore = outcomes.Count(o => o.Outcome == "failed");
        await session.StartAsync(TestSupport.Request(17, exe: "failgame.exe", flags: TestSupport.Only(FeatureNames.XInputSlotLock)), TestSupport.Accept);
        t.Eq(session.Snapshot().Phase, IsolationPhase.Failed, "startIsolation error fails");
        t.Eq(session.Snapshot().ErrorCode, "hookInjectionFailed", "startIsolation error code");
        t.Eq(session.Snapshot().ErrorMessage, "Injection failed.", "startIsolation error message");
        t.Eq(outcomes.Count(o => o.Outcome == "failed"), failedCountBefore + 1, "start failure emits one failed outcome");
        t.Check(outcomes.Any(o => o.ExeName == "failgame.exe" && o.Outcome == "failed"), "failed outcome names the exe");
        session.Dismiss();
        await client.RequestRawAsync("test:clearFailStart", new { });

        // alreadyRunning guard.
        await session.StartAsync(TestSupport.Request(18, flags: TestSupport.Only(FeatureNames.XInputSlotLock)), TestSupport.Accept);
        var already = await t.ThrowsAsync<HelperException>(() => session.StartAsync(TestSupport.Request(19), TestSupport.Accept),
            "start while running throws");
        t.Eq(already?.Code, "alreadyRunning", "alreadyRunning code");
        t.Eq(already?.Message, "Isolation is already running.", "alreadyRunning message");
        await session.StopAsync();
        session.Dismiss();

        // Pre-cancelled token fails with cancelled and no outcome.
        var outcomesBeforeCancel = outcomes.Count;
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await session.StartAsync(TestSupport.Request(20, flags: TestSupport.Only(FeatureNames.XInputSlotLock)), TestSupport.Accept, cts.Token);
        t.Eq(session.Snapshot().Phase, IsolationPhase.Failed, "cancelled start fails");
        t.Eq(session.Snapshot().ErrorCode, "cancelled", "cancelled code");
        t.Eq(session.Snapshot().ErrorMessage, "The start was cancelled.", "cancelled message");
        t.Eq(outcomes.Count, outcomesBeforeCancel, "cancelled start emits no outcome");
        session.Dismiss();

        // Backend checks are ordered before noFeatures (matches Electron).
        await client.StopAsync();
        var offline = new IsolationSession(client, log);
        var unavailable = await t.ThrowsAsync<HelperException>(
            () => offline.StartAsync(TestSupport.Request(21, flags: TestSupport.Only(FeatureNames.XInputSlotLock)), TestSupport.Accept),
            "start with backend down throws");
        t.Eq(unavailable?.Code, "backendUnavailable", "backendUnavailable code");
        t.Eq(unavailable?.Message, "The native helper is not running.", "backendUnavailable message");
        var unavailableNoFeatures = await t.ThrowsAsync<HelperException>(
            () => offline.StartAsync(TestSupport.Request(21, flags: TestSupport.Only(), slotLock: false), TestSupport.Accept),
            "backend check precedes feature check");
        t.Eq(unavailableNoFeatures?.Code, "backendUnavailable", "backendUnavailable before noFeatures");
        t.Eq(offline.LastStart, null, "failed backend validation leaves LastStart null");
    }

    private static async Task LifecycleEvents(TestContext t)
    {
        var log = new AppLog(null);
        await using var client = await TestSupport.StartFakeHelperAsync();
        var session = new IsolationSession(client, log);
        var phases = new ConcurrentQueue<IsolationPhase>();
        session.Changed += () => phases.Enqueue(session.Snapshot().Phase);
        var outcomes = new ConcurrentQueue<SessionOutcome>();
        session.Outcome += o => outcomes.Enqueue(o);

        var flags = TestSupport.Only(FeatureNames.ActivationShield, FeatureNames.XInputBackground, FeatureNames.XInputSlotLock, FeatureNames.BlockMouse);
        var request = TestSupport.Request(31, slot: 1, flags: flags, displayId: "DISPLAY1", moveWindow: true,
            restoreOnExit: true, audioToDisplay: true, hwnd: 555);
        await session.StartAsync(request, TestSupport.Accept);
        var snap = session.Snapshot();
        t.Eq(snap.Phase, IsolationPhase.Running, "session reaches running");
        t.Eq(snap.SessionId, 1L, "helper session id stored");
        t.Eq(snap.Target?.Pid, 31, "target stored");
        t.Eq(snap.ControllerSlot, 1, "locked controller slot stored");
        t.Eq(snap.DisplayId, "DISPLAY1", "display id stored");
        t.Check(snap.StartedAt is not null, "startedAt set");
        t.Eq(snap.WindowMoved, true, "window marked moved");
        t.Eq(snap.AudioDevice, "Test Speakers", "audio device stored");
        t.Check(snap.Counters is not null && snap.Counters.XinputReads == 0, "initial counters stored");
        t.Eq(snap.Features.Count, 7, "feature report has seven entries");
        t.Eq(snap.Features.First(f => f.Name == FeatureNames.XInputBackground).State, "pending", "xinputBackground pending without reads");
        t.Eq(snap.Features.First(f => f.Name == FeatureNames.XInputBackground).Reason, "waitingForReads", "pending reason");
        t.Eq(snap.Features.First(f => f.Name == FeatureNames.ActivationShield).State, "active", "activationShield active");
        t.Eq(snap.Features.First(f => f.Name == FeatureNames.BlockMouse).State, "active", "blockMouse active");
        t.Eq(snap.Features.First(f => f.Name == FeatureNames.CursorGuard).State, "off", "cursorGuard off");
        t.Check(phases.Contains(IsolationPhase.Checking), "Changed reported checking");
        t.Check(phases.Contains(IsolationPhase.Starting), "Changed reported starting");
        t.Check(phases.Contains(IsolationPhase.Running), "Changed reported running");
        t.Eq(session.IsLive, true, "running session is live");

        var calls = await TestSupport.CallsAsync(client);
        var start = TestSupport.LastCall(calls, "startIsolation");
        t.Check(start is not null, "startIsolation called");
        var startParams = start!.Value.GetProperty("params");
        t.Eq(startParams.GetProperty("pid").GetInt32(), 31, "startIsolation pid");
        t.Eq(startParams.GetProperty("hwnd").GetInt64(), 555L, "startIsolation hwnd");
        t.Eq(startParams.GetProperty("xinputSlot").GetInt32(), 1, "startIsolation xinputSlot");
        t.Check(!startParams.GetProperty("allowAntiCheat").GetBoolean(), "startIsolation allowAntiCheat=false");
        t.Eq(startParams.GetProperty("features").GetProperty("activationShield").GetBoolean(), true, "startIsolation features flags");
        t.Eq(startParams.GetProperty("features").GetProperty("cursorGuard").GetBoolean(), false, "startIsolation off flag");
        var move = TestSupport.LastCall(calls, "moveWindow");
        t.Check(move is not null && move.Value.GetProperty("params").GetProperty("displayId").GetString() == "DISPLAY1" &&
                move.Value.GetProperty("params").GetProperty("hwnd").GetInt64() == 555L &&
                move.Value.GetProperty("params").GetProperty("mode").GetString() == "auto", "moveWindow payload");
        var audio = TestSupport.LastCall(calls, "routeAudio");
        t.Check(audio is not null && audio.Value.GetProperty("params").GetProperty("sessionId").GetInt64() == 1L &&
                audio.Value.GetProperty("params").GetProperty("displayId").GetString() == "DISPLAY1", "routeAudio payload");

        await client.RequestRawAsync("test:updateSession", new
        {
            sessionId = 1,
            active = new[] { FeatureNames.ActivationShield, FeatureNames.XInputBackground, FeatureNames.XInputSlotLock, FeatureNames.BlockMouse },
            failed = new[] { FeatureNames.BlockMouse },
            detectedApis = new[] { "directInput8" },
            counters = new { xinputReads = 3, directInputReads = 1 },
        });
        snap = session.Snapshot();
        t.Eq(snap.Features.First(f => f.Name == FeatureNames.XInputBackground).State, "active", "xinputBackground active after reads");
        var blockMouse = snap.Features.First(f => f.Name == FeatureNames.BlockMouse);
        t.Eq(blockMouse.State, "failed", "failed feature reported");
        t.Eq(blockMouse.Reason, "hookFailed", "failed feature reason");
        t.Eq(snap.Counters?.XinputReads, 3L, "sessionStatus counters updated");
        t.Eq(snap.Counters?.DirectInputReads, 1L, "sessionStatus directInputReads updated");
        t.Check(snap.DetectedApis.Contains("directInput8"), "detected APIs updated");
        t.Eq(snap.Status?.SessionId, 1L, "raw status stored");

        await session.StopAsync();
        snap = session.Snapshot();
        t.Eq(snap.Phase, IsolationPhase.Ended, "stop ends the session");
        t.Eq(snap.EndedReason, SessionEndReasons.Stopped, "ended reason stopped");
        t.Eq(snap.ErrorCode, null, "clean stop has no error code");
        t.Eq(snap.AudioDevice, null, "stop clears audio device");
        t.Check(snap.Features.All(f => f.State == "off" && f.Reason is null), "ended features all off");
        t.Eq(snap.SessionId, null, "ended session clears session id");
        await TestSupport.WaitUntilAsync(() => outcomes.Any(o => o.ExeName == "game.exe"), "outcome emitted on stop");
        t.Check(outcomes.Any(o => o.ExeName == "game.exe" && o.Outcome == "limited"), "failed feature yields limited outcome");
        calls = await TestSupport.CallsAsync(client);
        t.Eq(TestSupport.CountCalls(calls, "restoreWindowRect"), 1, "window restored on clean stop");
        var restore = TestSupport.LastCall(calls, "restoreWindowRect");
        t.Check(restore is not null && restore.Value.GetProperty("params").GetProperty("hwnd").GetInt64() == 555L &&
                restore.Value.GetProperty("params").GetProperty("rect").GetProperty("x").GetInt32() == 10, "restore sends previous rect");

        session.Dismiss();
        snap = session.Snapshot();
        t.Eq(snap.Phase, IsolationPhase.Idle, "Dismiss returns to idle");
        t.Eq(snap.Target, null, "Dismiss clears target");
        t.Eq(snap.Status, null, "Dismiss clears status");
        t.Eq(snap.Counters, null, "Dismiss clears counters");
        t.Eq(snap.WindowMoved, false, "Dismiss clears windowMoved");
        t.Eq(snap.EndedReason, null, "Dismiss clears ended reason");
        t.Eq(phases.Last(), IsolationPhase.Idle, "Changed reported idle on dismiss");

        // processExited skips window restore.
        await client.RequestRawAsync("test:clearCalls", new { });
        var secondReq = TestSupport.Request(32, slot: 2, flags: TestSupport.Only(FeatureNames.XInputSlotLock), displayId: "DISPLAY2",
            moveWindow: true, restoreOnExit: true);
        await session.StartAsync(secondReq, TestSupport.Accept);
        t.Eq(session.Snapshot().SessionId, 2L, "second session id");
        await client.RequestRawAsync("test:emit", new
        {
            name = "sessionEnded",
            data = new { sessionId = 2, pid = 32, reason = "processExited" },
        });
        await TestSupport.WaitUntilAsync(() => session.Snapshot().Phase == IsolationPhase.Ended, "processExited ends session");
        snap = session.Snapshot();
        t.Eq(snap.EndedReason, "processExited", "ended reason processExited");
        t.Eq(snap.ErrorCode, null, "processExited is not an error");
        t.Eq(snap.ErrorMessage, null, "processExited has no error message");
        calls = await TestSupport.CallsAsync(client);
        t.Eq(TestSupport.CountCalls(calls, "restoreWindowRect"), 0, "processExited skips window restore");
        await TestSupport.WaitUntilAsync(() => outcomes.Any(o => o.ExeName == "game.exe" && o.Outcome == "works"),
            "works outcome emitted after processExited");
        session.Dismiss();

        // hookDisconnected ends with error code/message.
        await session.StartAsync(TestSupport.Request(33, flags: TestSupport.Only(FeatureNames.XInputSlotLock)), TestSupport.Accept);
        await client.RequestRawAsync("test:emit", new
        {
            name = "sessionEnded",
            data = new { sessionId = 3, pid = 33, reason = "hookDisconnected", message = "pipe closed" },
        });
        await TestSupport.WaitUntilAsync(() => session.Snapshot().Phase == IsolationPhase.Ended, "hookDisconnected ends session");
        snap = session.Snapshot();
        t.Eq(snap.EndedReason, "hookDisconnected", "hookDisconnected reason");
        t.Eq(snap.ErrorCode, "hookDisconnected", "hookDisconnected error code");
        t.Eq(snap.ErrorMessage, "pipe closed", "hookDisconnected error message");
        session.Dismiss();

        // Stop fallback when the helper does not send sessionEnded.
        await client.RequestRawAsync("test:stopWithoutEnded", new { enabled = true });
        await session.StartAsync(TestSupport.Request(34, flags: TestSupport.Only(FeatureNames.XInputSlotLock)), TestSupport.Accept);
        await session.StopAsync();
        snap = session.Snapshot();
        t.Eq(snap.Phase, IsolationPhase.Ended, "stop finishes locally when no sessionEnded arrives");
        t.Eq(snap.EndedReason, SessionEndReasons.Stopped, "fallback stop reason");
        await client.RequestRawAsync("test:stopWithoutEnded", new { enabled = false });
        session.Dismiss();

        // emergencyStop event only logs; the session stays running.
        await session.StartAsync(TestSupport.Request(35, flags: TestSupport.Only(FeatureNames.XInputSlotLock)), TestSupport.Accept);
        await client.RequestRawAsync("test:emit", new { name = "emergencyStop", data = new { stoppedSessions = 0 } });
        t.Eq(session.Snapshot().Phase, IsolationPhase.Running, "emergencyStop event alone does not end the session");
        await session.StopAsync();
        session.Dismiss();

        // Dismiss is a no-op while running and Failed before Start has no effect on Idle.
        await session.StartAsync(TestSupport.Request(36, flags: TestSupport.Only(FeatureNames.XInputSlotLock)), TestSupport.Accept);
        session.Dismiss();
        t.Eq(session.Snapshot().Phase, IsolationPhase.Running, "Dismiss ignores a running session");
        await session.StopAsync();
		session.Dismiss();
        session.Dismiss();
        t.Eq(session.Snapshot().Phase, IsolationPhase.Idle, "Dismiss on idle is a no-op");
        t.Check(log.All().Any(e => e.Message.Contains("Emergency stop")), "emergencyStop logged");
    }

    private static async Task SessionEventIsolation(TestContext t)
    {
        var log = new AppLog(null);
        await using var client = await TestSupport.StartFakeHelperAsync();
        var first = new IsolationSession(client, log, 0);
        var second = new IsolationSession(client, log, 1);
        t.Eq(first.Seat, 0, "first session seat 0");
        t.Eq(second.Seat, 1, "second session seat 1");

        var outcomesFirst = new ConcurrentQueue<SessionOutcome>();
        var outcomesSecond = new ConcurrentQueue<SessionOutcome>();
        first.Outcome += o => outcomesFirst.Enqueue(o);
        second.Outcome += o => outcomesSecond.Enqueue(o);

        await first.StartAsync(TestSupport.Request(41, slot: 0, flags: TestSupport.Only(FeatureNames.XInputSlotLock)), TestSupport.Accept);
        await second.StartAsync(TestSupport.Request(42, slot: 1), TestSupport.Accept);
        t.Eq(first.Snapshot().SessionId, 1L, "first session got id 1");
        t.Eq(second.Snapshot().SessionId, 2L, "second session got id 2");
        t.Eq(first.Snapshot().Phase, IsolationPhase.Running, "first running");
        t.Eq(second.Snapshot().Phase, IsolationPhase.Running, "second running");

        await client.RequestRawAsync("test:updateSession", new
        {
            sessionId = 2,
            active = new[] { FeatureNames.ActivationShield, FeatureNames.XInputBackground, FeatureNames.XInputSlotLock },
            counters = new { xinputReads = 5 },
        });
        t.Eq(second.Snapshot().Counters?.XinputReads, 5L, "second session accepts its status");
        t.Eq(first.Snapshot().Counters?.XinputReads, 0L, "first session ignores the other session's status");
        t.Eq(first.Snapshot().Features.First(f => f.Name == FeatureNames.XInputBackground).State, "off",
            "first session features unchanged by other status");

        await client.RequestRawAsync("test:emit", new
        {
            name = "sessionEnded",
            data = new { sessionId = 2, pid = 42, reason = "error", message = "other ended" },
        });
        await TestSupport.WaitUntilAsync(() => second.Snapshot().Phase == IsolationPhase.Ended, "second session ends on its own id");
        t.Eq(first.Snapshot().Phase, IsolationPhase.Running, "first session unaffected by second sessionEnded");
        t.Eq(first.Snapshot().ErrorCode, null, "first session has no error");
        await TestSupport.WaitUntilAsync(() => outcomesSecond.Any(), "second session emits outcome");
        t.Check(outcomesFirst.IsEmpty, "first session emitted no outcome yet");
        t.Eq(second.Snapshot().EndedReason, "error", "second ended reason");
        t.Eq(second.Snapshot().ErrorCode, "error", "second error code");
        t.Eq(second.Snapshot().ErrorMessage, "other ended", "second error message");

        await first.StopAsync();
        t.Eq(first.Snapshot().Phase, IsolationPhase.Ended, "first session stops independently");
        await TestSupport.WaitUntilAsync(() => outcomesFirst.Any(), "first outcome emitted");
        t.Check(outcomesFirst.Any(o => o.ExeName == "game.exe" && o.Outcome == "works"), "first session outcome works");
    }

    private static async Task HelperCrashEndsSession(TestContext t)
    {
        var log = new AppLog(null);
        await using var client = await TestSupport.StartFakeHelperAsync(restartBaseDelayMs: 25);
        var session = new IsolationSession(client, log);
        var outcomes = new ConcurrentQueue<SessionOutcome>();
        session.Outcome += o => outcomes.Enqueue(o);
        var pidBefore = (await client.HelloAsync()).Pid;
        await session.StartAsync(TestSupport.Request(51, flags: TestSupport.Only(FeatureNames.XInputSlotLock)), TestSupport.Accept);
        t.Eq(session.Snapshot().Phase, IsolationPhase.Running, "session running before helper exit");
        try
        {
            await client.RequestRawAsync("test:exit");
        }
        catch (HelperException)
        {
        }
        await TestSupport.WaitUntilAsync(() => session.Snapshot().Phase == IsolationPhase.Ended, "helper exit ends the session", 4000);
        var snap = session.Snapshot();
        t.Eq(snap.EndedReason, SessionEndReasons.HelperCrashed, "helper crash ended reason");
        t.Eq(snap.ErrorCode, SessionEndReasons.HelperCrashed, "helper crash error code");
        t.Eq(snap.ErrorMessage, SessionEndReasons.HelperCrashed, "helper crash error message");
        t.Eq(snap.SessionId, null, "helper crash clears session id");
        await TestSupport.WaitUntilAsync(() => outcomes.Any(o => o.ExeName == "game.exe" && o.Outcome == "works"), "crash emits outcome");
        t.Check(outcomes.Any(o => o.ExeName == "game.exe" && o.Outcome == "works"), "outcome works after crash");

        await TestSupport.WaitUntilAsync(() => client.State.Status == BackendStatus.Ready, "helper restarts after crash", 4000);
        var pidAfter = (await client.HelloAsync()).Pid;
        t.Check(pidBefore != pidAfter, "restarted helper is a new process");
        session.Dismiss();
        t.Eq(session.Snapshot().Phase, IsolationPhase.Idle, "dismiss after crash returns to idle");
        await session.StartAsync(TestSupport.Request(52, flags: TestSupport.Only(FeatureNames.XInputSlotLock)), TestSupport.Accept);
        t.Eq(session.Snapshot().Phase, IsolationPhase.Running, "session can start again on restarted helper");
        await session.StopAsync();
    }

    private static async Task HelperClientBasics(TestContext t)
    {
        await using var client = await TestSupport.StartFakeHelperAsync();
        t.Eq(client.State.Status, BackendStatus.Ready, "ready after start");
        t.Eq(client.State.Reason, null, "ready has no reason");
        t.Eq(client.State.HelperVersion, "9.9.9-test", "state helper version");
        t.Eq(client.State.WindowsBuild, 22631, "state windows build");
        t.Eq(client.State.IsElevated, false, "state elevated false");
        t.Eq(client.State.HookDllFound, true, "hook dll found");
        t.Eq(client.State.EmergencyHotkey, "Ctrl+Alt+F12", "state emergency hotkey");
        t.Eq(client.State.EmergencyHotkeyRegistered, false, "hotkey not registered");
        t.Check(client.ExecutablePath is not null, "ExecutablePath exposed");

        var hello = await client.HelloAsync();
        t.Eq(hello.ProtocolVersion, 1, "hello protocol 1");
        t.Eq(hello.HelperVersion, "9.9.9-test", "hello helper version");
        t.Eq(hello.HookProtocolVersion, 1, "hello hook protocol");
        t.Eq(hello.Architecture, "x64", "hello architecture");
        t.Eq(hello.EmergencyHotkey, "Ctrl+Alt+F12", "hello hotkey");
        t.Check(hello.Pid > 0 && hello.Pid != Environment.ProcessId, "hello pid is the helper process");

        var ping = await client.RequestAsync<PingResult>("ping");
        t.Check(ping.UptimeMs >= 0, "ping uptime non-negative");
        var raw = await client.RequestRawAsync("ping");
        t.Check(raw.ValueKind == JsonValueKind.Object && raw.TryGetProperty("uptimeMs", out _), "RequestRawAsync returns JsonElement");

        var err = await t.ThrowsAsync<HelperException>(
            () => client.RequestRawAsync("test:error", new { code = "customCode", message = "boom" }), "error response throws");
        t.Eq(err?.Code, "customCode", "helper error code preserved");
        t.Eq(err?.Message, "boom", "helper error message preserved");

        var unknown = await t.ThrowsAsync<HelperException>(() => client.RequestRawAsync("noSuchMethod"), "unknown method throws");
        t.Eq(unknown?.Code, "unknownMethod", "unknown method code");

        var mismatch = await t.ThrowsAsync<HelperException>(() => client.RequestAsync<int>("ping"), "shape mismatch throws");
        t.Eq(mismatch?.Code, "protocolMismatch", "protocolMismatch code");

        var timeout = await t.ThrowsAsync<HelperException>(
            () => client.RequestRawAsync("test:hang", new { }, TimeSpan.FromMilliseconds(120)), "hung request times out");
        t.Eq(timeout?.Code, "helperTimeout", "helperTimeout code");
        var pingAfter = await client.RequestAsync<PingResult>("ping");
        t.Check(pingAfter.UptimeMs >= 0, "request works after a timeout");

        var concurrent = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => client.RequestAsync<PingResult>("ping")));
        t.Eq(concurrent.Length, 12, "12 concurrent requests complete");
        t.Check(concurrent.All(p => p.UptimeMs >= 0), "all concurrent responses valid");

        await client.StopAsync();
        t.Eq(client.State.Status, BackendStatus.Unavailable, "stop marks backend unavailable");
        t.Eq(client.State.Reason, "stopped", "stop reason stopped");
        var afterStop = await t.ThrowsAsync<HelperException>(() => client.RequestAsync<PingResult>("ping"), "request after stop refused");
        t.Eq(afterStop?.Code, "backendUnavailable", "backendUnavailable after stop");
    }

    private static async Task HelperClientVariants(TestContext t)
    {
        await using (var hookMissing = await TestSupport.StartFakeHelperAsync("--hook-missing"))
        {
            t.Eq(hookMissing.State.Status, BackendStatus.Ready, "hook missing still ready");
            t.Eq(hookMissing.State.Reason, "hookMissing", "hookMissing reason");
            t.Eq(hookMissing.State.HookDllFound, false, "hookDllFound false");
            t.Eq((await hookMissing.HelloAsync()).HookDllFound, false, "hello hookDllFound false");
        }

        var dir = t.TempDir();
        await using (var missing = new HelperClient(Path.Combine(dir, "nope.exe"), new AppLog(null)))
        {
            await missing.StartAsync();
            t.Eq(missing.State.Status, BackendStatus.Unavailable, "missing helper is unavailable");
            t.Eq(missing.State.Reason, "helperMissing", "missing helper reason");
            var failed = await t.ThrowsAsync<HelperException>(() => missing.HelloAsync(), "hello on missing helper fails");
            t.Eq(failed?.Code, "backendUnavailable", "hello missing helper error code");
        }

        var (protoExe, protoArgs) = TestSupport.FakeHelperCommand("--protocol=2");
        await using (var badProto = new HelperClient(protoExe, new AppLog(null), protoArgs, 20, 5000, 1000))
        {
            var states = new ConcurrentQueue<string>();
            badProto.StateChanged += s => states.Enqueue($"{s.Status}:{s.Reason}");
            await badProto.StartAsync();
            await TestSupport.WaitUntilAsync(() => badProto.State.Status == BackendStatus.Crashed, "protocol mismatch ends crashed", 4000);
            t.Check(badProto.State.Reason is "helperCrashLoop" or "helperStartFailed", $"protocol mismatch reason ({badProto.State.Reason})");
            t.Check(states.Any(s => s.StartsWith("restarting")), "protocol mismatch restarted before giving up");
        }

        var (crashExe, crashArgs) = TestSupport.FakeHelperCommand("--crash");
        var crashed = new HelperClient(crashExe, new AppLog(null), crashArgs, 30, 5000, 1000);
        var crashStates = new ConcurrentQueue<string>();
        crashed.StateChanged += s => crashStates.Enqueue($"{s.Status}:{s.Reason}");
        await crashed.StartAsync();
        await TestSupport.WaitUntilAsync(() => crashed.State.Status == BackendStatus.Crashed, "crash loop ends crashed", 4000);
        t.Eq(crashed.State.Reason, "helperCrashLoop", "crash loop reason");
        t.Check(crashStates.Any(s => s == "restarting:helperExited"), "crash loop passed through restarting");
        t.Check(crashStates.Count(s => s == "restarting:helperExited") == 3, "three restarts before giving up");
        await crashed.DisposeAsync();
    }

    private static async Task HelperClientRestart(TestContext t)
    {
        var states = new ConcurrentQueue<string>();
        await using var client = await TestSupport.StartFakeHelperAsync(restartBaseDelayMs: 25);
        client.StateChanged += s => states.Enqueue($"{s.Status}:{s.Reason}");
        var pid1 = (await client.HelloAsync()).Pid;
        try
        {
            await client.RequestRawAsync("test:exit");
        }
        catch (HelperException)
        {
        }
        await TestSupport.WaitUntilAsync(
            () => client.State.Status == BackendStatus.Ready && states.Any(s => s.StartsWith("restarting")),
            "helper restarts after unexpected exit", 4000);
        var pid2 = (await client.HelloAsync()).Pid;
        t.Check(pid1 != pid2, "restart spawns a new helper process");
        t.Check(states.Any(s => s == "restarting:helperExited"), "restarting state with helperExited reason");
        t.Eq(client.State.Status, BackendStatus.Ready, "restarted helper ready");

        var pidBefore = (await client.HelloAsync()).Pid;
        await client.StartAsync();
        var pidAfter = (await client.HelloAsync()).Pid;
        t.Check(pidBefore != pidAfter, "StartAsync stops the old helper and starts a new one");
        t.Eq(client.State.Status, BackendStatus.Ready, "replacement helper is ready");
        var ping = await client.RequestAsync<PingResult>("ping");
        t.Check(ping.UptimeMs >= 0, "replacement answers requests");
    }

    private static async Task HelperClientPingAndDispose(TestContext t)
    {
        var states = new ConcurrentQueue<string>();
        await using (var client = await TestSupport.StartFakeHelperAsync(restartBaseDelayMs: 25, pingIntervalMs: 60, pingTimeoutMs: 80))
        {
            client.StateChanged += s => states.Enqueue($"{s.Status}:{s.Reason}");
            var pid1 = (await client.HelloAsync()).Pid;
            await client.RequestRawAsync("test:hangPing", new { enabled = true });
            await TestSupport.WaitUntilAsync(
                () => client.State.Status == BackendStatus.Ready && states.Any(s => s.StartsWith("restarting")),
                "unresponsive helper is killed and restarted", 5000);
            var pid2 = (await client.HelloAsync()).Pid;
            t.Check(pid1 != pid2, "ping watchdog replaced the helper process");
            await Task.Delay(260);
            t.Eq(client.State.Status, BackendStatus.Ready, "replacement stays ready after several pings");
            t.Check((await client.HelloAsync()).Pid == pid2, "replacement keeps answering pings");
        }

        var (exe, args) = TestSupport.FakeHelperCommand();
        var faulty = new HelperClient(exe, new AppLog(null), args, 25, 5000, 1000);
        var thrown = 0;
        faulty.StateChanged += _ =>
        {
            Interlocked.Increment(ref thrown);
            throw new InvalidOperationException("handler blew up");
        };
        var seen = 0;
        faulty.StateChanged += _ => Interlocked.Increment(ref seen);
        var events = new ConcurrentQueue<string>();
        faulty.EventReceived += _ => throw new InvalidOperationException("event handler blew up");
        faulty.EventReceived += e => events.Enqueue(e.Name);
        await faulty.StartAsync();
        t.Eq(faulty.State.Status, BackendStatus.Ready, "startup succeeds despite throwing StateChanged handler");
        t.Check(thrown > 0 && seen >= 2, "other StateChanged handlers still called");
        await faulty.RequestRawAsync("test:emit", new { name = "customEvent", data = new { value = 1 } });
        t.Check(events.Contains("customEvent"), "EventReceived still reaches other handlers");
        await faulty.DisposeAsync();
        await faulty.DisposeAsync();
        t.Eq(faulty.State.Status, BackendStatus.Unavailable, "disposed client is unavailable");
        var afterDispose = await t.ThrowsAsync<HelperException>(() => faulty.RequestAsync<PingResult>("ping"), "request after dispose fails");
        t.Eq(afterDispose?.Code, "backendUnavailable", "request after dispose code");
        var restart = await t.ThrowsAsync<ObjectDisposedException>(() => faulty.StartAsync(), "StartAsync after dispose throws");
        t.Check(restart is not null, "ObjectDisposedException raised after dispose");
    }
}
