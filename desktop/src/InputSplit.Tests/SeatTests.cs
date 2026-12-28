using System.Collections.Concurrent;
using System.Text.Json;
using InputSplit.Core;

namespace InputSplit.Tests;

internal static class SeatTests
{
    public static void Register(TestRunner runner)
    {
        runner.Add("SeatRules taken phases and conflict matrix", RulesMatrix);
        runner.Add("SeatRules second copy placement", SecondCopyRules);
        runner.AddAsync("SeatCoordinator lifecycle, conflicts and event isolation", CoordinatorLifecycle);
    }

    private static SessionSnapshot Snap(IsolationPhase phase, int? pid = 1, int? slot = 0, bool reads = true) => new(
        phase,
        phase is IsolationPhase.Idle or IsolationPhase.Ended or IsolationPhase.Failed ? null : 1L,
        pid is null ? null : new TargetRef(pid.Value, 1, "Game", $"game{pid}.exe", null),
        slot,
        null,
        null,
        [new FeatureReport(FeatureNames.XInputBackground, reads ? "active" : "off", null)],
        [],
        [],
        null,
        null,
        null,
        null,
        null,
        [],
        false,
        null);

    private static void RulesMatrix(TestContext t)
    {
        t.Eq(SeatRules.SeatCount, 2, "seat count is 2");
        t.Eq(SeatRules.IsSeatTaken(IsolationPhase.Idle), false, "idle seat is free");
        t.Eq(SeatRules.IsSeatTaken(IsolationPhase.Checking), true, "checking seat is taken");
        t.Eq(SeatRules.IsSeatTaken(IsolationPhase.Starting), true, "starting seat is taken");
        t.Eq(SeatRules.IsSeatTaken(IsolationPhase.Running), true, "running seat is taken");
        t.Eq(SeatRules.IsSeatTaken(IsolationPhase.Stopping), true, "stopping seat is taken");
        t.Eq(SeatRules.IsSeatTaken(IsolationPhase.Ended), false, "ended seat is free");
        t.Eq(SeatRules.IsSeatTaken(IsolationPhase.Failed), false, "failed seat is free");
        t.Eq(SeatRules.IsSeatTaken(SessionSnapshot.Idle), false, "idle snapshot is free");
        t.Eq(SeatRules.IsSeatTaken(Snap(IsolationPhase.Checking)), true, "checking snapshot is taken");

        var candidate = new SeatCandidate(2, 1, true);
        t.Eq(SeatRules.Conflict(candidate, SessionSnapshot.Idle), null, "free seat accepts anything");
        t.Eq(SeatRules.Conflict(candidate, Snap(IsolationPhase.Ended, 2, 1)), null, "ended seat accepts anything");
        t.Eq(SeatRules.Conflict(candidate, Snap(IsolationPhase.Failed, 2, 1)), null, "failed seat accepts anything");
        t.Eq(SeatRules.Conflict(candidate, Snap(IsolationPhase.Running, 1, 0)), null, "two games on two controllers");
        t.Eq(SeatRules.Conflict(candidate, Snap(IsolationPhase.Running, 2, 0)), SeatConflict.SameGame, "same pid is sameGame");
        t.Eq(SeatRules.Conflict(new SeatCandidate(2, 1, false), Snap(IsolationPhase.Running, 2, 0)), SeatConflict.SameGame,
            "same pid is sameGame even without controller reads");
        t.Eq(SeatRules.Conflict(candidate, Snap(IsolationPhase.Running, 1, 1)), SeatConflict.ControllerInUse, "same slot is controllerInUse");
        t.Eq(SeatRules.Conflict(candidate, Snap(IsolationPhase.Running, 1, null)), SeatConflict.ControllerShared, "other without slot is controllerShared");
        t.Eq(SeatRules.Conflict(new SeatCandidate(2, null, true), Snap(IsolationPhase.Running, 1, 0)), SeatConflict.ControllerShared,
            "candidate without slot is controllerShared");
        t.Eq(SeatRules.Conflict(candidate, Snap(IsolationPhase.Running, 1, 1, reads: false)), null,
            "other not reading controller allows anything");
        t.Eq(SeatRules.Conflict(new SeatCandidate(2, 1, false), Snap(IsolationPhase.Running, 1, 1)), null,
            "candidate not reading controller allows anything");
        t.Eq(SeatRules.Conflict(candidate, Snap(IsolationPhase.Checking, 1, 0)), null, "checking other with another slot is free");
        t.Eq(SeatRules.Conflict(candidate, Snap(IsolationPhase.Checking, 2, 0)), SeatConflict.SameGame, "checking other with same pid conflicts");
        t.Eq(SeatRules.Conflict(candidate, Snap(IsolationPhase.Running, 1, 0, reads: false)), null,
            "xinputBackground off allows shared controller");

        t.Eq(SeatRules.ConflictCode(SeatConflict.SameGame), "sameGame", "sameGame code");
        t.Eq(SeatRules.ConflictCode(SeatConflict.ControllerShared), "controllerShared", "controllerShared code");
        t.Eq(SeatRules.ConflictCode(SeatConflict.ControllerInUse), "controllerInUse", "controllerInUse code");
        t.Eq(SeatRules.ConflictMessage(SeatConflict.SameGame), "This game is already isolated for the other player.", "sameGame message");
        t.Eq(SeatRules.ConflictMessage(SeatConflict.ControllerShared),
            "Both games would read every controller: choose a controller for each.", "controllerShared message");
        t.Eq(SeatRules.ConflictMessage(SeatConflict.ControllerInUse), "The other player already uses this controller.", "controllerInUse message");

        var request = TestSupport.Request(5, slot: 2, slotLock: true, xinputBackground: true, flags: TestSupport.Only(FeatureNames.XInputSlotLock));
        var c = SeatRules.CandidateFor(request);
        t.Eq(c.Pid, 5, "CandidateFor pid");
        t.Eq(c.ControllerSlot, 2, "CandidateFor locked slot");
        t.Eq(c.ReadsController, false, "CandidateFor reads flag from xinputBackground");
        var unlocked = TestSupport.Request(5, slot: 2, slotLock: false);
        t.Eq(SeatRules.CandidateFor(unlocked).ControllerSlot, null, "CandidateFor null slot when lock off");
        var noBackground = TestSupport.Request(5, slot: 2, xinputBackground: false);
        t.Eq(SeatRules.CandidateFor(noBackground).ReadsController, false, "CandidateFor reads false when xinputBackground off");
    }

    private static void SecondCopyRules(TestContext t)
    {
        t.Eq(SeatRules.PlaysExe([Snap(IsolationPhase.Running, 50)], "game50.exe"), true, "taken seat plays exe case-insensitively");
        t.Eq(SeatRules.PlaysExe([Snap(IsolationPhase.Idle, 50)], "game50.exe"), false, "idle seat does not play exe");
        t.Eq(SeatRules.PlaysExe([Snap(IsolationPhase.Running, 50)], "other.exe"), false, "other exe is not a second copy");

        t.Eq(SeatRules.SecondCopySlot(2, [0], [0, 1, 2]), 2, "profile slot stays when the other seat uses another slot");
        t.Eq(SeatRules.SecondCopySlot(0, [0], [0, 2]), 2, "used profile slot falls back to the first free connected slot");
        t.Eq(SeatRules.SecondCopySlot(null, [0], [0, 1]), 1, "any-controller profile gets the first free connected slot");
        t.Eq(SeatRules.SecondCopySlot(0, [0, null], [0, 1]), 1, "null slots do not block a free slot");
        t.Eq(SeatRules.SecondCopySlot(null, [0, 1], [0, 1]), null, "no free connected slot yields null");
        t.Eq(SeatRules.SecondCopySlot(0, [0], []), null, "no connected controllers yields null");

        var displays = new List<DisplayInfo>
        {
            new() { Id = "DISPLAY1", Name = "Desk", IsPrimary = true },
            new() { Id = "DISPLAY3", Name = "TV", IsPrimary = false },
            new() { Id = "DISPLAY4", Name = "Side TV", IsPrimary = false },
        };
        t.Eq(SeatRules.SecondCopyDisplay("DISPLAY3", ["DISPLAY1"], displays), "DISPLAY3", "profile display stays when free");
        t.Eq(SeatRules.SecondCopyDisplay("DISPLAY3", ["DISPLAY3"], displays), "DISPLAY4", "used display falls back to a free secondary screen");
        t.Eq(SeatRules.SecondCopyDisplay("DISPLAY1", ["DISPLAY1"], displays), "DISPLAY3", "used primary falls back to a free secondary screen");
        t.Eq(SeatRules.SecondCopyDisplay("DISPLAY4", ["DISPLAY3", "DISPLAY4"], displays), null, "no free secondary screen leaves the window in place");
        t.Eq(SeatRules.SecondCopyDisplay(null, ["DISPLAY3"], displays), null, "profile without a display stays without one");
    }

    private static async Task CoordinatorLifecycle(TestContext t)
    {
        var log = new AppLog(null);
        await using var client = await TestSupport.StartFakeHelperAsync();
        var coordinator = new SeatCoordinator(client, log);
        var changes = new List<SeatChange>();
        var changesLock = new object();
        coordinator.Changed += change =>
        {
            lock (changesLock) changes.Add(change);
        };
        var outcomes = new ConcurrentQueue<SessionOutcome>();
        coordinator.Outcome += outcome => outcomes.Enqueue(outcome);

        bool HasChange(int seat, IsolationPhase phase)
        {
            lock (changesLock) return changes.Any(c => c.Seat == seat && c.Snapshot.Phase == phase);
        }

        t.Eq(coordinator.Snapshot(0).Phase, IsolationPhase.Idle, "seat 0 starts idle");
        t.Eq(coordinator.Snapshot(1).Phase, IsolationPhase.Idle, "seat 1 starts idle");
        t.Eq(coordinator.All().Count, 2, "All returns two snapshots");
        t.Eq(coordinator.AnyTaken, false, "no seat taken initially");
        t.Eq(coordinator.FreeSeat(true), 0, "free seat with two players is 0");
        t.Eq(coordinator.FreeSeat(false), 0, "free seat single-player is 0");
        t.Eq(coordinator.SeatForSlot(0), null, "no seat owns slot 0 initially");
        t.Eq(coordinator.LastStart, null, "no last start initially");
        t.Eq(coordinator.LastSeat, 0, "last seat starts at 0");

        var req0 = TestSupport.Request(100, slot: 0);
        var s0 = await coordinator.StartAsync(0, req0, TestSupport.Accept);
        t.Eq(s0.Phase, IsolationPhase.Running, "seat 0 running");
        t.Eq(s0.SessionId, 1L, "seat 0 got helper session 1");
        t.Eq(s0.Target?.Pid, 100, "seat 0 target pid");
        t.Eq(s0.ControllerSlot, 0, "seat 0 controller slot");
        t.Check(ReferenceEquals(coordinator.LastStart, req0), "LastStart is the seat 0 request");
        t.Eq(coordinator.LastSeat, 0, "LastSeat 0");
        t.Eq(coordinator.AnyTaken, true, "any taken with seat 0 live");
        t.Eq(coordinator.FreeSeat(true), 1, "seat 1 is free");
        t.Eq(coordinator.FreeSeat(false), null, "single-player has no free seat");
        t.Eq(coordinator.SeatForSlot(0), 0, "seat 0 owns slot 0");
        t.Eq(coordinator.SeatForSlot(1), null, "nobody owns slot 1");
        t.Check(HasChange(0, IsolationPhase.Checking), "Changed reported checking for seat 0");
        t.Check(HasChange(0, IsolationPhase.Starting), "Changed reported starting for seat 0");
        t.Check(HasChange(0, IsolationPhase.Running), "Changed reported running for seat 0");

        var reqSame = TestSupport.Request(100, slot: 1);
        var same = await coordinator.StartAsync(1, reqSame, TestSupport.Accept);
        t.Eq(same.Phase, IsolationPhase.Failed, "same game conflict fails the start");
        t.Eq(same.ErrorCode, "sameGame", "same game error code");
        t.Eq(same.ErrorMessage, "This game is already isolated for the other player.", "same game error message");
        t.Eq(same.Target?.Pid, 100, "failed conflict snapshot keeps the target");
        t.Eq(coordinator.LastSeat, 1, "LastSeat updates on failed start");
        t.Check(ReferenceEquals(coordinator.LastStart, reqSame), "LastStart updates on failed start");
        t.Eq(coordinator.Snapshot(0).Phase, IsolationPhase.Running, "seat 0 unaffected by seat 1 conflict");
        t.Check(HasChange(1, IsolationPhase.Failed), "Changed reported failed for seat 1");
        t.Eq(coordinator.Dismiss(1).Phase, IsolationPhase.Idle, "Dismiss clears failed seat 1");
        t.Eq(coordinator.Snapshot(1).Target, null, "dismiss clears target");

        var inUse = await coordinator.StartAsync(1, TestSupport.Request(200, slot: 0), TestSupport.Accept);
        t.Eq(inUse.Phase, IsolationPhase.Failed, "controller in use fails");
        t.Eq(inUse.ErrorCode, "controllerInUse", "controller in use code");
        t.Eq(inUse.ErrorMessage, "The other player already uses this controller.", "controller in use message");
        coordinator.Dismiss(1);

        var shared = await coordinator.StartAsync(1, TestSupport.Request(201, slot: 0, slotLock: false), TestSupport.Accept);
        t.Eq(shared.Phase, IsolationPhase.Failed, "controller shared fails");
        t.Eq(shared.ErrorCode, "controllerShared", "controller shared code");
        t.Eq(shared.ErrorMessage, "Both games would read every controller: choose a controller for each.", "controller shared message");
        coordinator.Dismiss(1);

        var sharedNull = await coordinator.StartAsync(1, TestSupport.Request(202, slot: null, slotLock: true), TestSupport.Accept);
        t.Eq(sharedNull.Phase, IsolationPhase.Failed, "null slot with lock on is controllerShared");
        t.Eq(sharedNull.ErrorCode, "controllerShared", "null slot conflict code");
        coordinator.Dismiss(1);

        var reqSeat1 = TestSupport.Request(200, slot: 1);
        var s1 = await coordinator.StartAsync(1, reqSeat1, TestSupport.Accept);
        t.Eq(s1.Phase, IsolationPhase.Running, "seat 1 running on other controller");
        t.Eq(s1.SessionId, 2L, "seat 1 got helper session 2");
        t.Eq(coordinator.AnyTaken, true, "both seats taken");
        t.Eq(coordinator.FreeSeat(true), null, "no free seat with both live");
        t.Eq(coordinator.SeatForSlot(1), 1, "seat 1 owns slot 1");
        t.Check(ReferenceEquals(coordinator.LastStart, reqSeat1), "LastStart is seat 1 request");

        // Session 2 status must only touch seat 1.
        await client.RequestRawAsync("test:updateSession", new
        {
            sessionId = 2,
            active = new[] { FeatureNames.ActivationShield, FeatureNames.XInputBackground, FeatureNames.XInputSlotLock },
            counters = new { xinputReads = 5 },
        });
        var afterSeat1Update = coordinator.Snapshot(1);
        t.Eq(afterSeat1Update.Counters?.XinputReads, 5L, "seat 1 receives its own sessionStatus counters");
        t.Eq(afterSeat1Update.Features.First(f => f.Name == FeatureNames.XInputBackground).State, "active",
            "seat 1 xinputBackground active after reads");
        t.Eq(coordinator.Snapshot(0).Counters?.XinputReads, 0L, "seat 0 ignores seat 1 status counters");
        t.Eq(coordinator.Snapshot(0).Features.First(f => f.Name == FeatureNames.XInputBackground).State, "pending",
            "seat 0 xinputBackground stays pending");

        // Session 1 status must only touch seat 0.
        await client.RequestRawAsync("test:updateSession", new
        {
            sessionId = 1,
            active = new[] { FeatureNames.ActivationShield, FeatureNames.XInputBackground, FeatureNames.XInputSlotLock },
            counters = new { xinputReads = 7 },
        });
        t.Eq(coordinator.Snapshot(0).Counters?.XinputReads, 7L, "seat 0 receives its own status");
        t.Eq(coordinator.Snapshot(1).Counters?.XinputReads, 5L, "seat 1 ignores seat 0 status");

        await client.RequestRawAsync("test:emit", new
        {
            name = "sessionEnded",
            data = new { sessionId = 999, pid = 200, reason = "stopped" },
        });
        await Task.Delay(60);
        t.Eq(coordinator.Snapshot(0).Phase, IsolationPhase.Running, "unknown sessionEnded ignored by seat 0");
        t.Eq(coordinator.Snapshot(1).Phase, IsolationPhase.Running, "unknown sessionEnded ignored by seat 1");

        await client.RequestRawAsync("test:emit", new
        {
            name = "sessionStatus",
            data = new
            {
                sessionId = 999,
                pid = 1,
                requested = new[] { FeatureNames.XInputSlotLock },
                active = new[] { FeatureNames.XInputSlotLock },
                failed = Array.Empty<string>(),
                detectedApis = Array.Empty<string>(),
                counters = new { xinputReads = 999 },
                subclassedWindows = 1,
            },
        });
        await Task.Delay(60);
        t.Eq(coordinator.Snapshot(0).Counters?.XinputReads, 7L, "unknown sessionStatus ignored by seat 0");
        t.Eq(coordinator.Snapshot(1).Counters?.XinputReads, 5L, "unknown sessionStatus ignored by seat 1");

        var stopped1 = await coordinator.StopAsync(1);
        t.Eq(stopped1.Phase, IsolationPhase.Ended, "seat 1 stopped");
        t.Eq(stopped1.EndedReason, SessionEndReasons.Stopped, "seat 1 ended reason stopped");
        t.Eq(coordinator.Snapshot(0).Phase, IsolationPhase.Running, "seat 0 keeps running when seat 1 stops");
        var callsAfterStop = await TestSupport.CallsAsync(client);
        var lastStop = TestSupport.LastCall(callsAfterStop, "stopIsolation");
        t.Check(lastStop is not null && lastStop.Value.GetProperty("params").GetProperty("sessionId").GetInt64() == 2L,
            "stopIsolation sent seat 1 session id");
        t.Eq(coordinator.FreeSeat(true), 1, "seat 1 free after stop");
        t.Eq(coordinator.SeatForSlot(1), null, "seat 1 no longer owns slot 1");
        t.Eq(coordinator.Dismiss(1).Phase, IsolationPhase.Idle, "seat 1 dismissed");

        var s1again = await coordinator.StartAsync(1, TestSupport.Request(300, slot: 2), TestSupport.Accept);
        t.Eq(s1again.Phase, IsolationPhase.Running, "seat 1 starts again");
        t.Eq(s1again.SessionId, 3L, "helper allocated session 3");
        await coordinator.StopAllAsync();
        t.Eq(coordinator.Snapshot(0).Phase, IsolationPhase.Ended, "StopAll stops seat 0");
        t.Eq(coordinator.Snapshot(1).Phase, IsolationPhase.Ended, "StopAll stops seat 1");
        t.Eq(coordinator.AnyTaken, false, "no seat taken after StopAll");
        t.Eq(coordinator.FreeSeat(true), 0, "seat 0 free after StopAll");
        coordinator.Dismiss(0);
        coordinator.Dismiss(1);

        // Outcomes: neither xinputBackground-only-without-reads => limited, minimal feature with reads => works.
        var limitedReq = TestSupport.Request(400, slot: 0, exe: "limited.exe",
            flags: TestSupport.Only(FeatureNames.ActivationShield, FeatureNames.XInputBackground, FeatureNames.XInputSlotLock));
        var limitedSnap = await coordinator.StartAsync(0, limitedReq, TestSupport.Accept);
        t.Eq(limitedSnap.Phase, IsolationPhase.Running, "limited-outcome session running");
        var limitedEnded = await coordinator.StopAsync(0);
        t.Eq(limitedEnded.Phase, IsolationPhase.Ended, "limited-outcome session ended");
        coordinator.Dismiss(0);
        t.Check(outcomes.Any(o => o.ExeName == "limited.exe" && o.Outcome == "limited"),
            "outcome limited forwarded for xinputBackground without reads");

        var worksReq = TestSupport.Request(401, slot: 0, exe: "works.exe", flags: TestSupport.Only(FeatureNames.XInputSlotLock));
        await coordinator.StartAsync(0, worksReq, TestSupport.Accept);
        await coordinator.StopAsync(0);
        coordinator.Dismiss(0);
        t.Check(outcomes.Any(o => o.ExeName == "works.exe" && o.Outcome == "works"),
            "outcome works forwarded");
        t.Check(outcomes.Any(o => o.ExeName == "game.exe" && o.Outcome == "works"),
            "earlier session outcome forwarded too");

        // Invalid seat indexes use the closed HelperException style.
        var badStart = await t.ThrowsAsync<HelperException>(() => coordinator.StartAsync(2, TestSupport.Request(1), TestSupport.Accept),
            "seat 2 start is rejected");
        t.Eq(badStart?.Code, "invalidSeat", "invalid seat code");
        var badSession = t.Throws<HelperException>(() => coordinator.Session(-1), "session -1 rejected");
        t.Eq(badSession?.Code, "invalidSeat", "invalid seat code from Session");
        t.Check(t.Throws<HelperException>(() => coordinator.Snapshot(2), "snapshot 2 rejected") is not null, "Snapshot rejects bad seat");
        t.Check(t.Throws<HelperException>(() => coordinator.Dismiss(2), "dismiss 2 rejected") is not null, "Dismiss rejects bad seat");

        // Concurrent starts of the same game must be serialised: exactly one wins.
        var race0 = coordinator.StartAsync(0, TestSupport.Request(500, slot: 0, exe: "race.exe", flags: TestSupport.Only(FeatureNames.XInputSlotLock)), TestSupport.Accept);
        var race1 = coordinator.StartAsync(1, TestSupport.Request(500, slot: 1, exe: "race.exe", flags: TestSupport.Only(FeatureNames.XInputSlotLock)), TestSupport.Accept);
        var raceResults = await Task.WhenAll(race0, race1);
        t.Eq(raceResults.Count(r => r.Phase == IsolationPhase.Running), 1, "race: exactly one seat starts");
        t.Eq(raceResults.Count(r => r.Phase == IsolationPhase.Failed && r.ErrorCode == "sameGame"), 1, "race: other seat refused sameGame");
    }
}
