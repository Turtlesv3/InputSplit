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

    private static readonly FontFamily OverlayFont = new("Segoe UI");
    private static readonly Brush LabelBrush = Frozen("#FFB6BAC3");
    private static readonly Brush ValueBrush = Frozen("#FFF5F6F8");
    private static readonly Brush GoodBrush = Frozen("#FF76EDA9");
    private static readonly Brush WarnBrush = Frozen("#FFFFD65F");
    private static readonly Brush BadBrush = Frozen("#FFFF8492");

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
        var hasNote = !string.IsNullOrEmpty(content.Note);
        NoteText.Text = content.Note;
        NoteText.Visibility = hasNote ? Visibility.Visible : Visibility.Collapsed;
    }

    private static UIElement BuildRow(OverlayLine line)
    {
        // Fixed label column keeps every value on the same left edge, so the readout scans as a table.
        var row = new Grid { Margin = new Thickness(0, 0, 0, 1) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var label = new TextBlock
        {
            Text = line.Label,
            FontFamily = OverlayFont,
            FontSize = 15,
            FontWeight = FontWeights.Medium,
            Foreground = LabelBrush,
            LineHeight = 21,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var value = new TextBlock
        {
            Text = line.Value,
            FontFamily = OverlayFont,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = line.Tone switch
            {
                "good" => GoodBrush,
                "warn" => WarnBrush,
                "bad" => BadBrush,
                _ => ValueBrush,
            },
            LineHeight = 21,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(label, 0);
        Grid.SetColumn(value, 1);
        row.Children.Add(label);
        row.Children.Add(value);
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
