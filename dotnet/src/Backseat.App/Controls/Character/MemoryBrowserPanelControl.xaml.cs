using System.Windows;
using System.Windows.Controls;

namespace Backseat.App.Controls.Character;

public partial class MemoryBrowserPanelControl : UserControl
{
    public const double WideThreshold = 620;

    public static readonly DependencyProperty ShowHeaderProperty = DependencyProperty.Register(
        nameof(ShowHeader),
        typeof(bool),
        typeof(MemoryBrowserPanelControl),
        new PropertyMetadata(true, OnShowHeaderChanged));

    public static readonly DependencyProperty WideBreakpointProperty = DependencyProperty.Register(
        nameof(WideBreakpoint),
        typeof(double),
        typeof(MemoryBrowserPanelControl),
        new PropertyMetadata(WideThreshold, OnWideBreakpointChanged));

    public MemoryBrowserPanelControl()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        SizeChanged += OnSizeChanged;
    }

    public bool ShowHeader
    {
        get => (bool)GetValue(ShowHeaderProperty);
        set => SetValue(ShowHeaderProperty, value);
    }

    public double WideBreakpoint
    {
        get => (double)GetValue(WideBreakpointProperty);
        set => SetValue(WideBreakpointProperty, value);
    }

    public bool IsCompactLayout { get; private set; }

    private static void OnShowHeaderChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((MemoryBrowserPanelControl)d).UpdateHeaderVisibility();
    }

    private static void OnWideBreakpointChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (MemoryBrowserPanelControl)d;
        control.UpdateLayoutMode(control.ActualWidth);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateHeaderVisibility();
        UpdateLayoutMode(ActualWidth);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateLayoutMode(e.NewSize.Width);
    }

    internal void UpdateHeaderVisibility()
    {
        if (Content is StackPanel root && root.Children.Count > 0 && root.Children[0] is UIElement header)
        {
            header.Visibility = ShowHeader ? Visibility.Visible : Visibility.Collapsed;
        }

        if (SearchRow is not null)
        {
            SearchRow.Margin = ShowHeader ? new Thickness(0, 12, 0, 0) : new Thickness(0);
        }
    }

    internal void UpdateLayoutMode(double width)
    {
        double threshold = WideBreakpoint > 0 ? WideBreakpoint : WideThreshold;
        bool compact = width > 0 && width < threshold;
        IsCompactLayout = compact;

        if (FileList is null || CompactPicker is null || ListPane is null)
        {
            return;
        }

        if (compact)
        {
            FileColumn.Width = new GridLength(1, GridUnitType.Star);
            DetailColumn.Width = new GridLength(0);
            FileRow.Height = GridLength.Auto;
            DetailRow.Height = GridLength.Auto;

            Grid.SetRow(ListPane, 0);
            Grid.SetColumn(ListPane, 0);
            ListPane.VerticalAlignment = VerticalAlignment.Top;

            Grid.SetRow(Seam, 0);
            Grid.SetColumn(Seam, 0);
            Seam.Width = double.NaN;
            Seam.Height = 1;
            Seam.HorizontalAlignment = HorizontalAlignment.Stretch;
            Seam.VerticalAlignment = VerticalAlignment.Bottom;

            Grid.SetRow(DetailPane, 1);
            Grid.SetColumn(DetailPane, 0);
            DetailPane.Padding = new Thickness(0, 12, 0, 0);

            FileList.Visibility = Visibility.Collapsed;
            CompactPicker.Visibility = Visibility.Visible;
        }
        else
        {
            double listWidth = threshold < WideThreshold ? 152 : 180;
            FileColumn.Width = new GridLength(listWidth);
            DetailColumn.Width = new GridLength(1, GridUnitType.Star);
            FileRow.Height = GridLength.Auto;
            DetailRow.Height = new GridLength(0);

            Grid.SetRow(ListPane, 0);
            Grid.SetColumn(ListPane, 0);
            ListPane.VerticalAlignment = VerticalAlignment.Top;

            Grid.SetRow(Seam, 0);
            Grid.SetColumn(Seam, 0);
            Seam.Width = 1;
            Seam.Height = double.NaN;
            Seam.HorizontalAlignment = HorizontalAlignment.Right;
            Seam.VerticalAlignment = VerticalAlignment.Stretch;

            Grid.SetRow(DetailPane, 0);
            Grid.SetColumn(DetailPane, 1);
            DetailPane.Padding = new Thickness(16, 0, 0, 0);

            FileList.Visibility = Visibility.Visible;
            CompactPicker.Visibility = Visibility.Collapsed;
        }
    }
}
