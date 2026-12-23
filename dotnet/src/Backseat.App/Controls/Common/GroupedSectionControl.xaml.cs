using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;

namespace Backseat.App.Controls.Common;

[ContentProperty(nameof(BodyContent))]
public partial class GroupedSectionControl : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title),
        typeof(string),
        typeof(GroupedSectionControl),
        new PropertyMetadata(string.Empty, OnHeaderChanged));

    public static readonly DependencyProperty ActionContentProperty = DependencyProperty.Register(
        nameof(ActionContent),
        typeof(object),
        typeof(GroupedSectionControl),
        new PropertyMetadata(null, OnHeaderChanged));

    public static readonly DependencyProperty BodyContentProperty = DependencyProperty.Register(
        nameof(BodyContent),
        typeof(object),
        typeof(GroupedSectionControl),
        new PropertyMetadata(null));

    public GroupedSectionControl()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        UpdateHeaderVisibility();
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public object? ActionContent
    {
        get => GetValue(ActionContentProperty);
        set => SetValue(ActionContentProperty, value);
    }

    public object? BodyContent
    {
        get => GetValue(BodyContentProperty);
        set => SetValue(BodyContentProperty, value);
    }

    private static void OnHeaderChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((GroupedSectionControl)d).UpdateHeaderVisibility();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateHeaderVisibility();
        UpdateCardClip();
    }

    private void OnCardClipHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateCardClip();
    }

    private void UpdateHeaderVisibility()
    {
        bool hasTitle = !string.IsNullOrWhiteSpace(Title);
        bool hasAction = ActionContent is not null;

        if (ActionHost is not null)
        {
            ActionHost.Visibility = hasAction ? Visibility.Visible : Visibility.Collapsed;
        }

        if (HeaderRow is not null)
        {
            HeaderRow.Visibility = (hasTitle || hasAction) ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void UpdateCardClip()
    {
        if (CardClipHost is null)
        {
            return;
        }

        double width = CardClipHost.ActualWidth;
        double height = CardClipHost.ActualHeight;
        if (width <= 0 || height <= 0)
        {
            CardClipHost.Clip = null;
            return;
        }

        double radius = TryFindResource("RLg") is CornerRadius cr ? cr.TopLeft : 10d;
        var clip = new RectangleGeometry(new Rect(0, 0, width, height), radius, radius);
        clip.Freeze();
        CardClipHost.Clip = clip;
    }
}
