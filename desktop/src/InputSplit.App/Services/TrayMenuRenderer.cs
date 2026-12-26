using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace InputSplit.App.Services;

/// <summary>Palette shared by the tray menu and its renderer (matches the app's dark theme).</summary>
internal static class TrayPalette
{
    public static readonly Drawing.Color Background = Drawing.Color.FromArgb(0x13, 0x15, 0x19);
    public static readonly Drawing.Color Border = Drawing.Color.FromArgb(0x33, 0x36, 0x42);
    public static readonly Drawing.Color Separator = Drawing.Color.FromArgb(0x2B, 0x2E, 0x38);
    public static readonly Drawing.Color Text = Drawing.Color.FromArgb(0xEC, 0xED, 0xF0);
    public static readonly Drawing.Color TextMuted = Drawing.Color.FromArgb(0x9B, 0x9F, 0xA8);
    public static readonly Drawing.Color TextFaint = Drawing.Color.FromArgb(0x68, 0x6C, 0x76);
    public static readonly Drawing.Color Accent = Drawing.Color.FromArgb(0x83, 0x81, 0xFF);
    public static readonly Drawing.Color Hover = Drawing.Color.FromArgb(0x23, 0x26, 0x34);
}

internal sealed class TrayColorTable : WinForms.ProfessionalColorTable
{
    public override Drawing.Color MenuBorder => TrayPalette.Border;
    public override Drawing.Color MenuItemBorder => TrayPalette.Border;
    public override Drawing.Color MenuItemSelected => TrayPalette.Hover;
    public override Drawing.Color MenuItemSelectedGradientBegin => TrayPalette.Hover;
    public override Drawing.Color MenuItemSelectedGradientEnd => TrayPalette.Hover;
    public override Drawing.Color MenuItemPressedGradientBegin => TrayPalette.Hover;
    public override Drawing.Color MenuItemPressedGradientEnd => TrayPalette.Hover;
    public override Drawing.Color ToolStripDropDownBackground => TrayPalette.Background;
    public override Drawing.Color ToolStripBorder => TrayPalette.Border;
    public override Drawing.Color ImageMarginGradientBegin => TrayPalette.Background;
    public override Drawing.Color ImageMarginGradientMiddle => TrayPalette.Background;
    public override Drawing.Color ImageMarginGradientEnd => TrayPalette.Background;
    public override Drawing.Color ImageMarginRevealedGradientBegin => TrayPalette.Background;
    public override Drawing.Color ImageMarginRevealedGradientMiddle => TrayPalette.Background;
    public override Drawing.Color ImageMarginRevealedGradientEnd => TrayPalette.Background;
    public override Drawing.Color SeparatorDark => TrayPalette.Separator;
    public override Drawing.Color SeparatorLight => TrayPalette.Separator;
    public override Drawing.Color MenuStripGradientBegin => TrayPalette.Background;
    public override Drawing.Color MenuStripGradientEnd => TrayPalette.Background;
    public override Drawing.Color ButtonSelectedHighlight => TrayPalette.Hover;
    public override Drawing.Color ButtonSelectedHighlightBorder => TrayPalette.Border;
}

/// <summary>Applies Windows 11 rounded window corners to popup menus so the tray menu matches the app.</summary>
internal static class TrayMenuCorners
{
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static void Apply(WinForms.ToolStripDropDown menu)
    {
        menu.HandleCreated += (_, _) => Round(menu);
        menu.Opened += (_, _) => Round(menu);
    }

    private static void Round(WinForms.ToolStripDropDown menu)
    {
        try
        {
            if (!menu.IsHandleCreated) return;
            var preference = DwmwcpRound;
            _ = DwmSetWindowAttribute(menu.Handle, DwmwaWindowCornerPreference, ref preference, sizeof(int));
        }
        catch (Exception)
        {
        }
    }
}

/// <summary>Dark flat renderer for the tray context menu.</summary>
internal sealed class TrayMenuRenderer : WinForms.ToolStripProfessionalRenderer
{
    private const int MenuCornerRadius = 8;

    public TrayMenuRenderer() : base(new TrayColorTable())
    {
        RoundedEdges = false;
    }

    protected override void OnRenderToolStripBackground(WinForms.ToolStripRenderEventArgs e)
    {
        var bounds = new Drawing.Rectangle(0, 0, Math.Max(1, e.ToolStrip.Width), Math.Max(1, e.ToolStrip.Height));
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var brush = new Drawing.SolidBrush(TrayPalette.Background);
        using var path = RoundedRect(bounds, Radius(e.ToolStrip));
        e.Graphics.FillPath(brush, path);
    }

    protected override void OnRenderToolStripBorder(WinForms.ToolStripRenderEventArgs e)
    {
        var width = Math.Max(1, e.ToolStrip.Width);
        var height = Math.Max(1, e.ToolStrip.Height);
        var bounds = new Drawing.Rectangle(0, 0, width, height);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Drawing.Pen(TrayPalette.Border);
        using var path = RoundedRect(bounds, Radius(e.ToolStrip));
        e.Graphics.DrawPath(pen, path);
    }

    private static int Radius(WinForms.ToolStrip strip) =>
        Math.Max(4, (int)Math.Round(MenuCornerRadius * strip.DeviceDpi / 96.0));

    protected override void OnRenderImageMargin(WinForms.ToolStripRenderEventArgs e)
    {
        using var brush = new Drawing.SolidBrush(TrayPalette.Background);
        e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }

    protected override void OnRenderSeparator(WinForms.ToolStripSeparatorRenderEventArgs e)
    {
        var y = e.Item.Height / 2;
        using var pen = new Drawing.Pen(TrayPalette.Separator);
        e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
    }

    protected override void OnRenderMenuItemBackground(WinForms.ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled) return;
        var bounds = new Drawing.Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = RoundedRect(bounds, 6);
        using var brush = new Drawing.SolidBrush(TrayPalette.Hover);
        e.Graphics.FillPath(brush, path);
    }

    protected override void OnRenderItemText(WinForms.ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = !e.Item.Enabled ? TrayPalette.TextMuted : TrayPalette.Text;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(WinForms.ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = e.Item?.Enabled == true ? TrayPalette.Text : TrayPalette.TextFaint;
        base.OnRenderArrow(e);
    }

    private static GraphicsPath RoundedRect(Drawing.Rectangle bounds, int radius)
    {
        var diameter = radius * 2;
        if (diameter > bounds.Width) diameter = bounds.Width;
        if (diameter > bounds.Height) diameter = bounds.Height;
        var path = new GraphicsPath();
        if (diameter <= 0)
        {
            path.AddRectangle(bounds);
            return path;
        }
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}
