// Which controller sits behind a slot, so the diagnostics view can draw its design.
//
// XInput reports a vendor and product id per slot. PlayStation, Nintendo and other pads
// only reach XInput through a translator (Steam Input, DS4Windows), which shows up as a
// virtual Xbox controller; for those slots the helper also lists the physical HID game
// controllers that are not XInput devices, and they are matched in order.
namespace InputSplit.Core;

public enum GamepadModel
{
    Generic,
    XboxSeries,
    XboxOne,
    Xbox360,
    DualSense,
    DualShock4,
    DualShock3,
    SwitchPro,
}

public sealed class ResolvedController
{
    public int Slot { get; init; }
    public bool Connected { get; init; }
    public string Kind { get; init; } = "";
    public GamepadModel? Model { get; init; }
    public bool Bridged { get; init; }
    public bool Virtual { get; init; }
    public bool Doubled { get; init; }
    public bool? Wireless { get; init; }
    public BatteryInfo? Battery { get; init; }
    public int? VendorId { get; init; }
    public int? ProductId { get; init; }
    public string? Name { get; init; }
    public int? OwnerPid { get; init; }
    public bool? Touchpad { get; init; }
}

public static class GamepadModels
{
    public const int MicrosoftVendor = 0x045e;
    public const int SonyVendor = 0x054c;
    public const int NintendoVendor = 0x057e;
    public const int ValveVendor = 0x28de;

    private const int Xbox360VirtualProduct = 0x028e; // also what ViGEm (DS4Windows) presents
    private static readonly HashSet<int> Xbox360Ids = [0x028e, 0x028f, 0x0291, 0x0719];
    private static readonly HashSet<int> XboxSeriesIds = [0x0b12, 0x0b13, 0x0b20, 0x0b21, 0x0b22];
    private static readonly HashSet<int> DualSenseIds = [0x0ce6, 0x0df2];
    private static readonly HashSet<int> DualShock4Ids = [0x05c4, 0x09cc, 0x0ba0];
    private static readonly HashSet<int> DualShock3Ids = [0x0268, 0x042f];

    /// <summary>The model a vendor and product id belong to, or null when the id says nothing.</summary>
    public static GamepadModel? FromIds(int? vendorId, int? productId)
    {
        if (vendorId is not int vendor || productId is not int product) return null;
        switch (vendor)
        {
            case MicrosoftVendor:
                if (Xbox360Ids.Contains(product)) return GamepadModel.Xbox360;
                if (XboxSeriesIds.Contains(product)) return GamepadModel.XboxSeries;
                return GamepadModel.XboxOne;
            case SonyVendor:
                if (DualSenseIds.Contains(product)) return GamepadModel.DualSense;
                if (DualShock4Ids.Contains(product)) return GamepadModel.DualShock4;
                if (DualShock3Ids.Contains(product)) return GamepadModel.DualShock3;
                return GamepadModel.DualShock4;
            case NintendoVendor:
                return GamepadModel.SwitchPro;
            default:
                return null;
        }
    }

    /// <summary>Fallback for named virtual or bridged pads whose ids do not identify them.</summary>
    public static GamepadModel? FromName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var lower = name.ToLowerInvariant();
        if (lower.Contains("dualsense") || lower.Contains("ps5")) return GamepadModel.DualSense;
        if (lower.Contains("dualshock 4") || lower.Contains("dualshock4") || lower.Contains("ps4")) return GamepadModel.DualShock4;
        if (lower.Contains("dualshock 3") || lower.Contains("dualshock3") || lower.Contains("ps3")) return GamepadModel.DualShock3;
        if (lower.Contains("switch pro") || lower.Contains("switchpro")) return GamepadModel.SwitchPro;
        if (lower.Contains("xbox series")) return GamepadModel.XboxSeries;
        if (lower.Contains("xbox 360") || lower.Contains("xbox360")) return GamepadModel.Xbox360;
        if (lower.Contains("xbox")) return GamepadModel.XboxOne;
        return null;
    }

    public static bool IsXbox(GamepadModel model) =>
        model is GamepadModel.XboxOne or GamepadModel.XboxSeries or GamepadModel.Xbox360;

    public static string DisplayName(GamepadModel model) => model switch
    {
        GamepadModel.XboxSeries => "Xbox Series X|S controller",
        GamepadModel.XboxOne => "Xbox One controller",
        GamepadModel.Xbox360 => "Xbox 360 controller",
        GamepadModel.DualSense => "DualSense (PS5)",
        GamepadModel.DualShock4 => "DualShock 4 (PS4)",
        GamepadModel.DualShock3 => "DualShock 3 (PS3)",
        GamepadModel.SwitchPro => "Switch Pro Controller",
        _ => "Generic controller",
    };

    /// <summary>Adds a model to every slot, including pads bridged or translated into a virtual slot.</summary>
    public static List<ResolvedController> Resolve(ControllerList list)
    {
        var controllers = list.Controllers ?? [];
        var unbridged = new List<HidGamepad>(list.HidGamepads ?? []);
        foreach (var pad in list.Bridged ?? [])
        {
            var index = unbridged.FindIndex(h => h.VendorId == pad.VendorId && h.ProductId == pad.ProductId);
            if (index != -1) unbridged.RemoveAt(index);
        }

        // Physical pads XInput cannot see directly: the ones a translator stands in for.
        var hidden = new List<GamepadModel>();
        foreach (var pad in unbridged)
        {
            if (FromIds(pad.VendorId, pad.ProductId) is GamepadModel model && !IsXbox(model))
                hidden.Add(model);
        }

        var result = new List<ResolvedController>(controllers.Count);
        foreach (var controller in controllers)
        {
            var bridge = (list.Bridged ?? []).FirstOrDefault(pad => pad.Slot == controller.Slot);
            var bridgedSlot = controller.Bridged == true || controller.Virtual == true;

            // Older helpers leave the slot empty and only list the bridge entry.
            if (!controller.Connected && bridge is not null && controller.Bridged is null && controller.Virtual is null)
            {
                result.Add(new ResolvedController
                {
                    Slot = controller.Slot,
                    Connected = bridge.Connected ?? true,
                    Kind = "gamepad",
                    Model = FromIds(bridge.VendorId, bridge.ProductId) ?? FromName(bridge.Name) ?? GamepadModel.Generic,
                    Bridged = true,
                    Virtual = bridge.Virtual == true,
                    Wireless = bridge.Wireless ?? controller.Wireless,
                    Battery = bridge.Battery ?? controller.Battery,
                    VendorId = bridge.VendorId,
                    ProductId = bridge.ProductId,
                    Name = bridge.Name ?? controller.Name,
                    OwnerPid = bridge.OwnerPid ?? controller.OwnerPid,
                    Touchpad = bridge.Touchpad ?? controller.Touchpad,
                });
                continue;
            }

            if (!controller.Connected || !string.Equals(controller.Kind, "gamepad", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(new ResolvedController
                {
                    Slot = controller.Slot,
                    Connected = controller.Connected,
                    Kind = controller.Kind,
                    Model = null,
                    Bridged = controller.Bridged == true,
                    Virtual = controller.Virtual == true,
                    Wireless = controller.Wireless,
                    Battery = controller.Battery,
                    VendorId = controller.VendorId,
                    ProductId = controller.ProductId,
                    Name = controller.Name,
                    OwnerPid = controller.OwnerPid,
                    Touchpad = controller.Touchpad,
                });
                continue;
            }

            var doubled = false;
            GamepadModel resolved;
            if (!bridgedSlot && MaybeVirtual(controller) && hidden.Count > 0)
            {
                resolved = hidden[0];
                hidden.RemoveAt(0);
                doubled = true;
            }
            else
            {
                var fromIds = controller.VendorId is int vendor && controller.VendorId != ValveVendor
                    ? FromIds(vendor, controller.ProductId)
                    : null;
                resolved = fromIds ?? FromName(controller.Name) ?? GamepadModel.Generic;
            }

            result.Add(new ResolvedController
            {
                Slot = controller.Slot,
                Connected = true,
                Kind = controller.Kind,
                Model = resolved,
                Bridged = controller.Bridged == true,
                Virtual = controller.Virtual == true,
                Doubled = doubled,
                Wireless = controller.Wireless,
                Battery = controller.Battery,
                VendorId = controller.VendorId,
                ProductId = controller.ProductId,
                Name = controller.Name,
                OwnerPid = controller.OwnerPid,
                Touchpad = controller.Touchpad,
            });
        }
        return result;
    }

    /// <summary>A slot a translator may have created on behalf of another controller.</summary>
    private static bool MaybeVirtual(ControllerInfo controller)
    {
        if (controller.VendorId is null || controller.ProductId is null) return true;
        return controller.VendorId == ValveVendor ||
               (controller.VendorId == MicrosoftVendor && controller.ProductId == Xbox360VirtualProduct);
    }
}
