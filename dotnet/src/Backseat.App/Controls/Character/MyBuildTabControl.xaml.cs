using System.Windows;
using System.Windows.Controls;
using Backseat.App.Infrastructure;
using Backseat.App.ViewModels;

namespace Backseat.App.Controls.Character;

public partial class MyBuildTabControl : UserControl
{
    internal const double StackedWidthThreshold = AdaptiveStateHelper.MediumMinWidth;

    private CharacterViewModel? _viewModel;
    private Window? _hostWindow;
    private bool _stacked;
    private bool _layoutApplied;

    public MyBuildTabControl()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
        SizeChanged += OnSizeChanged;
    }

    internal bool IsStackedLayout => _stacked;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Attach();
        AttachHostWindow();
        UpdateStacked();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Detach();
        DetachHostWindow();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        Detach();
        Attach();
        UpdateStacked();
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateStacked();
    }

    private void OnHostWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateStacked();
    }

    private void AttachHostWindow()
    {
        Window? window = Window.GetWindow(this);
        if (ReferenceEquals(_hostWindow, window))
        {
            return;
        }

        DetachHostWindow();
        _hostWindow = window;
        if (_hostWindow is not null)
        {
            _hostWindow.SizeChanged += OnHostWindowSizeChanged;
        }
    }

    private void DetachHostWindow()
    {
        if (_hostWindow is not null)
        {
            _hostWindow.SizeChanged -= OnHostWindowSizeChanged;
            _hostWindow = null;
        }
    }

    private void UpdateStacked()
    {
        if (AscendancyCard is null || KeyPassivesCard is null)
        {
            return;
        }

        double hostWidth = _hostWindow?.ActualWidth ?? 0;
        if (hostWidth > 0)
        {
            AdaptiveState state = AdaptiveStateHelper.FromWidth(hostWidth);
            ApplyStackedLayout(state is AdaptiveState.Narrow or AdaptiveState.Compact);
            return;
        }

        double width = ActualWidth;
        if (width <= 0)
        {
            return;
        }

        ApplyStackedLayout(width < StackedWidthThreshold);
    }

    private void ApplyStackedLayout(bool stacked)
    {
        if (_layoutApplied && _stacked == stacked)
        {
            return;
        }

        _stacked = stacked;
        _layoutApplied = true;
        if (stacked)
        {
            Grid.SetRow(AscendancyCard, 0);
            Grid.SetColumn(AscendancyCard, 0);
            Grid.SetColumnSpan(AscendancyCard, 3);
            AscendancyCard.Margin = new Thickness(0);

            Grid.SetRow(KeyPassivesCard, 1);
            Grid.SetColumn(KeyPassivesCard, 0);
            Grid.SetColumnSpan(KeyPassivesCard, 3);
            KeyPassivesCard.Margin = new Thickness(0, 12, 0, 0);
        }
        else
        {
            Grid.SetRow(AscendancyCard, 0);
            Grid.SetColumn(AscendancyCard, 0);
            Grid.SetColumnSpan(AscendancyCard, 1);
            AscendancyCard.Margin = new Thickness(0);

            Grid.SetRow(KeyPassivesCard, 0);
            Grid.SetColumn(KeyPassivesCard, 2);
            Grid.SetColumnSpan(KeyPassivesCard, 1);
            KeyPassivesCard.Margin = new Thickness(0);
        }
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
            case "keystones-name":
                KeystoneNameBox.Focus();
                break;
            case "notables-name":
                NotableNameBox.Focus();
                break;
            case "ascendancy-name":
                AscendancyNameBox.Focus();
                break;
            case "note-text":
                NoteTextBox.Focus();
                break;
            case "goal-text":
                GoalTextBox.Focus();
                break;
            default:
                break;
        }
    }
}
