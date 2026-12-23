using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Backseat.App.Controls.Common;

public partial class GroupedRowControl : UserControl
{
    public static readonly RoutedEvent ClickEvent = EventManager.RegisterRoutedEvent(
        nameof(Click),
        RoutingStrategy.Bubble,
        typeof(RoutedEventHandler),
        typeof(GroupedRowControl));

    public static readonly DependencyProperty IconKeyProperty = DependencyProperty.Register(
        nameof(IconKey),
        typeof(string),
        typeof(GroupedRowControl),
        new PropertyMetadata(null, OnLayoutPropertyChanged));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title),
        typeof(string),
        typeof(GroupedRowControl),
        new PropertyMetadata(string.Empty, OnLayoutPropertyChanged));

    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(
        nameof(Subtitle),
        typeof(string),
        typeof(GroupedRowControl),
        new PropertyMetadata(null, OnLayoutPropertyChanged));

    public static readonly DependencyProperty ValueTextProperty = DependencyProperty.Register(
        nameof(ValueText),
        typeof(string),
        typeof(GroupedRowControl),
        new PropertyMetadata(null, OnLayoutPropertyChanged));

    public static readonly DependencyProperty ValueBadgeContentProperty = DependencyProperty.Register(
        nameof(ValueBadgeContent),
        typeof(object),
        typeof(GroupedRowControl),
        new PropertyMetadata(null, OnLayoutPropertyChanged));

    public static readonly DependencyProperty ShowChevronProperty = DependencyProperty.Register(
        nameof(ShowChevron),
        typeof(bool),
        typeof(GroupedRowControl),
        new PropertyMetadata(false, OnLayoutPropertyChanged));

    public static readonly DependencyProperty ShowTopDividerProperty = DependencyProperty.Register(
        nameof(ShowTopDivider),
        typeof(bool),
        typeof(GroupedRowControl),
        new PropertyMetadata(false, OnLayoutPropertyChanged));

    public static readonly DependencyProperty IsClickableProperty = DependencyProperty.Register(
        nameof(IsClickable),
        typeof(bool),
        typeof(GroupedRowControl),
        new PropertyMetadata(false, OnLayoutPropertyChanged));

    public static readonly DependencyProperty IsCompactStackedProperty = DependencyProperty.Register(
        nameof(IsCompactStacked),
        typeof(bool),
        typeof(GroupedRowControl),
        new PropertyMetadata(false, OnLayoutPropertyChanged));

    public static readonly DependencyProperty CommandProperty = DependencyProperty.Register(
        nameof(Command),
        typeof(ICommand),
        typeof(GroupedRowControl),
        new PropertyMetadata(null, OnLayoutPropertyChanged));

    public static readonly DependencyProperty CommandParameterProperty = DependencyProperty.Register(
        nameof(CommandParameter),
        typeof(object),
        typeof(GroupedRowControl),
        new PropertyMetadata(null));

    private readonly Grid _rowBody;

    public GroupedRowControl()
    {
        InitializeComponent();
        _rowBody = RowBody;
        Loaded += (_, _) => ApplyLayout();
        ApplyLayout();
    }

    public event RoutedEventHandler Click
    {
        add => AddHandler(ClickEvent, value);
        remove => RemoveHandler(ClickEvent, value);
    }

    public string? IconKey
    {
        get => (string?)GetValue(IconKeyProperty);
        set => SetValue(IconKeyProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Subtitle
    {
        get => (string?)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    public string? ValueText
    {
        get => (string?)GetValue(ValueTextProperty);
        set => SetValue(ValueTextProperty, value);
    }

    public object? ValueBadgeContent
    {
        get => GetValue(ValueBadgeContentProperty);
        set => SetValue(ValueBadgeContentProperty, value);
    }

    public bool ShowChevron
    {
        get => (bool)GetValue(ShowChevronProperty);
        set => SetValue(ShowChevronProperty, value);
    }

    public bool ShowTopDivider
    {
        get => (bool)GetValue(ShowTopDividerProperty);
        set => SetValue(ShowTopDividerProperty, value);
    }

    public bool IsClickable
    {
        get => (bool)GetValue(IsClickableProperty);
        set => SetValue(IsClickableProperty, value);
    }

    public bool IsCompactStacked
    {
        get => (bool)GetValue(IsCompactStackedProperty);
        set => SetValue(IsCompactStackedProperty, value);
    }

    public ICommand? Command
    {
        get => (ICommand?)GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    public object? CommandParameter
    {
        get => GetValue(CommandParameterProperty);
        set => SetValue(CommandParameterProperty, value);
    }

    private static void OnLayoutPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((GroupedRowControl)d).ApplyLayout();
    }

    private void OnRowButtonClick(object sender, RoutedEventArgs e)
    {
        RaiseEvent(new RoutedEventArgs(ClickEvent, this));
    }

    private void ApplyLayout()
    {
        if (RowButton is null || StaticHost is null || _rowBody is null)
        {
            return;
        }

        bool hasIcon = !string.IsNullOrWhiteSpace(IconKey);
        bool hasSubtitle = !string.IsNullOrWhiteSpace(Subtitle);
        bool hasValueText = !string.IsNullOrWhiteSpace(ValueText);
        bool hasValueBadge = ValueBadgeContent is not null;
        bool hasRightSlot = hasValueText || hasValueBadge;
        bool effectiveClickable = IsClickable || Command is not null;

        IconGlyph.Icon = hasIcon ? IconKey : null;
        IconGlyph.Visibility = hasIcon ? Visibility.Visible : Visibility.Collapsed;

        SubtitleText.Visibility = hasSubtitle ? Visibility.Visible : Visibility.Collapsed;
        double rowMinHeight = hasSubtitle ? 56 : 46;
        RowButton.MinHeight = rowMinHeight;
        StaticHost.MinHeight = rowMinHeight;

        TopDivider.Margin = new Thickness(hasIcon ? 42 : 14, 0, 14, 0);
        TopDivider.Visibility = ShowTopDivider ? Visibility.Visible : Visibility.Collapsed;

        ValueTextBlock.Visibility = hasValueText ? Visibility.Visible : Visibility.Collapsed;
        ValueTextBlock.Margin = (hasValueText && hasValueBadge)
            ? new Thickness(0, 0, 8, 0)
            : new Thickness(0);
        ValueBadgeHost.Visibility = hasValueBadge ? Visibility.Visible : Visibility.Collapsed;
        RightSlot.Visibility = hasRightSlot ? Visibility.Visible : Visibility.Collapsed;

        if (IsCompactStacked)
        {
            Grid.SetRow(RightSlot, 1);
            Grid.SetColumn(RightSlot, 1);
            Grid.SetColumnSpan(RightSlot, 2);
            RightSlot.HorizontalAlignment = HorizontalAlignment.Left;
            RightSlot.Margin = hasRightSlot ? new Thickness(0, 8, 0, 0) : new Thickness(0);
            ValueTextBlock.MaxWidth = double.PositiveInfinity;
            ValueTextBlock.TextWrapping = TextWrapping.Wrap;
        }
        else
        {
            Grid.SetRow(RightSlot, 0);
            Grid.SetColumn(RightSlot, 2);
            Grid.SetColumnSpan(RightSlot, 1);
            RightSlot.HorizontalAlignment = HorizontalAlignment.Right;
            RightSlot.Margin = hasRightSlot ? new Thickness(12, 0, 0, 0) : new Thickness(0);
            ValueTextBlock.MaxWidth = 220;
            ValueTextBlock.TextWrapping = TextWrapping.NoWrap;
        }

        ChevronGlyph.Visibility = ShowChevron ? Visibility.Visible : Visibility.Collapsed;

        string explicitName = AutomationProperties.GetName(this);
        string accessibleName = !string.IsNullOrWhiteSpace(explicitName) ? explicitName : Title;
        if (!string.IsNullOrWhiteSpace(accessibleName))
        {
            AutomationProperties.SetName(RowButton, accessibleName);
        }

        if (effectiveClickable)
        {
            if (ReferenceEquals(StaticHost.Child, _rowBody))
            {
                StaticHost.Child = null;
            }

            StaticHost.Visibility = Visibility.Collapsed;
            if (!ReferenceEquals(RowButton.Content, _rowBody))
            {
                RowButton.Content = _rowBody;
            }

            RowButton.Visibility = Visibility.Visible;
        }
        else
        {
            if (ReferenceEquals(RowButton.Content, _rowBody))
            {
                RowButton.Content = null;
            }

            RowButton.Visibility = Visibility.Collapsed;
            if (!ReferenceEquals(StaticHost.Child, _rowBody))
            {
                StaticHost.Child = _rowBody;
            }

            StaticHost.Visibility = Visibility.Visible;
        }
    }
}
