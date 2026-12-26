using System.Windows;
using System.Windows.Input;
using InputSplit.App.Infrastructure;

namespace InputSplit.App.Views;

public partial class ReportProblemDialog : Window
{
    public ReportProblemDialog()
    {
        InitializeComponent();
    }

    public string WhatHappened => WhatBox.Text;
    public string Expected => ExpectedBox.Text;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Services.WindowChrome.Attach(this);
        Motion.AnimateDialogWindow(this);
        WhatBox.Focus();
    }

    private void OnCreateClick(object sender, RoutedEventArgs e) => DialogResult = true;

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            e.Handled = true;
        }
    }
}
