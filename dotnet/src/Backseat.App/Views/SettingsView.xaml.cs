using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Backseat.App.Controls.Settings;
using Backseat.App.ViewModels;

namespace Backseat.App.Views;

public partial class SettingsView : UserControl
{
    private const double CompactLayoutThreshold = 640;

    private Window? _window;
    private bool? _rowsStacked;
    private SettingsViewModel? _viewModel;
    private bool _pendingProfilesScroll;
    private bool _profilesScrollWatchersHooked;
    private string? _modelFilterQuery;

    public SettingsView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnIsVisibleChanged;
        DataContextChanged += OnDataContextChanged;
        ModelCombo.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(OnModelFilterTextChanged));
        ModelCombo.DropDownClosed += OnModelFilterDropDownClosed;
        ModelCombo.LostKeyboardFocus += OnModelComboLostKeyboardFocus;
        ApiKeyPasswordBox.PasswordChanged += OnApiKeyPasswordChanged;
        LostKeyboardFocus += OnLostKeyboardFocus;
        SizeChanged += OnSizeChanged;
    }

    private void OnLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_viewModel is null || !_viewModel.HasPendingDebouncedSave)
        {
            return;
        }

        _ = _viewModel.FlushPendingSaveAsync();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachWindow();
        AttachViewModel(DataContext as SettingsViewModel);
        UpdateResponsiveRows(ActualWidth);
        UpdateApiKeyPlaceholder();
        UpdateMarkerPosition();
        UpdateSpeechMarkerPosition();
        if (DataContext is SettingsViewModel viewModel && viewModel.HasPendingProfilesScroll)
        {
            _pendingProfilesScroll = true;
        }

        if (IsVisible)
        {
            StartLoadIfNeeded();
            SchedulePendingProfilesScroll();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _pendingProfilesScroll = false;
        UnhookProfilesScrollWatchers();
        DetachWindow();
        AttachViewModel(null);
        if (DataContext is SettingsViewModel viewModel)
        {
            _ = viewModel.FlushPendingSaveAsync();
            viewModel.StopMicTest();
            viewModel.StopVoicePreview();
        }
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            StartLoadIfNeeded();
            SchedulePendingProfilesScroll();
            return;
        }

        if (DataContext is SettingsViewModel viewModel)
        {
            _ = viewModel.FlushPendingSaveAsync();
            viewModel.StopMicTest();
            viewModel.StopVoicePreview();
        }
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is SettingsViewModel previous)
        {
            previous.ProfilesSectionRequested -= OnProfilesSectionRequested;
            _ = previous.FlushPendingSaveAsync();
            previous.StopMicTest();
            previous.StopVoicePreview();
        }

        _pendingProfilesScroll = false;
        UnhookProfilesScrollWatchers();

        if (e.NewValue is SettingsViewModel next)
        {
            next.ProfilesSectionRequested += OnProfilesSectionRequested;
            if (next.HasPendingProfilesScroll)
            {
                _pendingProfilesScroll = true;
                SchedulePendingProfilesScroll();
            }
        }

        AttachViewModel(e.NewValue as SettingsViewModel);
        _modelFilterQuery = null;
        RefreshModelFilter();
        UpdateApiKeyPlaceholder();
        UpdateMarkerPosition();
        UpdateSpeechMarkerPosition();

        if (IsLoaded && IsVisible)
        {
            StartLoadIfNeeded();
        }
    }

    private void AttachViewModel(SettingsViewModel? viewModel)
    {
        if (ReferenceEquals(_viewModel, viewModel))
        {
            return;
        }

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.ClearApiKeyInputRequested -= OnClearApiKeyInputRequested;
        }

        _viewModel = viewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.ClearApiKeyInputRequested += OnClearApiKeyInputRequested;
            if (_rowsStacked is bool stacked)
            {
                _viewModel.IsCompactVoiceEngineTable = stacked;
            }
        }
    }

    private void OnClearApiKeyInputRequested(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() =>
            {
                ApiKeyPasswordBox.Clear();
                UpdateApiKeyPlaceholder();
            });
            return;
        }

        ApiKeyPasswordBox.Clear();
        UpdateApiKeyPlaceholder();
    }

    private void OnApiKeyPasswordChanged(object sender, RoutedEventArgs e)
    {
        UpdateApiKeyPlaceholder();
    }

    private void UpdateApiKeyPlaceholder()
    {
        if (ApiKeyPlaceholderText is null || ApiKeyPasswordBox is null)
        {
            return;
        }

        bool show = _viewModel is { IsLocalProvider: true }
            && ApiKeyPasswordBox.Password.Length == 0;
        ApiKeyPlaceholderText.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSaveApiKeyClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        _viewModel.SaveApiKey(ApiKeyPasswordBox.Password);
    }

    private async void OnTestApiKeyClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        string password = ApiKeyPasswordBox.Password;
        await _viewModel.TestApiKeyConnectionAsync(password).ConfigureAwait(true);
    }

    private void OnApiKeyPasswordBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _viewModel is not null)
        {
            e.Handled = true;
            _viewModel.SaveApiKey(ApiKeyPasswordBox.Password);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsViewModel.ActiveSection))
        {
            ContentScroll.ScrollToTop();
            UpdateMarkerPosition();
            UpdateSpeechMarkerPosition();
            return;
        }

        if (e.PropertyName is nameof(SettingsViewModel.IsLocalProvider)
            or nameof(SettingsViewModel.ApiKeyPlaceholder)
            or null
            or "")
        {
            UpdateApiKeyPlaceholder();
        }

        if (e.PropertyName is nameof(SettingsViewModel.SilenceThresholdMarkerFraction)
            or nameof(SettingsViewModel.ShowSilenceThresholdMarker)
            or nameof(SettingsViewModel.ShowRmsThresholdSettings)
            or nameof(SettingsViewModel.ShowMicTestMeter)
            or null
            or "")
        {
            UpdateMarkerPosition();
        }

        if (e.PropertyName is nameof(SettingsViewModel.VadThresholdMarkerFraction)
            or nameof(SettingsViewModel.VadThresholdValue)
            or nameof(SettingsViewModel.ShowVadThresholdMarker)
            or nameof(SettingsViewModel.ShowVadThresholdSettings)
            or nameof(SettingsViewModel.ShowSpeechProbabilityMeter)
            or nameof(SettingsViewModel.SpeechProbabilityBarFraction)
            or nameof(SettingsViewModel.VadThresholdLabel)
            or null
            or "")
        {
            UpdateSpeechMarkerPosition();
        }
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateResponsiveRows(e.NewSize.Width);
    }

    private void UpdateResponsiveRows(double width)
    {
        bool stacked = width > 0 && width < CompactLayoutThreshold;
        if (_rowsStacked == stacked)
        {
            return;
        }

        _rowsStacked = stacked;
        PinnedBannerGrid.Margin = stacked
            ? new Thickness(16, 0, 16, 0)
            : new Thickness(24, 0, 24, 0);
        ContentMeasureGrid.Margin = stacked
            ? new Thickness(16, 16, 16, 24)
            : new Thickness(24, 20, 24, 24);

        ProviderRow.IsCompactStacked = stacked;
        CodexAccountRow.IsCompactStacked = stacked;
        GeminiSearchGroundingRow.IsCompactStacked = stacked;
        ApiBaseUrlRow.IsCompactStacked = stacked;
        LocalPresetRow.IsCompactStacked = stacked;
        LocalServerUrlRow.IsCompactStacked = stacked;
        EffortRow.IsCompactStacked = stacked;
        MaxTurnsRow.IsCompactStacked = stacked;
        IdleResetRow.IsCompactStacked = stacked;
        CompactAtTurnsRow.IsCompactStacked = stacked;
        CompactIdleRow.IsCompactStacked = stacked;
        OutputHeadsetRow.IsCompactStacked = stacked;
        RecordingModeRow.IsCompactStacked = stacked;
        TtsSpeedRow.IsCompactStacked = stacked;
        SttDeviceRow.IsCompactStacked = stacked;
        TtsDeviceRow.IsCompactStacked = stacked;
        SupertonicStepsRow.IsCompactStacked = stacked;
        ZonosUseGpuRow.IsCompactStacked = stacked;
        ZonosIdleUnloadRow.IsCompactStacked = stacked;
        SilenceStopRow.IsCompactStacked = stacked;
        SilenceThresholdRow.IsCompactStacked = stacked;
        MinSpeechRow.IsCompactStacked = stacked;
        NoSpeechTimeoutRow.IsCompactStacked = stacked;
        ClientLogPathRow.IsCompactStacked = stacked;
        TradeLeagueRow.IsCompactStacked = stacked;

        ControllerEnabledRow.IsCompactStacked = stacked;
        ControllerDeviceRow.IsCompactStacked = stacked;
        ControllerGlyphStyleRow.IsCompactStacked = stacked;
        ControllerActivationModeRow.IsCompactStacked = stacked;
        ControllerHoldThresholdRow.IsCompactStacked = stacked;
        ControllerVoiceTriggerRow.IsCompactStacked = stacked;
        ControllerConversationRow.IsCompactStacked = stacked;
        ControllerPttVisionRow.IsCompactStacked = stacked;
        ControllerStopSpeakingRow.IsCompactStacked = stacked;
        ControllerToggleMuteRow.IsCompactStacked = stacked;
        ControllerPttClipboardRow.IsCompactStacked = stacked;
        ControllerPttVoiceOnlyRow.IsCompactStacked = stacked;
        ControllerSnapVisionRow.IsCompactStacked = stacked;
        SteamInputTipExpander.MaxWidth = stacked ? 440 : 520;

        if (_viewModel is not null)
        {
            _viewModel.IsCompactVoiceEngineTable = stacked;
        }

        if (stacked)
        {
            ApplyStackedRow(InputMicHeader, InputMicControls, width: double.NaN, HorizontalAlignment.Left);
            ApplyStackedRow(TtsVoiceHeader, TtsVoiceControls, width: double.NaN, HorizontalAlignment.Stretch);
            ApplyStackedRow(TtsVolumeHeader, TtsVolumeControls, width: double.NaN, HorizontalAlignment.Left);
            ApplyStackedRow(ChimesHeader, ChimesControls, width: double.NaN, HorizontalAlignment.Left);
            ApplyStackedRow(ModelHeader, ModelControls, width: double.NaN, HorizontalAlignment.Stretch);
            ApplyStackedRow(SilenceDetectorHeader, SilenceDetectorControls, width: double.NaN, HorizontalAlignment.Stretch);
            SilenceDetectorCombo.Width = double.NaN;
            SilenceDetectorCombo.MinWidth = 0;
            ApplyStackedRow(VadThresholdHeader, VadThresholdControls, width: double.NaN, HorizontalAlignment.Stretch);
        }
        else
        {
            ApplyHorizontalRow(InputMicHeader, InputMicControls, width: double.NaN, HorizontalAlignment.Right);
            ApplyHorizontalRow(TtsVoiceHeader, TtsVoiceControls, width: 364, HorizontalAlignment.Stretch);
            ApplyHorizontalRow(TtsVolumeHeader, TtsVolumeControls, width: 240, HorizontalAlignment.Right);
            ApplyHorizontalRow(ChimesHeader, ChimesControls, width: double.NaN, HorizontalAlignment.Stretch);
            ApplyHorizontalRow(ModelHeader, ModelControls, width: 280, HorizontalAlignment.Stretch);
            ApplyHorizontalRow(SilenceDetectorHeader, SilenceDetectorControls, width: 280, HorizontalAlignment.Stretch);
            SilenceDetectorCombo.Width = 280;
            SilenceDetectorCombo.MinWidth = 260;
            ApplyHorizontalRow(VadThresholdHeader, VadThresholdControls, width: 280, HorizontalAlignment.Stretch);
        }
    }

    private void OnVoiceEngineCardClipHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0 || e.NewSize.Height <= 0)
        {
            return;
        }

        VoiceEngineCardClipHost.Clip = new RectangleGeometry(
            new Rect(0, 0, e.NewSize.Width, e.NewSize.Height),
            9,
            9);
    }

    private static void ApplyStackedRow(
        FrameworkElement header,
        FrameworkElement controls,
        double width,
        HorizontalAlignment alignment)
    {
        Grid.SetRow(controls, 1);
        Grid.SetColumn(controls, 0);
        Grid.SetColumnSpan(controls, 2);
        controls.Width = width;
        controls.HorizontalAlignment = alignment;
        controls.Margin = new Thickness(0, 0, 0, 12);
        header.Margin = new Thickness(0, 12, 0, 4);
    }

    private static void ApplyHorizontalRow(
        FrameworkElement header,
        FrameworkElement controls,
        double width,
        HorizontalAlignment alignment)
    {
        Grid.SetRow(controls, 0);
        Grid.SetColumn(controls, 1);
        Grid.SetColumnSpan(controls, 1);
        controls.Width = width;
        controls.HorizontalAlignment = alignment;
        controls.Margin = new Thickness(0);
        header.Margin = new Thickness(0, 12, 16, 12);
    }

    private void OnMeterSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateMarkerPosition();
    }

    private void OnSpeechMeterSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateSpeechMarkerPosition();
    }

    private void UpdateMarkerPosition()
    {
        double fraction = _viewModel?.SilenceThresholdMarkerFraction ?? 0;
        double clamped = double.IsFinite(fraction) ? Math.Clamp(fraction, 0.0, 1.0) : 0;
        double travel = Math.Max(0, MeterHost.ActualWidth - ThresholdMarker.Width);
        ThresholdMarker.Margin = new Thickness(travel * clamped, 0, 0, 0);
    }

    private void UpdateSpeechMarkerPosition()
    {
        if (SpeechMeterHost.ActualWidth <= 0)
        {
            return;
        }

        double fraction = _viewModel?.VadThresholdMarkerFraction ?? 0.5;
        double clamped = double.IsFinite(fraction) ? Math.Clamp(fraction, 0.0, 1.0) : 0;
        double travel = Math.Max(0, SpeechMeterHost.ActualWidth - VadThresholdMarker.Width);
        VadThresholdMarker.Margin = new Thickness(travel * clamped, 0, 0, 0);
    }

    private void OnModelFilterTextChanged(object sender, TextChangedEventArgs e)
    {
        if (!ModelCombo.IsKeyboardFocusWithin && !ModelCombo.IsDropDownOpen)
        {
            return;
        }

        string text = ((e.OriginalSource as TextBox)?.Text ?? ModelCombo.Text ?? string.Empty).Trim();
        _modelFilterQuery = text.Length == 0 ? null : text;
        RefreshModelFilter();
    }

    private void OnModelFilterDropDownClosed(object? sender, EventArgs e)
    {
        if (_modelFilterQuery is null)
        {
            return;
        }

        _modelFilterQuery = null;
        RefreshModelFilter();
    }

    private void OnModelComboLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (ModelCombo.IsDropDownOpen || _modelFilterQuery is null)
        {
            return;
        }

        _modelFilterQuery = null;
        RefreshModelFilter();
    }

    private void RefreshModelFilter()
    {
        if (ModelCombo.ItemsSource is null)
        {
            return;
        }

        ICollectionView view = CollectionViewSource.GetDefaultView(ModelCombo.ItemsSource);
        if (view is null)
        {
            return;
        }

        string? query = _modelFilterQuery;
        if (string.IsNullOrWhiteSpace(query))
        {
            view.Filter = null;
        }
        else
        {
            view.Filter = item => item is SettingOption option
                && (option.Label.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || option.Value.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        view.Refresh();
    }

    private void OnProfilesSectionRequested(object? sender, EventArgs e)
    {
        _pendingProfilesScroll = true;
        SchedulePendingProfilesScroll();
    }

    private void SchedulePendingProfilesScroll()
    {
        if (!_pendingProfilesScroll)
        {
            return;
        }

        HookProfilesScrollWatchers();
        TryScheduleProfilesScroll();
    }

    private void HookProfilesScrollWatchers()
    {
        if (_profilesScrollWatchersHooked)
        {
            return;
        }

        _profilesScrollWatchersHooked = true;
        ProfilesSection.IsVisibleChanged += OnProfilesSectionVisibilityChanged;
        ProfilesSection.LayoutUpdated += OnProfilesSectionLayoutUpdated;
    }

    private void UnhookProfilesScrollWatchers()
    {
        if (!_profilesScrollWatchersHooked)
        {
            return;
        }

        _profilesScrollWatchersHooked = false;
        ProfilesSection.IsVisibleChanged -= OnProfilesSectionVisibilityChanged;
        ProfilesSection.LayoutUpdated -= OnProfilesSectionLayoutUpdated;
    }

    private void OnProfilesSectionVisibilityChanged(object? sender, DependencyPropertyChangedEventArgs e)
    {
        TryScheduleProfilesScroll();
    }

    private void OnProfilesSectionLayoutUpdated(object? sender, EventArgs e)
    {
        TryScheduleProfilesScroll();
    }

    private void TryScheduleProfilesScroll()
    {
        if (!_pendingProfilesScroll
            || !IsLoaded
            || !IsVisible
            || ProfilesSection.Visibility != Visibility.Visible
            || ProfilesSection.ActualHeight <= 0)
        {
            return;
        }

        _pendingProfilesScroll = false;
        UnhookProfilesScrollWatchers();
        if (DataContext is SettingsViewModel viewModel)
        {
            viewModel.ClearPendingProfilesScroll();
        }

        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
        {
            if (!IsLoaded || !IsVisible || ProfilesSection.Visibility != Visibility.Visible)
            {
                return;
            }

            UpdateLayout();
            ProfilesSection.BringIntoView();
        }));
    }

    private void StartLoadIfNeeded()
    {
        if (DataContext is SettingsViewModel viewModel)
        {
            _ = viewModel.ActivateAsync();
        }
    }

    private void AttachWindow()
    {
        Window? window = Window.GetWindow(this);
        if (ReferenceEquals(window, _window))
        {
            return;
        }

        DetachWindow();
        _window = window;
        if (_window is not null)
        {
            _window.PreviewKeyDown += OnWindowPreviewKeyDown;
            _window.PreviewMouseDown += OnWindowPreviewMouseDown;
            _window.Closed += OnWindowClosed;
        }
    }

    private void DetachWindow()
    {
        if (_window is null)
        {
            return;
        }

        _window.PreviewKeyDown -= OnWindowPreviewKeyDown;
        _window.PreviewMouseDown -= OnWindowPreviewMouseDown;
        _window.Closed -= OnWindowClosed;
        _window = null;
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _pendingProfilesScroll = false;
        UnhookProfilesScrollWatchers();
        if (DataContext is SettingsViewModel viewModel)
        {
            viewModel.ProfilesSectionRequested -= OnProfilesSectionRequested;
            _ = viewModel.FlushPendingSaveAsync();
            viewModel.StopMicTest();
            viewModel.StopVoicePreview();
        }

        AttachViewModel(null);
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not SettingsViewModel viewModel)
        {
            return;
        }

        if (viewModel.Recorder.IsRecording)
        {
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.ImeProcessed)
            {
                key = e.ImeProcessedKey;
            }

            ModifierKeys modifiers = Keyboard.Modifiers;
            bool handled = viewModel.HandleKeyInput(
                key.ToString(),
                (modifiers & ModifierKeys.Control) == ModifierKeys.Control,
                (modifiers & ModifierKeys.Shift) == ModifierKeys.Shift,
                (modifiers & ModifierKeys.Alt) == ModifierKeys.Alt,
                e.IsRepeat);
            if (handled)
            {
                e.Handled = true;
            }

            return;
        }

        if (!e.Handled && e.Key == Key.Escape && !IsInsideOpenComboBox(e.OriginalSource as DependencyObject))
        {
            if (viewModel.HandleEscape())
            {
                e.Handled = true;
            }
        }
    }

    private static bool IsInsideOpenComboBox(DependencyObject? source)
    {
        DependencyObject? current = source;
        while (current is not null)
        {
            if (current is ComboBox { IsDropDownOpen: true })
            {
                return true;
            }

            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return false;
    }

    private void OnWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not SettingsViewModel viewModel || !viewModel.Recorder.IsRecording)
        {
            return;
        }

        bool onControl = IsOnKeybindControl(e.OriginalSource as DependencyObject);
        ModifierKeys modifiers = Keyboard.Modifiers;
        bool handled = viewModel.HandleMouseDown(
            (int)e.ChangedButton,
            (modifiers & ModifierKeys.Control) == ModifierKeys.Control,
            (modifiers & ModifierKeys.Shift) == ModifierKeys.Shift,
            (modifiers & ModifierKeys.Alt) == ModifierKeys.Alt,
            onControl);
        if (handled)
        {
            e.Handled = true;
        }
    }

    private static bool IsOnKeybindControl(DependencyObject? source)
    {
        DependencyObject? current = source;
        while (current is not null)
        {
            if (current is Button button && button.DataContext is KeybindFieldViewModel)
            {
                return true;
            }

            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return false;
    }
}
