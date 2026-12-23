using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Backseat.App.ViewModels;

namespace Backseat.App.Controls.Character;

public partial class Pob2BuildCardControl : UserControl
{
    internal const double StackedHeaderWidthThreshold = 640;

    private bool _stackedHeader;

    public Pob2BuildCardControl()
    {
        InitializeComponent();
        SizeChanged += OnSizeChanged;
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplyHeaderLayout(ActualWidth > 0 && ActualWidth < StackedHeaderWidthThreshold);
    }

    private void ApplyHeaderLayout(bool stacked)
    {
        if (_stackedHeader == stacked)
        {
            return;
        }

        _stackedHeader = stacked;
        ApplyHeaderLayout(EmptyHeaderGrid, EmptyTitleBlock, EmptyActionsPanel, stacked);
        ApplyHeaderLayout(SyncedHeaderGrid, SyncedTitleBlock, SyncedActionsPanel, stacked);
    }

    private static void ApplyHeaderLayout(
        Grid grid,
        FrameworkElement titleBlock,
        WrapPanel actionsPanel,
        bool stacked)
    {
        if (stacked)
        {
            Grid.SetRow(titleBlock, 0);
            Grid.SetColumn(titleBlock, 0);
            Grid.SetColumnSpan(titleBlock, 2);
            titleBlock.Margin = new Thickness(0);

            Grid.SetRow(actionsPanel, 1);
            Grid.SetColumn(actionsPanel, 0);
            Grid.SetColumnSpan(actionsPanel, 2);
            actionsPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
            actionsPanel.VerticalAlignment = VerticalAlignment.Center;
            actionsPanel.Margin = new Thickness(0, 8, 0, 0);
        }
        else
        {
            Grid.SetRow(titleBlock, 0);
            Grid.SetColumn(titleBlock, 0);
            Grid.SetColumnSpan(titleBlock, 1);
            titleBlock.Margin = new Thickness(0, 0, 12, 0);

            Grid.SetRow(actionsPanel, 0);
            Grid.SetColumn(actionsPanel, 1);
            Grid.SetColumnSpan(actionsPanel, 1);
            actionsPanel.HorizontalAlignment = HorizontalAlignment.Right;
            actionsPanel.VerticalAlignment = VerticalAlignment.Center;
            actionsPanel.Margin = new Thickness(0);
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || DataContext is not Pob2BuildViewModel viewModel)
        {
            return;
        }

        if (viewModel.IsPasteCodeOpen)
        {
            viewModel.CancelPasteCodeCommand.Execute(null);
            e.Handled = true;
        }
        else if (viewModel.IsConfirmingClear)
        {
            viewModel.CancelClearCommand.Execute(null);
            e.Handled = true;
        }
    }
}
