using System.Windows;
using System.Windows.Controls;
using Backseat.App.ViewModels;

namespace Backseat.App.Controls.Character;

public partial class GearTabControl : UserControl
{
    public const double CompactThreshold = 700;
    public const double CompactListMaxHeight = 220;

    private GearViewModel? _viewModel;

    public GearTabControl()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
        SizeChanged += OnSizeChanged;
    }

    public bool IsCompactLayout { get; private set; }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Attach();
        UpdateLayoutMode(ActualWidth);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Detach();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        Detach();
        Attach();
        UpdateLayoutMode(ActualWidth);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateLayoutMode(e.NewSize.Width);
    }

    private void Attach()
    {
        if (DataContext is GearViewModel viewModel && !ReferenceEquals(_viewModel, viewModel))
        {
            Detach();
            _viewModel = viewModel;
            _viewModel.SlotSelectionRequested += OnSlotSelectionRequested;
        }
    }

    private void Detach()
    {
        if (_viewModel is not null)
        {
            _viewModel.SlotSelectionRequested -= OnSlotSelectionRequested;
            _viewModel = null;
        }
    }

    private void OnSlotSelectionRequested(GearSlotItemViewModel item)
    {
        SlotsList.ScrollIntoView(item);
        Dispatcher.BeginInvoke(() => SlotsList.ScrollIntoView(item));
    }

    private void UpdateLayoutMode(double width)
    {
        bool compact = width > 0 && width < CompactThreshold;
        IsCompactLayout = compact;

        if (compact)
        {
            ToolbarMetaColumn.Width = new GridLength(1, GridUnitType.Star);
            ToolbarActionsColumn.Width = new GridLength(0);
            ToolbarMetaRow.Height = GridLength.Auto;
            ToolbarActionsRow.Height = GridLength.Auto;
            Grid.SetRow(ToolbarMeta, 0);
            Grid.SetColumn(ToolbarMeta, 0);
            ToolbarMeta.Margin = new Thickness(0, 0, 0, 6);
            Grid.SetRow(ToolbarActions, 1);
            Grid.SetColumn(ToolbarActions, 0);
            ToolbarActions.HorizontalAlignment = HorizontalAlignment.Left;

            ListColumn.Width = new GridLength(1, GridUnitType.Star);
            DetailColumn.Width = new GridLength(0);
            ListRow.Height = GridLength.Auto;
            DetailRow.Height = new GridLength(1, GridUnitType.Star);

            Grid.SetRow(ListPane, 0);
            Grid.SetColumn(ListPane, 0);
            ListPane.VerticalAlignment = VerticalAlignment.Top;
            ListPane.MaxHeight = CompactListMaxHeight;

            Grid.SetRow(Seam, 0);
            Grid.SetColumn(Seam, 0);
            Seam.Width = double.NaN;
            Seam.Height = 1;
            Seam.HorizontalAlignment = HorizontalAlignment.Stretch;
            Seam.VerticalAlignment = VerticalAlignment.Bottom;

            Grid.SetRow(DetailPane, 1);
            Grid.SetColumn(DetailPane, 0);
            DetailPane.Padding = new Thickness(0, 12, 0, 0);
        }
        else
        {
            ToolbarMetaColumn.Width = new GridLength(1, GridUnitType.Star);
            ToolbarActionsColumn.Width = GridLength.Auto;
            ToolbarMetaRow.Height = GridLength.Auto;
            ToolbarActionsRow.Height = new GridLength(0);
            Grid.SetRow(ToolbarMeta, 0);
            Grid.SetColumn(ToolbarMeta, 0);
            ToolbarMeta.Margin = new Thickness(0);
            Grid.SetRow(ToolbarActions, 0);
            Grid.SetColumn(ToolbarActions, 1);
            ToolbarActions.HorizontalAlignment = HorizontalAlignment.Right;

            ListColumn.Width = new GridLength(240);
            DetailColumn.Width = new GridLength(1, GridUnitType.Star);
            ListRow.Height = new GridLength(1, GridUnitType.Star);
            DetailRow.Height = new GridLength(0);

            Grid.SetRow(ListPane, 0);
            Grid.SetColumn(ListPane, 0);
            ListPane.VerticalAlignment = VerticalAlignment.Stretch;
            ListPane.MaxHeight = double.PositiveInfinity;

            Grid.SetRow(Seam, 0);
            Grid.SetColumn(Seam, 0);
            Seam.Width = 1;
            Seam.Height = double.NaN;
            Seam.HorizontalAlignment = HorizontalAlignment.Right;
            Seam.VerticalAlignment = VerticalAlignment.Stretch;

            Grid.SetRow(DetailPane, 0);
            Grid.SetColumn(DetailPane, 1);
            DetailPane.Padding = new Thickness(16, 0, 0, 0);
        }
    }
}
