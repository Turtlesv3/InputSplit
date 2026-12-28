using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using InputSplit.App.Infrastructure;
using InputSplit.App.ViewModels;
using InputSplit.App.Views;

namespace InputSplit.App;

public partial class MainWindow : Window
{
    private const double CompactWidthThreshold = 1000;
    private const double CompactHeightThreshold = 680;
    private const double WideSidebarWidth = 228;
    // 66 keeps the icon rail symmetric: 10px inset + 12px presenter margin + 11px half glyph column = 33 = rail centre.
    private const double RailSidebarWidth = 66;
    private const double NavRowPitch = 38;

    private MainViewModel? _vm;
    private int _lastPageIndex;
    private int _navIndicatorIndex = -1;
    private int _navAnimVersion;
    private int _diagVersion;
    private int _toastVersion;
    private IInputElement? _focusBeforeDiag;

    public static readonly DependencyProperty IsCompactChromeProperty = DependencyProperty.Register(
        nameof(IsCompactChrome), typeof(bool), typeof(MainWindow),
        new PropertyMetadata(false, OnIsCompactChromeChanged));

    public bool IsCompactChrome
    {
        get => (bool)GetValue(IsCompactChromeProperty);
        private set => SetValue(IsCompactChromeProperty, value);
    }

    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        SizeChanged += OnSizeChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyCompactChrome(IsCompactChrome, animate: false);
        UpdateSubtitleVisibility();
        _lastPageIndex = PageIndex(_vm?.CurrentPage);
        UpdateNavIndicator(animate: false);
        if (Motion.Enabled && PageHost.Content is not null)
            Motion.Reveal(PageHost, fromX: 0, fromY: 8, fromScale: 1, fade: true, durationMs: 240);
        if (_vm?.IsDiagnosticsOpen == true) SyncDiagnostics(true);
        if (_vm?.IsToastVisible == true) ShowToast(animate: false);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => UpdateCompactState();

    private void UpdateCompactState()
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        var compact = ActualWidth < CompactWidthThreshold || ActualHeight < CompactHeightThreshold;
        if (compact != IsCompactChrome) IsCompactChrome = compact;
    }

    private static void OnIsCompactChromeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is MainWindow window) window.ApplyCompactChrome(e.NewValue is true, animate: window.IsLoaded);
    }

    private void ApplyCompactChrome(bool compact, bool animate)
    {
        if (SidebarColumn is not null)
        {
            var from = SidebarColumn.ActualWidth > 0 ? SidebarColumn.ActualWidth : SidebarColumn.Width.Value;
            var target = compact ? RailSidebarWidth : WideSidebarWidth;
            SidebarColumn.Width = new GridLength(target);
            if (animate && Motion.Enabled && Math.Abs(from - target) > 0.5)
            {
                var animation = new GridLengthAnimation
                {
                    From = new GridLength(from),
                    To = new GridLength(target),
                    Duration = TimeSpan.FromMilliseconds(220),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop,
                };
                SidebarColumn.BeginAnimation(ColumnDefinition.WidthProperty, animation);
            }
            else
            {
                SidebarColumn.BeginAnimation(ColumnDefinition.WidthProperty, null);
            }
        }

        if (DiagDrawer is not null)
        {
            if (compact)
            {
                DiagDrawer.HorizontalAlignment = HorizontalAlignment.Stretch;
                DiagDrawer.Width = double.NaN;
                DiagDrawer.MaxWidth = double.PositiveInfinity;
            }
            else
            {
                DiagDrawer.HorizontalAlignment = HorizontalAlignment.Right;
                DiagDrawer.Width = 560;
                DiagDrawer.MaxWidth = 560;
            }
        }

        UpdateSubtitleVisibility();
    }

    private void UpdateSubtitleVisibility()
    {
        if (PageSubtitleBlock is null) return;
        PageSubtitleBlock.Visibility = !IsCompactChrome && !string.IsNullOrEmpty(_vm?.PageSubtitle)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        SyncWindowState();
    }

    private void SyncWindowState()
    {
        if (MaxRestoreGlyph is null) return;
        var maximized = WindowState == WindowState.Maximized;
        MaxRestoreGlyph.Text = maximized ? "\uE923" : "\uE922";
        var label = maximized ? "Restore" : "Maximize";
        MaxRestoreButton.ToolTip = label;
        AutomationProperties.SetName(MaxRestoreButton, label);
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaxRestoreClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_vm is not null) _vm.PropertyChanged -= OnViewModelPropertyChanged;
        _vm = e.NewValue as MainViewModel;
        if (_vm is not null) _vm.PropertyChanged += OnViewModelPropertyChanged;
        _lastPageIndex = PageIndex(_vm?.CurrentPage);
        UpdateNavIndicator(animate: false);
        UpdateSubtitleVisibility();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.CurrentPage) && IsLoaded)
        {
            AnimatePageReveal();
            UpdateNavIndicator(animate: true);
        }
        if (e.PropertyName == nameof(MainViewModel.PageSubtitle)) UpdateSubtitleVisibility();
        if (e.PropertyName == nameof(MainViewModel.IsToastVisible) && IsLoaded)
        {
            if (_vm?.IsToastVisible == true) ShowToast(animate: true);
            else HideToast(animate: true);
        }
        else if (e.PropertyName is nameof(MainViewModel.ToastTitle) or nameof(MainViewModel.ToastBody) &&
                 IsLoaded && _vm?.IsToastVisible == true &&
                 ToastHost.Visibility == Visibility.Visible && ToastHost.Opacity > 0.99)
        {
            // A second message replaced the first while it was still on screen.
            Motion.Pulse(ToastHost, 0.97, 190);
        }
        if (e.PropertyName is nameof(MainViewModel.HeaderStatusText) or nameof(MainViewModel.HeaderStatusTone)
            && IsLoaded && HeaderStatusPill is not null)
        {
            Motion.Pulse(HeaderStatusPill, 0.94, 230);
        }
        if (e.PropertyName == nameof(MainViewModel.IsDiagnosticsOpen))
            SyncDiagnostics(_vm?.IsDiagnosticsOpen == true);
        if (e.PropertyName is nameof(MainViewModel.IsDiagLogsTab) or nameof(MainViewModel.IsDiagSessionTab) or nameof(MainViewModel.IsDiagSystemTab) or nameof(MainViewModel.IsDiagControllersTab))
            AnimateDiagTab(e.PropertyName);
    }

    private static int PageIndex(object? page) => page switch
    {
        DashboardViewModel => 0,
        ApplicationsViewModel => 1,
        ControllersViewModel => 2,
        ProfilesViewModel => 3,
        SettingsViewModel => 4,
        AboutViewModel => 5,
        _ => 0,
    };

    private void AnimatePageReveal()
    {
        var next = PageIndex(_vm?.CurrentPage);
        var dx = next == _lastPageIndex ? 0 : next > _lastPageIndex ? 14 : -14;
        _lastPageIndex = next;
        Motion.Reveal(PageHost, fromX: dx, fromY: 3, fromScale: 1, fade: true, durationMs: 260);
    }

    private void UpdateNavIndicator(bool animate)
    {
        if (NavIndicatorSlide is null || _vm is null) return;
        var index = PageIndex(_vm.CurrentPage);
        var targetY = index * NavRowPitch;
        var version = ++_navAnimVersion;
        if (!animate || !Motion.Enabled || _navIndicatorIndex < 0 || _navIndicatorIndex == index)
        {
            _navIndicatorIndex = index;
            NavIndicatorSlide.BeginAnimation(TranslateTransform.YProperty, null);
            NavIndicatorSlide.Y = targetY;
            return;
        }
        _navIndicatorIndex = index;
        // Begin from wherever the pill currently is so rapid cycling never jumps.
        var fromY = NavIndicatorSlide.Y;
        NavIndicatorSlide.Y = targetY;
        var animation = new DoubleAnimation(fromY, targetY, TimeSpan.FromMilliseconds(300))
        {
            EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop,
        };
        animation.Completed += (_, _) =>
        {
            if (version != _navAnimVersion) return;
            NavIndicatorSlide.BeginAnimation(TranslateTransform.YProperty, null);
            NavIndicatorSlide.Y = targetY;
        };
        NavIndicatorSlide.BeginAnimation(TranslateTransform.YProperty, animation);
    }

    private void AnimateDiagTab(string? propertyName)
    {
        if (!IsLoaded) return;
        var panel = propertyName switch
        {
            nameof(MainViewModel.IsDiagLogsTab) => DiagLogsPanel,
            nameof(MainViewModel.IsDiagSessionTab) => DiagSessionPanel,
            nameof(MainViewModel.IsDiagSystemTab) => DiagSystemPanel,
            nameof(MainViewModel.IsDiagControllersTab) => DiagControllersPanel,
            _ => null,
        };
        if (panel is null) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (panel.Visibility == Visibility.Visible)
                Motion.Reveal(panel, fromX: 0, fromY: 6, fromScale: 1, fade: true, durationMs: 190);
        });
    }

    private void SyncDiagnostics(bool open)
    {
        if (open)
        {
            _diagVersion++;
            if (DiagOverlay.Visibility != Visibility.Visible)
                _focusBeforeDiag = Keyboard.FocusedElement;
            DiagOverlay.Visibility = Visibility.Visible;
            Motion.Reveal(DiagScrim, fromX: 0, fromY: 0, fromScale: 1, fade: true, durationMs: 200);
            Motion.Reveal(DiagDrawer, fromX: 36, fromY: 0, fromScale: 1, fade: true, durationMs: 240);
            FocusDiagnosticsDrawer();
            return;
        }
        var version = ++_diagVersion;
        if (DiagOverlay.Visibility != Visibility.Visible)
        {
            RestoreFocusAfterDiagnostics();
            return;
        }
        Motion.Dismiss(DiagScrim, durationMs: 140, toX: 0, toY: 0, toScale: 1);
        Motion.Dismiss(DiagDrawer, durationMs: 160, toX: 28, toY: 0, toScale: 1, completed: () =>
        {
            if (version != _diagVersion || _vm?.IsDiagnosticsOpen == true) return;
            DiagOverlay.Visibility = Visibility.Collapsed;
            RestoreFocusAfterDiagnostics();
        });
    }

    // The drawer is modal in practice (a scrim blocks the page behind it), so keyboard focus moves into it
    // on open and returns to whatever had focus before once the exit animation has finished.
    private void FocusDiagnosticsDrawer()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (_vm?.IsDiagnosticsOpen == true && DiagOverlay.Visibility == Visibility.Visible)
                DiagCloseButton.Focus();
        });
    }

    private void RestoreFocusAfterDiagnostics()
    {
        var target = _focusBeforeDiag;
        _focusBeforeDiag = null;
        if (target is not DependencyObject node || PresentationSource.FromDependencyObject(node) is null) return;
        if (target is UIElement element && (!element.IsVisible || !element.IsEnabled)) return;
        Keyboard.Focus(target);
    }

    private void ShowToast(bool animate)
    {
        var version = ++_toastVersion;
        ToastHost.IsHitTestVisible = true;
        ToastHost.Visibility = Visibility.Visible;
        if (!animate)
        {
            Motion.Reset(ToastHost);
            return;
        }
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (version != _toastVersion || _vm?.IsToastVisible != true) return;
            Motion.Reveal(ToastHost, fromX: 0, fromY: 10, fromScale: 1, fade: true, durationMs: 220);
        });
    }

    private void HideToast(bool animate)
    {
        var version = ++_toastVersion;
        if (ToastHost.Visibility != Visibility.Visible) return;
        ToastHost.IsHitTestVisible = false;
        if (!animate || !IsLoaded || !IsVisible)
        {
            Motion.Reset(ToastHost);
            ToastHost.Visibility = Visibility.Collapsed;
            return;
        }
        Motion.Dismiss(ToastHost, durationMs: 150, toX: 0, toY: 8, toScale: 0.98, completed: () =>
        {
            if (version == _toastVersion && _vm?.IsToastVisible != true)
                ToastHost.Visibility = Visibility.Collapsed;
        });
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (Application.Current is App app && !app.AllowWindowClose()) e.Cancel = true;
    }

    private void OnScrimClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is MainViewModel vm) vm.IsDiagnosticsOpen = false;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        // A key-binding row on the Controllers page is waiting for this key: the page owns it.
        if (vm.Controllers.CapturingKey) return;
        // Shortcuts must not fire while typing, auto-repeating, or while a dialog is open.
        if (e.IsRepeat) return;

        // Escape closes the diagnostics drawer regardless of which control inside it has focus.
        if (e.Key == Key.Escape && vm.IsDiagnosticsOpen)
        {
            vm.IsDiagnosticsOpen = false;
            e.Handled = true;
            return;
        }

        if (IsTextInputFocused() || HasOpenDialog()) return;
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;

        // Ctrl+Enter starts or stops isolation from any page.
        if (ctrl && e.Key == Key.Enter)
        {
            if (vm.Dashboard.ToggleCommand.CanExecute(null)) vm.Dashboard.ToggleCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F5)
        {
            if (vm.IsDashboardSelected && vm.Dashboard.RefreshCommand.CanExecute(null))
                vm.Dashboard.RefreshCommand.Execute(null);
            else if (vm.IsApplicationsSelected && vm.Applications.RefreshCommand.CanExecute(null))
                vm.Applications.RefreshCommand.Execute(null);
            else if (vm.IsControllersSelected && vm.Controllers.RefreshCommand.CanExecute(null))
                vm.Controllers.RefreshCommand.Execute(null);
            else if (vm.IsProfilesSelected)
                vm.Profiles.Refresh();
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key is >= Key.D1 and <= Key.D6)
        {
            vm.Navigate(e.Key switch
            {
                Key.D1 => "dashboard",
                Key.D2 => "applications",
                Key.D3 => "controllers",
                Key.D4 => "profiles",
                Key.D5 => "settings",
                _ => "about",
            });
            e.Handled = true;
        }
    }

    private static bool IsTextInputFocused()
    {
        var current = Keyboard.FocusedElement as DependencyObject;
        while (current is not null)
        {
            if (current is TextBoxBase or PasswordBox or ComboBox) return true;
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return false;
    }

    private bool HasOpenDialog()
    {
        foreach (Window window in Application.Current.Windows)
        {
            if (ReferenceEquals(window, this) || !window.IsLoaded || !window.IsVisible) continue;
            // Tray toasts, controller notices and the FPS overlay are transient surfaces, not
            // dialogs: shortcuts must keep working in the main window while any of them is up.
            if (window is TrayToastWindow or NoticeWindow or OverlayWindow) continue;
            return true;
        }
        return false;
    }
}
