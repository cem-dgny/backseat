using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Backseat.App.Controls.Live;

public partial class SpinnerControl : UserControl
{
    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
        nameof(Size),
        typeof(double),
        typeof(SpinnerControl),
        new PropertyMetadata(14d, OnSizeChanged));

    public static readonly DependencyProperty IsSpinningProperty = DependencyProperty.Register(
        nameof(IsSpinning),
        typeof(bool),
        typeof(SpinnerControl),
        new PropertyMetadata(true, OnIsSpinningChanged));

    public SpinnerControl()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public double Size
    {
        get => (double)GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    public bool IsSpinning
    {
        get => (bool)GetValue(IsSpinningProperty);
        set => SetValue(IsSpinningProperty, value);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateAnimation();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (SpinRotate is not null)
        {
            SpinRotate.BeginAnimation(RotateTransform.AngleProperty, null);
        }
    }

    private void UpdateAnimation()
    {
        if (SpinRotate is null)
        {
            return;
        }

        if (IsSpinning && IsLoaded)
        {
            var animation = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.8))
            {
                RepeatBehavior = RepeatBehavior.Forever,
            };
            SpinRotate.BeginAnimation(RotateTransform.AngleProperty, animation);
        }
        else
        {
            SpinRotate.BeginAnimation(RotateTransform.AngleProperty, null);
        }
    }

    private static void OnSizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (SpinnerControl)d;
        double value = (double)e.NewValue;
        if (double.IsNaN(value) || value < 0)
        {
            return;
        }

        control.Width = value;
        control.Height = value;
    }

    private static void OnIsSpinningChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((SpinnerControl)d).UpdateAnimation();
    }
}
