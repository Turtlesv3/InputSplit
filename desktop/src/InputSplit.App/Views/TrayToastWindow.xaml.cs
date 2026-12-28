using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using InputSplit.App.Infrastructure;
using InputSplit.App.Services;

namespace InputSplit.App.Views;

/// <summary>
/// In-app tray notification: carries the InputSplit logo and accent, stays out of the way,
/// pauses its countdown under the pointer, and opens the window when clicked. Used instead of
/// a shell balloon, which loses the icon on Windows 11.
/// </summary>
public partial class TrayToastWindow : Window
{
    private static readonly TimeSpan AutoDismiss = TimeSpan.FromSeconds(5);
    private const double HoverSpeedRatio = 0.35;
    private static readonly Brush FallbackAccent = new SolidColorBrush(Color.FromRgb(0x6E, 0x6C, 0xFF));

    private readonly DispatcherTimer _timer;
    private readonly Action? _onClosed;
    private Action? _onClick;
    private ClockController? _progress;
    private TimeSpan _remaining = AutoDismiss;
    private long _resumedAt;
    private double _speedRatio = 1.0;
    private bool _hovered;
    private bool _closing;
    private bool _closed;

    public TrayToastWindow(Action? onClosed = null)
    {
        _onClosed = onClosed;
        InitializeComponent();
        _timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = AutoDismiss };
        _timer.Tick += (_, _) => HideToast();
    }

    public void ShowToast(string title, string body, bool warning, Action onClick)
    {
        _onClick = onClick;
        var accentKey = warning ? "WarningBrush" : "AccentBrush";
        var softKey = warning ? "WarningSoftBrush" : "AccentSoftBrush";
        var accent = Resource(accentKey);
        AccentBar.Background = accent;
        ActionChip.Background = Resource(softKey);
        ActionText.Foreground = accent;
        ActionGlyph.Foreground = accent;
        ProgressFill.Background = accent;
        HeaderText.Text = warning ? "InputSplit  ·  warning" : "InputSplit";
        TitleText.Text = title;
        BodyText.Text = body;
        BodyText.Visibility = string.IsNullOrWhiteSpace(body) ? Visibility.Collapsed : Visibility.Visible;
        ApplyShadowTone();

        if (!IsVisible) Show();
        UpdateLayout();
        var work = SystemParameters.WorkArea;
        Left = Math.Max(work.Left, work.Right - ActualWidth - 6);
        Top = Math.Max(work.Top, work.Bottom - ActualHeight - 2);

        Motion.Reveal(Card, fromY: 14, fromScale: 0.955, fade: true, durationMs: 280, overshoot: true);
        Motion.Reveal(LogoTile, fromScale: 0.66, fade: true, delayMs: 70, durationMs: 300, overshoot: true);
        Motion.Reveal(ContentPanel, fromX: 9, fromY: 0, fade: true, delayMs: 45, durationMs: 240);

        _closing = false;
        _remaining = AutoDismiss;
        StartCountdown();
    }

    public void HideToast()
    {
        if (_closing) return;
        _closing = true;
        _timer.Stop();
        _progress?.Pause();
        _onClick = null;
        if (!IsVisible || _closed)
        {
            if (!_closed) Close();
            return;
        }
        Motion.Dismiss(Card, durationMs: 150, toY: 10, toScale: 0.97, completed: () =>
        {
            if (!_closed) Close();
        });
    }

    private Brush Resource(string key) => TryFindResource(key) as Brush ?? FallbackAccent;

    // A 0.38 black drop shadow reads as a smudge on the light card; keep it crisp there instead.
    private void ApplyShadowTone()
    {
        var opacity = ThemeService.IsDark ? 0.42 : 0.2;
        if (Card.Effect is DropShadowEffect shadow && !shadow.IsFrozen)
        {
            shadow.Opacity = opacity;
            return;
        }
        Card.Effect = new DropShadowEffect
        {
            BlurRadius = 20,
            ShadowDepth = 5,
            Direction = 270,
            Color = Colors.Black,
            Opacity = opacity,
        };
    }

    private void StartCountdown()
    {
        _timer.Stop();
        var wait = _remaining > TimeSpan.Zero ? _remaining : TimeSpan.FromMilliseconds(1);
        _speedRatio = 1.0;
        _timer.Interval = ScaledInterval(wait);
        _resumedAt = Stopwatch.GetTimestamp();
        _timer.Start();

        ProgressScale.ApplyAnimationClock(ScaleTransform.ScaleXProperty, null);
        ProgressScale.ScaleX = 1;
        var anim = new DoubleAnimation(1, 0, wait) { FillBehavior = FillBehavior.HoldEnd };
        var clock = anim.CreateClock();
        ProgressScale.ApplyAnimationClock(ScaleTransform.ScaleXProperty, clock);
        _progress = clock.Controller;
        _progress.Begin();
    }

    private TimeSpan ScaledInterval(TimeSpan virtualTime) =>
        TimeSpan.FromMilliseconds(Math.Max(1, virtualTime.TotalMilliseconds / _speedRatio));

    private void ConsumeElapsed()
    {
        _remaining -= Stopwatch.GetElapsedTime(_resumedAt) * _speedRatio;
        if (_remaining < TimeSpan.Zero) _remaining = TimeSpan.Zero;
        _resumedAt = Stopwatch.GetTimestamp();
    }

    private void OnMouseEnter(object sender, MouseEventArgs e)
    {
        if (_closing || _hovered) return;
        _hovered = true;
        ConsumeElapsed();
        if (_remaining <= TimeSpan.Zero)
        {
            HideToast();
            return;
        }
        _speedRatio = HoverSpeedRatio;
        _timer.Stop();
        _timer.Interval = ScaledInterval(_remaining);
        _timer.Start();
        if (_progress is not null) _progress.SpeedRatio = HoverSpeedRatio;
    }

    private void OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (_closing || !_hovered) return;
        _hovered = false;
        ConsumeElapsed();
        if (_remaining <= TimeSpan.Zero)
        {
            HideToast();
            return;
        }
        _speedRatio = 1.0;
        _timer.Stop();
        _timer.Interval = ScaledInterval(_remaining);
        _timer.Start();
        if (_progress is not null) _progress.SpeedRatio = 1.0;
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        _closed = true;
        _closing = true;
        _onClick = null;
        _progress = null;
        base.OnClosed(e);
        _onClosed?.Invoke();
    }

    private void OnClick(object sender, MouseButtonEventArgs e)
    {
        if (_closing) return;
        e.Handled = true;
        var action = _onClick;
        HideToast();
        action?.Invoke();
    }

    private void OnDismissClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        HideToast();
    }
}
