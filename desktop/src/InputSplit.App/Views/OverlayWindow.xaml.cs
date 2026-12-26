using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using InputSplit.Core;

namespace InputSplit.App.Views;

/// <summary>
/// The click-through FPS / input-latency panel. Never takes focus or mouse input, lives in the
/// top-left of the monitor showing the game window; <see cref="Services.OverlayWindows"/>
/// places it in physical pixels.
/// </summary>
public partial class OverlayWindow : Window
{
    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x00000020L;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExNoActivate = 0x08000000L;

    private static readonly Brush LabelBrush = Frozen("#FFA9ADB6");
    private static readonly Brush ValueBrush = Frozen("#FFF2F3F5");
    private static readonly Brush GoodBrush = Frozen("#FF6EE7A0");
    private static readonly Brush WarnBrush = Frozen("#FFFCD34D");
    private static readonly Brush BadBrush = Frozen("#FFFB7185");

    public OverlayWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => MakeClickThrough();
    }

    /// <summary>Replaces the rows and note. Must be called on the UI thread.</summary>
    public void Render(OverlayContent content)
    {
        RowsHost.Children.Clear();
        foreach (var line in content.Lines)
            RowsHost.Children.Add(BuildRow(line));
        NoteText.Text = content.Note;
    }

    private static UIElement BuildRow(OverlayLine line)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock
        {
            Text = line.Label,
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 15,
            FontWeight = FontWeights.Medium,
            Foreground = LabelBrush,
            LineHeight = 21.75,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            Margin = new Thickness(0, 0, 10, 0),
        });
        row.Children.Add(new TextBlock
        {
            Text = line.Value,
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = line.Tone switch
            {
                "good" => GoodBrush,
                "warn" => WarnBrush,
                "bad" => BadBrush,
                _ => ValueBrush,
            },
            LineHeight = 21.75,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
        });
        return row;
    }

    private void MakeClickThrough()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var exStyle = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
        var next = exStyle | WsExTransparent | WsExToolWindow | WsExNoActivate;
        if (next != exStyle) SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(next));
    }

    private static Brush Frozen(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
}
