using System.Windows;
using System.Windows.Controls;

namespace InputSplit.App.Views;

public partial class DashboardPage : UserControl
{
    private const double StackBreakpoint = 840;
    private bool? _stacked;

    public DashboardPage()
    {
        InitializeComponent();
        SizeChanged += (_, _) => UpdateLowerLayout();
    }

    /// <summary>Stacks the protections and diagnostics cards when the page gets too narrow for two columns.</summary>
    private void UpdateLowerLayout()
    {
        if (ActualWidth <= 0) return;
        var stacked = ActualWidth < StackBreakpoint;
        if (_stacked == stacked) return;
        _stacked = stacked;

        if (stacked)
        {
            ProtectionsColumn.Width = new GridLength(1, GridUnitType.Star);
            LowerGapColumn.Width = new GridLength(0);
            DiagnosticsColumn.Width = new GridLength(0);
            Grid.SetColumn(ProtectionsCard, 0);
            Grid.SetRow(ProtectionsCard, 0);
            Grid.SetColumn(DiagnosticsCard, 0);
            Grid.SetRow(DiagnosticsCard, 1);
            DiagnosticsCard.Margin = new Thickness(0, 10, 0, 0);
        }
        else
        {
            ProtectionsColumn.Width = new GridLength(1, GridUnitType.Star);
            LowerGapColumn.Width = new GridLength(12);
            DiagnosticsColumn.Width = new GridLength(316);
            Grid.SetColumn(ProtectionsCard, 0);
            Grid.SetRow(ProtectionsCard, 0);
            Grid.SetColumn(DiagnosticsCard, 2);
            Grid.SetRow(DiagnosticsCard, 0);
            DiagnosticsCard.Margin = new Thickness(0);
        }
    }
}
