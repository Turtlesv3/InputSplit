using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace InputSplit.App.Views;

public partial class DialogTitleBar : UserControl
{
    public DialogTitleBar() => InitializeComponent();

    private void OnDragAreaMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.ButtonState != MouseButtonState.Pressed) return;
        if (Window.GetWindow(this) is not Window window) return;
        try
        {
            window.DragMove();
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Window.GetWindow(this)?.Close();
}
