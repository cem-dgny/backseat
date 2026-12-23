using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Backseat.App.ViewModels;

namespace Backseat.App.Views;

public partial class CharacterView : UserControl
{
    private HistoryViewModel? _history;
    private bool _wasHistoryOpen;

    public CharacterView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
        SizeChanged += OnSizeChanged;
    }

    public bool HandleEscape()
    {
        return DataContext is CharacterViewModel viewModel && viewModel.HandleEscape();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachHistory();
        UpdateResponsive(ActualWidth);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        DetachHistory();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        DetachHistory();
        AttachHistory();
        UpdateResponsive(ActualWidth);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateResponsive(e.NewSize.Width);
    }

    private void UpdateResponsive(double width)
    {
        if (HistoryDrawer is null)
        {
            return;
        }

        Window? window = Window.GetWindow(this);
        double windowWidth = window?.ActualWidth ?? 0;
        double effectiveWidth = windowWidth > 0 ? windowWidth : width;
        HistoryDrawer.IsCompact = effectiveWidth > 0 && effectiveWidth < 880;
        HistoryDrawer.AvailableWidth = width > 0 ? width : effectiveWidth;
    }

    private void AttachHistory()
    {
        if (DataContext is not CharacterViewModel viewModel)
        {
            return;
        }

        HistoryViewModel history = viewModel.History;
        if (!ReferenceEquals(_history, history))
        {
            DetachHistory();
            _history = history;
            _history.PropertyChanged += OnHistoryPropertyChanged;
            _wasHistoryOpen = history.IsOpen;
        }
    }

    private void DetachHistory()
    {
        if (_history is not null)
        {
            _history.PropertyChanged -= OnHistoryPropertyChanged;
            _history = null;
        }
    }

    private void OnHistoryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_history is null)
        {
            return;
        }

        if (string.IsNullOrEmpty(e.PropertyName) || string.Equals(e.PropertyName, nameof(HistoryViewModel.IsOpen), StringComparison.Ordinal))
        {
            if (_wasHistoryOpen && !_history.IsOpen)
            {
                HistoryButton.Focus();
            }

            _wasHistoryOpen = _history.IsOpen;
        }
    }

    private void OnTabListPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not CharacterViewModel viewModel || viewModel.Tabs.Count == 0)
        {
            return;
        }

        int currentIndex = -1;
        for (int index = 0; index < viewModel.Tabs.Count; index++)
        {
            if (string.Equals(viewModel.Tabs[index].Id, viewModel.ActiveTabId, StringComparison.Ordinal))
            {
                currentIndex = index;
                break;
            }
        }

        if (currentIndex < 0)
        {
            return;
        }

        int nextIndex = e.Key switch
        {
            Key.Right => (currentIndex + 1) % viewModel.Tabs.Count,
            Key.Left => (currentIndex - 1 + viewModel.Tabs.Count) % viewModel.Tabs.Count,
            Key.Home => 0,
            Key.End => viewModel.Tabs.Count - 1,
            _ => -1,
        };
        if (nextIndex < 0)
        {
            return;
        }

        e.Handled = true;
        CharacterTabViewModel target = viewModel.Tabs[nextIndex];
        viewModel.SelectTab(target.Id);
        TabList.SelectedItem = target;
        if (TabList.ItemContainerGenerator.ContainerFromItem(target) is ListBoxItem container)
        {
            container.Focus();
        }
        else
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (TabList.ItemContainerGenerator.ContainerFromItem(target) is ListBoxItem created)
                {
                    created.Focus();
                }
            });
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && HandleEscape())
        {
            e.Handled = true;
        }
    }
}
