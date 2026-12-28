using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using InputSplit.App.ViewModels;
using InputSplit.Core;

namespace InputSplit.App.Services;

/// <summary>
/// Starts profiles marked Automatic once their game window has been open for a few seconds.
/// Mirrors Electron's AutomationService.checkAutomaticStart for the two-seat shell:
/// each game process is started automatically at most once, so a manual stop is left alone
/// until that process exits.
/// </summary>
public sealed class AutomaticStartWatcher : IDisposable
{
    public const int WatchIntervalMs = 3000;
    // While the window sits in the tray nothing needs a 3-second poll: each tick wakes the
    // UI dispatcher and the helper. Ten seconds keeps auto-start working without idle churn.
    public const int HiddenWatchIntervalMs = 10_000;
    public const int SettleMs = 4000;

    private readonly AppHost _host;
    private readonly DispatcherTimer _timer;
    private readonly object _gate = new();
    private readonly HashSet<int> _handledPids = [];
    private readonly Dictionary<int, long> _firstSeen = [];
    private readonly Action<ProfileRecord, WindowInfo, int>? _beforeStart;
    private bool _ticking;
    private bool _playing;
    private bool _disposed;

    public AutomaticStartWatcher(AppHost host, Action<ProfileRecord, WindowInfo, int>? beforeStart = null)
    {
        _host = host;
        _beforeStart = beforeStart;
        host.Seats.Changed += OnSeatChanged;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(HiddenWatchIntervalMs) };
        _timer.Tick += (_, _) => _ = CheckAsync();
        _timer.Start();
    }

    /// <summary>Faster auto-start polling while the window is visible, slow polling in the tray.</summary>
    public void SetWindowActive(bool active)
    {
        if (_disposed) return;
        var interval = TimeSpan.FromMilliseconds(active ? WatchIntervalMs : HiddenWatchIntervalMs);
        if (_timer.Interval != interval) _timer.Interval = interval;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _host.Seats.Changed -= OnSeatChanged;
    }

    private void OnSeatChanged(SeatChange change)
    {
        // Only after a session actually ran (or is running): a start that failed or was declined
        // before reaching the game must not mark the process as handled.
        var snap = change.Snapshot;
        if (snap.Target is not null && snap.Phase is IsolationPhase.Running or IsolationPhase.Stopping or IsolationPhase.Ended)
        {
            lock (_gate) _handledPids.Add(snap.Target.Pid);
        }
    }

    /// <summary>The game window to isolate among several windows of the same executable.</summary>
    public static WindowInfo? BestWindow(IReadOnlyList<WindowInfo> windows, string exeName) =>
        windows
            .Where(w => string.Equals(w.ExeName, exeName, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(w => w.IsLikelyGame)
            .ThenByDescending(w => w.GameScore)
            .ThenByDescending(w => (long)w.Rect.Width * w.Rect.Height)
            .FirstOrDefault();

    /// <summary>One pass of the automatic start (runs every few seconds while the app runs).</summary>
    public async Task CheckAsync()
    {
        if (_disposed || _ticking || _playing) return;
        var automatic = _host.Profiles.Profiles
            .Where(p => p.AutoStart)
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (automatic.Count == 0)
        {
            lock (_gate) _firstSeen.Clear();
            return;
        }
        var views = _host.Seats.All();
        var starting = views.Any(v => v.Phase is IsolationPhase.Checking or IsolationPhase.Starting);
        if (_host.Helper.State.Status != BackendStatus.Ready ||
            starting ||
            _host.Seats.FreeSeat(_host.Settings.TwoPlayers) is null)
        {
            return;
        }
        _ticking = true;
        try
        {
            // listWindows enumerates every process, window and module (tens of ms in the
            // helper). With no automatic profile's game running there is nothing to watch,
            // so the idle poll is a Toolhelp process-name scan instead.
            var exeNames = automatic
                .Select(p => p.ExeName)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (exeNames.Length == 0) return;
            var running = await _host.Helper.RequestAsync<JsonElement>("findProcesses", new { names = exeNames });
            if (!running.TryGetProperty("running", out var runningList) ||
                runningList.ValueKind != JsonValueKind.Array ||
                runningList.GetArrayLength() == 0)
            {
                lock (_gate)
                {
                    _handledPids.Clear();
                    _firstSeen.Clear();
                }
                return;
            }

            var list = await _host.Helper.RequestAsync<WindowList>("listWindows", new { excludePids = new[] { Environment.ProcessId } });
            var windows = list.Windows;
            var alive = new HashSet<int>(windows.Select(w => w.Pid));
            var now = Environment.TickCount64;
            List<WindowInfo> fresh;
            lock (_gate)
            {
                _handledPids.RemoveWhere(pid => !alive.Contains(pid));
                foreach (var pid in _firstSeen.Keys.Where(pid => !alive.Contains(pid)).ToList())
                    _firstSeen.Remove(pid);
                // A window that was already handled must not hide a new process of the same game.
                fresh = windows.Where(w => !_handledPids.Contains(w.Pid)).ToList();
            }

            foreach (var profile in automatic)
            {
                // A profile locked to a controller another seat already plays with cannot start there.
                if (profile.ControllerSlot is int slot && _host.Seats.SeatForSlot(slot) is not null) continue;
                var window = BestWindow(fresh, profile.ExeName);
                if (window is null) continue;
                long seen;
                lock (_gate)
                {
                    if (!_firstSeen.TryGetValue(window.Pid, out seen))
                    {
                        seen = now;
                        _firstSeen[window.Pid] = seen;
                    }
                }
                if (now - seen < SettleMs) continue;

                var seat = _host.Seats.FreeSeat(_host.Settings.TwoPlayers);
                if (seat is null) return;
                var request = BuildRequest(profile, window);
                if (HasConflict(seat.Value, request)) continue;

                _host.Log.Info($"Automatic start for profile {profile.ExeName} (pid {window.Pid})");
                _beforeStart?.Invoke(profile, window, seat.Value);
                try
                {
                    await _host.Profiles.MarkUsedAsync(profile.Id);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
                {
                    _host.Log.Warn($"Could not mark profile as used: {ex.Message}");
                }
                if (await StartForAsync(seat.Value, request))
                {
                    lock (_gate) _handledPids.Add(window.Pid);
                }
                return; // one game at a time
            }
        }
        catch (HelperException ex)
        {
            if (ex.Code is not ("backendUnavailable" or "helperExited"))
                _host.Log.Warn($"Automatic start check failed: {ex.Message}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _host.Log.Warn($"Automatic start check failed: {ex.Message}");
        }
        finally
        {
            _ticking = false;
        }
    }

    /// <summary>
    /// Tray and profile Play: isolates the profile's game, launching it first when it is not
    /// open. Pressing Play while the other player already runs the same game starts a second
    /// copy with a free controller and screen.
    /// Throws InvalidOperationException with a user-facing message when it cannot start.
    /// </summary>
    public async Task PlayProfileAsync(string profileId)
    {
        if (_disposed) return;
        if (_playing) throw new InvalidOperationException("Another profile is already being started.");
        var profile = _host.Profiles.Profiles.FirstOrDefault(p => p.Id == profileId)
            ?? throw new InvalidOperationException("The profile no longer exists.");
        if (_host.Helper.State.Status != BackendStatus.Ready)
            throw new InvalidOperationException("The InputSplit service is not running.");
        if (_host.Seats.FreeSeat(_host.Settings.TwoPlayers) is null)
        {
            if (!_host.Settings.TwoPlayers && SeatRules.PlaysExe(_host.Seats.All(), profile.ExeName))
                throw new InvalidOperationException("This game is already isolated for the other player. Turn on Two players in Settings to run a second copy.");
            throw new InvalidOperationException("Every player is already playing. Stop one first.");
        }
        _playing = true;
        try
        {
            var views = _host.Seats.All();
            var others = views.Where(SeatRules.IsSeatTaken).ToList();
            var secondCopy = SeatRules.PlaysExe(views, profile.ExeName);
            var placed = secondCopy ? await PlaceSecondCopyAsync(profile, others) : profile;
            var window = await FindWindowAsync(profile.ExeName);
            if (window is null)
            {
                var exePath = placed.ExePath;
                if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                {
                    throw new InvalidOperationException(secondCopy
                        ? "This profile does not know where the game is. Choose the game file in the profile."
                        : $"{profile.ExeName} is not running. Start the game, then press Play again.");
                }
                Launch(exePath);
                var deadline = Environment.TickCount64 + 180_000;
                while (window is null && Environment.TickCount64 < deadline && !_disposed)
                {
                    await Task.Delay(1500);
                    if (_host.Helper.State.Status != BackendStatus.Ready)
                        throw new InvalidOperationException("The InputSplit service stopped while waiting for the game.");
                    window = await FindWindowAsync(profile.ExeName);
                }
                if (window is null)
                {
                    throw new InvalidOperationException(secondCopy
                        ? "The game did not open a second copy. Some games allow only one copy at a time."
                        : "The game window did not appear in time.");
                }
            }
            var seat = _host.Seats.FreeSeat(_host.Settings.TwoPlayers)
                ?? throw new InvalidOperationException("Every player is already playing. Stop one first.");
            var request = BuildRequest(placed, window);
            if (HasConflict(seat, request))
                throw new InvalidOperationException("Another player is already using that game or controller.");
            _host.Log.Info(secondCopy
                ? $"Play for profile {profile.Name} ({profile.ExeName}, pid {window.Pid}) as a second copy on controller slot {placed.ControllerSlot}"
                : $"Play for profile {profile.Name} ({profile.ExeName}, pid {window.Pid})");
            _beforeStart?.Invoke(placed, window, seat);
            try
            {
                await _host.Profiles.MarkUsedAsync(profile.Id);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            {
                _host.Log.Warn($"Could not mark profile as used: {ex.Message}");
            }
            if (!await StartForAsync(seat, request))
                throw new InvalidOperationException(secondCopy ? "The second copy could not be isolated." : "The game could not be isolated.");
        }
        finally
        {
            _playing = false;
        }
    }

    /// <summary>
    /// The second copy gets the profile's controller and screen unless the other player
    /// already has them; then a free connected controller and a free secondary screen.
    /// </summary>
    private async Task<ProfileRecord> PlaceSecondCopyAsync(ProfileRecord profile, IReadOnlyList<SessionSnapshot> others)
    {
        var usedSlots = others.Select(view => view.ControllerSlot).ToList();
        var usedDisplays = others.Select(view => view.DisplayId).ToList();
        var placed = profile.Clone();
        if (placed.ControllerSlot is null || usedSlots.Contains(placed.ControllerSlot))
        {
            var list = await _host.Helper.RequestAsync<ControllerList>("listControllers");
            var connected = list.Controllers
                .Where(controller => controller.Connected)
                .OrderBy(controller => controller.Slot)
                .Select(controller => controller.Slot)
                .ToList();
            placed.ControllerSlot = SeatRules.SecondCopySlot(placed.ControllerSlot, usedSlots, connected);
            if (placed.ControllerSlot is null)
                throw new InvalidOperationException("Connect a controller for the second player.");
        }
        if (placed.DisplayId is not null && usedDisplays.Contains(placed.DisplayId, StringComparer.OrdinalIgnoreCase))
        {
            var list = await _host.Helper.RequestAsync<DisplayList>("listDisplays");
            var displayId = SeatRules.SecondCopyDisplay(placed.DisplayId, usedDisplays, list.Displays);
            placed.DisplayId = displayId;
            placed.DisplayName = displayId is null
                ? null
                : list.Displays.FirstOrDefault(display => display.Id == displayId)?.Name;
        }
        return placed;
    }

    private async Task<WindowInfo?> FindWindowAsync(string exeName)
    {
        try
        {
            var list = await _host.Helper.RequestAsync<WindowList>("listWindows", new { excludePids = new[] { Environment.ProcessId } });
            // A window another player already plays is not a candidate: Play on the same game
            // launches a fresh copy instead.
            var taken = _host.Seats.All()
                .Where(SeatRules.IsSeatTaken)
                .Select(view => view.Target?.Pid)
                .Where(pid => pid is not null)
                .Select(pid => pid!.Value)
                .ToHashSet();
            var free = list.Windows.Where(window => !taken.Contains(window.Pid)).ToList();
            return BestWindow(free, exeName);
        }
        catch (HelperException ex)
        {
            throw new InvalidOperationException(FeatureCatalog.ErrorText(ex.Code, ex.Message), ex);
        }
    }

    private static void Launch(string exePath)
    {
        try
        {
            var start = new ProcessStartInfo(exePath)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? "",
            };
            // SDL games keep reading controllers while their window is in the background.
            start.Environment["SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS"] = "1";
            using var process = Process.Start(start);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            throw new InvalidOperationException($"Could not start the game: {ex.Message}", ex);
        }
    }

    private StartRequest BuildRequest(ProfileRecord profile, WindowInfo window)
    {
        var display = profile.DisplayId;
        var features = profile.Features.Clone();
        if (profile.ControllerSlot is null) features.XInputSlotLock = false;
        return new StartRequest(
            new TargetRef(window.Pid, window.Hwnd, window.Title, window.ExeName, window.ExePath),
            profile.ControllerSlot,
            display,
            profile.MoveWindow && display is not null,
            profile.RestoreOnExit,
            _host.Settings.GameAudioToDisplay && display is not null,
            !_host.Settings.AntiCheatProtection,
            features);
    }

    private bool HasConflict(int seat, StartRequest request)
    {
        var views = _host.Seats.All();
        var candidate = SeatRules.CandidateFor(request);
        for (var other = 0; other < views.Count; other++)
        {
            if (other == seat) continue;
            if (SeatRules.Conflict(candidate, views[other]) is not null) return true;
        }
        return false;
    }

    private async Task<bool> StartForAsync(int seat, StartRequest request)
    {
        try
        {
            var snapshot = await _host.Seats.StartAsync(seat, request, _host.ConfirmRiskAsync);
            return snapshot.Phase is IsolationPhase.Running or IsolationPhase.Starting;
        }
        catch (HelperException ex)
        {
            _host.Log.Warn($"Automatic start failed: {ex.Message}");
            return false;
        }
    }
}
