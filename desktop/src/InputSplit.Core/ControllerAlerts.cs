// Ported from src/shared/controller-alerts.ts: what to tell the player on the TV about their
// controller (it went away, came back, or its battery is running low), computed from two
// consecutive controller lists.
namespace InputSplit.Core;

public sealed record ControllerAlert(int Slot, string Kind)
{
    public const string Disconnected = "disconnected";
    public const string Reconnected = "reconnected";
    public const string LowBattery = "lowBattery";
}

public static class ControllerAlertRules
{
    public const string Disconnected = "disconnected";
    public const string Reconnected = "reconnected";
    public const string LowBattery = "lowBattery";

    /// <summary>Alerts for the <paramref name="watched"/> slots between two controller lists.</summary>
    public static List<ControllerAlert> Compute(
        IReadOnlyList<ControllerInfo> previous,
        IReadOnlyList<ControllerInfo> next,
        IReadOnlySet<int> watched)
    {
        var alerts = new List<ControllerAlert>();
        foreach (var slot in watched.OrderBy(s => s))
        {
            var before = previous.FirstOrDefault(c => c.Slot == slot);
            var after = next.FirstOrDefault(c => c.Slot == slot);
            var was = before?.Connected == true;
            var isConnected = after?.Connected == true;
            if (was && !isConnected)
                alerts.Add(new ControllerAlert(slot, Disconnected));
            else if (!was && isConnected && before is not null)
                alerts.Add(new ControllerAlert(slot, Reconnected));
            if (isConnected && IsLow(after) && !(was && IsLow(before)))
                alerts.Add(new ControllerAlert(slot, LowBattery));
        }
        return alerts;
    }

    private static bool IsLow(ControllerInfo? controller) =>
        controller is { Connected: true, Wireless: true, Battery: { } battery } &&
        battery.Level is "low" or "empty" &&
        battery.Type is not ("wired" or "disconnected");
}
