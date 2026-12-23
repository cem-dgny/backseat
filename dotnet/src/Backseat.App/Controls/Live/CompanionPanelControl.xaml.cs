using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Backseat.App.ViewModels;

namespace Backseat.App.Controls.Live;

public partial class CompanionPanelControl : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel),
        typeof(CompanionViewModel),
        typeof(CompanionPanelControl),
        new PropertyMetadata(null, OnViewModelChanged));

    public CompanionPanelControl()
    {
        InitializeComponent();
        PreviewKeyDown += OnPreviewKeyDown;
    }

    public CompanionViewModel? ViewModel
    {
        get => (CompanionViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    private static void OnViewModelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (CompanionPanelControl)d;
        control.DataContext = e.NewValue;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
        {
            return;
        }

        if (DataContext is CompanionViewModel viewModel && viewModel.HandleEscape())
        {
            e.Handled = true;
        }
    }

    private void OnCompanionQuickAddGameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        if (DataContext is CompanionViewModel viewModel && viewModel.QuickAddGame.SubmitCommand.CanExecute(null))
        {
            viewModel.QuickAddGame.SubmitCommand.Execute(null);
            e.Handled = true;
        }
    }
}
