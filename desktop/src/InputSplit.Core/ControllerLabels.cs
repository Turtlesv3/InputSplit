// Controller names shared by every selector and drawer, so bridged and translated pads
// read the same as the live test instead of the virtual Xbox identity XInput exposes.
namespace InputSplit.Core;

public static class ControllerLabels
{
    public static string KindName(string? kind) => kind switch
    {
        "gamepad" => "Xbox controller",
        "wheel" => "Racing wheel",
        "arcadeStick" => "Arcade stick",
        "flightStick" => "Flight stick",
        "dancePad" => "Dance pad",
        "guitar" => "Guitar",
        "drumKit" => "Drum kit",
        "arcadePad" => "Arcade pad",
        "unknown" => "Controller",
        _ => string.IsNullOrEmpty(kind) ? "Controller" : kind,
    };

    /// <summary>Physical controller name (DualShock 4, Switch Pro, ...) behind a slot.</summary>
    public static string Name(ResolvedController controller)
    {
        if (controller.Model is { } model)
        {
            if (model == GamepadModel.Generic && !string.IsNullOrWhiteSpace(controller.Name))
                return controller.Name.Trim();
            return GamepadModels.DisplayName(model);
        }
        if (!string.IsNullOrWhiteSpace(controller.Name)) return controller.Name.Trim();
        return KindName(controller.Kind);
    }

    public static string Connection(ResolvedController controller) =>
        controller.Wireless == true ? "Wireless" : "Wired";

    public static string BatterySuffix(BatteryInfo? battery)
    {
        if (battery is null) return "";
        if (battery.Type == "wired") return " · USB";
        if (battery.Type is "alkaline" or "nimh" &&
            !string.IsNullOrWhiteSpace(battery.Level) &&
            battery.Level != "unknown")
            return $" · {battery.Level} battery";
        return "";
    }

    /// <summary>One-line selector subtitle: "DualShock 4 (PS4) · Wired · USB".</summary>
    public static string Summary(ResolvedController controller) =>
        controller.Connected
            ? $"{Name(controller)} · {Connection(controller)}{BatterySuffix(controller.Battery)}"
            : "Not connected";
}
