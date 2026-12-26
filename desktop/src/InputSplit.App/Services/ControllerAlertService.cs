// Mirrors the controller-alert part of src/main/index.ts: a controller of a running game
// disconnects, comes back or runs low on battery -> say so on the game's screen and notify.
using System.IO;
using System.Text.Json;
using InputSplit.Core;

namespace InputSplit.App.Services;

public sealed class ControllerAlertService : IDisposable
{
    private readonly HelperClient _helper;
    private readonly SeatCoordinator _seats;
    private readonly SettingsStore _settings;
    private readonly AppLog _log;
    private readonly NoticeWindows _notices;
    private readonly Action<string, bool> _notify;
    private readonly object _gate = new();
    private List<ControllerInfo> _last = [];
    private bool _disposed;

    public ControllerAlertService(
        HelperClient helper,
        SeatCoordinator seats,
        SettingsStore settings,
        AppLog log,
        NoticeWindows notices,
        Action<string, bool> notify)
    {
        _helper = helper;
        _seats = seats;
        _settings = settings;
        _log = log;
        _notices = notices;
        _notify = notify;
        _helper.EventReceived += OnHelperEvent;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _helper.EventReceived -= OnHelperEvent;
    }

    private void OnHelperEvent(HelperEvent helperEvent)
    {
        if (helperEvent.Name != "controllersChanged" || _disposed) return;
        ControllerList? list;
        try
        {
            list = helperEvent.Data.Deserialize<ControllerList>(JsonDefaults.Options);
        }
        catch (JsonException)
        {
            return;
        }
        if (list is null) return;

        List<ControllerInfo> previous;
        lock (_gate)
        {
            previous = _last;
            _last = list.Controllers;
        }
        if (!_settings.Settings.ControllerAlerts) return;

        var running = _seats.All().Where(view => view.Phase == IsolationPhase.Running).ToList();
        if (running.Count == 0) return;

        var watched = new HashSet<int>();
        foreach (var view in running)
        {
            if (view.ControllerSlot is int slot)
            {
                watched.Add(slot);
            }
            else
            {
                foreach (var controller in previous)
                    if (controller.Connected) watched.Add(controller.Slot);
            }
        }

        foreach (var alert in ControllerAlertRules.Compute(previous, list.Controllers, watched))
        {
            var view = running.FirstOrDefault(v => v.ControllerSlot == alert.Slot) ?? running[0];
            var text = alert.Kind switch
            {
                ControllerAlertRules.Disconnected => $"Controller {alert.Slot + 1} disconnected",
                ControllerAlertRules.Reconnected => $"Controller {alert.Slot + 1} is back",
                _ => $"Controller {alert.Slot + 1}: battery is low",
            };
            _ = ShowAsync(view, text, alert.Kind == ControllerAlertRules.Reconnected);
        }
    }

    private async Task ShowAsync(SessionSnapshot view, string text, bool good)
    {
        PixelRect? monitor = null;
        if (view.Target is { } target)
        {
            try
            {
                var result = await _helper
                    .RequestAsync<WindowMonitorResult>("windowMonitor", new { hwnd = target.Hwnd })
                    .ConfigureAwait(false);
                monitor = result.Bounds;
            }
            catch (Exception ex) when (IsHelperFailure(ex))
            {
            }
        }
        if (_disposed) return;
        _notices.Show(monitor, text, good);
        _notify(text, good);
        _log.Info($"Controller alert: {text}");
    }

    private static bool IsHelperFailure(Exception ex) =>
        ex is HelperException or JsonException or IOException or OperationCanceledException or ObjectDisposedException;
}
