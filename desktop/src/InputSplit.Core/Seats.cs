// Two-player seats, ported from src/shared/seats.ts and src/main/services/seats-service.ts.
//
// Seat 0 is always available; seat 1 only while "Two players" is on. Each seat owns one
// IsolationSession over the shared HelperClient. The helper protocol has no seat field:
// startIsolation allocates a session id and each session filters helper events by that id.
namespace InputSplit.Core;

public enum SeatConflict
{
    SameGame,
    ControllerShared,
    ControllerInUse,
}

/// <summary>A game that wants a seat: pid, controller slot (null = reads every controller) and whether it reads controllers.</summary>
public sealed record SeatCandidate(int Pid, int? ControllerSlot, bool ReadsController);

public static class SeatRules
{
    public const int SeatCount = 2;

    /// <summary>A seat is taken while its session is checking, starting, running or stopping.</summary>
    public static bool IsSeatTaken(IsolationPhase phase) =>
        phase is IsolationPhase.Checking or IsolationPhase.Starting or IsolationPhase.Running or IsolationPhase.Stopping;

    public static bool IsSeatTaken(SessionSnapshot view) => IsSeatTaken(view.Phase);

    /// <summary>Why <paramref name="candidate"/> cannot run next to the session in <paramref name="other"/>, or null if it can.</summary>
    public static SeatConflict? Conflict(SeatCandidate candidate, SessionSnapshot other)
    {
        if (!IsSeatTaken(other)) return null;
        if (other.Target?.Pid == candidate.Pid) return SeatConflict.SameGame;
        var otherReads = other.Features.Any(f => f.Name == FeatureNames.XInputBackground && f.State != "off");
        if (!candidate.ReadsController || !otherReads) return null;
        // Without a slot lock a game reads every controller, including the other player's.
        if (candidate.ControllerSlot is null || other.ControllerSlot is null) return SeatConflict.ControllerShared;
        if (candidate.ControllerSlot == other.ControllerSlot) return SeatConflict.ControllerInUse;
        return null;
    }

    public static string ConflictCode(SeatConflict conflict) => conflict switch
    {
        SeatConflict.SameGame => "sameGame",
        SeatConflict.ControllerShared => "controllerShared",
        SeatConflict.ControllerInUse => "controllerInUse",
        _ => "conflict",
    };

    public static string ConflictMessage(SeatConflict conflict) => conflict switch
    {
        SeatConflict.SameGame => "This game is already isolated for the other player.",
        SeatConflict.ControllerShared => "Both games would read every controller: choose a controller for each.",
        SeatConflict.ControllerInUse => "The other player already uses this controller.",
        _ => "The two seats conflict.",
    };

    public static SeatCandidate CandidateFor(StartRequest request) => new(
        request.Target.Pid,
        request.Features.XInputSlotLock ? request.ControllerSlot : null,
        request.Features.XInputBackground);

    /// <summary>True when a taken seat is already playing <paramref name="exeName"/>.</summary>
    public static bool PlaysExe(IReadOnlyList<SessionSnapshot> seats, string exeName) =>
        seats.Any(view => IsSeatTaken(view) && view.Target is not null &&
                          string.Equals(view.Target.ExeName, exeName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A controller for a second copy of the same game: the profile's own slot while no other
    /// seat uses it, otherwise a free connected slot.
    /// </summary>
    public static int? SecondCopySlot(int? profileSlot, IEnumerable<int?> usedSlots, IEnumerable<int> connectedSlots)
    {
        var used = usedSlots.Where(slot => slot is not null).Select(slot => slot!.Value).ToHashSet();
        if (profileSlot is int own && !used.Contains(own)) return own;
        foreach (var slot in connectedSlots)
            if (!used.Contains(slot)) return slot;
        return null;
    }

    /// <summary>
    /// A screen for a second copy of the same game: the profile's own while no other seat uses
    /// it, otherwise a free secondary screen. Null leaves the game window where it opens.
    /// </summary>
    public static string? SecondCopyDisplay(string? profileDisplayId, IEnumerable<string?> usedDisplays, IReadOnlyList<DisplayInfo> displays)
    {
        var used = usedDisplays.Where(id => !string.IsNullOrEmpty(id)).ToHashSet(StringComparer.OrdinalIgnoreCase)!;
        if (profileDisplayId is null || !used.Contains(profileDisplayId)) return profileDisplayId;
        return displays.FirstOrDefault(d => !d.IsPrimary && !used.Contains(d.Id))?.Id;
    }
}

/// <summary>Which seat changed and what its snapshot now is.</summary>
public sealed record SeatChange(int Seat, SessionSnapshot Snapshot);

public sealed class SeatCoordinator
{
    private readonly IsolationSession[] _sessions;
    private readonly AppLog _log;
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private int _lastSeat;

    public SeatCoordinator(HelperClient helper, AppLog log)
    {
        _log = log;
        _sessions = new IsolationSession[SeatRules.SeatCount];
        for (var seat = 0; seat < SeatRules.SeatCount; seat++)
        {
            var index = seat;
            var session = new IsolationSession(helper, log, index, request => ConflictFor(index, request));
            session.Changed += () => OnSessionChanged(index);
            session.Outcome += RaiseOutcome;
            _sessions[index] = session;
        }
    }

    /// <summary>Raised for every state change of either seat.</summary>
    public event Action<SeatChange>? Changed;

    /// <summary>Forwards each seat's compatibility outcome (works / limited / failed).</summary>
    public event Action<SessionOutcome>? Outcome;

    public IsolationSession Session(int seat)
    {
        ValidateSeat(seat);
        return _sessions[seat];
    }

    public SessionSnapshot Snapshot(int seat)
    {
        ValidateSeat(seat);
        return _sessions[seat].Snapshot();
    }

    public IReadOnlyList<SessionSnapshot> All() => _sessions.Select(s => s.Snapshot()).ToArray();

    /// <summary>True while any seat holds a game.</summary>
    public bool AnyTaken => _sessions.Any(s => SeatRules.IsSeatTaken(s.Snapshot()));

    /// <summary>The first seat that can take a new game, or null when every usable seat is busy.</summary>
    public int? FreeSeat(bool twoPlayers)
    {
        var usable = twoPlayers ? SeatRules.SeatCount : 1;
        for (var seat = 0; seat < usable; seat++)
        {
            if (!SeatRules.IsSeatTaken(_sessions[seat].Snapshot())) return seat;
        }
        return null;
    }

    /// <summary>The seat whose game is (or would be) locked to <paramref name="slot"/>.</summary>
    public int? SeatForSlot(int slot)
    {
        for (var seat = 0; seat < _sessions.Length; seat++)
        {
            var view = _sessions[seat].Snapshot();
            if (SeatRules.IsSeatTaken(view) && view.ControllerSlot == slot) return seat;
        }
        return null;
    }

    /// <summary>The most recent start request on any seat (the controller shortcut repeats it).</summary>
    public StartRequest? LastStart => _sessions[_lastSeat].LastStart;

    public int LastSeat => _lastSeat;

    public async Task<SessionSnapshot> StartAsync(
        int seat,
        StartRequest request,
        Func<RiskInfo, Task<bool>> confirmRisk,
        CancellationToken cancellationToken = default)
    {
        ValidateSeat(seat);
        Task startTask;
        await _startGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _lastSeat = seat;
            startTask = _sessions[seat].StartAsync(request, confirmRisk, cancellationToken);
        }
        finally
        {
            _startGate.Release();
        }
        await startTask.ConfigureAwait(false);
        return _sessions[seat].Snapshot();
    }

    public async Task<SessionSnapshot> StopAsync(int seat)
    {
        ValidateSeat(seat);
        await _sessions[seat].StopAsync().ConfigureAwait(false);
        return _sessions[seat].Snapshot();
    }

    public SessionSnapshot Dismiss(int seat)
    {
        ValidateSeat(seat);
        _sessions[seat].Dismiss();
        return _sessions[seat].Snapshot();
    }

    public async Task StopAllAsync()
    {
        await Task.WhenAll(_sessions.Select(s => s.StopAsync())).ConfigureAwait(false);
    }

    // -----------------------------------------------------------------------------------

    private HelperException? ConflictFor(int seat, StartRequest request)
    {
        var candidate = SeatRules.CandidateFor(request);
        for (var other = 0; other < _sessions.Length; other++)
        {
            if (other == seat) continue;
            var conflict = SeatRules.Conflict(candidate, _sessions[other].Snapshot());
            if (conflict is not null)
                return new HelperException(SeatRules.ConflictCode(conflict.Value), SeatRules.ConflictMessage(conflict.Value));
        }
        return null;
    }

    private void OnSessionChanged(int seat)
    {
        var change = new SeatChange(seat, _sessions[seat].Snapshot());
        if (Changed is null) return;
        foreach (var handler in Changed.GetInvocationList().Cast<Action<SeatChange>>())
        {
            try
            {
                handler(change);
            }
            catch (Exception ex)
            {
                _log.Error($"Seat handler failed: {ex.Message}");
            }
        }
    }

    private void RaiseOutcome(SessionOutcome outcome)
    {
        if (Outcome is null) return;
        foreach (var handler in Outcome.GetInvocationList().Cast<Action<SessionOutcome>>())
        {
            try
            {
                handler(outcome);
            }
            catch (Exception ex)
            {
                _log.Error($"Seat outcome handler failed: {ex.Message}");
            }
        }
    }

    private static void ValidateSeat(int seat)
    {
        if (seat is < 0 or >= SeatRules.SeatCount)
            throw new HelperException("invalidSeat", "Seat must be 0 or 1.");
    }
}
