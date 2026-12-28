using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using InputSplit.App.Infrastructure;

namespace InputSplit.App.Views;

public partial class ReportProblemDialog : Window
{
    private const int MaxLength = 1500;

    public ReportProblemDialog()
    {
        InitializeComponent();
        UpdateCounters();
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

    private void OnFieldTextChanged(object sender, TextChangedEventArgs e) => UpdateCounters();

    private void UpdateCounters()
    {
        if (WhatCount is null || ExpectedCount is null || WhatBox is null || ExpectedBox is null) return;
        WhatCount.Text = $"{WhatBox.Text.Length} / {MaxLength}";
        ExpectedCount.Text = $"{ExpectedBox.Text.Length} / {MaxLength}";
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
