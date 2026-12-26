using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using InputSplit.App.ViewModels;

namespace InputSplit.App.Views;

public partial class ControllersPage : UserControl
{
    public ControllersPage()
    {
        InitializeComponent();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not ControllersViewModel vm) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (vm.HandleCapturedKey(key)) e.Handled = true;
    }

    private void OnCaptureLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (DataContext is ControllersViewModel vm &&
            sender is FrameworkElement { DataContext: KeyBindingRow { IsCapturing: true } row })
        {
            vm.ToggleCaptureCommand.Execute(row);
        }
    }
}
