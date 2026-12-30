using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

namespace Backseat.App.Controls.Settings;

[ContentProperty(nameof(RowContent))]
public partial class SettingRowControl : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title),
        typeof(string),
        typeof(SettingRowControl),
        new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
        nameof(Description),
        typeof(string),
        typeof(SettingRowControl),
        new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty ErrorProperty = DependencyProperty.Register(
        nameof(Error),
        typeof(string),
        typeof(SettingRowControl),
        new PropertyMetadata(null));

    public static readonly DependencyProperty RowContentProperty = DependencyProperty.Register(
        nameof(RowContent),
        typeof(object),
        typeof(SettingRowControl),
        new PropertyMetadata(null));

    public static readonly DependencyProperty IsCompactStackedProperty = DependencyProperty.Register(
        nameof(IsCompactStacked),
        typeof(bool),
        typeof(SettingRowControl),
        new PropertyMetadata(false, OnIsCompactStackedChanged));

    public static readonly DependencyProperty StretchRowContentProperty = DependencyProperty.Register(
        nameof(StretchRowContent),
        typeof(bool),
        typeof(SettingRowControl),
        new PropertyMetadata(false, OnStretchRowContentChanged));

    public SettingRowControl()
    {
        InitializeComponent();
        Loaded += (_, _) => ApplyLayout();
        ApplyLayout();
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Description
    {
        get => (string)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    public string? Error
    {
        get => (string?)GetValue(ErrorProperty);
        set => SetValue(ErrorProperty, value);
    }

    public object? RowContent
    {
        get => GetValue(RowContentProperty);
        set => SetValue(RowContentProperty, value);
    }

    public bool IsCompactStacked
    {
        get => (bool)GetValue(IsCompactStackedProperty);
        set => SetValue(IsCompactStackedProperty, value);
    }

    public bool StretchRowContent
    {
        get => (bool)GetValue(StretchRowContentProperty);
        set => SetValue(StretchRowContentProperty, value);
    }

    private static void OnIsCompactStackedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((SettingRowControl)d).ApplyLayout();
    }

    private static void OnStretchRowContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((SettingRowControl)d).ApplyLayout();
    }

    private void ApplyLayout()
    {
        if (HeaderStack is null || ContentHost is null)
        {
            return;
        }

        if (IsCompactStacked || StretchRowContent)
        {
            Grid.SetRow(ContentHost, 1);
            Grid.SetColumn(ContentHost, 0);
            Grid.SetColumnSpan(ContentHost, 2);
            ContentHost.HorizontalAlignment = StretchRowContent
                ? HorizontalAlignment.Stretch
                : HorizontalAlignment.Left;
            ContentHost.Margin = new Thickness(0, 0, 0, 12);
            HeaderStack.Margin = new Thickness(0, 12, 0, 4);
        }
        else
        {
            Grid.SetRow(ContentHost, 0);
            Grid.SetColumn(ContentHost, 1);
            Grid.SetColumnSpan(ContentHost, 1);
            ContentHost.HorizontalAlignment = HorizontalAlignment.Right;
            ContentHost.Margin = new Thickness(0);
            HeaderStack.Margin = new Thickness(0, 12, 16, 12);
        }
    }
}
