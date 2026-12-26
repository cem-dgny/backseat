using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Backseat.App.ViewModels;

namespace Backseat.App.Controls.Onboarding;

/// <summary>
/// Step 3 (Voice) onboarding control for microphone verification, local TTS
/// engine selection/download/preview, Supertonic language picking, and mute mode.
/// </summary>
public partial class OnboardingVoiceStepControl : UserControl
{
    private INotifyCollectionChanged? _subscribedDevices;
    private bool _syncQueued;

    public OnboardingVoiceStepControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        IsVisibleChanged += OnIsVisibleChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SyncInputDeviceSelection();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        UnsubscribeDevices();
        if (e.NewValue is OnboardingViewModel vm)
        {
            _subscribedDevices = vm.VoiceStep.InputDevices;
            _subscribedDevices.CollectionChanged += OnInputDevicesChanged;
            QueueSyncInputDeviceSelection();
        }
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            QueueSyncInputDeviceSelection();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        UnsubscribeDevices();
    }

    private void OnInputDevicesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        QueueSyncInputDeviceSelection();
    }

    private void QueueSyncInputDeviceSelection()
    {
        if (_syncQueued)
        {
            return;
        }

        _syncQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _syncQueued = false;
            SyncInputDeviceSelection();
        }, DispatcherPriority.Loaded);
    }

    private void SyncInputDeviceSelection()
    {
        if (DataContext is not OnboardingViewModel vm)
        {
            return;
        }

        // RefreshDevices clears and repopulates InputDevices without raising
        // PropertyChanged for SelectedInputDevice when the value is unchanged.
        // Force a clean ComboBox re-selection when SelectionBoxItem is blank so
        // the dropdown never displays empty.
        InputDeviceComboBox.GetBindingExpression(Selector.SelectedItemProperty)?.UpdateTarget();
        string desired = vm.VoiceStep.SelectedInputDevice;
        int matchIndex = vm.VoiceStep.InputDevices.IndexOf(desired);
        if (matchIndex >= 0
            && (InputDeviceComboBox.SelectedIndex != matchIndex
                || string.IsNullOrEmpty(InputDeviceComboBox.SelectionBoxItem?.ToString())))
        {
            InputDeviceComboBox.SelectedIndex = -1;
            InputDeviceComboBox.SelectedIndex = matchIndex;
        }
    }

    private void UnsubscribeDevices()
    {
        if (_subscribedDevices is not null)
        {
            _subscribedDevices.CollectionChanged -= OnInputDevicesChanged;
            _subscribedDevices = null;
        }
    }
}
