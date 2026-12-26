// The isolation state machine for the desktop shell.
//
// Same contract as src/main/services/isolation-service.ts: "active" is only ever taken from
// the hook DLL's own sessionStatus, a start is refused when checkTarget reports a blocker,
// and an anti-cheat game with protection off requires an explicit confirmation. A helper
// crash ends the session honestly; the DLL has already disabled itself through its pipe.
using System.Text.Json;

namespace InputSplit.Core;

public sealed record SessionSnapshot(
    IsolationPhase Phase,
    long? SessionId,
    TargetRef? Target,
    int? ControllerSlot,
    string? DisplayId,
    DateTimeOffset? StartedAt,
    IReadOnlyList<FeatureReport> Features,
    IReadOnlyList<Finding> Warnings,
    IReadOnlyList<string> Limitations,
    string? ErrorCode,
    string? ErrorMessage,
    string? EndedReason,
    SessionStatus? Status,
    SessionCounters? Counters,
    IReadOnlyList<string> DetectedApis,
    bool WindowMoved,
    string? AudioDevice)
{
    public bool IsLive => Phase is IsolationPhase.Running or IsolationPhase.Starting or IsolationPhase.Stopping;
    public bool IsBusy => Phase is IsolationPhase.Checking or IsolationPhase.Starting or IsolationPhase.Stopping;

    public static SessionSnapshot Idle { get; } = new(
        IsolationPhase.Idle, null, null, null, null, null, [], [], [], null, null, null, null, null, [], false, null);
}

/// <summary>How a session went, for the compatibility memory (works / limited / failed).</summary>
public sealed record SessionOutcome(string ExeName, string Outcome);

public sealed class IsolationSession
{
    private readonly HelperClient _helper;
    private readonly AppLog _log;
    private readonly Func<StartRequest, HelperException?>? _conflict;
    private readonly object _gate = new();

    private IsolationPhase _phase = IsolationPhase.Idle;
    private long? _sessionId;
    private TargetRef? _target;
    private int? _controllerSlot;
    private string? _displayId;
    private DateTimeOffset? _startedAt;
    private List<FeatureReport> _features = [];
    private List<Finding> _warnings = [];
    private List<string> _limitations = [];
    private string? _errorCode;
    private string? _errorMessage;
    private string? _endedReason;
    private SessionStatus? _status;
    private SessionCounters? _counters;
    private List<string> _detectedApis = [];
    private bool _windowMoved;
    private string? _audioDevice;

    private long _movedHwnd;
    private PixelRect? _movedFrom;
    private bool _restoreOnExit;
    private bool _moveFailed;
    private int _startRun;
    private int _epoch;
    private bool _finishing;
    private TaskCompletionSource? _finishDone;

    public IsolationSession(HelperClient helper, AppLog log)
        : this(helper, log, 0, null)
    {
    }

    public IsolationSession(HelperClient helper, AppLog log, int seat)
        : this(helper, log, seat, null)
    {
    }

    internal IsolationSession(HelperClient helper, AppLog log, int seat, Func<StartRequest, HelperException?>? conflict)
    {
        _helper = helper;
        _log = log;
        Seat = seat;
        _conflict = conflict;
        _helper.EventReceived += OnHelperEvent;
        _helper.StateChanged += OnHelperStateChanged;
    }

    /// <summary>0 = player 1, 1 = player 2. Seat identity lives here, not on the wire.</summary>
    public int Seat { get; }

    /// <summary>The most recent start request that passed validation (used to repeat it).</summary>
    public StartRequest? LastStart { get; private set; }

    public event Action? Changed;

    /// <summary>Raised once per started session with its compatibility outcome.</summary>
    public event Action<SessionOutcome>? Outcome;

    public bool IsLive
    {
        get
        {
            lock (_gate) return _phase is IsolationPhase.Running or IsolationPhase.Starting or IsolationPhase.Stopping;
        }
    }

    public SessionSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new SessionSnapshot(
                _phase,
                _sessionId,
                _target,
                _controllerSlot,
                _displayId,
                _startedAt,
                [.. _features],
                [.. _warnings],
                [.. _limitations],
                _errorCode,
                _errorMessage,
                _endedReason,
                _status,
                _counters,
                [.. _detectedApis],
                _windowMoved,
                _audioDevice);
        }
    }

    public async Task StartAsync(
        StartRequest request,
        Func<RiskInfo, Task<bool>> confirmRisk,
        CancellationToken cancellationToken = default)
    {
        var requested = FeatureNames.All.Where(name => request.Features.Get(name)).ToArray();
        var helperReady = _helper.State.Status == BackendStatus.Ready;
        int run;
        int epoch;
        lock (_gate)
        {
            if (_phase is IsolationPhase.Running or IsolationPhase.Starting or IsolationPhase.Stopping or IsolationPhase.Checking)
                throw new HelperException("alreadyRunning", "Isolation is already running.");
            if (!helperReady)
                throw new HelperException("backendUnavailable", "The native helper is not running.");
            if (requested.Length == 0)
                throw new HelperException("noFeatures", "Select at least one protection.");

            run = ++_startRun;
            epoch = ++_epoch;
            LastStart = request;
            _phase = IsolationPhase.Checking;
            _sessionId = null;
            _target = request.Target;
            _controllerSlot = request.Features.XInputSlotLock ? request.ControllerSlot : null;
            _displayId = request.DisplayId;
            _startedAt = null;
            _features = FeatureNames.All
                .Select(name => new FeatureReport(name, request.Features.Get(name) ? "pending" : "off", null))
                .ToList();
            _warnings = [];
            _limitations = [];
            _errorCode = null;
            _errorMessage = null;
            _endedReason = null;
            _status = null;
            _counters = null;
            _detectedApis = [];
            _windowMoved = false;
            _audioDevice = null;
            _movedHwnd = 0;
            _movedFrom = null;
            _restoreOnExit = request.RestoreOnExit;
            _moveFailed = false;
        }
        _log.Info($"Starting isolation for {request.Target.ExeName} (pid {request.Target.Pid})");
        RaiseChanged();

        var compat = CompatCatalog.Lookup(request.Target.ExeName);
        if (!request.AllowAntiCheat && compat?.Kind == "blocked")
        {
            await FailAsync("antiCheat", $"Protected by {compat.AntiCheat ?? "an anti-cheat system"}.").ConfigureAwait(false);
            return;
        }

        var clash = _conflict?.Invoke(request);
        if (clash is not null)
        {
            await FailAsync(clash.Code, clash.Message).ConfigureAwait(false);
            return;
        }

        try
        {
            var check = await _helper.RequestAsync<TargetCheck>("checkTarget", new
            {
                pid = request.Target.Pid,
                allowAntiCheat = request.AllowAntiCheat,
            }, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (IsStartStale(run, epoch)) return;

            var blocker = check.Blockers.FirstOrDefault();
            if (blocker is not null)
            {
                await FailAsync(blocker.Code, blocker.Message).ConfigureAwait(false);
                return;
            }
            if (check.ExePath is not null && request.Target.ExePath is not null &&
                !string.Equals(check.ExePath, request.Target.ExePath, StringComparison.OrdinalIgnoreCase))
            {
                await FailAsync("targetChanged", "The selected process was replaced.").ConfigureAwait(false);
                return;
            }

            var antiCheat = check.AntiCheat ?? (compat?.Kind == "blocked" ? compat.AntiCheat : null);
            // AllowAntiCheat=true is the helper's "anti-cheat protection is off" switch.
            if (request.AllowAntiCheat &&
                (antiCheat is not null || compat?.Kind is "blocked" or "online"))
            {
                var accepted = await confirmRisk(new RiskInfo(
                    string.IsNullOrEmpty(request.Target.Title) ? request.Target.ExeName : request.Target.Title,
                    antiCheat)).ConfigureAwait(false);
                if (!accepted)
                {
                    await FailAsync("riskDeclined", "The ban risk was not accepted.").ConfigureAwait(false);
                    return;
                }
                _log.Warn($"Anti-cheat protection is off: the user accepted the ban risk for {request.Target.ExeName}" +
                          (antiCheat is not null ? $" ({antiCheat})" : ""));
            }

            lock (_gate)
            {
                if (_startRun != run || _epoch != epoch) return;
                _phase = IsolationPhase.Starting;
                _warnings = [.. check.Warnings];
            }
            RaiseChanged();

            // Not cancellable mid-flight: a cancelled response could hide a session the helper
            // already started. The token is checked right after the answer instead.
            var status = await _helper.RequestAsync<SessionStatus>("startIsolation", new
            {
                pid = request.Target.Pid,
                hwnd = request.Target.Hwnd,
                features = request.Features.ToDictionary(),
                xinputSlot = request.Features.XInputSlotLock ? request.ControllerSlot : null,
                allowAntiCheat = request.AllowAntiCheat,
            }, TimeSpan.FromSeconds(30)).ConfigureAwait(false);

            bool stale;
            lock (_gate)
            {
                stale = _startRun != run || _epoch != epoch;
                if (!stale)
                {
                    _phase = IsolationPhase.Running;
                    _sessionId = status.SessionId;
                    _startedAt = DateTimeOffset.UtcNow;
                }
            }
            if (stale || cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await _helper.RequestAsync<JsonElement>("stopIsolation", new { sessionId = status.SessionId },
                        TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                }
                catch (HelperException ex)
                {
                    if (ex.Code != "sessionNotFound") _log.Warn($"Stop after cancelled start failed: {ex.Message}");
                }
                if (!stale) await FailAsync("cancelled", "The start was cancelled.").ConfigureAwait(false);
                return;
            }
            ApplyStatus(status);
            _log.Info($"Isolation running: {(status.Active.Count > 0 ? string.Join(", ", status.Active) : "no features")}");
            if (status.Failed.Count > 0) _log.Warn($"Features failed: {string.Join(", ", status.Failed)}");
        }
        catch (Exception ex) when (ex is HelperException or OperationCanceledException or JsonException or IOException)
        {
            if (IsStartStale(run, epoch)) return;
            if (ex is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                await FailAsync("cancelled", "The start was cancelled.").ConfigureAwait(false);
                return;
            }
            var code = ex is HelperException helper ? helper.Code : "helperFailed";
            await FailAsync(code, ex.Message).ConfigureAwait(false);
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (IsStartStale(run, epoch)) return;
            await FailAsync("internalError", ex.Message).ConfigureAwait(false);
            return;
        }

        if (request.MoveWindow && request.DisplayId is not null)
            await MoveWindowAsync(request.Target, request.DisplayId).ConfigureAwait(false);
        if (request.DisplayId is not null && request.AudioToDisplay)
            await RouteAudioAsync(request.DisplayId).ConfigureAwait(false);
    }

    public async Task StopAsync()
    {
        long? sessionId = null;
        bool cancelStart = false;
        lock (_gate)
        {
            if (_phase == IsolationPhase.Stopping) return;
            if (_phase is IsolationPhase.Checking or IsolationPhase.Starting)
            {
                // Cancel the in-flight start; StartAsync sees the bumped run after its awaits
                // and stops the helper session if startIsolation already went through.
                _startRun++;
                cancelStart = true;
            }
            else if (_phase == IsolationPhase.Running && _sessionId is not null)
            {
                sessionId = _sessionId.Value;
                _phase = IsolationPhase.Stopping;
            }
            else
            {
                return;
            }
        }
        RaiseChanged();

        if (cancelStart)
        {
            await FinishAsync(SessionEndReasons.Stopped, null).ConfigureAwait(false);
            return;
        }

        try
        {
            await _helper.RequestAsync<JsonElement>("stopIsolation", new { sessionId = sessionId!.Value }, TimeSpan.FromSeconds(10))
                .ConfigureAwait(false);
        }
        catch (HelperException ex)
        {
            if (ex.Code != "sessionNotFound")
            {
                // Keep the seat tracked (Stopping + session id) so a retry or a late
                // sessionEnded can still end it instead of forgetting a live session.
                _log.Warn($"Stop failed: {ex.Message}");
                return;
            }
        }

        bool stillStopping;
        lock (_gate)
        {
            stillStopping = _phase == IsolationPhase.Stopping;
            if (!stillStopping) _sessionId = null;
        }
        if (stillStopping) await FinishAsync(SessionEndReasons.Stopped, null).ConfigureAwait(false);
    }

    private bool IsStartStale(int run, int epoch)
    {
        lock (_gate) return _startRun != run || _epoch != epoch;
    }

    public void Dismiss()
    {
        lock (_gate)
        {
            if (_phase is not (IsolationPhase.Ended or IsolationPhase.Failed)) return;
            ResetLocked();
        }
        RaiseChanged();
    }

    // -----------------------------------------------------------------------------------

    private async Task FailAsync(string code, string message)
    {
        _log.Warn($"Isolation refused or failed: {code} - {message}");
        bool emit;
        string? exe;
        lock (_gate)
        {
            emit = _phase == IsolationPhase.Starting && _target is not null;
            exe = _target?.ExeName;
            _phase = IsolationPhase.Failed;
            _sessionId = null;
            _errorCode = code;
            _errorMessage = message;
        }
        RaiseChanged();
        if (emit && exe is not null) RaiseOutcome(new SessionOutcome(exe, "failed"));
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private async Task MoveWindowAsync(TargetRef target, string displayId)
    {
        long? sessionId;
        bool restoreOnExit;
        lock (_gate)
        {
            sessionId = _sessionId;
            restoreOnExit = _restoreOnExit;
        }
        try
        {
            var result = await _helper.RequestAsync<MoveWindowResult>("moveWindow", new
            {
                hwnd = target.Hwnd,
                displayId,
                mode = "auto",
            }).ConfigureAwait(false);
            bool stale;
            lock (_gate)
            {
                stale = _phase != IsolationPhase.Running || sessionId is null || _sessionId != sessionId;
                if (!stale)
                {
                    _movedHwnd = target.Hwnd;
                    _movedFrom = result.Previous;
                    _windowMoved = true;
                }
            }
            if (stale)
            {
                // The session ended while the move was in flight, so FinishAsync never saw the old rect.
                // Undo the move now when that session would have restored it on exit.
                if (restoreOnExit && _helper.State.Status == BackendStatus.Ready)
                {
                    try
                    {
                        await _helper.RequestAsync<JsonElement>("restoreWindowRect", new
                        {
                            hwnd = target.Hwnd,
                            rect = result.Previous,
                        }).ConfigureAwait(false);
                    }
                    catch (HelperException ex)
                    {
                        _log.Warn($"Window restore failed: {ex.Message}");
                    }
                }
                return;
            }
            ApplyStatus(CurrentStatus());
        }
        catch (HelperException ex)
        {
            _log.Warn($"Could not move the game window: {ex.Message}");
            lock (_gate)
            {
                if (_phase == IsolationPhase.Running && sessionId is not null && _sessionId == sessionId)
                    _moveFailed = true;
            }
            ApplyStatus(CurrentStatus());
        }
    }

    private async Task RouteAudioAsync(string displayId)
    {
        long? sessionId;
        lock (_gate) sessionId = _sessionId;
        if (sessionId is null) return;
        try
        {
            var result = await _helper.RequestAsync<AudioRouteResult>("routeAudio", new
            {
                sessionId = sessionId.Value,
                displayId,
            }).ConfigureAwait(false);
            if (!result.Routed)
            {
                _log.Info($"Game sound stays on its current device ({result.Reason ?? "unknown"})");
                return;
            }
            bool applied;
            lock (_gate)
            {
                applied = _sessionId == sessionId && _phase == IsolationPhase.Running;
                if (applied) _audioDevice = result.Device;
            }
            if (applied) RaiseChanged();
        }
        catch (HelperException ex)
        {
            _log.Warn($"Could not move the game's sound: {ex.Message}");
        }
    }

    private SessionStatus? CurrentStatus()
    {
        lock (_gate) return _status;
    }

    private void OnHelperEvent(HelperEvent helperEvent)
    {
        switch (helperEvent.Name)
        {
            case "sessionStatus":
                ApplySessionStatus(helperEvent.Data);
                break;
            case "sessionEnded":
                HandleSessionEnded(helperEvent.Data);
                break;
            case "emergencyStop":
                _log.Warn("Emergency stop hotkey pressed");
                break;
        }
    }

    private void ApplySessionStatus(JsonElement data)
    {
        SessionStatus? status;
        try
        {
            status = data.Deserialize<SessionStatus>(JsonDefaults.Options);
        }
        catch (JsonException ex)
        {
            _log.Warn($"Bad sessionStatus payload: {ex.Message}");
            return;
        }
        if (status is null) return;

        lock (_gate)
        {
            if (_phase != IsolationPhase.Running || _sessionId != status.SessionId) return;
        }
        ApplyStatus(status);
    }

    private void HandleSessionEnded(JsonElement data)
    {
        SessionEnded? ended;
        try
        {
            ended = data.Deserialize<SessionEnded>(JsonDefaults.Options);
        }
        catch (JsonException)
        {
            return;
        }
        if (ended is null) return;

        bool matches;
        lock (_gate) matches = _sessionId == ended.SessionId && _phase is IsolationPhase.Running or IsolationPhase.Starting or IsolationPhase.Stopping;
        if (!matches) return;
        _log.Info($"Session ended: {ended.Reason}");
        _ = FinishAsync(ended.Reason, ended.Message);
    }

    private void OnHelperStateChanged(BackendState state)
    {
        if (state.Status == BackendStatus.Ready) return;
        bool live;
        lock (_gate) live = _phase is IsolationPhase.Running or IsolationPhase.Starting or IsolationPhase.Stopping;
        if (!live) return;
        _log.Error("Native helper stopped during isolation; the game is back to normal");
        _ = FinishAsync(SessionEndReasons.HelperCrashed, null);
    }

    private void ApplyStatus(SessionStatus? status)
    {
        if (status is null) return;
        DateTimeOffset startedAt;
        lock (_gate) startedAt = _startedAt ?? DateTimeOffset.UtcNow;
        var now = DateTimeOffset.UtcNow;
        var features = SessionEvaluator.Evaluate(status, startedAt, now);
        var graceOver = (now - startedAt).TotalMilliseconds >= SessionEvaluator.XInputGraceMs;
        var limitations = SessionEvaluator.Limitations(status, graceOver).ToList();
        bool applied;
        lock (_gate)
        {
            applied = _phase == IsolationPhase.Running;
            if (!applied) return;
            if (_moveFailed && !limitations.Contains("windowMoveFailed")) limitations.Add("windowMoveFailed");
            _status = status;
            _features = [.. features];
            _limitations = limitations;
            _counters = status.Counters;
            _detectedApis = [.. status.DetectedApis];
        }
        if (applied) RaiseChanged();
    }

    private async Task FinishAsync(string reason, string? message)
    {
        long movedHwnd = 0;
        PixelRect? movedFrom = null;
        bool restoreOnExit = false;
        int epoch = 0;
        string? outcomeExe = null;
        string? outcomeValue = null;
        TaskCompletionSource? inFlight = null;
        lock (_gate)
        {
            if (_phase is IsolationPhase.Ended or IsolationPhase.Failed or IsolationPhase.Idle) return;
            if (_finishing)
            {
                inFlight = _finishDone;
            }
            else
            {
                _finishing = true;
                _finishDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                epoch = _epoch;
                movedHwnd = _movedHwnd;
                movedFrom = _movedFrom;
                restoreOnExit = _restoreOnExit;
                _movedHwnd = 0;
                _movedFrom = null;
                if (_target is not null && _startedAt is not null)
                {
                    outcomeExe = _target.ExeName;
                    outcomeValue = EvaluateOutcomeLocked();
                }
            }
        }
        if (inFlight is not null)
        {
            // Another path (sessionEnded, helper crash) is already finishing: wait for it so
            // StopAsync does not return while the session is still mid-restore.
            await inFlight.Task.ConfigureAwait(false);
            return;
        }

        try
        {
            if (movedFrom is not null && restoreOnExit &&
                reason != SessionEndReasons.ProcessExited && _helper.State.Status == BackendStatus.Ready)
            {
                try
                {
                    await _helper.RequestAsync<JsonElement>("restoreWindowRect", new
                    {
                        hwnd = movedHwnd,
                        rect = movedFrom,
                    }).ConfigureAwait(false);
                }
                catch (HelperException ex)
                {
                    _log.Warn($"Window restore failed: {ex.Message}");
                }
            }

            var unexpected = reason is SessionEndReasons.HookDisconnected or SessionEndReasons.Error or SessionEndReasons.HelperCrashed;
            lock (_gate)
            {
                // A newer session started while the window restore was awaiting: leave it alone.
                if (_epoch != epoch) return;
                if (_phase is IsolationPhase.Ended or IsolationPhase.Failed or IsolationPhase.Idle) return;
                _phase = IsolationPhase.Ended;
                _sessionId = null;
                _endedReason = reason;
                _audioDevice = null;
                _errorCode = unexpected ? reason : null;
                _errorMessage = unexpected ? message ?? reason : null;
                _features = _features.Select(f => f with { State = "off", Reason = null }).ToList();
            }
            RaiseChanged();
            if (outcomeExe is not null && outcomeValue is not null)
                RaiseOutcome(new SessionOutcome(outcomeExe, outcomeValue));
        }
        finally
        {
            TaskCompletionSource? signal;
            lock (_gate)
            {
                _finishing = false;
                signal = _finishDone;
                _finishDone = null;
            }
            signal?.TrySetResult();
        }
    }

    /// <summary>Judged from what the game did while it ran, not from how the session ended.</summary>
    private string EvaluateOutcomeLocked()
    {
        var controller = _features.FirstOrDefault(f => f.Name == FeatureNames.XInputBackground);
        var reads = SessionEvaluator.ControllerReads(_counters);
        if (controller is not null && controller.State != "off" && reads == 0) return "limited";
        var degraded = _features.Any(f => f.State is "failed" or "unsupported");
        var limited = _limitations.Any(l => l != "windowMoveFailed");
        return degraded || limited ? "limited" : "works";
    }

    private void ResetLocked()
    {
        _phase = IsolationPhase.Idle;
        _sessionId = null;
        _target = null;
        _controllerSlot = null;
        _displayId = null;
        _startedAt = null;
        _features = [];
        _warnings = [];
        _limitations = [];
        _errorCode = null;
        _errorMessage = null;
        _endedReason = null;
        _status = null;
        _counters = null;
        _detectedApis = [];
        _windowMoved = false;
        _audioDevice = null;
        _movedHwnd = 0;
        _movedFrom = null;
        _moveFailed = false;
    }

    private void RaiseChanged()
    {
        if (Changed is null) return;
        foreach (var handler in Changed.GetInvocationList().Cast<Action>())
        {
            try
            {
                handler();
            }
            catch (Exception ex)
            {
                _log.Error($"Session handler failed: {ex.Message}");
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
                _log.Error($"Outcome handler failed: {ex.Message}");
            }
        }
    }
}
