using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Backseat.App.ViewModels;

namespace Backseat.App.Views;

/// <summary>
/// Full-panel first-run hybrid onboarding wizard view (Batch Q). Designed to
/// render calmly at both 1280x800 and 560x800 inside <c>MainWindow</c>.
/// </summary>
public partial class OnboardingView : UserControl
{
    private OnboardingViewModel? _subscribedVm;

    public OnboardingView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateCompactState(ActualWidth);
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_subscribedVm is not null)
        {
            _subscribedVm.ClearApiKeyRequested -= OnClearApiKeyRequested;
            _subscribedVm = null;
        }

        if (e.NewValue is OnboardingViewModel vm)
        {
            _subscribedVm = vm;
            _subscribedVm.ClearApiKeyRequested += OnClearApiKeyRequested;
            UpdateCompactState(ActualWidth);
        }
    }

    private void OnViewSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateCompactState(e.NewSize.Width);
    }

    private void UpdateCompactState(double width)
    {
        if (width > 0 && DataContext is OnboardingViewModel vm)
        {
            vm.IsCompact = width < 640;
        }
    }

    private void OnClearApiKeyRequested(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(ApiKeyPasswordBox.Clear);
            return;
        }

        ApiKeyPasswordBox.Clear();
    }

    private async void OnTestAndConnectClick(object sender, RoutedEventArgs e)
    {
        await SubmitApiKeyAsync().ConfigureAwait(true);
    }

    private async void OnTestLocalServerClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is OnboardingViewModel vm)
        {
            await vm.TestAndConnectLocalServerAsync().ConfigureAwait(true);
        }
    }

    private async void OnApiKeyPasswordBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await SubmitApiKeyAsync().ConfigureAwait(true);
        }
    }

    private void OnClearApiKeyClick(object sender, RoutedEventArgs e)
    {
        ApiKeyPasswordBox.Clear();
        ApiKeyPasswordBox.Focus();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DataContext is OnboardingViewModel vm && vm.HandleEscape())
        {
            e.Handled = true;
        }
    }

    private async Task SubmitApiKeyAsync()
    {
        if (DataContext is not OnboardingViewModel vm)
        {
            return;
        }

        string password = ApiKeyPasswordBox.Password;
        await vm.TestAndConnectApiKeyAsync(password).ConfigureAwait(true);
    }
}
