using System.Windows;
using System.Windows.Input;
using InputSplit.App.Infrastructure;
using InputSplit.Core;

namespace InputSplit.App.Views;

public partial class RiskDialog : Window
{
    public RiskDialog(RiskInfo risk)
    {
        InitializeComponent();
        Title = "Anti-cheat protection is off";
        GameText.Text = risk.Game;
        BodyText.Text =
            $"InputSplit detected anti-cheat ({risk.AntiCheat ?? "unknown"}) in this game. With anti-cheat protection off, " +
            "InputSplitHook does not step aside for it. Running an isolated game with anti-cheat active can get your account banned.";
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Services.WindowChrome.Attach(this);
        Motion.AnimateDialogWindow(this);
        // Start on Cancel so a stray Enter or Space never accepts the risk.
        CancelButton.Focus();
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e) => DialogResult = true;

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            e.Handled = true;
        }
    }
}
