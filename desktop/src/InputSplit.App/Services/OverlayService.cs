// The FPS and input-latency overlay, shown on the screen of an isolated game.
//
// Ported from src/main/services/overlay-service.ts. LB + RB + Menu on a controller turns it on
// or off for that player's game. While it is on, the hook DLL counts the game's frames (it hooks
// the Present calls the first time) and every status message turns into one refresh of the
// overlay. The overlay window itself is a click-through, never-focused window on the game's
// monitor.
using System.IO;
using System.Text.Json;
using InputSplit.Core;

namespace InputSplit.App.Services;

public sealed class OverlayService : IDisposable
{
    /// <summary>About every five seconds: the game window may have moved to another monitor.</summary>
    private const int ReplaceEvery = 5;

    private readonly HelperClient _helper;
    private readonly SeatCoordinator _seats;
    private readonly IOverlayScreen _screen;
    private readonly AppLog _log;
    private readonly object _gate = new();
    private readonly Dictionary<int, SeatOverlay> _active = [];
    private readonly Dictionary<long, long> _gameWindows = [];
    private int _busy;
    private int _generation;
    private bool _disposed;

    public OverlayService(HelperClient helper, SeatCoordinator seats, IOverlayScreen screen, AppLog log)
    {
        _helper = helper;
        _seats = seats;
        _screen = screen;
        _log = log;
        _helper.EventReceived += OnHelperEvent;
        _seats.Changed += OnSeatChanged;
    }

    public bool IsOn(int seat)
    {
        lock (_gate) return _active.ContainsKey(seat);
    }

    /// <summary>The overlay shortcut, pressed on <paramref name="slot"/>: on or off for that player's running game.</summary>
    public async Task<string> ToggleAsync(int slot)
    {
        if (Interlocked.Exchange(ref _busy, 1) != 0) return "nothing";
        try
        {
            var seat = SeatFor(slot);
            if (seat is null) return "nothing";
            bool isOn;
            lock (_gate) isOn = _active.ContainsKey(seat.Value);
            if (isOn)
            {
                await TurnOffAsync(seat.Value).ConfigureAwait(false);
                return "off";
            }
            return await TurnOnAsync(seat.Value).ConfigureAwait(false) ? "on" : "nothing";
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    /// <summary>Hides every overlay at once and stops the frame counters.</summary>
    public void CloseAll()
    {
        int[] seats;
        lock (_gate)
        {
            _generation++;
            seats = [.. _active.Keys];
        }
        foreach (var seat in seats) _ = TurnOffAsync(seat);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _helper.EventReceived -= OnHelperEvent;
        _seats.Changed -= OnSeatChanged;
        CloseAll();
        _screen.Dispose();
    }

    // -----------------------------------------------------------------------------------

    private async Task<bool> TurnOnAsync(int seat)
    {
        var view = _seats.Snapshot(seat);
        if (view.Phase != IsolationPhase.Running || view.SessionId is not long sessionId) return false;
        int generation;
        lock (_gate) generation = _generation;
        try
        {
            await _helper.RequestAsync<JsonElement>("setFrameStats", new { sessionId, enabled = true })
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (IsHelperFailure(ex))
        {
            _log.Warn($"FPS overlay: could not start the frame counter: {ex.Message}");
            return false;
        }

        // The session may have ended, or CloseAll may have run, while the helper was answering.
        var now = _seats.Snapshot(seat);
        if (now.Phase != IsolationPhase.Running || now.SessionId != sessionId) return false;
        var overlay = new SeatOverlay(sessionId);
        lock (_gate)
        {
            if (generation != _generation) return false;
            _active[seat] = overlay;
        }

        var monitor = await MonitorOfAsync(sessionId).ConfigureAwait(false);
        bool stillActive;
        lock (_gate)
        {
            stillActive = _active.TryGetValue(seat, out var current) && ReferenceEquals(current, overlay);
        }
        if (!stillActive)
        {
            // The overlay was closed while its monitor was being looked up: never show it now.
            return false;
        }
        var refreshHz = _screen.Show(seat, monitor);
        OverlayContent content;
        lock (_gate)
        {
            stillActive = _active.TryGetValue(seat, out var current) && ReferenceEquals(current, overlay);
            if (stillActive) overlay.RefreshHz = refreshHz;
            content = ContentLocked(overlay, FrameStatsMath.Measuring);
        }
        if (!stillActive)
        {
            _screen.Hide(seat);
            return false;
        }
        _screen.Update(seat, content);
        _log.Info($"FPS overlay on for player {seat + 1}");
        return true;
    }

    private async Task TurnOffAsync(int seat)
    {
        SeatOverlay? overlay;
        lock (_gate)
        {
            if (!_active.Remove(seat, out overlay)) return;
        }
        _screen.Hide(seat);
        try
        {
            await _helper.RequestAsync<JsonElement>("setFrameStats", new
            {
                sessionId = overlay.SessionId,
                enabled = false,
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsHelperFailure(ex))
        {
            // The session ended: the hook is not counting any more anyway.
        }
        _log.Info($"FPS overlay off for player {seat + 1}");
    }

    private void Close(int seat)
    {
        bool removed;
        lock (_gate) removed = _active.Remove(seat);
        if (removed) _screen.Hide(seat);
    }

    private void OnHelperEvent(HelperEvent helperEvent)
    {
        if (helperEvent.Name == "sessionStatus")
        {
            SessionStatus? status;
            try
            {
                status = helperEvent.Data.Deserialize<SessionStatus>(JsonDefaults.Options);
            }
            catch (JsonException)
            {
                return;
            }
            if (status is not null) OnStatus(status);
        }
        else if (helperEvent.Name == "sessionEnded")
        {
            try
            {
                var ended = helperEvent.Data.Deserialize<SessionEnded>(JsonDefaults.Options);
                if (ended is not null)
                {
                    lock (_gate) _gameWindows.Remove(ended.SessionId);
                }
            }
            catch (JsonException)
            {
            }
        }
    }

    private void OnStatus(SessionStatus status)
    {
        if (status.GameWindow > 0)
        {
            lock (_gate) _gameWindows[status.SessionId] = status.GameWindow;
        }
        if (status.FrameStats is null) return;

        List<(int Seat, OverlayContent Content)> updates = [];
        List<(int Seat, SeatOverlay Overlay)> replace = [];
        lock (_gate)
        {
            foreach (var (seat, overlay) in _active)
            {
                if (overlay.SessionId != status.SessionId) continue;
                var readout = FrameStatsMath.Readout(overlay.Previous, status.FrameStats);
                overlay.Previous = status.FrameStats;
                if (readout.LatencyMs is double latencyMs)
                {
                    overlay.LatencyMs = latencyMs;
                    overlay.WorstLatencyMs = readout.WorstLatencyMs;
                }
                updates.Add((seat, ContentLocked(overlay, readout)));
                if (++overlay.SincePlaced >= ReplaceEvery)
                {
                    overlay.SincePlaced = 0;
                    replace.Add((seat, overlay));
                }
            }
        }
        foreach (var (seat, content) in updates) _screen.Update(seat, content);
        foreach (var (seat, overlay) in replace) _ = ReplaceAsync(seat, overlay);
    }

    private void OnSeatChanged(SeatChange change)
    {
        bool close;
        lock (_gate)
        {
            close = _active.TryGetValue(change.Seat, out var overlay) &&
                (change.Snapshot.Phase != IsolationPhase.Running || change.Snapshot.SessionId != overlay.SessionId);
        }
        if (close) Close(change.Seat);
    }

    private async Task ReplaceAsync(int seat, SeatOverlay overlay)
    {
        var monitor = await MonitorOfAsync(overlay.SessionId).ConfigureAwait(false);
        bool active;
        lock (_gate)
        {
            active = _active.TryGetValue(seat, out var current) && ReferenceEquals(current, overlay);
        }
        if (!active) return;
        var refreshHz = _screen.Show(seat, monitor);
        lock (_gate)
        {
            if (_active.TryGetValue(seat, out var current) && ReferenceEquals(current, overlay))
                overlay.RefreshHz = refreshHz;
        }
    }

    private async Task<PixelRect?> MonitorOfAsync(long sessionId)
    {
        long hwnd;
        lock (_gate)
        {
            if (!_gameWindows.TryGetValue(sessionId, out hwnd)) return null;
        }
        try
        {
            var result = await _helper.RequestAsync<WindowMonitorResult>("windowMonitor", new { hwnd })
                .ConfigureAwait(false);
            return result.Bounds;
        }
        catch (Exception ex) when (IsHelperFailure(ex))
        {
        }
        return null;
    }

    /// <summary>The player's running game: their own seat, a game reading every controller, or the only one.</summary>
    private int? SeatFor(int slot)
    {
        var views = _seats.All();
        static bool running(SessionSnapshot v) => v.Phase == IsolationPhase.Running && v.SessionId is not null;
        for (var seat = 0; seat < views.Count; seat++)
        {
            if (running(views[seat]) && views[seat].ControllerSlot == slot) return seat;
        }
        for (var seat = 0; seat < views.Count; seat++)
        {
            if (running(views[seat]) && views[seat].ControllerSlot is null) return seat;
        }
        var runningSeats = Enumerable.Range(0, views.Count).Where(seat => running(views[seat])).ToList();
        return runningSeats.Count == 1 ? runningSeats[0] : null;
    }

    private static OverlayContent ContentLocked(SeatOverlay overlay, FrameReadout readout) =>
        OverlayContentBuilder.Build(readout, overlay.LatencyMs, overlay.WorstLatencyMs, overlay.RefreshHz);

    private static bool IsHelperFailure(Exception ex) =>
        ex is HelperException or JsonException or IOException or OperationCanceledException or ObjectDisposedException;

    private sealed class SeatOverlay(long sessionId)
    {
        public long SessionId { get; } = sessionId;
        public FrameStats? Previous { get; set; }
        /// <summary>The last measured latency; kept while nothing is pressed.</summary>
        public double? LatencyMs { get; set; }
        public double? WorstLatencyMs { get; set; }
        public double? RefreshHz { get; set; }
        /// <summary>Status messages since the overlay was last placed (it follows a moved game window).</summary>
        public int SincePlaced { get; set; }
    }
}
