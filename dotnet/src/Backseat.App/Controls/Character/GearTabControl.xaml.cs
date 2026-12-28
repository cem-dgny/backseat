using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Backseat.App.ViewModels;

namespace Backseat.App.Controls.Character;

public partial class GearTabControl : UserControl
{
    public const double CompactThreshold = 680;

    private GearViewModel? _viewModel;
    private bool? _lastCompactMode;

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
            _viewModel.SetHoveredSlot(null);
            _viewModel = null;
        }
    }

    private void OnSlotSelectionRequested(GearSlotItemViewModel item)
    {
        FrameworkElement? target = FindSlotTile(item.Slot);
        target?.BringIntoView();
        Dispatcher.BeginInvoke(() => FindSlotTile(item.Slot)?.BringIntoView());
    }

    private void OnTileClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: GearSlotItemViewModel slot } && _viewModel is not null)
        {
            _viewModel.SelectSlotCommand.Execute(slot);
        }
    }

    private void OnTileMouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: GearSlotItemViewModel slot } && _viewModel is not null)
        {
            _viewModel.SetHoveredSlot(slot);
        }
    }

    private void OnTileMouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: GearSlotItemViewModel slot }
            && _viewModel is not null
            && ReferenceEquals(_viewModel.HoveredSlot, slot))
        {
            _viewModel.SetHoveredSlot(null);
        }
    }

    private FrameworkElement? FindSlotTile(string slot)
    {
        if (IsCompactLayout)
        {
            GearSlotItemViewModel? compactMatch = _viewModel?.CompactSlots.FirstOrDefault(
                item => string.Equals(item.Slot, slot, StringComparison.OrdinalIgnoreCase));
            if (compactMatch is not null
                && CompactList.ItemContainerGenerator.ContainerFromItem(compactMatch) is FrameworkElement container)
            {
                return container;
            }

            return CompactList;
        }

        return slot.Trim().ToLowerInvariant() switch
        {
            "weapon" => TileWeapon,
            "offhand" => TileOffhand,
            "helm" or "helmet" => TileHelm,
            "body armour" or "body" => TileBodyArmour,
            "amulet" => TileAmulet,
            "ring 1" => TileRing1,
            "ring 2" => TileRing2,
            "gloves" => TileGloves,
            "belt" => TileBelt,
            "boots" => TileBoots,
            "life flask" => TileLifeFlask,
            "mana flask" => TileManaFlask,
            "charm 1" => TileCharm1,
            "charm 2" => TileCharm2,
            "charm 3" => TileCharm3,
            _ => OverflowSection.Visibility == Visibility.Visible ? OverflowSection : null,
        };
    }

    private void UpdateLayoutMode(double width)
    {
        bool compact = width > 0 && width < CompactThreshold;
        if (_lastCompactMode == compact)
        {
            return;
        }

        _lastCompactMode = compact;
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

            PaperDollColumn.Width = new GridLength(1, GridUnitType.Star);
            GapColumn.Width = new GridLength(0);
            InspectorColumn.Width = new GridLength(0);
            PaperDollRow.Height = GridLength.Auto;
            GapRow.Height = new GridLength(12);
            InspectorRow.Height = GridLength.Auto;

            Grid.SetRow(PaperDollStage, 0);
            Grid.SetColumn(PaperDollStage, 0);
            Grid.SetRow(InspectorPane, 2);
            Grid.SetColumn(InspectorPane, 0);

            WideStage.Visibility = Visibility.Collapsed;
            CompactList.Visibility = Visibility.Visible;
            LayoutHintLabel.Visibility = Visibility.Collapsed;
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

            PaperDollColumn.Width = new GridLength(1.54, GridUnitType.Star);
            GapColumn.Width = new GridLength(16);
            InspectorColumn.Width = new GridLength(1, GridUnitType.Star);
            PaperDollRow.Height = GridLength.Auto;
            GapRow.Height = new GridLength(0);
            InspectorRow.Height = GridLength.Auto;

            Grid.SetRow(PaperDollStage, 0);
            Grid.SetColumn(PaperDollStage, 0);
            Grid.SetRow(InspectorPane, 0);
            Grid.SetColumn(InspectorPane, 2);

            WideStage.Visibility = Visibility.Visible;
            CompactList.Visibility = Visibility.Collapsed;
            LayoutHintLabel.Visibility = Visibility.Visible;
        }
    }
}
