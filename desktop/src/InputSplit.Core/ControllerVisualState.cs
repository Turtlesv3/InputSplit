// Normalized live pad values drawn by the desktop's controller artwork.
// Raw XInput numbers (sticks -32768..32767, triggers 0..255) and touchpad pixel
// coordinates are clamped once here so the view only handles -1..1 and 0..1.
namespace InputSplit.Core;

public sealed class ControllerVisualState
{
    public static ControllerVisualState Empty { get; } = new();

    public int Buttons { get; init; }
    public double LeftStickX { get; init; }
    public double LeftStickY { get; init; }
    public double RightStickX { get; init; }
    public double RightStickY { get; init; }
    public int LeftTrigger { get; init; }
    public int RightTrigger { get; init; }
    public bool Guide { get; init; }
    public bool HasTouchpad { get; init; }
    public bool TouchpadClick { get; init; }
    public bool Touch0Active { get; init; }
    public bool Touch1Active { get; init; }
    public double Touch0X { get; init; }
    public double Touch0Y { get; init; }
    public double Touch1X { get; init; }
    public double Touch1Y { get; init; }

    public static ControllerVisualState From(ControllerState? state)
    {
        if (state is null) return Empty;

        var touchpad = state.Touchpad;
        var hasTouchpad = touchpad is not null;
        var width = Math.Max(1, touchpad?.Width ?? 1);
        var height = Math.Max(1, touchpad?.Height ?? 1);
        var contacts = touchpad?.Contacts ?? [];
        var first = contacts.Count > 0 ? contacts[0] : null;
        var second = contacts.Count > 1 ? contacts[1] : null;

        return new ControllerVisualState
        {
            Buttons = state.Buttons ?? 0,
            LeftStickX = Stick(state.ThumbLX),
            LeftStickY = Stick(state.ThumbLY),
            RightStickX = Stick(state.ThumbRX),
            RightStickY = Stick(state.ThumbRY),
            LeftTrigger = Trigger(state.LeftTrigger),
            RightTrigger = Trigger(state.RightTrigger),
            Guide = state.Guide == true,
            HasTouchpad = hasTouchpad,
            TouchpadClick = touchpad?.Click == true,
            Touch0Active = first?.Active == true,
            Touch0X = first is null ? 0 : Math.Clamp(first.X / (double)width, 0, 1),
            Touch0Y = first is null ? 0 : Math.Clamp(first.Y / (double)height, 0, 1),
            Touch1Active = second?.Active == true,
            Touch1X = second is null ? 0 : Math.Clamp(second.X / (double)width, 0, 1),
            Touch1Y = second is null ? 0 : Math.Clamp(second.Y / (double)height, 0, 1),
        };
    }

    private static double Stick(int? raw) =>
        raw is int value ? Math.Clamp(value / 32767.0, -1, 1) : 0;

    private static int Trigger(int? raw) => Math.Clamp(raw ?? 0, 0, 255);
}
