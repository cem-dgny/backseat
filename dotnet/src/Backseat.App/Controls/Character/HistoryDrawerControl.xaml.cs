using System.Windows;
using System.Windows.Controls;

namespace Backseat.App.Controls.Character;

public partial class HistoryDrawerControl : UserControl
{
    public const double DrawerWidth = 360;
    public const double MinDrawerWidth = 260;
    public const double DrawerMargin = 32;

    public static readonly DependencyProperty IsCompactProperty = DependencyProperty.Register(
        nameof(IsCompact),
        typeof(bool),
        typeof(HistoryDrawerControl),
        new PropertyMetadata(false, OnGeometryChanged));

    public static readonly DependencyProperty AvailableWidthProperty = DependencyProperty.Register(
        nameof(AvailableWidth),
        typeof(double),
        typeof(HistoryDrawerControl),
        new PropertyMetadata(0.0, OnGeometryChanged));

    public HistoryDrawerControl()
    {
        InitializeComponent();
        ApplyGeometry();
    }

    public bool IsCompact
    {
        get => (bool)GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }

    public double AvailableWidth
    {
        get => (double)GetValue(AvailableWidthProperty);
        set => SetValue(AvailableWidthProperty, value);
    }

    public static double ClampWidth(double availableWidth)
    {
        if (!double.IsFinite(availableWidth) || availableWidth <= 0)
        {
            return DrawerWidth;
        }

        return Math.Min(DrawerWidth, Math.Max(MinDrawerWidth, availableWidth - DrawerMargin));
    }

    private static void OnGeometryChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((HistoryDrawerControl)d).ApplyGeometry();
    }

    private void ApplyGeometry()
    {
        HorizontalAlignment = HorizontalAlignment.Right;
        double effectiveAvailable = AvailableWidth > 0
            ? AvailableWidth
            : (Parent is FrameworkElement parent ? parent.ActualWidth : 0);
        Width = ClampWidth(effectiveAvailable);
    }
}
