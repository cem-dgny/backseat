using System.Windows;
using System.Windows.Controls;
using Backseat.App.ViewModels;

namespace Backseat.App.Controls.Character;

public partial class PassivesTabControl : UserControl
{
    private CharacterViewModel? _viewModel;

    public PassivesTabControl()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Attach();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Detach();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        Detach();
        Attach();
    }

    private void Attach()
    {
        if (DataContext is CharacterViewModel viewModel && !ReferenceEquals(_viewModel, viewModel))
        {
            Detach();
            _viewModel = viewModel;
            _viewModel.FocusRequested += OnFocusRequested;
        }
    }

    private void Detach()
    {
        if (_viewModel is not null)
        {
            _viewModel.FocusRequested -= OnFocusRequested;
            _viewModel = null;
        }
    }

    private void OnFocusRequested(string field)
    {
        switch (field)
        {
            case "keystones-name":
                KeystoneNameBox.Focus();
                break;
            case "notables-name":
                NotableNameBox.Focus();
                break;
            case "ascendancy-name":
                AscendancyNameBox.Focus();
                break;
            default:
                break;
        }
    }
}
