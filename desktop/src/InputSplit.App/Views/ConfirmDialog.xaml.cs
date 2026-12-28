using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using InputSplit.App.Infrastructure;
using InputSplit.App.Services;

namespace InputSplit.App.Views;

public sealed class ConfirmBulletRow
{
    public string Text { get; init; } = "";
    public string Tone { get; init; } = "accent";
}

public partial class ConfirmDialog : Window
{
    private readonly bool _danger;

    public ConfirmDialog(
        string title,
        string body,
        IReadOnlyList<ConfirmBullet> bullets,
        string confirmLabel,
        ConfirmTone tone,
        string cancelLabel = "Cancel")
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        BodyText.Text = body;
        BodyText.Visibility = body.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ConfirmButton.Content = confirmLabel;
        CancelButton.Content = cancelLabel;
        ConfirmButton.Style = (Style)FindResource(tone == ConfirmTone.Danger ? "DangerButton" : "PrimaryButton");

        _danger = tone == ConfirmTone.Danger;
        IconBadge.SetResourceReference(Border.BackgroundProperty, _danger ? "WarningSoftBrush" : "AccentSoftBrush");
        IconGlyph.SetResourceReference(TextBlock.ForegroundProperty, _danger ? "WarningBrush" : "AccentBrush");
        IconGlyph.Text = _danger ? "\uE7BA" : "\uE946";

        var rows = bullets
            .Select(b => new ConfirmBulletRow
            {
                Text = b.Text,
                Tone = b.Danger ? "danger" : _danger ? "warning" : "accent",
            })
            .ToList();
        BulletList.ItemsSource = rows;
        BulletList.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Services.WindowChrome.Attach(this);
        Motion.AnimateDialogWindow(this);
        // Destructive prompts start on Cancel so a stray Enter or Space never confirms them.
        (_danger ? CancelButton : ConfirmButton).Focus();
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
