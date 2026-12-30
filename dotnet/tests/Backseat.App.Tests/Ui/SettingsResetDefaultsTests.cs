using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Backseat.App.Controls.Common;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class SettingsResetDefaultsTests
{
    [Fact]
    public void Fresh_defaults_disable_all_five_reset_buttons_and_commands()
    {
        (SettingsViewModel vm, _, ToastService toasts) = CreateLoaded();
        using (vm)
        using (toasts)
        {
            Assert.False(vm.CanResetAiAndModel);
            Assert.False(vm.CanResetVoiceAndAudio);
            Assert.False(vm.CanResetHotkeys);
            Assert.False(vm.CanResetGamesAndProfiles);
            Assert.False(vm.CanResetSystemAndHealth);

            Assert.False(vm.ResetAiAndModelCommand.CanExecute(null));
            Assert.False(vm.ResetVoiceAndAudioCommand.CanExecute(null));
            Assert.False(vm.ResetHotkeysCommand.CanExecute(null));
            Assert.False(vm.ResetGamesAndProfilesCommand.CanExecute(null));
            Assert.False(vm.ResetSystemAndHealthCommand.CanExecute(null));
        }
    }

    [Fact]
    public void Ai_and_model_change_enables_only_its_reset_and_restores_defaults()
    {
        (SettingsViewModel vm, ResetFakeConfigService configService, ToastService toasts) = CreateLoaded();
        using (vm)
        using (toasts)
        {
            vm.ScreenMaxWidth = 0;

            Assert.True(vm.CanResetAiAndModel);
            Assert.True(vm.ResetAiAndModelCommand.CanExecute(null));
            Assert.False(vm.CanResetVoiceAndAudio);
            Assert.False(vm.CanResetHotkeys);
            Assert.False(vm.CanResetGamesAndProfiles);
            Assert.False(vm.CanResetSystemAndHealth);

            int patchCountBeforeReset = configService.Patches.Count;
            vm.ResetAiAndModelCommand.Execute(null);

            Assert.Equal(patchCountBeforeReset + 1, configService.Patches.Count);
            ConfigPatch patch = configService.Patches[^1];
            ConfigPatch expected = ConfigDefaultsCatalog.BuildAiAndModelResetPatch();
            Assert.NotNull(patch.Llm);
            Assert.NotNull(patch.Memory);
            Assert.NotNull(patch.Screen);
            Assert.Equal(expected.Screen!.MaxWidth, patch.Screen!.MaxWidth);
            Assert.Equal(expected.Llm!.AutoCompact, patch.Llm!.AutoCompact);
            Assert.Equal(expected.Llm.MaxTurns, patch.Llm.MaxTurns);
            Assert.Equal(expected.Memory!.AutoCapture, patch.Memory!.AutoCapture);

            Assert.Equal(1600, vm.ScreenMaxWidth);
            Assert.True(vm.AutoCompact);
            Assert.False(vm.CanResetAiAndModel);
            Assert.False(vm.ResetAiAndModelCommand.CanExecute(null));
            Assert.Equal("Reset to defaults", vm.SaveStatusText);
            Assert.False(vm.SaveStatusIsError);
        }
    }

    [Fact]
    public void Voice_and_audio_reset_restores_kokoro_and_clears_reverted_restart_key()
    {
        (SettingsViewModel vm, ResetFakeConfigService configService, ToastService toasts) = CreateLoaded();
        using (vm)
        using (toasts)
        {
            vm.TtsEngine = TtsEngineCatalog.PocketTts;
            vm.SttDevice = "cpu";

            Assert.True(vm.CanResetVoiceAndAudio);
            Assert.False(vm.CanResetAiAndModel);
            Assert.False(vm.CanResetHotkeys);
            Assert.False(vm.CanResetGamesAndProfiles);
            Assert.False(vm.CanResetSystemAndHealth);
            Assert.Contains("stt.device", vm.RestartRequired);

            int patchCountBeforeReset = configService.Patches.Count;
            vm.ResetVoiceAndAudioCommand.Execute(null);

            Assert.Equal(patchCountBeforeReset + 1, configService.Patches.Count);
            ConfigPatch patch = configService.Patches[^1];
            ConfigPatch expected = ConfigDefaultsCatalog.BuildVoiceAndAudioResetPatch();
            Assert.NotNull(patch.Tts);
            Assert.NotNull(patch.Stt);
            Assert.NotNull(patch.Audio);
            Assert.NotNull(patch.Ui);
            Assert.Equal(expected.Tts!.Engine, patch.Tts!.Engine);
            Assert.Equal(expected.Stt!.Device, patch.Stt!.Device);

            Assert.Equal(TtsEngineCatalog.Kokoro, vm.TtsEngine);
            Assert.Equal("cuda", vm.SttDevice);
            Assert.Empty(vm.RestartRequired);
            Assert.False(vm.HasRestartRequired);
            Assert.False(vm.CanResetVoiceAndAudio);
            Assert.Equal("Reset to defaults", vm.SaveStatusText);
            Assert.False(vm.SaveStatusIsError);
        }
    }

    [Fact]
    public void Hotkeys_reset_cancels_active_recorders_and_restores_keyboard_and_controller_defaults()
    {
        (SettingsViewModel vm, ResetFakeConfigService configService, ToastService toasts) = CreateLoaded();
        using (vm)
        using (toasts)
        {
            KeybindFieldViewModel talkRow = vm.HotkeyRows.Single(r => r.Field == "conversation");
            talkRow.StartCommand.Execute(null);
            Assert.True(vm.Recorder.IsRecording);
            vm.HandleKeyInput("F7", ctrl: false, shift: false, alt: false, isRepeat: false);
            Assert.Equal("F7", talkRow.Binding);

            vm.ControllerEnabled = true;
            vm.ApplySafeControllerPresetCommand.Execute(null);

            Assert.True(vm.CanResetHotkeys);
            Assert.False(vm.CanResetAiAndModel);
            Assert.False(vm.CanResetVoiceAndAudio);
            Assert.False(vm.CanResetGamesAndProfiles);
            Assert.False(vm.CanResetSystemAndHealth);

            // Start the recorder before resetting to confirm it cancels cleanly.
            talkRow.StartCommand.Execute(null);
            Assert.True(vm.Recorder.IsRecording);

            int patchCountBeforeReset = configService.Patches.Count;
            vm.ResetHotkeysCommand.Execute(null);

            Assert.False(vm.Recorder.IsRecording);
            Assert.False(vm.ControllerRecorder.IsRecording);
            Assert.Equal(patchCountBeforeReset + 1, configService.Patches.Count);

            Assert.Equal("F8", vm.HotkeyRows.Single(r => r.Field == "conversation").Binding);
            Assert.Equal("F9", vm.HotkeyRows.Single(r => r.Field == "ptt_vision").Binding);
            Assert.False(vm.ControllerEnabled);
            Assert.False(vm.HasAnyControllerBinding);
            Assert.False(vm.CanResetHotkeys);
            Assert.Equal("Reset to defaults", vm.SaveStatusText);
        }
    }

    [Fact]
    public void Games_and_profiles_reset_restores_poe2_defaults()
    {
        (SettingsViewModel vm, ResetFakeConfigService configService, ToastService toasts) = CreateLoaded();
        using (vm)
        using (toasts)
        {
            vm.AutoStageCopiedItems = true;

            Assert.True(vm.CanResetGamesAndProfiles);
            Assert.False(vm.CanResetAiAndModel);
            Assert.False(vm.CanResetVoiceAndAudio);
            Assert.False(vm.CanResetHotkeys);
            Assert.False(vm.CanResetSystemAndHealth);

            int patchCountBeforeReset = configService.Patches.Count;
            vm.ResetGamesAndProfilesCommand.Execute(null);

            Assert.Equal(patchCountBeforeReset + 1, configService.Patches.Count);
            Assert.False(vm.AutoStageCopiedItems);
            Assert.False(vm.CanResetGamesAndProfiles);
            Assert.Equal("Reset to defaults", vm.SaveStatusText);
        }
    }

    [Fact]
    public void System_and_health_reset_restores_tray_defaults()
    {
        (SettingsViewModel vm, ResetFakeConfigService configService, ToastService toasts) = CreateLoaded();
        using (vm)
        using (toasts)
        {
            vm.MinimizeToTray = true;

            Assert.True(vm.CanResetSystemAndHealth);
            Assert.False(vm.CanResetAiAndModel);
            Assert.False(vm.CanResetVoiceAndAudio);
            Assert.False(vm.CanResetHotkeys);
            Assert.False(vm.CanResetGamesAndProfiles);

            int patchCountBeforeReset = configService.Patches.Count;
            vm.ResetSystemAndHealthCommand.Execute(null);

            Assert.Equal(patchCountBeforeReset + 1, configService.Patches.Count);
            Assert.False(vm.MinimizeToTray);
            Assert.False(vm.CloseToTray);
            Assert.False(vm.CanResetSystemAndHealth);
            Assert.Equal("Reset to defaults", vm.SaveStatusText);
        }
    }

    [Fact]
    public void Resetting_hotkeys_preserves_ai_and_model_customizations()
    {
        (SettingsViewModel vm, _, ToastService toasts) = CreateLoaded();
        using (vm)
        using (toasts)
        {
            vm.ScreenMaxWidth = 0;
            vm.ControllerEnabled = true;

            Assert.True(vm.CanResetAiAndModel);
            Assert.True(vm.CanResetHotkeys);

            vm.ResetHotkeysCommand.Execute(null);

            Assert.False(vm.ControllerEnabled);
            Assert.False(vm.CanResetHotkeys);
            Assert.Equal(0, vm.ScreenMaxWidth);
            Assert.True(vm.CanResetAiAndModel);
            Assert.Equal("Reset to defaults", vm.SaveStatusText);
        }
    }

    [Fact]
    public void Failed_reset_surfaces_error_status_without_corrupting_ui_state()
    {
        (SettingsViewModel vm, ResetFakeConfigService configService, ToastService toasts) = CreateLoaded();
        using (vm)
        using (toasts)
        {
            vm.ScreenMaxWidth = 0;
            configService.PatchHandler = _ => throw new InvalidOperationException("Disk is read-only");

            vm.ResetAiAndModelCommand.Execute(null);

            Assert.True(vm.SaveStatusIsError);
            Assert.Equal("Not saved", vm.SaveStatusText);
            Assert.True(vm.HasSaveError);
            Assert.Contains("Disk is read-only", vm.SaveError);
            Assert.Equal(0, vm.ScreenMaxWidth);
            Assert.True(vm.CanResetAiAndModel);
        }
    }

    [Fact]
    public void Reset_footer_buttons_render_unclipped_across_all_subpages_at_wide_and_compact()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                (SettingsViewModel vm, _, ToastService toasts) = CreateLoaded();
                using (vm)
                using (toasts)
                {
                    vm.Update(SettingsHarness.CreateSnapshot());
                    var view = new SettingsView { DataContext = vm };

                    // Overview stays at exactly 6 rows.
                    vm.OpenSection(SettingsSection.Overview);
                    VisualFixture.RenderPng(view, 1280, 800);
                    var overview = Assert.IsType<StackPanel>(view.FindName("OverviewPanel"));
                    int overviewRows = FindVisualChildren<GroupedRowControl>(overview).Count();
                    Assert.Equal(6, overviewRows);

                    (SettingsSection Section, string ButtonName, string AutoName)[] pages =
                    [
                        (SettingsSection.AiAndModel, "ResetAiModelDefaultsButton", "Reset AI and Model to defaults"),
                        (SettingsSection.VoiceAndAudio, "ResetVoiceAudioDefaultsButton", "Reset Voice and Audio to defaults"),
                        (SettingsSection.Hotkeys, "ResetHotkeysDefaultsButton", "Reset Hotkeys to defaults"),
                        (SettingsSection.GamesAndProfiles, "ResetGamesProfilesDefaultsButton", "Reset Games and Profiles to defaults"),
                        (SettingsSection.SystemAndHealth, "ResetSystemHealthDefaultsButton", "Reset System and Health to defaults"),
                    ];

                    foreach ((SettingsSection section, string buttonName, string autoName) in pages)
                    {
                        vm.OpenSection(section);
                        var button = Assert.IsType<Button>(view.FindName(buttonName));
                        Assert.Equal("Reset to defaults", button.Content);
                        Assert.Equal(autoName, AutomationProperties.GetName(button));
                        Assert.False(button.IsEnabled);

                        foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                        {
                            byte[] png = VisualFixture.RenderPng(view, width, height);
                            Assert.NotEmpty(png);

                            var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                            Assert.True(
                                scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                                $"{section} at {width}: extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");
                            Assert.True(button.ActualWidth > 0 && button.ActualHeight > 0);
                            Assert.Equal(Visibility.Visible, button.Visibility);

                            Rect bounds = button.TransformToAncestor(view)
                                .TransformBounds(new Rect(0, 0, button.ActualWidth, button.ActualHeight));
                            Assert.True(
                                bounds.Left >= -0.5 && bounds.Right <= width + 0.5,
                                $"{section} at {width}: button {buttonName} clipped horizontally ({bounds.Left}..{bounds.Right}).");
                        }
                    }

                    // Soul sub-page does not duplicate a SettingsView reset footer button.
                    vm.OpenSection(SettingsSection.Soul);
                    VisualFixture.RenderPng(view, 1280, 800);
                    var soulSubPage = Assert.IsType<StackPanel>(view.FindName("SoulSubPage"));
                    Assert.DoesNotContain(
                        FindVisualChildren<Button>(soulSubPage),
                        b => Equals(b.Content, "Reset to defaults"));
                }
            });
        });
    }

    private static (SettingsViewModel ViewModel, ResetFakeConfigService Config, ToastService Toasts) CreateLoaded()
    {
        var configService = new ResetFakeConfigService(ConfigDefaultsCatalog.CreateDefaultView());
        var deviceService = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
        var toasts = SettingsHarness.CreateToasts();
        var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            deviceService,
            autoSaveDebounceDelay: TimeSpan.Zero);
        vm.EnsureLoadedAsync().GetAwaiter().GetResult();
        return (vm, configService, toasts);
    }

    private static void RunWithBindingTrace(Action action)
    {
        var listener = new BindingTraceListener();
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
        try
        {
            action();
        }
        finally
        {
            PresentationTraceSources.DataBindingSource.Listeners.Remove(listener);
        }

        Assert.Empty(listener.Messages);
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root)
        where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed)
            {
                yield return typed;
            }

            foreach (T descendant in FindVisualChildren<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private sealed class ResetFakeConfigService : IConfigService
    {
        public ResetFakeConfigService(ConfigView view)
        {
            View = view;
        }

        public AppConfig Config { get; } = new();

        public ConfigView View { get; set; }

        public List<ConfigPatch> Patches { get; } = [];

        public Func<ConfigPatch, Task<ConfigPatchResult>>? PatchHandler { get; set; }

        public ConfigView GetView() => View;

        public Task<ConfigPatchResult> PatchAsync(ConfigPatch patch)
        {
            Patches.Add(patch);
            if (PatchHandler is not null)
            {
                return PatchHandler(patch);
            }

            bool prevPoe2Enabled = View.Poe2.Enabled;
            string prevClientLogPath = View.Poe2.ClientLogPath;
            string prevSttDevice = View.Stt.Device;
            string prevTtsDevice = View.Tts.Device;

            ApplyPatch(View, patch);
            var restart = new List<string>();
            if (patch.Poe2?.Enabled is bool enabled && enabled != prevPoe2Enabled)
            {
                restart.Add("poe2.enabled");
            }

            if (patch.Poe2?.ClientLogPath is string clientLogPath
                && !string.Equals(clientLogPath, prevClientLogPath, StringComparison.Ordinal))
            {
                restart.Add("poe2.client_log_path");
            }

            if (patch.Stt?.Device is string sttDevice
                && !string.Equals(sttDevice, prevSttDevice, StringComparison.OrdinalIgnoreCase))
            {
                restart.Add("stt.device");
            }

            if (patch.Tts?.Device is string ttsDevice
                && !string.Equals(ttsDevice, prevTtsDevice, StringComparison.OrdinalIgnoreCase))
            {
                restart.Add("tts.device");
            }

            return Task.FromResult(new ConfigPatchResult { Config = View, RestartRequired = restart });
        }

        private static void ApplyPatch(ConfigView view, ConfigPatch patch)
        {
            if (patch.Llm is { } llm)
            {
                if (llm.Provider is not null) view.Llm.Provider = llm.Provider;
                if (llm.Model is not null) view.Llm.Model = llm.Model;
                if (llm.Effort is not null) view.Llm.Effort = llm.Effort;
                if (llm.MaxTurns is int maxTurns) view.Llm.MaxTurns = maxTurns;
                if (llm.IdleResetSeconds is int idleReset) view.Llm.IdleResetSeconds = idleReset;
                if (llm.AutoCompact is bool autoCompact) view.Llm.AutoCompact = autoCompact;
                if (llm.CompactAtTurns is int atTurns) view.Llm.CompactAtTurns = atTurns;
                if (llm.CompactIdleSeconds is int compactIdle) view.Llm.CompactIdleSeconds = compactIdle;
                if (llm.CompactTimeoutSeconds is int compactTimeout) view.Llm.CompactTimeoutSeconds = compactTimeout;
                if (llm.CompactBargeWaitMs is int bargeWait) view.Llm.CompactBargeWaitMs = bargeWait;
                if (llm.CompactPrewarm is bool prewarm) view.Llm.CompactPrewarm = prewarm;
            }

            if (patch.Memory is { } memory)
            {
                if (memory.Enabled is bool enabled) view.Memory.Enabled = enabled;
                if (memory.AutoCapture is bool autoCapture) view.Memory.AutoCapture = autoCapture;
                if (memory.ConfirmMassChanges is bool confirm) view.Memory.ConfirmMassChanges = confirm;
                if (memory.HandoffMaxAgeHours is int maxAge) view.Memory.HandoffMaxAgeHours = maxAge;
                if (memory.HistoryLimit is int limit) view.Memory.HistoryLimit = limit;
            }

            if (patch.Screen is { } screen)
            {
                if (screen.MaxWidth is int maxWidth) view.Screen.MaxWidth = maxWidth;
            }

            if (patch.Audio is { } audio)
            {
                if (audio.InputDevice is not null) view.Audio.InputDevice = audio.InputDevice;
                if (audio.OutputDevice is not null) view.Audio.OutputDevice = audio.OutputDevice;
                if (audio.ChimesEnabled is bool chimes) view.Audio.ChimesEnabled = chimes;
                if (audio.ChimesVolume is double volume) view.Audio.ChimesVolume = volume;
                if (audio.TtsMuted is bool muted) view.Audio.TtsMuted = muted;
                if (audio.MinHoldMs is int minHold) view.Audio.MinHoldMs = minHold;
                if (audio.MaxRecordS is int maxRecord) view.Audio.MaxRecordS = maxRecord;
                if (audio.RecordingMode is not null) view.Audio.RecordingMode = audio.RecordingMode;
                if (audio.SilenceStopMs is int stopMs) view.Audio.SilenceStopMs = stopMs;
                if (audio.SilenceThresholdRms is double rms) view.Audio.SilenceThresholdRms = rms;
                if (audio.MinSpeechMs is int minSpeech) view.Audio.MinSpeechMs = minSpeech;
                if (audio.NoSpeechTimeoutMs is int noSpeech) view.Audio.NoSpeechTimeoutMs = noSpeech;
                if (audio.SilenceDetector is not null) view.Audio.SilenceDetector = audio.SilenceDetector;
                if (audio.VadThreshold is double vad) view.Audio.VadThreshold = vad;
            }

            if (patch.Stt is { } stt)
            {
                if (stt.Device is not null) view.Stt.Device = stt.Device;
            }

            if (patch.Tts is { } tts)
            {
                if (tts.Engine is not null) view.Tts.Engine = tts.Engine;
                if (tts.Voice is not null) view.Tts.Voice = tts.Voice;
                if (tts.PocketVoice is not null) view.Tts.PocketVoice = tts.PocketVoice;
                if (tts.Speed is double speed) view.Tts.Speed = speed;
                if (tts.Volume is double volume) view.Tts.Volume = volume;
                if (tts.Device is not null) view.Tts.Device = tts.Device;
            }

            if (patch.Ui is { } ui)
            {
                if (ui.Theme is not null) view.Ui.Theme = ui.Theme;
                if (ui.SpeakTypedReplies is bool speak) view.Ui.SpeakTypedReplies = speak;
                if (ui.MinimizeToTray is bool min) view.Ui.MinimizeToTray = min;
                if (ui.CloseToTray is bool close) view.Ui.CloseToTray = close;
            }

            if (patch.Poe2 is { } poe2)
            {
                if (poe2.Enabled is bool enabled) view.Poe2.Enabled = enabled;
                if (poe2.ClientLogPath is not null) view.Poe2.ClientLogPath = poe2.ClientLogPath;
                if (poe2.AutoStageCopiedItems is bool autoStage) view.Poe2.AutoStageCopiedItems = autoStage;
                if (poe2.Pob2BuildPath is not null) view.Poe2.Pob2BuildPath = poe2.Pob2BuildPath;
            }

            if (patch.Hotkeys is { } hotkeys)
            {
                if (hotkeys.PttVision is not null) view.Hotkeys.PttVision = hotkeys.PttVision;
                if (hotkeys.PttClipboard is not null) view.Hotkeys.PttClipboard = hotkeys.PttClipboard;
                if (hotkeys.PttVoiceOnly is not null) view.Hotkeys.PttVoiceOnly = hotkeys.PttVoiceOnly;
                if (hotkeys.Conversation is not null) view.Hotkeys.Conversation = hotkeys.Conversation;
                if (hotkeys.StopSpeaking is not null) view.Hotkeys.StopSpeaking = hotkeys.StopSpeaking;
                if (hotkeys.SnapVision is not null) view.Hotkeys.SnapVision = hotkeys.SnapVision;
                if (hotkeys.SnapClipboard is not null) view.Hotkeys.SnapClipboard = hotkeys.SnapClipboard;
                if (hotkeys.SwitchProfile is not null) view.Hotkeys.SwitchProfile = hotkeys.SwitchProfile;
                if (hotkeys.ResetMemory is not null) view.Hotkeys.ResetMemory = hotkeys.ResetMemory;
                if (hotkeys.SaveGear is not null) view.Hotkeys.SaveGear = hotkeys.SaveGear;
                if (hotkeys.CompactSession is not null) view.Hotkeys.CompactSession = hotkeys.CompactSession;
            }

            if (patch.ControllerHotkeys is { } controller)
            {
                if (controller.Enabled is bool enabled) view.ControllerHotkeys.Enabled = enabled;
                if (controller.DeviceMode is not null) view.ControllerHotkeys.DeviceMode = controller.DeviceMode;
                if (controller.DeviceSlot is int slot) view.ControllerHotkeys.DeviceSlot = slot;
                if (controller.GlyphStyle is not null) view.ControllerHotkeys.GlyphStyle = controller.GlyphStyle;
                if (controller.ActivationMode is not null) view.ControllerHotkeys.ActivationMode = controller.ActivationMode;
                if (controller.HoldThresholdMs is int holdMs) view.ControllerHotkeys.HoldThresholdMs = holdMs;
                if (controller.VoiceTriggerMode is not null) view.ControllerHotkeys.VoiceTriggerMode = controller.VoiceTriggerMode;
                if (controller.PollHz is int pollHz) view.ControllerHotkeys.PollHz = pollHz;
                if (controller.Conversation is not null) view.ControllerHotkeys.Conversation = controller.Conversation;
                if (controller.PttVision is not null) view.ControllerHotkeys.PttVision = controller.PttVision;
                if (controller.PttClipboard is not null) view.ControllerHotkeys.PttClipboard = controller.PttClipboard;
                if (controller.PttVoiceOnly is not null) view.ControllerHotkeys.PttVoiceOnly = controller.PttVoiceOnly;
                if (controller.StopSpeaking is not null) view.ControllerHotkeys.StopSpeaking = controller.StopSpeaking;
                if (controller.ToggleMute is not null) view.ControllerHotkeys.ToggleMute = controller.ToggleMute;
                if (controller.SnapVision is not null) view.ControllerHotkeys.SnapVision = controller.SnapVision;
            }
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
