using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Backseat.App.Controls.Live;

public partial class CompactionDividerControl : UserControl
{
    public static readonly DependencyProperty MessageProperty = DependencyProperty.Register(
        nameof(Message),
        typeof(string),
        typeof(CompactionDividerControl),
        new PropertyMetadata("Chat compacted. Handoff saved."));

    public static readonly DependencyProperty ViewHandoffCommandProperty = DependencyProperty.Register(
        nameof(ViewHandoffCommand),
        typeof(ICommand),
        typeof(CompactionDividerControl),
        new PropertyMetadata(null));

    public static readonly DependencyProperty ShowViewHandoffProperty = DependencyProperty.Register(
        nameof(ShowViewHandoff),
        typeof(bool),
        typeof(CompactionDividerControl),
        new PropertyMetadata(true));

    public static readonly DependencyProperty ViewHandoffTextProperty = DependencyProperty.Register(
        nameof(ViewHandoffText),
        typeof(string),
        typeof(CompactionDividerControl),
        new PropertyMetadata("View handoff"));

    public static readonly DependencyProperty IconKeyProperty = DependencyProperty.Register(
        nameof(IconKey),
        typeof(string),
        typeof(CompactionDividerControl),
        new PropertyMetadata("IconCompact"));

    public CompactionDividerControl()
    {
        InitializeComponent();
    }

    public string Message
    {
        get => (string)GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    public ICommand? ViewHandoffCommand
    {
        get => (ICommand?)GetValue(ViewHandoffCommandProperty);
        set => SetValue(ViewHandoffCommandProperty, value);
    }

    public bool ShowViewHandoff
    {
        get => (bool)GetValue(ShowViewHandoffProperty);
        set => SetValue(ShowViewHandoffProperty, value);
    }

    public string ViewHandoffText
    {
        get => (string)GetValue(ViewHandoffTextProperty);
        set => SetValue(ViewHandoffTextProperty, value);
    }

    public string IconKey
    {
        get => (string)GetValue(IconKeyProperty);
        set => SetValue(IconKeyProperty, value);
    }
}
