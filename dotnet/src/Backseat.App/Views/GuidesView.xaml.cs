using System.Windows;
using System.Windows.Controls;
using Backseat.App.ViewModels;

namespace Backseat.App.Views;

public partial class GuidesView : UserControl
{
    public static readonly DependencyProperty ShowHeaderProperty = DependencyProperty.Register(
        nameof(ShowHeader),
        typeof(bool),
        typeof(GuidesView),
        new PropertyMetadata(true, OnShowHeaderChanged));

    public GuidesView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        DataContextChanged += OnDataContextChanged;
        ApplyShowHeader();
    }

    public bool ShowHeader
    {
        get => (bool)GetValue(ShowHeaderProperty);
        set => SetValue(ShowHeaderProperty, value);
    }

    private static void OnShowHeaderChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((GuidesView)d).ApplyShowHeader();
    }

    private void ApplyShowHeader()
    {
        bool showHeader = ShowHeader;
        if (HeaderBorder is not null)
        {
            if (showHeader)
            {
                HeaderBorder.Style = (Style)FindResource("ViewHeaderBorderStyle");
                HeaderBorder.Padding = new Thickness(16, 0, 16, 0);
                HeaderBorder.Margin = new Thickness(0);
            }
            else
            {
                HeaderBorder.Style = null;
                HeaderBorder.Height = double.NaN;
                HeaderBorder.MinHeight = 32;
                HeaderBorder.Background = System.Windows.Media.Brushes.Transparent;
                HeaderBorder.BorderThickness = new Thickness(0);
                HeaderBorder.Padding = new Thickness(0);
                HeaderBorder.Margin = new Thickness(0, 0, 0, 8);
            }
        }

        if (HeaderIcon is not null)
        {
            HeaderIcon.Visibility = showHeader ? Visibility.Visible : Visibility.Collapsed;
        }

        if (HeaderTitle is not null)
        {
            HeaderTitle.Visibility = showHeader ? Visibility.Visible : Visibility.Collapsed;
        }

        if (HeaderMetaText is not null)
        {
            HeaderMetaText.Margin = showHeader ? new Thickness(8, 0, 0, 0) : new Thickness(0);
        }

        if (PreviewContentStack is not null)
        {
            PreviewContentStack.MaxWidth = showHeader ? 860 : 760;
            PreviewContentStack.HorizontalAlignment = showHeader
                ? HorizontalAlignment.Stretch
                : HorizontalAlignment.Left;
            PreviewContentStack.Margin = showHeader
                ? (Thickness)FindResource("PadView")
                : new Thickness(0, 4, 0, 0);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is GuidesViewModel viewModel)
        {
            _ = viewModel.EnsureLoadedAsync();
        }
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsLoaded && e.NewValue is GuidesViewModel viewModel)
        {
            _ = viewModel.EnsureLoadedAsync();
        }
    }
}
