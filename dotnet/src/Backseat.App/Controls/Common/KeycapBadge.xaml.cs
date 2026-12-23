using System.Windows;
using System.Windows.Controls;

namespace Backseat.App.Controls.Common;

public partial class KeycapBadge : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text),
        typeof(string),
        typeof(KeycapBadge),
        new PropertyMetadata(string.Empty));

    public KeycapBadge()
    {
        InitializeComponent();
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }
}
