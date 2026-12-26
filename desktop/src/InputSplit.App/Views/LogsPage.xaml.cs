using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using InputSplit.App.ViewModels;

namespace InputSplit.App.Views;

public partial class LogsPage : UserControl
{
    private System.Collections.ObjectModel.ObservableCollection<LogRow>? _rows;

    public LogsPage()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) => ScrollToEnd();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_rows is not null) _rows.CollectionChanged -= OnRowsChanged;
        _rows = (e.NewValue as LogsViewModel)?.Rows;
        if (_rows is not null)
        {
            _rows.CollectionChanged += OnRowsChanged;
            ScrollToEnd();
        }
    }

    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add) ScrollToEnd();
    }

    private void ScrollToEnd()
    {
        if (_rows is null || _rows.Count == 0) return;
        var last = _rows[^1];
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => LogList.ScrollIntoView(last));
    }
}
