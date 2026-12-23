using System.Windows;
using System.Windows.Controls;

namespace Backseat.App.Controls.Settings;

public partial class ControllerBindRowControl : UserControl
{
    public const double CompactBreakpoint = 480.0;

    public static readonly DependencyProperty ShowTopDividerProperty = DependencyProperty.Register(
        nameof(ShowTopDivider),
        typeof(bool),
        typeof(ControllerBindRowControl),
        new PropertyMetadata(false, OnLayoutPropertyChanged));

    public static readonly DependencyProperty IsCompactStackedProperty = DependencyProperty.Register(
        nameof(IsCompactStacked),
        typeof(bool),
        typeof(ControllerBindRowControl),
        new PropertyMetadata(false, OnLayoutPropertyChanged));

    public ControllerBindRowControl()
    {
        InitializeComponent();
        Loaded += (_, _) => ApplyLayout();
        SizeChanged += (_, _) => ApplyLayout();
        ApplyLayout();
    }

    public bool ShowTopDivider
    {
        get => (bool)GetValue(ShowTopDividerProperty);
        set => SetValue(ShowTopDividerProperty, value);
    }

    public bool IsCompactStacked
    {
        get => (bool)GetValue(IsCompactStackedProperty);
        set => SetValue(IsCompactStackedProperty, value);
    }

    private static void OnLayoutPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((ControllerBindRowControl)d).ApplyLayout();
    }

    private void ApplyLayout()
    {
        if (HeaderStack is null || ActionHost is null || RecordButton is null || TopDivider is null)
        {
            return;
        }

        TopDivider.Visibility = ShowTopDivider ? Visibility.Visible : Visibility.Collapsed;

        bool stacked = IsCompactStacked || (ActualWidth > 0 && ActualWidth < CompactBreakpoint);
        if (stacked)
        {
            Grid.SetRow(ActionHost, 1);
            Grid.SetColumn(ActionHost, 0);
            Grid.SetColumnSpan(ActionHost, 2);
            ActionHost.HorizontalAlignment = HorizontalAlignment.Left;
            ActionHost.Margin = new Thickness(0, 0, 0, 12);
            ActionHost.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            HeaderStack.Margin = new Thickness(0, 12, 0, 8);
            RecordButton.MinWidth = 140;
            RecordButton.MaxWidth = ActualWidth > 56 ? Math.Max(140, ActualWidth - 44) : 280;
            FeedbackStack.Margin = new Thickness(0);
        }
        else
        {
            Grid.SetRow(ActionHost, 0);
            Grid.SetColumn(ActionHost, 1);
            Grid.SetColumnSpan(ActionHost, 1);
            ActionHost.HorizontalAlignment = HorizontalAlignment.Right;
            ActionHost.Margin = new Thickness(0, 12, 0, 12);
            ActionHost.ColumnDefinitions[0].Width = GridLength.Auto;
            HeaderStack.Margin = new Thickness(0, 12, 16, 12);
            RecordButton.MinWidth = 180;
            RecordButton.MaxWidth = 280;
            FeedbackStack.Margin = new Thickness(0);
        }
    }
}
