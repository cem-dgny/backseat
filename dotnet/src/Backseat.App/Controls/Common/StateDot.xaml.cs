using System.Windows;
using System.Windows.Controls;
using Backseat.Core.Contracts;

namespace Backseat.App.Controls.Common;

public partial class StateDot : UserControl
{
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State),
        typeof(UiState),
        typeof(StateDot),
        new PropertyMetadata(UiState.Ready));

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
        nameof(Size),
        typeof(double),
        typeof(StateDot),
        new PropertyMetadata(8d, OnSizeChanged));

    public StateDot()
    {
        InitializeComponent();
    }

    public UiState State
    {
        get => (UiState)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    public double Size
    {
        get => (double)GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    private static void OnSizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var dot = (StateDot)d;
        double value = (double)e.NewValue;
        if (double.IsNaN(value) || value < 0)
        {
            return;
        }

        dot.Width = value;
        dot.Height = value;
    }
}
