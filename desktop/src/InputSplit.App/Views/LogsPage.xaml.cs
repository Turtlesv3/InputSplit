using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using InputSplit.App.ViewModels;

namespace InputSplit.App.Views;

public partial class LogsPage : UserControl
{
    private const double BottomTolerance = 8;

    private System.Collections.ObjectModel.ObservableCollection<LogRow>? _rows;
    private bool _autoScroll = true;
    private bool _scrollPending;

    public LogsPage()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) =>
        {
            _autoScroll = true;
            RequestScrollToEnd();
        };
    }

    private void OnDataContextChanged(object? sender, DependencyPropertyChangedEventArgs e)
    {
        if (_rows is not null) _rows.CollectionChanged -= OnRowsChanged;
        _rows = (e.NewValue as LogsViewModel)?.Rows;
        if (_rows is not null)
        {
            _rows.CollectionChanged += OnRowsChanged;
            _autoScroll = true;
            RequestScrollToEnd();
        }
    }

    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add)
        {
            RequestScrollToEnd();
        }
        else if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            // A filter change rebuilds the list; follow the newest entries of the new selection.
            _autoScroll = true;
        }
    }

    // Follow new entries only while the view is already parked at the bottom, so scrolling up to
    // read older lines is never interrupted by incoming log traffic.
    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentHeightChange != 0) return;
        _autoScroll = e.VerticalOffset >= e.ExtentHeight - e.ViewportHeight - BottomTolerance;
    }

    private void RequestScrollToEnd()
    {
        if (!_autoScroll || _scrollPending || _rows is null || _rows.Count == 0) return;
        _scrollPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _scrollPending = false;
            if (!_autoScroll || _rows is null || _rows.Count == 0) return;
            LogList.ScrollIntoView(_rows[^1]);
        }));
    }
}
