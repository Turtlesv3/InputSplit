using System.Windows;
using System.Windows.Input;
using InputSplit.App.Infrastructure;

namespace InputSplit.App.Views;

public partial class BackupImportDialog : Window
{
    public BackupImportDialog(int profileCount, int playtimeCount)
    {
        InitializeComponent();
        SummaryText.Text = $"The file holds {profileCount} profile(s) and play time for {playtimeCount} game(s).";
    }

    public bool IncludeSettings => SettingsCheck.IsChecked == true;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Services.WindowChrome.Attach(this);
        Motion.AnimateDialogWindow(this);
        ImportButton.Focus();
    }

    private void OnImportClick(object sender, RoutedEventArgs e) => DialogResult = true;

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            e.Handled = true;
        }
    }
}
