using System.Windows;
using System.Windows.Controls;

namespace Backseat.App.Controls.Character;

public partial class SoulEditorPanelControl : UserControl
{
    public static readonly DependencyProperty ShowHeaderProperty = DependencyProperty.Register(
        nameof(ShowHeader),
        typeof(bool),
        typeof(SoulEditorPanelControl),
        new PropertyMetadata(true, OnShowHeaderChanged));

    public SoulEditorPanelControl()
    {
        InitializeComponent();
        Loaded += (_, _) => UpdateHeaderVisibility();
        UpdateHeaderVisibility();
    }

    public bool ShowHeader
    {
        get => (bool)GetValue(ShowHeaderProperty);
        set => SetValue(ShowHeaderProperty, value);
    }

    private static void OnShowHeaderChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((SoulEditorPanelControl)d).UpdateHeaderVisibility();
    }

    internal void UpdateHeaderVisibility()
    {
        if (HeaderGrid is not null)
        {
            HeaderGrid.Visibility = ShowHeader ? Visibility.Visible : Visibility.Collapsed;
        }

        if (SubtitleText is not null)
        {
            SubtitleText.Margin = ShowHeader ? new Thickness(0, 6, 0, 0) : new Thickness(0);
        }
    }
}
