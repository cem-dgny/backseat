using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Backseat.App.Controls.Common;
using Backseat.App.Controls.Settings;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.App.Views.Diagnostics;
using Backseat.Core.Contracts;
using Backseat.Windows.Input;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class SettingsControllerUiTests
{
    [Fact]
    public void Disabled_by_default_shows_only_toggle_row_and_omits_summary_suffix()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                var controllerService = new FakeControllerService(connected: false);
                var configService = new ControllerFakeConfigService();
                using SettingsViewModel vm = CreateLoadedViewModel(configService, controllerService);
                vm.OpenSection(SettingsSection.Hotkeys);

                Assert.False(vm.ControllerEnabled);
                Assert.DoesNotContain("Controller on", vm.HotkeysSummaryText, StringComparison.Ordinal);
                Assert.False(vm.HasConnectedController);
                Assert.Equal(UiState.Starting, vm.ControllerStatusDotState);
                Assert.Contains("No controller detected", vm.ControllerStatusText, StringComparison.Ordinal);

                var view = new SettingsView { DataContext = vm };
                byte[] png = VisualFixture.RenderPng(view, 1280, 800);
                Assert.NotEmpty(png);

                var enabledRow = Assert.IsType<SettingRowControl>(view.FindName("ControllerEnabledRow"));
                var toggle = Assert.IsType<CheckBox>(enabledRow.RowContent);
                var expanded = Assert.IsType<StackPanel>(view.FindName("ControllerExpandedPanel"));
                Assert.Equal(Visibility.Visible, enabledRow.Visibility);
                Assert.Equal(Visibility.Visible, toggle.Visibility);
                Assert.Equal(Visibility.Collapsed, expanded.Visibility);
                Assert.Equal(0, expanded.ActualHeight);
                AssertNoHorizontalOverflow(view, 1280);
            });
        });
    }

    [Fact]
    public void Enabling_controller_reveals_controls_patches_config_without_restart_and_updates_summary()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                var controllerService = new FakeControllerService(connected: true);
                var configService = new ControllerFakeConfigService();
                using SettingsViewModel vm = CreateLoadedViewModel(configService, controllerService);
                vm.OpenSection(SettingsSection.Hotkeys);

                var view = new SettingsView { DataContext = vm };
                VisualFixture.RenderPng(view, 1280, 800);

                var expanded = Assert.IsType<StackPanel>(view.FindName("ControllerExpandedPanel"));
                var holdPanel = Assert.IsType<StackPanel>(view.FindName("ControllerHoldThresholdPanel"));
                var restartBanner = Assert.IsType<Border>(view.FindName("RestartBanner"));

                Assert.Equal(Visibility.Collapsed, expanded.Visibility);

                vm.ControllerEnabled = true;
                FlushDispatcher(view);

                Assert.True(vm.ControllerEnabled);
                Assert.Contains("Controller on", vm.HotkeysSummaryText, StringComparison.Ordinal);
                Assert.Equal(Visibility.Visible, expanded.Visibility);
                Assert.Equal(Visibility.Collapsed, holdPanel.Visibility);
                Assert.Equal(Visibility.Collapsed, restartBanner.Visibility);
                Assert.False(vm.HasRestartRequired);
                Assert.True(vm.HasConnectedController);
                Assert.Equal(UiState.Ready, vm.ControllerStatusDotState);
                Assert.Equal("Xbox Controller (Slot 1)", vm.ControllerStatusText);

                ConfigPatch lastPatch = Assert.Single(configService.Patches);
                Assert.NotNull(lastPatch.ControllerHotkeys);
                Assert.Equal(true, lastPatch.ControllerHotkeys!.Enabled);

                Assert.True(expanded.ActualHeight > 0);
                AssertNoHorizontalOverflow(view, 1280);
            });
        });
    }

    [Fact]
    public void Apply_safe_preset_sets_expected_chords_and_patches_without_restart()
    {
        var controllerService = new FakeControllerService(connected: true);
        var configService = new ControllerFakeConfigService();
        using SettingsViewModel vm = CreateLoadedViewModel(configService, controllerService);
        vm.ControllerEnabled = true;

        Assert.False(vm.HasAnyControllerBinding);

        vm.ApplySafeControllerPresetCommand.Execute(null);

        Assert.True(vm.HasAnyControllerBinding);
        Assert.Equal("VIEW+DPAD_UP", vm.ControllerConversationBind.CanonicalBinding);
        Assert.Equal("VIEW+DPAD_RIGHT", vm.ControllerPttVisionBind.CanonicalBinding);
        Assert.Equal("VIEW+DPAD_DOWN", vm.ControllerStopSpeakingBind.CanonicalBinding);
        Assert.Equal("VIEW+DPAD_LEFT", vm.ControllerToggleMuteBind.CanonicalBinding);
        Assert.False(vm.HasRestartRequired);

        ConfigPatch presetPatch = configService.Patches[^1];
        Assert.NotNull(presetPatch.ControllerHotkeys);
        Assert.Equal("VIEW+DPAD_UP", presetPatch.ControllerHotkeys!.Conversation);
        Assert.Equal("VIEW+DPAD_RIGHT", presetPatch.ControllerHotkeys.PttVision);
        Assert.Equal("VIEW+DPAD_DOWN", presetPatch.ControllerHotkeys.StopSpeaking);
        Assert.Equal("VIEW+DPAD_LEFT", presetPatch.ControllerHotkeys.ToggleMute);
    }

    [Fact]
    public void Selecting_long_press_reveals_hold_threshold_slider_and_device_slot_option_maps_cleanly()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                var controllerService = new FakeControllerService(connected: true);
                var configService = new ControllerFakeConfigService();
                using SettingsViewModel vm = CreateLoadedViewModel(configService, controllerService);
                vm.OpenSection(SettingsSection.Hotkeys);
                vm.ControllerEnabled = true;

                var view = new SettingsView { DataContext = vm };
                VisualFixture.RenderPng(view, 1280, 800);

                var holdPanel = Assert.IsType<StackPanel>(view.FindName("ControllerHoldThresholdPanel"));
                Assert.False(vm.IsControllerLongPress);
                Assert.Equal(Visibility.Collapsed, holdPanel.Visibility);
                Assert.Equal("400 ms", vm.ControllerHoldThresholdLabel);

                vm.ControllerActivationMode = "long_press";
                FlushDispatcher(view);

                Assert.True(vm.IsControllerLongPress);
                Assert.Equal(Visibility.Visible, holdPanel.Visibility);
                Assert.True(holdPanel.ActualHeight > 0);

                vm.ControllerHoldThresholdMs = 550;
                Assert.Equal("550 ms", vm.ControllerHoldThresholdLabel);

                vm.ControllerDeviceOptionValue = "slot:2";
                Assert.Equal("slot", vm.ControllerDeviceMode);
                Assert.Equal(2, vm.ControllerDeviceSlot);
                Assert.Equal("slot:2", vm.ControllerDeviceOptionValue);

                vm.ControllerDeviceOptionValue = "auto";
                Assert.Equal("auto", vm.ControllerDeviceMode);
                Assert.Equal("auto", vm.ControllerDeviceOptionValue);
            });
        });
    }

    [Fact]
    public void Escape_cancels_active_controller_recorder_before_returning_to_overview()
    {
        var controllerService = new FakeControllerService(connected: true);
        var configService = new ControllerFakeConfigService();
        using SettingsViewModel vm = CreateLoadedViewModel(configService, controllerService);
        vm.OpenSection(SettingsSection.Hotkeys);
        vm.ControllerEnabled = true;

        vm.ControllerConversationBind.RecordCommand.Execute(null);
        Assert.True(vm.ControllerRecorder.IsRecording);
        Assert.True(controllerService.SuppressDispatch);

        // First Escape cancels controller recording while staying on Hotkeys.
        bool handledFirst = vm.HandleEscape();
        Assert.True(handledFirst);
        Assert.False(vm.ControllerRecorder.IsRecording);
        Assert.False(controllerService.SuppressDispatch);
        Assert.Equal(SettingsSection.Hotkeys, vm.ActiveSection);

        // Second Escape navigates back to Settings Overview.
        bool handledSecond = vm.HandleEscape();
        Assert.True(handledSecond);
        Assert.Equal(SettingsSection.Overview, vm.ActiveSection);
    }

    [Fact]
    public void Duplicate_controller_chord_is_rejected_and_preserves_existing_binding()
    {
        var controllerService = new FakeControllerService(connected: true);
        var configService = new ControllerFakeConfigService();
        using SettingsViewModel vm = CreateLoadedViewModel(configService, controllerService);
        vm.ControllerEnabled = true;
        vm.ApplySafeControllerPresetCommand.Execute(null);

        vm.ControllerPttVisionBind.RecordCommand.Execute(null);
        vm.ControllerRecorder.ProcessSample(Pad(ControllerButtons.View | ControllerButtons.DpadUp, packet: 1), 1.000);
        vm.ControllerRecorder.ProcessSample(Pad(ControllerButtons.None, packet: 2), 1.060);

        Assert.True(vm.ControllerPttVisionBind.HasError);
        Assert.Contains("Conversation mode", vm.ControllerPttVisionBind.ErrorText, StringComparison.Ordinal);
        Assert.Equal("VIEW+DPAD_RIGHT", vm.ControllerPttVisionBind.CanonicalBinding);
    }

    [Fact]
    public void Status_changed_from_service_updates_live_status_and_dot_state()
    {
        var controllerService = new FakeControllerService(connected: false);
        var configService = new ControllerFakeConfigService();
        using SettingsViewModel vm = CreateLoadedViewModel(configService, controllerService);

        Assert.False(vm.HasConnectedController);
        Assert.Equal(UiState.Starting, vm.ControllerStatusDotState);

        controllerService.RaiseStatusChanged(connected: true);

        Assert.True(vm.HasConnectedController);
        Assert.Equal(UiState.Ready, vm.ControllerStatusDotState);
        Assert.Equal("Xbox Controller (Slot 1)", vm.ControllerStatusText);
    }

    [Fact]
    public void Hotkey_diagnostics_window_shows_live_controller_readout_and_unsubscribes_on_close()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                var controllerService = new FakeControllerService(connected: true);
                var window = new HotkeyDiagnosticsWindow(
                    new HotkeyDiagnostics(),
                    TimeSpan.FromSeconds(60),
                    logger: null,
                    controllerHotkeys: controllerService)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                };
                try
                {
                    Assert.True(window.HasControllerDiagnostics);
                    Assert.Equal(UiState.Ready, window.ControllerDotState);
                    Assert.Equal("Xbox Controller (Slot 1)", window.ControllerStatusLine);
                    Assert.Equal("Buttons: none", window.ControllerButtonsLine);

                    // Invoke Loaded lifecycle cleanly without showing on primary monitor.
                    window.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                    FlushDispatcher(window);
                    Assert.True(controllerService.HasRawInputSubscribers);
                    Assert.True(controllerService.HasStatusSubscribers);

                    controllerService.RaiseRawInput(Pad(ControllerButtons.View | ControllerButtons.DpadUp, packet: 2));
                    WaitForDispatcherCondition(
                        window,
                        () => window.ControllerButtonsLine.Contains("View + D-Pad Up", StringComparison.Ordinal),
                        TimeSpan.FromSeconds(15));
                    Assert.Contains("View + D-Pad Up", window.ControllerButtonsLine, StringComparison.Ordinal);
                    Assert.Contains(window.Lines, line => line.Contains("View + D-Pad Up", StringComparison.Ordinal));

                    window.Close();
                    FlushDispatcher(window);
                    Assert.False(controllerService.HasRawInputSubscribers);
                    Assert.False(controllerService.HasStatusSubscribers);
                }
                finally
                {
                    if (window.IsVisible || controllerService.HasRawInputSubscribers || controllerService.HasStatusSubscribers)
                    {
                        window.Close();
                    }
                }
            });
        });
    }

    [Fact]
    public void Settings_hotkeys_renders_offscreen_at_wide_and_compact_widths_without_overflow_or_binding_errors()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                var controllerService = new FakeControllerService(connected: true);
                var configService = new ControllerFakeConfigService();
                using SettingsViewModel vm = CreateLoadedViewModel(configService, controllerService);
                vm.OpenSection(SettingsSection.Hotkeys);

                var view = new SettingsView { DataContext = vm };
                var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                var moreExpander = Assert.IsType<Expander>(view.FindName("MoreControllerActionsExpander"));
                var steamExpander = Assert.IsType<Expander>(view.FindName("SteamInputTipExpander"));

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    // Controller disabled
                    vm.ControllerEnabled = false;
                    byte[] disabledPng = VisualFixture.RenderPng(view, width, height);
                    Assert.NotEmpty(disabledPng);
                    AssertNoHorizontalOverflow(view, width);
                    Assert.True(
                        scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                        $"Width {width} (disabled): extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");

                    // Controller enabled with safe preset and long-press slider expanded
                    vm.ControllerEnabled = true;
                    vm.ApplySafeControllerPresetCommand.Execute(null);
                    vm.ControllerActivationMode = "long_press";
                    moreExpander.IsExpanded = false;
                    steamExpander.IsExpanded = false;
                    byte[] enabledPng = VisualFixture.RenderPng(view, width, height);
                    Assert.NotEmpty(enabledPng);
                    AssertNoHorizontalOverflow(view, width);
                    Assert.True(
                        scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                        $"Width {width} (enabled): extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");

                    // Expand both secondary expanders at this width
                    moreExpander.IsExpanded = true;
                    steamExpander.IsExpanded = true;
                    byte[] expandedPng = VisualFixture.RenderPng(view, width, height);
                    Assert.NotEmpty(expandedPng);
                    AssertNoHorizontalOverflow(view, width);
                    Assert.True(
                        scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                        $"Width {width} (expanders open): extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");
                }
            });
        });
    }

    private static SettingsViewModel CreateLoadedViewModel(
        ControllerFakeConfigService configService,
        FakeControllerService controllerService)
    {
        var dispatcher = new ImmediateUiDispatcher();
        var toasts = new ToastService(dispatcher);
        var vm = new SettingsViewModel(
            dispatcher,
            toasts,
            configService,
            new StubAudioDeviceService(),
            autoSaveDebounceDelay: TimeSpan.Zero,
            controllerHotkeys: controllerService);
        vm.LoadAsync().GetAwaiter().GetResult();
        return vm;
    }

    private static GamepadSlotSnapshot Pad(
        ControllerButtons buttons,
        string deviceId = "xinput:0",
        int slotIndex = 0,
        string family = "xbox",
        bool connected = true,
        uint packet = 1)
    {
        return new GamepadSlotSnapshot(
            DeviceId: deviceId,
            SlotIndex: slotIndex,
            DisplayName: $"Xbox Controller (Slot {slotIndex + 1})",
            DetectedFamily: family,
            Connected: connected,
            PacketNumber: packet,
            Buttons: buttons);
    }

    private static void FlushDispatcher(FrameworkElement element)
    {
        Dispatcher dispatcher = element.Dispatcher;
        if (dispatcher.CheckAccess())
        {
            var frame = new DispatcherFrame();
            dispatcher.BeginInvoke(
                DispatcherPriority.ContextIdle,
                new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }
        else
        {
            dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        }

        element.UpdateLayout();
    }

    private static void WaitForDispatcherCondition(
        FrameworkElement element,
        Func<bool> condition,
        TimeSpan timeout)
    {
        Dispatcher dispatcher = element.Dispatcher;
        DateTime deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException(
                    $"Dispatcher condition was not satisfied within {timeout.TotalSeconds:0.#}s.");
            }

            FlushDispatcher(element);
            if (condition())
            {
                return;
            }

            var frame = new DispatcherFrame();
            var delay = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(10),
            };
            delay.Tick += (_, _) =>
            {
                delay.Stop();
                frame.Continue = false;
            };
            delay.Start();
            Dispatcher.PushFrame(frame);
        }
    }

    private static void AssertNoHorizontalOverflow(FrameworkElement root, double maxWidth)
    {
        double tolerance = 1.5;
        foreach (FrameworkElement element in EnumerateVisualTree(root))
        {
            if (!element.IsVisible || element.ActualWidth <= 0)
            {
                continue;
            }

            if (element is TextBlock or Button or ComboBox or CheckBox or Slider or ControllerBindRowControl)
            {
                Rect bounds = element.TransformToAncestor(root)
                    .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                Assert.True(
                    bounds.Right <= maxWidth + tolerance,
                    $"Element {element.GetType().Name} ('{element.Name}') right edge {bounds.Right:0.0} exceeded width {maxWidth}.");
            }
        }
    }

    private static IEnumerable<FrameworkElement> EnumerateVisualTree(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement fe)
            {
                yield return fe;
            }

            foreach (FrameworkElement descendant in EnumerateVisualTree(child))
            {
                yield return descendant;
            }
        }
    }

    private static void RunWithBindingTrace(Action action)
    {
        TraceSource dataBinding = PresentationTraceSources.DataBindingSource;
        SourceLevels previousLevel = dataBinding.Switch.Level;
        var listener = new BindingTraceListener();
        dataBinding.Switch.Level = SourceLevels.Warning;
        dataBinding.Listeners.Add(listener);
        try
        {
            action();
        }
        finally
        {
            dataBinding.Listeners.Remove(listener);
            dataBinding.Switch.Level = previousLevel;
        }

        Assert.True(
            listener.Messages.Count == 0,
            "WPF binding trace messages:\n" + string.Join("\n", listener.Messages));
    }

    private sealed class StubAudioDeviceService : IAudioDeviceService
    {
        public Task<DevicesResponse> GetAsync()
        {
            return Task.FromResult(new DevicesResponse { Inputs = [], Outputs = [] });
        }
    }

    private sealed class ControllerFakeConfigService : IConfigService
    {
        public AppConfig Config { get; } = new();

        public ConfigView View { get; } = new();

        public List<ConfigPatch> Patches { get; } = [];

        public ConfigView GetView() => View;

        public Task<ConfigPatchResult> PatchAsync(ConfigPatch patch)
        {
            Patches.Add(patch);
            if (patch.ControllerHotkeys is ControllerHotkeysConfigPatch ch)
            {
                if (ch.Enabled is bool enabled) View.ControllerHotkeys.Enabled = enabled;
                if (ch.DeviceMode is not null) View.ControllerHotkeys.DeviceMode = ch.DeviceMode;
                if (ch.DeviceSlot is int slot) View.ControllerHotkeys.DeviceSlot = slot;
                if (ch.GlyphStyle is not null) View.ControllerHotkeys.GlyphStyle = ch.GlyphStyle;
                if (ch.ActivationMode is not null) View.ControllerHotkeys.ActivationMode = ch.ActivationMode;
                if (ch.HoldThresholdMs is int threshold) View.ControllerHotkeys.HoldThresholdMs = threshold;
                if (ch.VoiceTriggerMode is not null) View.ControllerHotkeys.VoiceTriggerMode = ch.VoiceTriggerMode;
                if (ch.PollHz is int pollHz) View.ControllerHotkeys.PollHz = pollHz;
                if (ch.Conversation is not null) View.ControllerHotkeys.Conversation = ch.Conversation;
                if (ch.PttVision is not null) View.ControllerHotkeys.PttVision = ch.PttVision;
                if (ch.PttClipboard is not null) View.ControllerHotkeys.PttClipboard = ch.PttClipboard;
                if (ch.PttVoiceOnly is not null) View.ControllerHotkeys.PttVoiceOnly = ch.PttVoiceOnly;
                if (ch.StopSpeaking is not null) View.ControllerHotkeys.StopSpeaking = ch.StopSpeaking;
                if (ch.ToggleMute is not null) View.ControllerHotkeys.ToggleMute = ch.ToggleMute;
                if (ch.SnapVision is not null) View.ControllerHotkeys.SnapVision = ch.SnapVision;
            }

            return Task.FromResult(new ConfigPatchResult
            {
                Config = View,
                RestartRequired = [],
            });
        }
    }

    private sealed class FakeControllerService : IControllerHotkeyService
    {
        private ControllerStatusSnapshot _status;
        private Action<ControllerStatusSnapshot>? _statusChanged;
        private Action<GamepadSlotSnapshot>? _rawInputSampled;

        public FakeControllerService(bool connected, string activeFamily = "xbox")
        {
            _status = BuildStatus(connected, activeFamily);
        }

        public event Action<PttEvent>? PttReceived;

        public event Action<ActionEvent>? ActionReceived;

        public event Action<ControllerStatusSnapshot>? StatusChanged
        {
            add => _statusChanged += value;
            remove => _statusChanged -= value;
        }

        public event Action<GamepadSlotSnapshot>? RawInputSampled
        {
            add => _rawInputSampled += value;
            remove => _rawInputSampled -= value;
        }

        public bool HasStatusSubscribers => _statusChanged is not null;

        public bool HasRawInputSubscribers => _rawInputSampled is not null;

        public bool IsRunning => true;

        public ControllerStatusSnapshot CurrentStatus => _status;

        public bool SuppressDispatch { get; set; }

        public void Start()
        {
        }

        public void Stop()
        {
        }

        public void Reload(ControllerHotkeysConfig cfg)
        {
        }

        public void RaiseRawInput(GamepadSlotSnapshot snapshot)
        {
            _rawInputSampled?.Invoke(snapshot);
        }

        public void RaiseStatusChanged(bool connected, string activeFamily = "xbox")
        {
            _status = BuildStatus(connected, activeFamily);
            _statusChanged?.Invoke(_status);
        }

        public void Dispose()
        {
            _ = PttReceived;
            _ = ActionReceived;
        }

        private static ControllerStatusSnapshot BuildStatus(bool connected, string activeFamily)
        {
            return new ControllerStatusSnapshot(
                Enabled: true,
                HasConnectedController: connected,
                ActiveDeviceId: connected ? "xinput:0" : null,
                ActiveDeviceLabel: connected ? "Xbox Controller (Slot 1)" : "No controller detected",
                ActiveFamily: connected ? activeFamily : string.Empty,
                Devices: connected ? [Pad(ControllerButtons.None, family: activeFamily)] : []);
        }
    }

    private sealed class BindingTraceListener : TraceListener
    {
        private readonly StringBuilder _buffer = new();

        public List<string> Messages { get; } = [];

        public override void Write(string? message)
        {
            if (!string.IsNullOrEmpty(message))
            {
                _buffer.Append(message);
            }
        }

        public override void WriteLine(string? message)
        {
            Write(message);
            string line = _buffer.ToString();
            _buffer.Clear();
            if (!string.IsNullOrWhiteSpace(line))
            {
                Messages.Add(line);
            }
        }

        public override void Fail(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                Messages.Add(message);
            }
        }
    }
}
