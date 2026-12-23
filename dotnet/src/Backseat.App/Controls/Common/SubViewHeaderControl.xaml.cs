using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Backseat.App.Controls.Common;

public partial class SubViewHeaderControl : UserControl
{
    public static readonly DependencyProperty ParentLabelProperty = DependencyProperty.Register(
        nameof(ParentLabel),
        typeof(string),
        typeof(SubViewHeaderControl),
        new PropertyMetadata(string.Empty, OnHeaderPropertyChanged));

    public static readonly DependencyProperty CurrentTitleProperty = DependencyProperty.Register(
        nameof(CurrentTitle),
        typeof(string),
        typeof(SubViewHeaderControl),
        new PropertyMetadata(string.Empty, OnHeaderPropertyChanged));

    public static readonly DependencyProperty BackCommandProperty = DependencyProperty.Register(
        nameof(BackCommand),
        typeof(ICommand),
        typeof(SubViewHeaderControl),
        new PropertyMetadata(null));

    public static readonly DependencyProperty RightContentProperty = DependencyProperty.Register(
        nameof(RightContent),
        typeof(object),
        typeof(SubViewHeaderControl),
        new PropertyMetadata(null, OnHeaderPropertyChanged));

    public static readonly DependencyProperty IsCompactProperty = DependencyProperty.Register(
        nameof(IsCompact),
        typeof(bool),
        typeof(SubViewHeaderControl),
        new PropertyMetadata(false, OnHeaderPropertyChanged));

    public SubViewHeaderControl()
    {
        InitializeComponent();
        Loaded += (_, _) => ApplyLayout();
        ApplyLayout();
    }

    public string ParentLabel
    {
        get => (string)GetValue(ParentLabelProperty);
        set => SetValue(ParentLabelProperty, value);
    }

    public string CurrentTitle
    {
        get => (string)GetValue(CurrentTitleProperty);
        set => SetValue(CurrentTitleProperty, value);
    }

    public ICommand? BackCommand
    {
        get => (ICommand?)GetValue(BackCommandProperty);
        set => SetValue(BackCommandProperty, value);
    }

    public object? RightContent
    {
        get => GetValue(RightContentProperty);
        set => SetValue(RightContentProperty, value);
    }

    public bool IsCompact
    {
        get => (bool)GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }

    private static void OnHeaderPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((SubViewHeaderControl)d).ApplyLayout();
    }

    private void ApplyLayout()
    {
        if (HeaderBorder is null)
        {
            return;
        }

        string trimmedParent = ParentLabel?.Trim() ?? string.Empty;
        AutomationProperties.SetName(
            BackButton,
            trimmedParent.Length > 0 ? $"Back to {trimmedParent}" : "Back");

        RightContentHost.Visibility = RightContent is not null ? Visibility.Visible : Visibility.Collapsed;

        double fsSm = TryFindResource("FsSm") is double sm ? sm : 13d;
        double fsBase = TryFindResource("FsBase") is double b ? b : 14d;
        double fsLg = TryFindResource("FsLg") is double lg ? lg : 16d;

        if (IsCompact)
        {
            HeaderBorder.Height = 44;
            HeaderBorder.Padding = new Thickness(12, 0, 12, 0);
            ParentText.FontSize = fsSm;
            BreadcrumbSlash.FontSize = fsSm;
            CurrentTitleText.FontSize = fsBase;
            ChevronBackIcon.Size = 14;
        }
        else
        {
            HeaderBorder.Height = 52;
            HeaderBorder.Padding = TryFindResource("PadHeader") is Thickness pad
                ? pad
                : new Thickness(16, 0, 16, 0);
            ParentText.FontSize = fsBase;
            BreadcrumbSlash.FontSize = fsBase;
            CurrentTitleText.FontSize = fsLg;
            ChevronBackIcon.Size = 16;
        }
    }
}
