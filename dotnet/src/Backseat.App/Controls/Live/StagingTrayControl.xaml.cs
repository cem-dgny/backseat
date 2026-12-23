using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Backseat.App.ViewModels;

namespace Backseat.App.Controls.Live;

public partial class StagingTrayControl : UserControl
{
    public static readonly DependencyProperty StagingProperty = DependencyProperty.Register(
        nameof(Staging),
        typeof(StagingViewModel),
        typeof(StagingTrayControl),
        new PropertyMetadata(null));

    public static readonly DependencyProperty RemoveCommandProperty = DependencyProperty.Register(
        nameof(RemoveCommand),
        typeof(ICommand),
        typeof(StagingTrayControl),
        new PropertyMetadata(null));

    public static readonly DependencyProperty ClearCommandProperty = DependencyProperty.Register(
        nameof(ClearCommand),
        typeof(ICommand),
        typeof(StagingTrayControl),
        new PropertyMetadata(null));

    public static readonly DependencyProperty OpenImageCommandProperty = DependencyProperty.Register(
        nameof(OpenImageCommand),
        typeof(ICommand),
        typeof(StagingTrayControl),
        new PropertyMetadata(null));

    public static readonly DependencyProperty SnapVisionKeyProperty = DependencyProperty.Register(
        nameof(SnapVisionKey),
        typeof(string),
        typeof(StagingTrayControl),
        new PropertyMetadata("CTRL+F9"));

    public static readonly DependencyProperty SnapClipboardKeyProperty = DependencyProperty.Register(
        nameof(SnapClipboardKey),
        typeof(string),
        typeof(StagingTrayControl),
        new PropertyMetadata("CTRL+F10"));

    public StagingTrayControl()
    {
        InitializeComponent();
    }

    public StagingViewModel? Staging
    {
        get => (StagingViewModel?)GetValue(StagingProperty);
        set => SetValue(StagingProperty, value);
    }

    public ICommand? RemoveCommand
    {
        get => (ICommand?)GetValue(RemoveCommandProperty);
        set => SetValue(RemoveCommandProperty, value);
    }

    public ICommand? ClearCommand
    {
        get => (ICommand?)GetValue(ClearCommandProperty);
        set => SetValue(ClearCommandProperty, value);
    }

    public ICommand? OpenImageCommand
    {
        get => (ICommand?)GetValue(OpenImageCommandProperty);
        set => SetValue(OpenImageCommandProperty, value);
    }

    public string SnapVisionKey
    {
        get => (string)GetValue(SnapVisionKeyProperty);
        set => SetValue(SnapVisionKeyProperty, value);
    }

    public string SnapClipboardKey
    {
        get => (string)GetValue(SnapClipboardKeyProperty);
        set => SetValue(SnapClipboardKeyProperty, value);
    }
}
