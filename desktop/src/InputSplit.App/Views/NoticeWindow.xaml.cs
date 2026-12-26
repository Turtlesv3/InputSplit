using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace InputSplit.App.Views;

/// <summary>The click-through controller notice. Never takes focus or mouse input.</summary>
public partial class NoticeWindow : Window
{
    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x00000020L;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExNoActivate = 0x08000000L;

    private static readonly Brush WarnBorder = Frozen("#8CFCD34D");
    private static readonly Brush GoodBorder = Frozen("#806EE7A0");

    public NoticeWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => MakeClickThrough();
    }

    public void SetText(string text, bool good)
    {
        NoticeText.Text = text;
        Panel.BorderBrush = good ? GoodBorder : WarnBorder;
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
