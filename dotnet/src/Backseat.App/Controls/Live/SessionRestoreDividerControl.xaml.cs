using System.Windows;
using System.Windows.Controls;

namespace Backseat.App.Controls.Live;

public partial class SessionRestoreDividerControl : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title),
        typeof(string),
        typeof(SessionRestoreDividerControl),
        new PropertyMetadata("Earlier in this chat"));

    public static readonly DependencyProperty TimestampTextProperty = DependencyProperty.Register(
        nameof(TimestampText),
        typeof(string),
        typeof(SessionRestoreDividerControl),
        new PropertyMetadata(string.Empty, OnTimestampTextChanged));

    public static readonly DependencyProperty HasTimestampProperty = DependencyProperty.Register(
        nameof(HasTimestamp),
        typeof(bool),
        typeof(SessionRestoreDividerControl),
        new PropertyMetadata(false));

    public SessionRestoreDividerControl()
    {
        InitializeComponent();
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string TimestampText
    {
        get => (string)GetValue(TimestampTextProperty);
        set => SetValue(TimestampTextProperty, value);
    }

    public bool HasTimestamp
    {
        get => (bool)GetValue(HasTimestampProperty);
        private set => SetValue(HasTimestampProperty, value);
    }

    private static void OnTimestampTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (SessionRestoreDividerControl)d;
        control.HasTimestamp = !string.IsNullOrWhiteSpace(e.NewValue as string);
    }
}
