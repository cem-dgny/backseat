using System.Windows;
using System.Windows.Controls;
using Backseat.App.ViewModels;

namespace Backseat.App.Controls.Character;

public partial class SkillsTabControl : UserControl
{
    private CharacterViewModel? _viewModel;

    public SkillsTabControl()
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
            case "skill-name":
                SkillNameBox.Focus();
                break;
            case "skill-level":
                SkillLevelBox.Focus();
                break;
            case "skill-supports":
                SkillSupportsBox.Focus();
                break;
            default:
                break;
        }
    }
}
