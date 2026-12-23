using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Backseat.App.Controls.Settings;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class ControllerRecorderTests
{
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

    [Fact]
    public void Union_on_release_records_two_button_chord_and_manages_suppress_dispatch()
    {
        var service = new FakeControllerHotkeyService(connected: true, activeFamily: "xbox");
        var committed = new List<(string ActionKey, string Binding)>();
        using var recorder = new ControllerRecorderViewModel(
            controllerService: service,
            onBindingCommitted: (key, binding) => committed.Add((key, binding)));

        ControllerBindFieldViewModel field = recorder.CreateField(
            "conversation",
            "Conversation mode",
            "Toggle hands-free voice chat",
            isVoiceAction: true);

        Assert.Equal("Not set", field.DisplayBinding);
        Assert.Equal("Not set", field.PillText);
        Assert.False(field.HasBinding);
        Assert.False(field.CanClear);

        field.RecordCommand.Execute(null);

        Assert.True(field.IsRecording);
        Assert.True(recorder.IsRecording);
        Assert.Equal("conversation", recorder.RecordingActionKey);
        Assert.True(service.SuppressDispatch);
        Assert.Equal(ControllerRecorderViewModel.RecordingPromptText, field.PillText);
        Assert.False(field.CanClear);

        // Press View first.
        recorder.ProcessSample(Pad(ControllerButtons.View, packet: 1), 1.000);
        Assert.Equal("View + ...", field.PillText);
        Assert.True(field.IsRecording);

        // Add D-Pad Up while still holding View.
        recorder.ProcessSample(Pad(ControllerButtons.View | ControllerButtons.DpadUp, packet: 2), 1.020);
        Assert.Equal("View + D-Pad Up", field.PillText);
        Assert.True(field.IsRecording);

        // Staggered release: release D-Pad Up first; peak chord stays visible.
        recorder.ProcessSample(Pad(ControllerButtons.View, packet: 3), 1.045);
        Assert.Equal("View + D-Pad Up", field.PillText);
        Assert.True(field.IsRecording);

        // Release all buttons after >= 40 ms hold.
        recorder.ProcessSample(Pad(ControllerButtons.None, packet: 4), 1.060);

        Assert.False(field.IsRecording);
        Assert.False(recorder.IsRecording);
        Assert.Null(recorder.RecordingActionKey);
        Assert.False(service.SuppressDispatch);
        Assert.Equal("VIEW+DPAD_UP", field.CanonicalBinding);
        Assert.Equal("View + D-Pad Up", field.DisplayBinding);
        Assert.Equal("View + D-Pad Up", field.PillText);
        Assert.True(field.HasBinding);
        Assert.True(field.CanClear);
        Assert.False(field.HasWarning);
        Assert.False(field.HasError);
        Assert.False(field.HasHint);
        Assert.Equal([("conversation", "VIEW+DPAD_UP")], committed);
    }

    [Fact]
    public void Sub_40ms_bounce_does_not_commit_and_keeps_recording()
    {
        var service = new FakeControllerHotkeyService(connected: true);
        var committed = new List<(string, string)>();
        using var recorder = new ControllerRecorderViewModel(
            controllerService: service,
            onBindingCommitted: (k, b) => committed.Add((k, b)));

        ControllerBindFieldViewModel field = recorder.CreateField("stop_speaking", "Stop speaking", "Cancel TTS");
        recorder.BeginRecording(field);

        recorder.ProcessSample(Pad(ControllerButtons.View), 2.000);
        recorder.ProcessSample(Pad(ControllerButtons.None), 2.020);

        Assert.True(field.IsRecording);
        Assert.True(service.SuppressDispatch);
        Assert.Equal(string.Empty, field.CanonicalBinding);
        Assert.Empty(committed);

        // Valid hold >= 40 ms commits normally.
        recorder.ProcessSample(Pad(ControllerButtons.View | ControllerButtons.DpadDown), 2.100);
        recorder.ProcessSample(Pad(ControllerButtons.None), 2.150);

        Assert.False(field.IsRecording);
        Assert.False(service.SuppressDispatch);
        Assert.Equal("VIEW+DPAD_DOWN", field.CanonicalBinding);
        Assert.Equal([("stop_speaking", "VIEW+DPAD_DOWN")], committed);
    }

    [Fact]
    public void Third_button_is_ignored_with_max_buttons_hint_and_commits_first_two()
    {
        var service = new FakeControllerHotkeyService(connected: true);
        using var recorder = new ControllerRecorderViewModel(controllerService: service);

        ControllerBindFieldViewModel field = recorder.CreateField("ptt_vision", "Ask about screen", "Screen capture", isVoiceAction: true);
        recorder.BeginRecording(field);

        recorder.ProcessSample(Pad(ControllerButtons.View), 1.000);
        recorder.ProcessSample(Pad(ControllerButtons.View | ControllerButtons.DpadRight), 1.015);
        recorder.ProcessSample(Pad(ControllerButtons.View | ControllerButtons.DpadRight | ControllerButtons.A), 1.030);

        Assert.True(field.HasHint);
        Assert.Equal(ControllerRecorderViewModel.MaxButtonsHintText, field.HintText);
        Assert.Equal("View + D-Pad Right", field.PillText);

        recorder.ProcessSample(Pad(ControllerButtons.None), 1.080);

        Assert.False(field.IsRecording);
        Assert.Equal("VIEW+DPAD_RIGHT", field.CanonicalBinding);
        Assert.Equal("View + D-Pad Right", field.DisplayBinding);
        Assert.False(field.HasHint);
        Assert.Equal(string.Empty, field.HintText);
    }

    [Fact]
    public void Single_face_button_warns_in_chord_mode_and_clears_in_long_press_mode()
    {
        var service = new FakeControllerHotkeyService(connected: true);
        using var recorder = new ControllerRecorderViewModel(controllerService: service);

        ControllerBindFieldViewModel field = recorder.CreateField("toggle_mute", "Mute / unmute voice", "Toggle TTS mute");
        recorder.BeginRecording(field);

        recorder.ProcessSample(Pad(ControllerButtons.A), 1.000);
        recorder.ProcessSample(Pad(ControllerButtons.None), 1.080);

        Assert.Equal("A", field.CanonicalBinding);
        Assert.Equal("A", field.DisplayBinding);
        Assert.True(field.HasWarning);
        Assert.Contains("Single button (A)", field.WarningText);
        Assert.False(field.HasError);

        recorder.ActivationMode = "long_press";
        Assert.False(field.HasWarning);
        Assert.Equal(string.Empty, field.WarningText);

        recorder.ActivationMode = "chord";
        Assert.True(field.HasWarning);
        Assert.Contains("Single button (A)", field.WarningText);
    }

    [Fact]
    public void Hold_mode_two_button_voice_chord_warns_while_tap_mode_is_clean()
    {
        using var recorder = new ControllerRecorderViewModel();
        ControllerBindFieldViewModel field = recorder.CreateField(
            "ptt_vision",
            "Ask about screen",
            "Screen question",
            isVoiceAction: true,
            canonicalBinding: "VIEW+DPAD_RIGHT");

        Assert.False(field.HasWarning);

        recorder.VoiceTriggerMode = "hold";
        Assert.True(field.HasWarning);
        Assert.Contains("Holding two buttons", field.WarningText);

        recorder.VoiceTriggerMode = "tap";
        Assert.False(field.HasWarning);
    }

    [Fact]
    public void Duplicate_binding_is_rejected_and_preserves_original_binding()
    {
        var service = new FakeControllerHotkeyService(connected: true);
        var committed = new List<(string, string)>();
        using var recorder = new ControllerRecorderViewModel(
            controllerService: service,
            onBindingCommitted: (k, b) => committed.Add((k, b)),
            validateDuplicate: (actionKey, canonical) =>
                canonical == "VIEW+DPAD_UP"
                    ? $"Binding '{canonical}' is already used by Conversation mode."
                    : null);

        ControllerBindFieldViewModel field = recorder.CreateField(
            "stop_speaking",
            "Stop speaking",
            "Cancel TTS",
            canonicalBinding: "VIEW+DPAD_DOWN");

        recorder.BeginRecording(field);
        Assert.True(service.SuppressDispatch);

        recorder.ProcessSample(Pad(ControllerButtons.View | ControllerButtons.DpadUp), 1.000);
        recorder.ProcessSample(Pad(ControllerButtons.None), 1.080);

        Assert.False(field.IsRecording);
        Assert.False(recorder.IsRecording);
        Assert.False(service.SuppressDispatch);
        Assert.True(field.HasError);
        Assert.Contains("already used by Conversation mode", field.ErrorText);
        Assert.Equal("VIEW+DPAD_DOWN", field.CanonicalBinding);
        Assert.Equal("View + D-Pad Down", field.DisplayBinding);
        Assert.Empty(committed);
    }

    [Fact]
    public void Escape_and_cancel_restore_suppress_dispatch_and_leave_binding_unchanged()
    {
        var service = new FakeControllerHotkeyService(connected: true);
        var committed = new List<(string, string)>();
        using var recorder = new ControllerRecorderViewModel(
            controllerService: service,
            onBindingCommitted: (k, b) => committed.Add((k, b)));

        ControllerBindFieldViewModel field = recorder.CreateField(
            "conversation",
            "Conversation mode",
            "Toggle hands-free voice chat",
            isVoiceAction: true,
            canonicalBinding: "VIEW+DPAD_UP");

        Assert.False(recorder.HandleEscape());

        recorder.BeginRecording(field);
        Assert.True(service.SuppressDispatch);
        recorder.ProcessSample(Pad(ControllerButtons.Lb | ControllerButtons.Rb | ControllerButtons.A), 1.000);
        Assert.True(field.HasHint);

        Assert.True(recorder.HandleEscape());

        Assert.False(recorder.IsRecording);
        Assert.False(field.IsRecording);
        Assert.False(service.SuppressDispatch);
        Assert.False(field.HasHint);
        Assert.Equal("VIEW+DPAD_UP", field.CanonicalBinding);
        Assert.Equal("View + D-Pad Up", field.DisplayBinding);
        Assert.Equal("View + D-Pad Up", field.PillText);
        Assert.Empty(committed);
        Assert.False(recorder.HandleEscape());
    }

    [Fact]
    public void Clear_button_clears_binding_warnings_errors_and_invokes_callback()
    {
        var service = new FakeControllerHotkeyService(connected: true);
        var committed = new List<(string ActionKey, string Binding)>();
        using var recorder = new ControllerRecorderViewModel(
            controllerService: service,
            onBindingCommitted: (k, b) => committed.Add((k, b)));

        ControllerBindFieldViewModel field = recorder.CreateField(
            "toggle_mute",
            "Mute / unmute voice",
            "Toggle TTS mute",
            canonicalBinding: "A");

        Assert.True(field.HasBinding);
        Assert.True(field.CanClear);
        Assert.True(field.HasWarning);

        field.ClearCommand.Execute(null);

        Assert.Equal(string.Empty, field.CanonicalBinding);
        Assert.Equal("Not set", field.DisplayBinding);
        Assert.Equal("Not set", field.PillText);
        Assert.False(field.HasBinding);
        Assert.False(field.CanClear);
        Assert.False(field.HasWarning);
        Assert.False(field.HasError);
        Assert.Equal([("toggle_mute", string.Empty)], committed);

        // Clearing while actively recording stops capture and restores SuppressDispatch.
        field.CanonicalBinding = "VIEW+DPAD_LEFT";
        recorder.BeginRecording(field);
        Assert.True(service.SuppressDispatch);
        Assert.True(field.IsRecording);

        field.ClearCommand.Execute(null);

        Assert.False(field.IsRecording);
        Assert.False(recorder.IsRecording);
        Assert.False(service.SuppressDispatch);
        Assert.Equal(string.Empty, field.CanonicalBinding);
        Assert.Equal(2, committed.Count);
        Assert.Equal(("toggle_mute", string.Empty), committed[1]);
    }

    [Fact]
    public void Glyph_style_switching_updates_display_binding_across_families()
    {
        using var recorder = new ControllerRecorderViewModel();
        ControllerBindFieldViewModel field = recorder.CreateField(
            "conversation",
            "Conversation mode",
            "Toggle hands-free voice chat",
            isVoiceAction: true,
            canonicalBinding: "VIEW+DPAD_UP");

        recorder.GlyphStyle = "xbox";
        Assert.Equal("View + D-Pad Up", field.DisplayBinding);
        Assert.Equal("View + D-Pad Up", field.PillText);

        recorder.GlyphStyle = "playstation";
        Assert.Equal("Create + D-Pad Up", field.DisplayBinding);
        Assert.Equal("Create + D-Pad Up", field.PillText);

        recorder.GlyphStyle = "nintendo";
        Assert.Equal("Minus + D-Pad Up", field.DisplayBinding);
        Assert.Equal("Minus + D-Pad Up", field.PillText);

        recorder.GlyphStyle = "auto";
        recorder.DetectedFamily = "playstation";
        Assert.Equal("Create + D-Pad Up", field.DisplayBinding);

        recorder.DetectedFamily = "nintendo";
        Assert.Equal("Minus + D-Pad Up", field.DisplayBinding);
    }

    [Fact]
    public void Second_controller_cannot_interfere_and_slot_mode_filters_by_slot()
    {
        var service = new FakeControllerHotkeyService(connected: true);
        using var recorder = new ControllerRecorderViewModel(controllerService: service);

        ControllerBindFieldViewModel field = recorder.CreateField("ptt_clipboard", "Ask about copied item", "Clipboard check", isVoiceAction: true);
        recorder.BeginRecording(field);

        // First pad starts chord.
        recorder.ProcessSample(Pad(ControllerButtons.View, deviceId: "xinput:0", slotIndex: 0), 1.000);
        // Second pad presses and releases buttons; must be ignored.
        recorder.ProcessSample(Pad(ControllerButtons.DpadUp, deviceId: "xinput:1", slotIndex: 1), 1.010);
        recorder.ProcessSample(Pad(ControllerButtons.None, deviceId: "xinput:1", slotIndex: 1), 1.060);
        Assert.True(field.IsRecording);
        Assert.Equal("View + ...", field.PillText);

        // First pad finishes chord.
        recorder.ProcessSample(Pad(ControllerButtons.View | ControllerButtons.DpadRight, deviceId: "xinput:0", slotIndex: 0), 1.020);
        recorder.ProcessSample(Pad(ControllerButtons.None, deviceId: "xinput:0", slotIndex: 0), 1.080);
        Assert.False(field.IsRecording);
        Assert.Equal("VIEW+DPAD_RIGHT", field.CanonicalBinding);

        // Slot pinning ignores slot 0 and records slot 1.
        recorder.DeviceMode = "slot";
        recorder.DeviceSlot = 1;
        recorder.BeginRecording(field);

        recorder.ProcessSample(Pad(ControllerButtons.View | ControllerButtons.DpadUp, deviceId: "xinput:0", slotIndex: 0), 2.000);
        recorder.ProcessSample(Pad(ControllerButtons.None, deviceId: "xinput:0", slotIndex: 0), 2.080);
        Assert.True(field.IsRecording);
        Assert.Equal("VIEW+DPAD_RIGHT", field.CanonicalBinding);

        recorder.ProcessSample(Pad(ControllerButtons.Lb | ControllerButtons.Rb, deviceId: "xinput:1", slotIndex: 1), 2.100);
        recorder.ProcessSample(Pad(ControllerButtons.None, deviceId: "xinput:1", slotIndex: 1), 2.180);
        Assert.False(field.IsRecording);
        Assert.Equal("LB+RB", field.CanonicalBinding);
    }

    [Fact]
    public async Task Disconnected_prompt_updates_on_connect_and_inactivity_timer_auto_cancels()
    {
        var service = new FakeControllerHotkeyService(connected: false);
        using var recorder = new ControllerRecorderViewModel(
            controllerService: service,
            inactivityTimeoutSeconds: 0.08);

        ControllerBindFieldViewModel field = recorder.CreateField(
            "snap_vision",
            "Stage screenshot",
            "Stage screen for next turn",
            canonicalBinding: "VIEW+DPAD_LEFT");

        recorder.BeginRecording(field);
        Assert.Equal(ControllerRecorderViewModel.NoControllerPromptText, field.PillText);
        Assert.True(service.SuppressDispatch);

        service.RaiseStatusChanged(connected: true, activeFamily: "playstation");
        Assert.Equal(ControllerRecorderViewModel.RecordingPromptText, field.PillText);
        Assert.Equal("Create + D-Pad Left", field.DisplayBinding);

        // Wait for auto-cancel timer to fire cleanly.
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (recorder.IsRecording && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        Assert.False(recorder.IsRecording);
        Assert.False(field.IsRecording);
        Assert.False(service.SuppressDispatch);
        Assert.Equal("VIEW+DPAD_LEFT", field.CanonicalBinding);
    }

    [Fact]
    public void Raw_input_sampled_event_commits_and_dispose_restores_suppress_dispatch()
    {
        var clock = new FakeClock(5.0);
        var service = new FakeControllerHotkeyService(connected: true);
        using var recorder = new ControllerRecorderViewModel(controllerService: service, clock: clock);

        ControllerBindFieldViewModel field = recorder.CreateField("conversation", "Conversation mode", "Toggle voice", isVoiceAction: true);
        recorder.BeginRecording(field);

        service.RaiseRawInput(Pad(ControllerButtons.View | ControllerButtons.DpadUp));
        clock.Advance(0.060);
        service.RaiseRawInput(Pad(ControllerButtons.None));

        Assert.False(field.IsRecording);
        Assert.False(service.SuppressDispatch);
        Assert.Equal("VIEW+DPAD_UP", field.CanonicalBinding);

        // Disposing mid-capture restores SuppressDispatch.
        recorder.BeginRecording(field);
        Assert.True(service.SuppressDispatch);
        recorder.Dispose();
        Assert.False(service.SuppressDispatch);
        Assert.False(recorder.IsRecording);
    }

    [Fact]
    public void ControllerBindRowControl_renders_wide_and_compact_offscreen_without_binding_errors_or_overflow()
    {
        RunWithBindingTrace(() =>
        {
            // 1. Idle bound state.
            var idleField = new ControllerBindFieldViewModel(
                "conversation",
                "Conversation mode",
                "Toggle hands-free voice chat",
                isVoiceAction: true,
                canonicalBinding: "VIEW+DPAD_UP");

            AssertRowRendersCleanly(idleField, 680, showTopDivider: false, expectClearVisible: true, expectWarning: false, expectError: false, expectHint: false);
            AssertRowRendersCleanly(idleField, 440, showTopDivider: true, expectClearVisible: true, expectWarning: false, expectError: false, expectHint: false);

            // 2. Recording state (live prompt + disconnected long prompt).
            using var recorder = new ControllerRecorderViewModel();
            var recordingField = recorder.CreateField(
                "ptt_vision",
                "Ask about screen",
                "Tap to talk with your screen",
                isVoiceAction: true,
                canonicalBinding: "VIEW+DPAD_RIGHT");
            recorder.BeginRecording(recordingField);
            recordingField.HintText = ControllerRecorderViewModel.MaxButtonsHintText;

            AssertRowRendersCleanly(recordingField, 680, showTopDivider: true, expectClearVisible: false, expectWarning: false, expectError: false, expectHint: true);
            AssertRowRendersCleanly(recordingField, 440, showTopDivider: true, expectClearVisible: false, expectWarning: false, expectError: false, expectHint: true);

            // Long disconnected recording prompt must also wrap cleanly with zero overflow.
            recordingField.PillText = ControllerRecorderViewModel.NoControllerPromptText;
            AssertRowRendersCleanly(recordingField, 440, showTopDivider: true, expectClearVisible: false, expectWarning: false, expectError: false, expectHint: true);
            recorder.CancelRecording();

            // 3. Single-button warning state (amber).
            var warningField = recorder.CreateField(
                "toggle_mute",
                "Mute / unmute voice",
                "Toggle TTS voice output",
                canonicalBinding: "A");
            Assert.True(warningField.HasWarning);

            AssertRowRendersCleanly(warningField, 680, showTopDivider: true, expectClearVisible: true, expectWarning: true, expectError: false, expectHint: false);
            AssertRowRendersCleanly(warningField, 440, showTopDivider: true, expectClearVisible: true, expectWarning: true, expectError: false, expectHint: false);

            // 4. Error state (red).
            var errorField = new ControllerBindFieldViewModel(
                "stop_speaking",
                "Stop speaking",
                "Cancel active TTS playback",
                canonicalBinding: "VIEW+DPAD_DOWN")
            {
                ErrorText = "Binding 'VIEW+DPAD_UP' is already used by Conversation mode.",
            };

            AssertRowRendersCleanly(errorField, 680, showTopDivider: true, expectClearVisible: true, expectWarning: false, expectError: true, expectHint: false);
            AssertRowRendersCleanly(errorField, 440, showTopDivider: true, expectClearVisible: true, expectWarning: false, expectError: true, expectHint: false);
        });
    }

    private static void AssertRowRendersCleanly(
        ControllerBindFieldViewModel field,
        double width,
        bool showTopDivider,
        bool expectClearVisible,
        bool expectWarning,
        bool expectError,
        bool expectHint)
    {
        var control = new ControllerBindRowControl
        {
            DataContext = field,
            ShowTopDivider = showTopDivider,
            Width = width,
        };

        var host = new Border
        {
            Width = width,
            Background = Application.Current!.TryFindResource("BgCardBrush") as Brush ?? Brushes.Black,
            Padding = new Thickness(16, 0, 16, 0),
            Child = control,
        };

        double innerWidth = width - 32;
        control.Width = innerWidth;

        host.Measure(new Size(width, double.PositiveInfinity));
        host.Arrange(new Rect(0, 0, width, host.DesiredSize.Height));
        host.UpdateLayout();

        // Second measure/arrange pass lets SizeChanged-triggered stacked layout settle.
        host.Measure(new Size(width, double.PositiveInfinity));
        host.Arrange(new Rect(0, 0, width, host.DesiredSize.Height));
        host.UpdateLayout();

        var topDivider = Assert.IsType<Border>(control.FindName("TopDivider"));
        var recordButton = Assert.IsType<Button>(control.FindName("RecordButton"));
        var clearButton = Assert.IsType<Button>(control.FindName("ClearButton"));
        var actionHost = Assert.IsType<Grid>(control.FindName("ActionHost"));
        var warningText = Assert.IsType<TextBlock>(control.FindName("WarningTextBlock"));
        var errorText = Assert.IsType<TextBlock>(control.FindName("ErrorTextBlock"));
        var hintText = Assert.IsType<TextBlock>(control.FindName("HintTextBlock"));

        Assert.Equal(showTopDivider ? Visibility.Visible : Visibility.Collapsed, topDivider.Visibility);
        Assert.Equal(expectClearVisible ? Visibility.Visible : Visibility.Collapsed, clearButton.Visibility);
        Assert.Equal(expectWarning ? Visibility.Visible : Visibility.Collapsed, warningText.Visibility);
        Assert.Equal(expectError ? Visibility.Visible : Visibility.Collapsed, errorText.Visibility);
        Assert.Equal(expectHint ? Visibility.Visible : Visibility.Collapsed, hintText.Visibility);

        bool expectStacked = innerWidth < ControllerBindRowControl.CompactBreakpoint;
        Assert.Equal(expectStacked ? 1 : 0, Grid.GetRow(actionHost));

        // Zero horizontal overflow checks for every visible element.
        Rect controlBounds = new(0, 0, innerWidth + 0.5, control.ActualHeight + 0.5);
        AssertWithinWidth(recordButton, control, controlBounds.Right, "RecordButton");
        if (clearButton.Visibility == Visibility.Visible)
        {
            AssertWithinWidth(clearButton, control, controlBounds.Right, "ClearButton");
        }

        if (warningText.Visibility == Visibility.Visible)
        {
            AssertWithinWidth(warningText, control, controlBounds.Right, "WarningTextBlock");
        }

        if (errorText.Visibility == Visibility.Visible)
        {
            AssertWithinWidth(errorText, control, controlBounds.Right, "ErrorTextBlock");
        }

        if (hintText.Visibility == Visibility.Visible)
        {
            AssertWithinWidth(hintText, control, controlBounds.Right, "HintTextBlock");
        }

        // Render offscreen via RenderTargetBitmap to confirm visual tree renders cleanly.
        int pixelWidth = Math.Max(1, (int)Math.Ceiling(host.ActualWidth));
        int pixelHeight = Math.Max(1, (int)Math.Ceiling(host.ActualHeight));
        var bitmap = new RenderTargetBitmap(pixelWidth, pixelHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(host);
        int stride = pixelWidth * 4;
        var pixels = new byte[stride * pixelHeight];
        bitmap.CopyPixels(pixels, stride, 0);
        Assert.Contains(pixels, b => b != 0);
    }

    private static void AssertWithinWidth(FrameworkElement element, Visual ancestor, double maxRight, string name)
    {
        Rect bounds = element.TransformToAncestor(ancestor)
            .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        Assert.True(
            bounds.Right <= maxRight,
            $"{name} overflowed horizontally: right={bounds.Right:F1} > max={maxRight:F1}.");
    }

    private static void RunWithBindingTrace(Action action)
    {
        StaTestApplication.RunOnSta(() =>
        {
            PresentationTraceSources.Refresh();
            TraceSource dataBinding = PresentationTraceSources.DataBindingSource;
            SourceLevels previousLevel = dataBinding.Switch.Level;
            var listener = new BindingTraceListener();
            dataBinding.Listeners.Add(listener);
            dataBinding.Switch.Level = SourceLevels.Warning;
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
        });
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

    private sealed class FakeClock : IClock
    {
        public FakeClock(double initialMonotonicSeconds = 0.0)
        {
            MonotonicSeconds = initialMonotonicSeconds;
        }

        public double MonotonicSeconds { get; private set; }

        public double UnixSeconds => 1700000000.0 + MonotonicSeconds;

        public DateTimeOffset UtcNow => DateTimeOffset.FromUnixTimeMilliseconds((long)(UnixSeconds * 1000));

        public void Advance(double seconds) => MonotonicSeconds += seconds;
    }

    private sealed class FakeControllerHotkeyService : IControllerHotkeyService
    {
        private ControllerStatusSnapshot _status;

        public FakeControllerHotkeyService(bool connected, string activeFamily = "xbox")
        {
            _status = BuildStatus(connected, activeFamily);
        }

        public event Action<PttEvent>? PttReceived;

        public event Action<ActionEvent>? ActionReceived;

        public event Action<ControllerStatusSnapshot>? StatusChanged;

        public event Action<GamepadSlotSnapshot>? RawInputSampled;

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
            RawInputSampled?.Invoke(snapshot);
        }

        public void RaiseStatusChanged(bool connected, string activeFamily = "xbox")
        {
            _status = BuildStatus(connected, activeFamily);
            StatusChanged?.Invoke(_status);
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
}
