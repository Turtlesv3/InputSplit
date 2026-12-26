using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace InputSplit.App.Infrastructure;

/// <summary>
/// Shared motion helpers for the WPF shell. Every animation runs on Opacity and
/// RenderTransform only (GPU-composited, no layout passes), stays short, and is skipped
/// entirely when Windows has client-area animations turned off.
/// </summary>
public static class Motion
{
    public const int FastMs = 140;
    public const int BaseMs = 220;
    public const int SlowMs = 300;

    private sealed class Parts
    {
        public readonly ScaleTransform Scale = new(1, 1);
        public readonly TranslateTransform Translate = new(0, 0);
        public int Version;
    }

    private static readonly DependencyProperty PartsProperty = DependencyProperty.RegisterAttached(
        "MotionParts", typeof(Parts), typeof(Motion), new PropertyMetadata(null));

    public static bool Enabled => SystemParameters.ClientAreaAnimation;

    /// <summary>Fades and rises the visible children of a panel in sequence when it loads.</summary>
    public static readonly DependencyProperty StaggerChildrenProperty = DependencyProperty.RegisterAttached(
        "StaggerChildren", typeof(bool), typeof(Motion),
        new PropertyMetadata(false, OnStaggerChildrenChanged));

    public static bool GetStaggerChildren(DependencyObject obj) => (bool)obj.GetValue(StaggerChildrenProperty);

    public static void SetStaggerChildren(DependencyObject obj, bool value) => obj.SetValue(StaggerChildrenProperty, value);

    private static void OnStaggerChildrenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement root) return;
        if (e.NewValue is true) root.Loaded += OnStaggerRootLoaded;
        else root.Loaded -= OnStaggerRootLoaded;
    }

    private static void OnStaggerRootLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement root || !Enabled) return;
        StaggerChildren(root);
    }

    private static void StaggerChildren(FrameworkElement root)
    {
        if (!Enabled || !root.IsLoaded) return;
        IEnumerable<FrameworkElement> children = root is Panel panel
            ? panel.Children.OfType<FrameworkElement>()
            : LogicalTreeHelper.GetChildren(root).OfType<FrameworkElement>();
        var index = 0;
        foreach (var child in children)
        {
            if (child.Visibility != Visibility.Visible) continue;
            // Skip elements whose opacity is already owned by a binding or decoration.
            if (child.Opacity < 0.999 || BindingOperations.IsDataBound(child, UIElement.OpacityProperty)) continue;
            Reveal(child, fromX: 0, fromY: 9, fromScale: 1, fade: true, delayMs: index * 32, durationMs: 240);
            if (++index >= 10) break;
        }
    }

    private static CubicEase EaseOutCubic(bool frozen = false)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        if (frozen) ease.Freeze();
        return ease;
    }

    private static QuinticEase EaseOutQuintic()
    {
        var ease = new QuinticEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    private static Parts EnsureParts(FrameworkElement element)
    {
        if (element.GetValue(PartsProperty) is Parts existing) return existing;

        var parts = new Parts();
        var group = new TransformGroup();
        if (element.RenderTransform is Transform current &&
            !ReferenceEquals(current, Transform.Identity) &&
            current.Value != Matrix.Identity)
        {
            group.Children.Add(current);
        }
        group.Children.Add(parts.Scale);
        group.Children.Add(parts.Translate);
        element.RenderTransform = group;
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        element.SetValue(PartsProperty, parts);
        return parts;
    }

    /// <summary>
    /// Reveals an element with a short fade + rise/slide/pop. Uses HoldEnd animations and
    /// restores clean base values on completion so no animation clocks linger afterwards.
    /// </summary>
    public static void Reveal(
        FrameworkElement element,
        double fromX = 0,
        double fromY = 10,
        double fromScale = 1,
        bool fade = true,
        int delayMs = 0,
        int durationMs = 260,
        bool overshoot = false)
    {
        if (element is null) return;
        var parts = EnsureParts(element);
        var version = ++parts.Version;
        var duration = TimeSpan.FromMilliseconds(Math.Max(1, durationMs));
        var begin = delayMs > 0 ? TimeSpan.FromMilliseconds(delayMs) : TimeSpan.Zero;

        if (!Enabled)
        {
            ResetToRest(element, parts, version);
            return;
        }

        // Base values hold the starting pose so a delayed clock does not flash the final pose.
        element.Opacity = fade ? 0 : 1;
        parts.Scale.ScaleX = fromScale;
        parts.Scale.ScaleY = fromScale;
        parts.Translate.X = fromX;
        parts.Translate.Y = fromY;

        IEasingFunction easing = overshoot
            ? new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.16 }
            : EaseOutCubic(frozen: true);
        var slideEasing = EaseOutQuintic();
        var fadeEasing = EaseOutCubic(frozen: true);

        var fadeAnim = new DoubleAnimation(0, 1, duration)
        {
            BeginTime = begin,
            EasingFunction = fadeEasing,
            FillBehavior = FillBehavior.HoldEnd,
        };
        var scaleXAnim = new DoubleAnimation(fromScale, 1, duration)
        {
            BeginTime = begin,
            EasingFunction = easing,
            FillBehavior = FillBehavior.HoldEnd,
        };
        var scaleYAnim = new DoubleAnimation(fromScale, 1, duration)
        {
            BeginTime = begin,
            EasingFunction = easing,
            FillBehavior = FillBehavior.HoldEnd,
        };
        var translateXAnim = new DoubleAnimation(fromX, 0, duration)
        {
            BeginTime = begin,
            EasingFunction = slideEasing,
            FillBehavior = FillBehavior.HoldEnd,
        };
        var translateYAnim = new DoubleAnimation(fromY, 0, duration)
        {
            BeginTime = begin,
            EasingFunction = slideEasing,
            FillBehavior = FillBehavior.HoldEnd,
        };

        void Cleanup(object? sender, EventArgs args)
        {
            if (parts.Version != version) return;
            element.Opacity = 1;
            parts.Scale.ScaleX = 1;
            parts.Scale.ScaleY = 1;
            parts.Translate.X = 0;
            parts.Translate.Y = 0;
            element.BeginAnimation(UIElement.OpacityProperty, null);
            parts.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            parts.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            parts.Translate.BeginAnimation(TranslateTransform.XProperty, null);
            parts.Translate.BeginAnimation(TranslateTransform.YProperty, null);
        }

        translateYAnim.Completed += Cleanup;
        if (fade) element.BeginAnimation(UIElement.OpacityProperty, fadeAnim);
        else
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 1;
        }
        parts.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleXAnim);
        parts.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleYAnim);
        parts.Translate.BeginAnimation(TranslateTransform.XProperty, translateXAnim);
        parts.Translate.BeginAnimation(TranslateTransform.YProperty, translateYAnim);
    }

    /// <summary>A tiny pop used when status text or badges change.</summary>
    public static void Pulse(FrameworkElement element, double fromScale = 0.92, int durationMs = 240)
    {
        if (element is null) return;
        var parts = EnsureParts(element);
        var version = ++parts.Version;
        if (!Enabled)
        {
            ResetToRest(element, parts, version, opacity: element.Opacity);
            return;
        }
        parts.Scale.ScaleX = fromScale;
        parts.Scale.ScaleY = fromScale;

        var duration = TimeSpan.FromMilliseconds(Math.Max(1, durationMs));
        var easing = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.22 };
        var animX = new DoubleAnimation(fromScale, 1, duration) { EasingFunction = easing, FillBehavior = FillBehavior.HoldEnd };
        var animY = new DoubleAnimation(fromScale, 1, duration) { EasingFunction = easing, FillBehavior = FillBehavior.HoldEnd };
        animY.Completed += (_, _) =>
        {
            if (parts.Version != version) return;
            parts.Scale.ScaleX = 1;
            parts.Scale.ScaleY = 1;
            parts.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            parts.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        };
        parts.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, animX);
        parts.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, animY);
    }

    /// <summary>
    /// Fades/slides an element out and invokes <paramref name="completed"/> when the exit
    /// finishes (immediately when motion is disabled). The caller owns hiding the element.
    /// </summary>
    public static void Dismiss(
        FrameworkElement element,
        int durationMs = 150,
        double toX = 0,
        double toY = 6,
        double toScale = 0.98,
        Action? completed = null)
    {
        if (element is null)
        {
            completed?.Invoke();
            return;
        }
        var parts = EnsureParts(element);
        var version = ++parts.Version;
        if (!Enabled)
        {
            ResetToRest(element, parts, version, opacity: 0, x: toX, y: toY, scale: toScale);
            completed?.Invoke();
            return;
        }
        var duration = TimeSpan.FromMilliseconds(Math.Max(1, durationMs));
        var easing = EaseOutCubic(frozen: true);
        var fromOpacity = element.Opacity;
        var fromX = parts.Translate.X;
        var fromY = parts.Translate.Y;
        var fromScaleX = parts.Scale.ScaleX;
        var fromScaleY = parts.Scale.ScaleY;

        var fade = new DoubleAnimation(fromOpacity, 0, duration) { EasingFunction = easing, FillBehavior = FillBehavior.HoldEnd };
        var sx = new DoubleAnimation(fromScaleX, toScale, duration) { EasingFunction = easing, FillBehavior = FillBehavior.HoldEnd };
        var sy = new DoubleAnimation(fromScaleY, toScale, duration) { EasingFunction = easing, FillBehavior = FillBehavior.HoldEnd };
        var tx = new DoubleAnimation(fromX, toX, duration) { EasingFunction = easing, FillBehavior = FillBehavior.HoldEnd };
        var ty = new DoubleAnimation(fromY, toY, duration) { EasingFunction = easing, FillBehavior = FillBehavior.HoldEnd };

        void Cleanup(object? sender, EventArgs args)
        {
            if (parts.Version != version) return;
            element.Opacity = 0;
            parts.Scale.ScaleX = toScale;
            parts.Scale.ScaleY = toScale;
            parts.Translate.X = toX;
            parts.Translate.Y = toY;
            element.BeginAnimation(UIElement.OpacityProperty, null);
            parts.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            parts.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            parts.Translate.BeginAnimation(TranslateTransform.XProperty, null);
            parts.Translate.BeginAnimation(TranslateTransform.YProperty, null);
            completed?.Invoke();
        }

        ty.Completed += Cleanup;
        element.BeginAnimation(UIElement.OpacityProperty, fade);
        parts.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, sx);
        parts.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, sy);
        parts.Translate.BeginAnimation(TranslateTransform.XProperty, tx);
        parts.Translate.BeginAnimation(TranslateTransform.YProperty, ty);
    }

    /// <summary>Immediately restores an element managed by Motion to its resting pose.</summary>
    public static void Reset(FrameworkElement element, double opacity = 1)
    {
        var parts = EnsureParts(element);
        ResetToRest(element, parts, ++parts.Version, opacity);
    }

    private static void ResetToRest(
        FrameworkElement element,
        Parts parts,
        int version,
        double opacity = 1,
        double x = 0,
        double y = 0,
        double scale = 1)
    {
        if (parts.Version != version) return;
        element.Opacity = opacity;
        parts.Scale.ScaleX = scale;
        parts.Scale.ScaleY = scale;
        parts.Translate.X = x;
        parts.Translate.Y = y;
        element.BeginAnimation(UIElement.OpacityProperty, null);
        parts.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        parts.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        parts.Translate.BeginAnimation(TranslateTransform.XProperty, null);
        parts.Translate.BeginAnimation(TranslateTransform.YProperty, null);
    }

    /// <summary>Pop/fade the root content of a dialog window on its first frame.</summary>
    public static void AnimateDialogWindow(Window? window)
    {
        if (window is null || !Enabled) return;
        if (window.Tag is "motion-shown") return;
        window.Tag = "motion-shown";
        void Play()
        {
            if (window.Content is FrameworkElement content)
                Reveal(content, fromX: 0, fromY: 10, fromScale: 0.985, fade: true, durationMs: 230, overshoot: true);
        }
        if (window.IsLoaded) Play();
        else window.Loaded += OnLoaded;
        void OnLoaded(object sender, RoutedEventArgs e)
        {
            window.Loaded -= OnLoaded;
            Play();
        }
    }
}
