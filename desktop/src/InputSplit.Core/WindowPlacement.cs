// Last-window placement shared by the desktop shell and its tests.
namespace InputSplit.Core;

/// <summary>Saved normal window rectangle (DIPs) and whether the window was maximized.</summary>
public sealed class WindowBounds
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Maximized { get; set; }
}

/// <summary>Screen geometry in DIPs: the whole virtual desktop and the primary work area.</summary>
public readonly record struct WindowPlacementArea(
    double VirtualLeft,
    double VirtualTop,
    double VirtualWidth,
    double VirtualHeight,
    double WorkLeft,
    double WorkTop,
    double WorkWidth,
    double WorkHeight);

public static class WindowPlacement
{
    public const double DefaultWidth = 1200;
    public const double DefaultHeight = 790;
    public const double MinWidth = 760;
    public const double MinHeight = 540;
    private const double MinVisibleWidth = 160;
    private const double MinVisibleHeight = 44;

    /// <summary>
    /// Returns a rectangle that is safe to show: the saved size clamped to the desktop and,
    /// when the saved position is off-screen (unplugged monitor, changed resolution), a
    /// centered window on the primary work area.
    /// </summary>
    public static WindowBounds Clamp(WindowBounds? saved, WindowPlacementArea area)
    {
        var virtualWidth = area.VirtualWidth > 0 && double.IsFinite(area.VirtualWidth) ? area.VirtualWidth : DefaultWidth;
        var virtualHeight = area.VirtualHeight > 0 && double.IsFinite(area.VirtualHeight) ? area.VirtualHeight : DefaultHeight;
        var workWidth = area.WorkWidth > 0 && double.IsFinite(area.WorkWidth) ? area.WorkWidth : virtualWidth;
        var workHeight = area.WorkHeight > 0 && double.IsFinite(area.WorkHeight) ? area.WorkHeight : virtualHeight;
        var virtualLeft = double.IsFinite(area.VirtualLeft) ? area.VirtualLeft : 0;
        var virtualTop = double.IsFinite(area.VirtualTop) ? area.VirtualTop : 0;
        var workLeft = double.IsFinite(area.WorkLeft) ? area.WorkLeft : virtualLeft;
        var workTop = double.IsFinite(area.WorkTop) ? area.WorkTop : virtualTop;

        var radiusWidth = Math.Max(1, virtualWidth);
        var radiusHeight = Math.Max(1, virtualHeight);
        var minWidth = Math.Min(MinWidth, radiusWidth);
        var minHeight = Math.Min(MinHeight, radiusHeight);

        var width = saved is not null && IsPositive(saved.Width) ? saved.Width : DefaultWidth;
        var height = saved is not null && IsPositive(saved.Height) ? saved.Height : DefaultHeight;
        width = Math.Clamp(width, minWidth, Math.Max(minWidth, radiusWidth));
        height = Math.Clamp(height, minHeight, Math.Max(minHeight, radiusHeight));

        if (saved is not null && double.IsFinite(saved.Left) && double.IsFinite(saved.Top))
        {
            var visibleWidth = Math.Min(saved.Left + width, virtualLeft + virtualWidth) - Math.Max(saved.Left, virtualLeft);
            var visibleHeight = Math.Min(saved.Top + height, virtualTop + virtualHeight) - Math.Max(saved.Top, virtualTop);
            // A bit of the title bar must stay reachable; a fully visible window is shifted back
            // inside the desktop, while one that is almost entirely gone is centered instead.
            if (visibleWidth >= Math.Min(MinVisibleWidth, width) && visibleHeight >= Math.Min(MinVisibleHeight, height))
            {
                var maxLeft = virtualLeft + virtualWidth - width;
                var maxTop = virtualTop + virtualHeight - height;
                var left = Math.Clamp(saved.Left, virtualLeft, Math.Max(virtualLeft, maxLeft));
                var top = Math.Clamp(saved.Top, virtualTop, Math.Max(virtualTop, maxTop));
                return Round(left, top, width, height, saved.Maximized);
            }
        }

        // First launch or an off-screen saved position: center on the primary work area.
        var centerMinWidth = Math.Min(MinWidth, Math.Max(1, workWidth));
        var centerMinHeight = Math.Min(MinHeight, Math.Max(1, workHeight));
        width = Math.Clamp(width, centerMinWidth, Math.Max(centerMinWidth, workWidth));
        height = Math.Clamp(height, centerMinHeight, Math.Max(centerMinHeight, workHeight));
        var centerLeft = workLeft + (workWidth - width) / 2;
        var centerTop = workTop + (workHeight - height) / 2;
        return Round(centerLeft, centerTop, width, height, saved?.Maximized ?? false);
    }

    private static bool IsPositive(double value) => double.IsFinite(value) && value > 0;

    private static WindowBounds Round(double left, double top, double width, double height, bool maximized) => new()
    {
        Left = Math.Round(left),
        Top = Math.Round(top),
        Width = Math.Round(width),
        Height = Math.Round(height),
        Maximized = maximized,
    };
}
