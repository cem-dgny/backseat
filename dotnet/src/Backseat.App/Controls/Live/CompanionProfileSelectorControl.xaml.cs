using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using Backseat.App.ViewModels;

namespace Backseat.App.Controls.Live;

public partial class CompanionProfileSelectorControl : UserControl
{
    private CompanionProfileSelectorViewModel? _viewModel;

    public CompanionProfileSelectorControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.RevealRequested -= OnRevealRequested;
        }

        _viewModel = e.NewValue as CompanionProfileSelectorViewModel;
        if (_viewModel is not null)
        {
            _viewModel.RevealRequested += OnRevealRequested;
        }
    }

    private void OnRevealRequested()
    {
        var animation = new DoubleAnimation(0.9, 0.0, TimeSpan.FromMilliseconds(950))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        };
        DetailsAttentionRing.BeginAnimation(OpacityProperty, animation);
    }

    private void OnGuideImportPreviewKeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key != Key.Escape || _viewModel is null || !_viewModel.Guide.IsImportOpen)
        {
            return;
        }

        _viewModel.Guide.HandleEscape();
        e.Handled = true;
    }
}
