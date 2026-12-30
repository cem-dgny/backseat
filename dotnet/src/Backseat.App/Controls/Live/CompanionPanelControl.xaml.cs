using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Backseat.App.ViewModels;

namespace Backseat.App.Controls.Live;

public partial class CompanionPanelControl : UserControl
{
    private CompanionViewModel? _focusSubscribedViewModel;
    private bool _providerPickerFocusPending;

    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel),
        typeof(CompanionViewModel),
        typeof(CompanionPanelControl),
        new PropertyMetadata(null, OnViewModelChanged));

    public CompanionPanelControl()
    {
        InitializeComponent();
        PreviewKeyDown += OnPreviewKeyDown;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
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

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SubscribeFocusRequest();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        UnsubscribeFocusRequest();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsLoaded)
        {
            SubscribeFocusRequest();
        }
    }

    private void SubscribeFocusRequest()
    {
        CompanionViewModel? viewModel = DataContext as CompanionViewModel;
        if (ReferenceEquals(_focusSubscribedViewModel, viewModel))
        {
            return;
        }

        UnsubscribeFocusRequest();
        if (viewModel is null)
        {
            return;
        }

        _focusSubscribedViewModel = viewModel;
        viewModel.ProviderPickerFocusRequested += OnProviderPickerFocusRequested;
    }

    private void UnsubscribeFocusRequest()
    {
        _providerPickerFocusPending = false;
        if (_focusSubscribedViewModel is null)
        {
            return;
        }

        _focusSubscribedViewModel.ProviderPickerFocusRequested -= OnProviderPickerFocusRequested;
        _focusSubscribedViewModel = null;
    }

    private void OnProviderPickerFocusRequested()
    {
        if (!IsLoaded || _providerPickerFocusPending)
        {
            return;
        }

        _providerPickerFocusPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(TryFocusProviderPicker));
    }

    private void TryFocusProviderPicker()
    {
        _providerPickerFocusPending = false;
        if (!IsLoaded)
        {
            return;
        }

        UpdateLayout();
        if (!IsVisible)
        {
            return;
        }

        CompanionViewModel? viewModel = _focusSubscribedViewModel ?? DataContext as CompanionViewModel;
        if (viewModel is null || !viewModel.IsSessionSubView || !viewModel.ShowProviderSwitcher)
        {
            return;
        }

        ComboBox? providerCombo = FindProviderPickerCombo(this);
        if (providerCombo is null
            || !providerCombo.IsLoaded
            || providerCombo.Visibility != Visibility.Visible
            || !providerCombo.IsEnabled
            || !providerCombo.IsVisible
            || providerCombo.ActualWidth <= 0
            || providerCombo.ActualHeight <= 0)
        {
            return;
        }

        providerCombo.BringIntoView();
        providerCombo.Focus();
        Keyboard.Focus(providerCombo);
        FocusManager.SetFocusedElement(FocusManager.GetFocusScope(providerCombo), providerCombo);
    }

    private static ComboBox? FindProviderPickerCombo(DependencyObject root)
    {
        // The provider picker sits inside GroupedSectionControl's content scope, so it cannot
        // carry an x:Name here; locate it by its stable automation name instead.
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is ComboBox combo
                && string.Equals(
                    AutomationProperties.GetName(combo),
                    "Switch provider",
                    StringComparison.Ordinal))
            {
                return combo;
            }

            ComboBox? nested = FindProviderPickerCombo(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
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
