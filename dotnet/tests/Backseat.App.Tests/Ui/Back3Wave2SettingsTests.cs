using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Backseat.App.Controls.Settings;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class Back3Wave2SettingsViewModelTests
{
    [Fact]
    public void Recording_mode_offers_hands_free_open_mic_third_with_plain_english_copy_and_autosave()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        Assert.Equal(
            [
                new SettingOption("hold", "Hold to talk"),
                new SettingOption("tap_silence", "Tap to talk"),
                new SettingOption("open_mic", "Hands-free (open mic)"),
            ],
            vm.RecordingModeOptions);
        Assert.Equal("Hold a key to talk, or tap once and pause to send", vm.RecordingModeDescription);
        Assert.False(vm.ShowSilenceSettings);

        vm.RecordingMode = "open_mic";

        Assert.Equal("open_mic", vm.RecordingMode);
        Assert.Equal("open_mic", vm.Draft!.Audio.RecordingMode);
        Assert.True(vm.ShowSilenceSettings);
        Assert.True(vm.ShowVadThresholdSettings);
        Assert.False(vm.ShowRmsThresholdSettings);
        Assert.Contains("Voice only by default", vm.RecordingModeDescription, StringComparison.Ordinal);
        Assert.Contains("press F9 anytime for a screenshot", vm.RecordingModeDescription, StringComparison.Ordinal);
        Assert.Contains(
            "F8 Conversation remains a separate quick toggle",
            vm.RecordingModeDescription,
            StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", vm.RecordingModeDescription, StringComparison.Ordinal);
        Assert.Contains(nameof(SettingsViewModel.RecordingMode), changed);
        Assert.Contains(nameof(SettingsViewModel.RecordingModeDescription), changed);
        Assert.Contains(nameof(SettingsViewModel.ShowSilenceSettings), changed);
        AudioConfigPatch patch = Assert.IsType<AudioConfigPatch>(Assert.Single(configService.Patches).Audio);
        Assert.Equal("open_mic", patch.RecordingMode);

        vm.RecordingMode = "tap_silence";
        Assert.True(vm.ShowSilenceSettings);
        Assert.True(vm.ShowVadThresholdSettings);
        Assert.StartsWith("Tap once to start and pause to send", vm.RecordingModeDescription, StringComparison.Ordinal);

        vm.RecordingMode = "hold";
        Assert.False(vm.ShowSilenceSettings);
        Assert.False(vm.ShowVadThresholdSettings);
        Assert.False(vm.ShowRmsThresholdSettings);
        Assert.Equal("Hold a key to talk, or tap once and pause to send", vm.RecordingModeDescription);
    }

    [Fact]
    public void Open_mic_shows_silence_settings_for_both_vad_and_rms_detectors()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();

        vm.RecordingMode = "open_mic";
        Assert.True(vm.ShowSilenceSettings);
        Assert.True(vm.ShowVadThresholdSettings);
        Assert.False(vm.ShowRmsThresholdSettings);

        vm.SilenceDetector = "rms";
        Assert.True(vm.ShowSilenceSettings);
        Assert.True(vm.ShowRmsThresholdSettings);
        Assert.False(vm.ShowVadThresholdSettings);
        Assert.True(vm.ShowSilenceThresholdMarker);

        vm.RecordingMode = "tap_silence";
        Assert.True(vm.ShowSilenceSettings);
        Assert.True(vm.ShowRmsThresholdSettings);
        Assert.Contains("Tap to talk and Hands-free", vm.SilenceDetectorToolTip, StringComparison.Ordinal);

        vm.RecordingMode = "hold";
        Assert.False(vm.ShowSilenceSettings);
        Assert.False(vm.ShowRmsThresholdSettings);
        Assert.False(vm.ShowSilenceThresholdMarker);
    }

    [Fact]
    public async Task Retry_vad_warmup_command_uses_orchestrator_guards_concurrency_and_updates_status()
    {
        var vad = new FakeVoiceActivityDetector();
        var orchestrator = new LiveFakeOrchestrator();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        orchestrator.OnRetryVadWarmup = async ct =>
        {
            started.TrySetResult();
            await finish.Task.WaitAsync(ct).ConfigureAwait(false);
            vad.IsReady = true;
            orchestrator.LastError = null;
        };
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(vad: vad, orchestrator: orchestrator);

        Assert.True(vm.IsVadUnavailable);
        Assert.True(vm.ShowVadRetryButton);
        Assert.True(vm.RetryVadWarmupCommand.CanExecute(null));

        Task first = vm.RetryVadWarmupCommand.ExecuteAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, orchestrator.RetryVadWarmupCalls);
        Assert.True(vm.IsVadDownloading);
        Assert.Equal("Downloading Silero VAD...", vm.VadStatusText);
        Assert.False(vm.ShowVadRetryButton);
        Assert.False(vm.RetryVadWarmupCommand.CanExecute(null));

        await vm.RetryVadWarmupCommand.ExecuteAsync();
        Assert.Equal(1, orchestrator.RetryVadWarmupCalls);

        finish.SetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(vm.IsVadReady);
        Assert.False(vm.IsVadDownloading);
        Assert.False(vm.IsVadUnavailable);
        Assert.Equal("Silero VAD ready", vm.VadStatusText);
        Assert.Null(vm.VadLastError);
        Assert.False(vm.ShowVadRetryButton);
        Assert.False(vm.RetryVadWarmupCommand.CanExecute(null));
    }

    [Fact]
    public async Task Retry_vad_warmup_failure_surfaces_redacted_last_error_and_allows_another_retry()
    {
        var vad = new FakeVoiceActivityDetector();
        var orchestrator = new LiveFakeOrchestrator();
        string rawError =
            $"Download failed for key sk-abcdefghijklmnopqrstuvwx at C:\\Users\\{Environment.UserName}\\AppData\\Backseat\\silero_vad.onnx";
        orchestrator.OnRetryVadWarmup = _ =>
        {
            orchestrator.LastError = rawError;
            return Task.CompletedTask;
        };
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(vad: vad, orchestrator: orchestrator);

        await vm.RetryVadWarmupCommand.ExecuteAsync();

        Assert.Equal(1, orchestrator.RetryVadWarmupCalls);
        Assert.False(vm.IsVadReady);
        Assert.True(vm.IsVadUnavailable);
        Assert.False(vm.IsVadDownloading);
        Assert.Equal("Silero VAD unavailable (RMS fallback)", vm.VadStatusText);
        string? lastError = vm.VadLastError;
        Assert.NotNull(lastError);
        Assert.Contains("a local file", lastError, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", lastError, StringComparison.Ordinal);
        Assert.DoesNotContain(Environment.UserName, lastError, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AppData", lastError, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-abcdefghijklmnopqrstuvwx", lastError, StringComparison.Ordinal);
        Assert.True(vm.ShowVadRetryButton);
        Assert.True(vm.RetryVadWarmupCommand.CanExecute(null));

        orchestrator.OnRetryVadWarmup = _ =>
        {
            vad.IsReady = true;
            orchestrator.LastError = null;
            return Task.CompletedTask;
        };
        await vm.RetryVadWarmupCommand.ExecuteAsync();

        Assert.Equal(2, orchestrator.RetryVadWarmupCalls);
        Assert.True(vm.IsVadReady);
        Assert.Equal("Silero VAD ready", vm.VadStatusText);
        Assert.Null(vm.VadLastError);
    }

    [Fact]
    public async Task Retry_vad_warmup_falls_back_to_detector_and_dispose_cancels_in_flight_retry()
    {
        int calls = 0;
        var succeeding = new FakeVoiceActivityDetector();
        succeeding.EnsureReadyHandler = () =>
        {
            calls++;
            succeeding.IsReady = true;
            return Task.FromResult(true);
        };
        (SettingsViewModel vmSuccess, _, _, _) = SettingsHarness.CreateLoaded(vad: succeeding);

        await vmSuccess.RetryVadWarmupCommand.ExecuteAsync();

        Assert.Equal(1, calls);
        Assert.True(vmSuccess.IsVadReady);
        Assert.Equal("Silero VAD ready", vmSuccess.VadStatusText);

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelingVad = new TokenAwareVoiceActivityDetector(started, canceled);
        (SettingsViewModel vmCancel, _, _, _) = SettingsHarness.CreateLoaded(vad: cancelingVad);

        Task retry = vmCancel.RetryVadWarmupCommand.ExecuteAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(vmCancel.IsVadDownloading);
        Assert.Equal("Downloading Silero VAD...", vmCancel.VadStatusText);

        vmCancel.Dispose();

        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await retry.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, cancelingVad.EnsureReadyCalls);
        Assert.False(vmCancel.IsVadReady);
        vmCancel.Dispose();
    }

    [Fact]
    public void Vad_last_error_scrubs_spaced_paths_unc_posix_home_uris_urls_and_tokens_fail_closed()
    {
        var vad = new FakeVoiceActivityDetector();
        var orchestrator = new LiveFakeOrchestrator();
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(vad: vad, orchestrator: orchestrator);

        const string plainMessage =
            "Voice detector download was interrupted. Check your connection and retry.";
        Assert.Equal(plainMessage, SanitizeViaVm(vm, orchestrator, plainMessage));
        Assert.Equal(
            "Silero VAD could not be loaded; using RMS fallback.",
            SanitizeViaVm(vm, orchestrator, "Silero VAD could not be loaded; using RMS fallback."));

        string spacedDrive = SanitizeViaVm(
            vm,
            orchestrator,
            @"Could not load C:\Program Files (x86)\Backseat\data\secret.onnx; retry from Settings.");
        Assert.StartsWith("Could not load a local file", spacedDrive, StringComparison.Ordinal);
        foreach (string leak in new[]
                 {
                     "Program Files",
                     "Files (x86)",
                     "Backseat",
                     "data",
                     "secret.onnx",
                     "retry from Settings",
                 })
        {
            Assert.DoesNotContain(leak, spacedDrive, StringComparison.OrdinalIgnoreCase);
        }

        string apostropheDrive = SanitizeViaVm(
            vm,
            orchestrator,
            @"Could not load C:\Users\John O'Brien\secret.onnx please retry");
        Assert.StartsWith("Could not load a local file", apostropheDrive, StringComparison.Ordinal);
        foreach (string leak in new[] { "John", "O'Brien", "Users", "secret.onnx", "please retry" })
        {
            Assert.DoesNotContain(leak, apostropheDrive, StringComparison.OrdinalIgnoreCase);
        }

        string[] uncSamples =
        [
            @"Share unavailable: \\server\My Share\models\secret\vad.onnx (code 5)",
            @"Share unavailable: //server/My Share/models/secret/vad.onnx (code 5)",
            @"Share unavailable: \\server/My Share/models/secret/vad.onnx (code 5)",
            @"Share unavailable: //server\My Share\models\secret\vad.onnx (code 5)",
            @"Share unavailable: \/server\My Share\models\secret\vad.onnx (code 5)",
            @"Share unavailable: /\server\My Share\models\secret\vad.onnx (code 5)",
        ];
        foreach (string sample in uncSamples)
        {
            string uncShare = SanitizeViaVm(vm, orchestrator, sample);
            Assert.StartsWith("Share unavailable: a local file", uncShare, StringComparison.Ordinal);
            foreach (string leak in new[] { "server", "My Share", "models", "secret", "vad.onnx", "code 5" })
            {
                Assert.DoesNotContain(leak, uncShare, StringComparison.OrdinalIgnoreCase);
            }
        }

        string posixHome = SanitizeViaVm(
            vm,
            orchestrator,
            "File missing: /home/player/secret/model.onnx (please retry)");
        Assert.StartsWith("File missing: a local file", posixHome, StringComparison.Ordinal);
        foreach (string leak in new[] { "/home", "player", "secret", "model.onnx", "please retry" })
        {
            Assert.DoesNotContain(leak, posixHome, StringComparison.OrdinalIgnoreCase);
        }

        string posixUsers = SanitizeViaVm(
            vm,
            orchestrator,
            "Access denied: /Users/John Doe/secret/config.json please retry");
        Assert.StartsWith("Access denied: a local file", posixUsers, StringComparison.Ordinal);
        foreach (string leak in new[] { "/Users", "John Doe", "secret", "config.json", "please retry" })
        {
            Assert.DoesNotContain(leak, posixUsers, StringComparison.OrdinalIgnoreCase);
        }

        foreach (string sample in new[]
                 {
                     "File missing: ~/secret/model.onnx please retry",
                     @"File missing: ~\secret\model.onnx please retry",
                 })
        {
            string tildePath = SanitizeViaVm(vm, orchestrator, sample);
            Assert.StartsWith("File missing: a local file", tildePath, StringComparison.Ordinal);
            foreach (string leak in new[] { "~/", @"~\", "secret", "model.onnx", "please retry" })
            {
                Assert.DoesNotContain(leak, tildePath, StringComparison.OrdinalIgnoreCase);
            }
        }

        string fileUri = SanitizeViaVm(
            vm,
            orchestrator,
            "Bad model: file:///C:/Users/Player/My Documents/secret.onnx?download=1 retry now");
        Assert.StartsWith("Bad model: a local file", fileUri, StringComparison.Ordinal);
        foreach (string leak in new[] { "file://", "My Documents", "secret.onnx", "download=1", "retry now" })
        {
            Assert.DoesNotContain(leak, fileUri, StringComparison.OrdinalIgnoreCase);
        }

        string httpsUrl = SanitizeViaVm(
            vm,
            orchestrator,
            "Fetch failed: https://example.com/download?token=abc123&key=supersecret#frag please retry");
        Assert.StartsWith("Fetch failed: a web link", httpsUrl, StringComparison.Ordinal);
        foreach (string leak in new[] { "example.com", "token", "abc123", "key=", "supersecret", "#frag" })
        {
            Assert.DoesNotContain(leak, httpsUrl, StringComparison.OrdinalIgnoreCase);
        }

        string httpUrl = SanitizeViaVm(
            vm,
            orchestrator,
            "Fetch failed: http://example.com/download?token=abc123&key=supersecret#frag please retry");
        Assert.StartsWith("Fetch failed: a web link", httpUrl, StringComparison.Ordinal);
        foreach (string leak in new[] { "http://", "example.com", "token", "abc123", "key=", "supersecret", "#frag", "retry" })
        {
            Assert.DoesNotContain(leak, httpUrl, StringComparison.OrdinalIgnoreCase);
        }

        string combined = SanitizeViaVm(
            vm,
            orchestrator,
            @"Download failed for C:\Program Files (x86)\Backseat\data\silero_vad.onnx; retry from \\server\My Share\models\vad.onnx or /home/alice/models/vad.onnx at https://example.com/a/b?x=1.");
        Assert.Equal("Download failed for a local file", combined);

        string authorization = SanitizeViaVm(
            vm,
            orchestrator,
            "Auth error: Authorization: Bearer abcdef123456");
        Assert.Equal("Auth error: [REDACTED]", authorization);

        string standaloneBearer = SanitizeViaVm(
            vm,
            orchestrator,
            "Rejected Bearer abcdef123456 please retry");
        Assert.Equal("Rejected [REDACTED]", standaloneBearer);

        string shortStandaloneBearer = SanitizeViaVm(
            vm,
            orchestrator,
            "Rejected Bearer abc please retry");
        Assert.Equal("Rejected [REDACTED]", shortStandaloneBearer);

        string googleHeader = SanitizeViaVm(
            vm,
            orchestrator,
            "Rejected x-goog-api-key: shortvalue123 please retry");
        Assert.Equal("Rejected [REDACTED]", googleHeader);

        string googleHeaderEquals = SanitizeViaVm(
            vm,
            orchestrator,
            "Rejected x-goog-api-key=abc please retry");
        Assert.Equal("Rejected [REDACTED]", googleHeaderEquals);

        string apiKeyAssignment = SanitizeViaVm(vm, orchestrator, "Config failed: api_key=topsecretvalue retry");
        Assert.Equal("Config failed: [REDACTED]", apiKeyAssignment);

        string geminiKey = SanitizeViaVm(
            vm,
            orchestrator,
            "Provider rejected AIzaSyExampleKey0123456789abcdef");
        Assert.DoesNotContain("AIza", geminiKey, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", geminiKey, StringComparison.Ordinal);

        Assert.Equal(
            "Short [REDACTED] rejected",
            SanitizeViaVm(vm, orchestrator, "Short sk-abc123 rejected"));
        Assert.Equal(
            "Short [REDACTED] rejected",
            SanitizeViaVm(vm, orchestrator, "Short AIzaShort1 rejected"));

        string identity = SanitizeViaVm(
            vm,
            orchestrator,
            $"User {Environment.UserName} could not load the detector, retry.");
        Assert.DoesNotContain(Environment.UserName, identity, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[REDACTED]", identity, StringComparison.Ordinal);
    }

    [Fact]
    public void Vad_identity_scrubbing_redacts_bounded_short_identities_and_prefers_longest_matches()
    {
        Assert.Equal(
            "User [REDACTED] failed; also alert normal",
            SettingsViewModel.ScrubVadIdentityText(
                "User al failed; also alert normal",
                userName: "al",
                machineName: null));
        Assert.Equal(
            "User [REDACTED] failed",
            SettingsViewModel.ScrubVadIdentityText("User AL failed", userName: "al", machineName: null));
        Assert.Equal(
            "User-[REDACTED]!",
            SettingsViewModel.ScrubVadIdentityText("User-al!", userName: "al", machineName: null));
        Assert.Equal(
            "[REDACTED] on [REDACTED]",
            SettingsViewModel.ScrubVadIdentityText(
                "annabelle on ann",
                userName: "ann",
                machineName: "annabelle"));
        Assert.Equal(
            "[REDACTED] on [REDACTED]",
            SettingsViewModel.ScrubVadIdentityText(
                "annabelle on ann",
                userName: "annabelle",
                machineName: "ann"));
        Assert.Equal(
            "x[REDACTED]y",
            SettingsViewModel.ScrubVadIdentityText("xplayery", userName: "player", machineName: null));
    }

    private static string SanitizeViaVm(
        SettingsViewModel vm,
        LiveFakeOrchestrator orchestrator,
        string rawError)
    {
        orchestrator.LastError = rawError;
        string? sanitized = vm.VadLastError;
        Assert.NotNull(sanitized);
        return sanitized!;
    }

    [Fact]
    public void Toggle_mic_mute_hotkey_row_binds_validates_autosaves_and_stays_distinct_from_tts_mute()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded();
        KeybindFieldViewModel row = Assert.Single(vm.HotkeyRows, candidate => candidate.Field == "toggle_mic_mute");

        Assert.Equal("Pause open mic", row.Label);
        Assert.Equal(
            "Temporarily pause hands-free listening for Discord or friends",
            row.Description);
        Assert.Equal("Not set", row.DisplayText);
        Assert.DoesNotContain(vm.CoreHotkeyRows, candidate => candidate.Field == "toggle_mic_mute");
        Assert.Contains(row, vm.MoreHotkeyRows);
        Assert.NotEqual("Mute voice replies", row.Label);
        Assert.False(vm.Draft!.Audio.TtsMuted);

        row.StartCommand.Execute(null);
        Assert.True(row.IsRecording);
        Assert.True(vm.HandleKeyInput("M", ctrl: true, shift: false, alt: true));

        Assert.False(row.IsRecording);
        Assert.Null(row.Error);
        Assert.Equal("CTRL+ALT+M", row.Binding);
        Assert.Equal("CTRL+ALT+M", row.DisplayText);
        Assert.Equal("CTRL+ALT+M", vm.Draft.Hotkeys.ToggleMicMute);
        Assert.False(vm.Draft.Audio.TtsMuted);
        Assert.False(vm.IsDirty);
        ConfigPatch saved = Assert.Single(configService.Patches);
        HotkeysConfigPatch hotkeys = Assert.IsType<HotkeysConfigPatch>(saved.Hotkeys);
        Assert.Equal("CTRL+ALT+M", hotkeys.ToggleMicMute);
        Assert.Null(saved.Audio);

        row.StartCommand.Execute(null);
        Assert.True(vm.HandleKeyInput("F9", ctrl: false, shift: false, alt: false));
        Assert.False(row.IsRecording);
        Assert.NotNull(row.Error);
        Assert.Contains("hotkeys.toggle_mic_mute", row.Error, StringComparison.Ordinal);
        Assert.Contains("duplicates hotkeys.ptt_vision", row.Error, StringComparison.Ordinal);
        Assert.Equal("CTRL+ALT+M", row.Binding);
        Assert.Single(configService.Patches);

        row.ClearCommand.Execute(null);
        Assert.Equal(string.Empty, row.Binding);
        Assert.Equal("Not set", row.DisplayText);
        Assert.Equal(string.Empty, vm.Draft.Hotkeys.ToggleMicMute);
        ConfigPatch cleared = configService.Patches[^1];
        Assert.Equal(string.Empty, Assert.IsType<HotkeysConfigPatch>(cleared.Hotkeys).ToggleMicMute);

        ConfigView viewWithBinding = SettingsHarness.CreateConfig(config =>
            config.Hotkeys.ToggleMicMute = "CTRL+ALT+P");
        (SettingsViewModel loaded, _, _, _) = SettingsHarness.CreateLoaded(viewWithBinding);
        KeybindFieldViewModel loadedRow = Assert.Single(
            loaded.HotkeyRows,
            candidate => candidate.Field == "toggle_mic_mute");
        Assert.Equal("CTRL+ALT+P", loadedRow.Binding);
    }

    private sealed class TokenAwareVoiceActivityDetector : IVoiceActivityDetector
    {
        private readonly TaskCompletionSource _started;
        private readonly TaskCompletionSource _canceled;

        public TokenAwareVoiceActivityDetector(TaskCompletionSource started, TaskCompletionSource canceled)
        {
            _started = started;
            _canceled = canceled;
        }

        public bool IsReady => false;

        public string ActiveEngine => "rms";

        public int EnsureReadyCalls { get; private set; }

        public float? EvaluateFrame(ReadOnlySpan<short> pcm16k) => null;

        public void Reset()
        {
        }

        public async Task<bool> EnsureReadyAsync(IProgress<double>? progress = null, CancellationToken ct = default)
        {
            EnsureReadyCalls++;
            _started.TrySetResult();
            var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using CancellationTokenRegistration registration = ct.Register(() =>
            {
                _canceled.TrySetResult();
                canceled.TrySetCanceled(ct);
            });
            try
            {
                await canceled.Task.ConfigureAwait(false);
                return false;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }
    }
}

public sealed class Back3Wave2SettingsViewStaTests
{
    [Fact]
    public void SettingsView_open_mic_shows_vad_sliders_status_retry_and_redacted_error_without_overflow()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                var vad = new FakeVoiceActivityDetector();
                var orchestrator = new LiveFakeOrchestrator
                {
                    LastError =
                        $"Model download failed for C:\\Users\\{Environment.UserName}\\AppData\\silero_vad.onnx",
                };
                (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(
                    configureConfig: view => view.Audio.RecordingMode = "open_mic",
                    vad: vad,
                    orchestrator: orchestrator);
                vm.Update(SettingsHarness.CreateSnapshot() with
                {
                    Ui = new UiSettingsView { RecordingMode = "open_mic" },
                });
                vm.OpenSection(SettingsSection.VoiceAndAudio);
                var view = new SettingsView { DataContext = vm };

                var recordingRow = Assert.IsType<SettingRowControl>(view.FindName("RecordingModeRow"));
                var detectorRow = Assert.IsType<Grid>(view.FindName("SilenceDetectorRow"));
                var vadRow = Assert.IsType<Grid>(view.FindName("VadThresholdRow"));
                var statusText = Assert.IsType<TextBlock>(view.FindName("VadStatusText"));
                var lastErrorText = Assert.IsType<TextBlock>(view.FindName("VadLastErrorText"));
                var retryButton = Assert.IsType<Button>(view.FindName("RetryVadButton"));
                var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                VisualFixture.RenderPng(view, 1280, 800);
                FlushDispatcher(view);

                Assert.Contains("Voice only by default", recordingRow.Description, StringComparison.Ordinal);
                Assert.Contains("F9", recordingRow.Description, StringComparison.Ordinal);
                Assert.Contains("F8 Conversation", recordingRow.Description, StringComparison.Ordinal);
                Assert.Equal("Retry", retryButton.Content);
                Assert.Equal("Retry Silero VAD", AutomationProperties.GetName(retryButton));
                Assert.Same(view.FindResource("SecondaryButtonStyle"), retryButton.Style);
                Assert.Contains(
                    FindVisualChildren<TextBlock>(view),
                    block => block.Text.Contains("Tap to talk and Hands-free", StringComparison.Ordinal));

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    byte[] png = VisualFixture.RenderPng(view, width, height);
                    Assert.NotEmpty(png);
                    FlushDispatcher(view);

                    ComboBox modeCombo = FindVisualChildren<ComboBox>(view)
                        .Single(box => AutomationProperties.GetName(box) == "Recording mode");
                    Assert.Contains(
                        "Hands-free (open mic)",
                        FindVisualChildren<TextBlock>(modeCombo)
                            .Where(block => block.Visibility == Visibility.Visible)
                            .Select(block => block.Text));
                    Assert.Equal(Visibility.Visible, detectorRow.Visibility);
                    Assert.Equal(Visibility.Visible, vadRow.Visibility);
                    Assert.True(vadRow.ActualHeight > 0);

                    Slider probabilitySlider = FindVisualChildren<Slider>(view)
                        .Single(slider => AutomationProperties.GetName(slider) == "Speech probability threshold");
                    Assert.Equal(0.10, probabilitySlider.Minimum, 9);
                    Assert.Equal(0.95, probabilitySlider.Maximum, 9);

                    Assert.Equal("Silero VAD unavailable (RMS fallback)", statusText.Text);
                    Assert.Equal(Visibility.Visible, statusText.Visibility);
                    Assert.Same(view.FindResource("TextMutedBrush"), statusText.Foreground);
                    Assert.Equal(Visibility.Visible, lastErrorText.Visibility);
                    Assert.Contains("a local file", lastErrorText.Text, StringComparison.Ordinal);
                    Assert.DoesNotContain(Environment.UserName, lastErrorText.Text, StringComparison.OrdinalIgnoreCase);
                    Assert.Equal(Visibility.Visible, retryButton.Visibility);
                    Assert.True(retryButton.IsEnabled);
                    Assert.Contains("Voice only by default", recordingRow.Description, StringComparison.Ordinal);
                    AssertNoHorizontalOverflow(view, width);
                    Assert.True(
                        scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                        $"Width {width}: extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");
                }

                orchestrator.OnRetryVadWarmup = _ =>
                {
                    vad.IsReady = true;
                    orchestrator.LastError = null;
                    return Task.CompletedTask;
                };
                retryButton.Command!.Execute(null);
                FlushDispatcher(view);

                Assert.Equal(1, orchestrator.RetryVadWarmupCalls);
                Assert.True(vm.IsVadReady);
                Assert.Equal("Silero VAD ready", statusText.Text);
                Assert.Equal(Visibility.Collapsed, lastErrorText.Visibility);
                Assert.Equal(Visibility.Collapsed, retryButton.Visibility);
                AssertNoHorizontalOverflow(view, 560);
            });
        });
    }

    [Fact]
    public void SettingsView_hotkeys_shows_pause_open_mic_row_distinct_from_tts_mute_without_overflow()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
                vm.OpenSection(SettingsSection.Hotkeys);
                var view = new SettingsView { DataContext = vm };
                var moreHotkeys = Assert.IsType<Expander>(view.FindName("MoreHotkeysExpander"));
                moreHotkeys.IsExpanded = true;
                FlushDispatcher(view);

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    VisualFixture.RenderPng(view, width, height);
                    FlushDispatcher(view);
                    string[] visibleTexts = FindVisualChildren<TextBlock>(view)
                        .Where(block => block.Visibility == Visibility.Visible)
                        .Select(block => block.Text)
                        .ToArray();
                    Assert.Contains("Pause open mic", visibleTexts);
                    Assert.Contains(
                        "Temporarily pause hands-free listening for Discord or friends",
                        visibleTexts);
                    Assert.DoesNotContain("Mute voice replies", visibleTexts);
                    Button keybindButton = FindVisualChildren<Button>(view)
                        .Single(button =>
                            AutomationProperties.GetName(button) == "Pause open mic hotkey: Not set");
                    Assert.True(keybindButton.IsEnabled);
                    AssertNoHorizontalOverflow(view, width);
                    var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                    Assert.True(
                        scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                        $"Width {width}: extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");
                }

                KeybindFieldViewModel row = vm.HotkeyRows.Single(candidate => candidate.Field == "toggle_mic_mute");
                row.StartCommand.Execute(null);
                vm.HandleKeyInput("M", ctrl: true, shift: false, alt: true);
                FlushDispatcher(view);

                Assert.False(row.IsRecording);
                Assert.Equal("CTRL+ALT+M", row.Binding);
                Assert.Equal("CTRL+ALT+M", vm.Draft!.Hotkeys.ToggleMicMute);
                Assert.Contains(
                    FindVisualChildren<Button>(view),
                    button => AutomationProperties.GetName(button) == "Pause open mic hotkey: CTRL+ALT+M");
            });
        });
    }

    private static void FlushDispatcher(SettingsView view)
    {
        view.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        view.UpdateLayout();
    }

    private static void AssertNoHorizontalOverflow(FrameworkElement root, double width)
    {
        foreach (FrameworkElement element in FindVisualChildren<FrameworkElement>(root))
        {
            if (!element.IsVisible || element.ActualWidth <= 0 || element.ActualHeight <= 0)
            {
                continue;
            }

            Rect bounds;
            try
            {
                bounds = element.TransformToAncestor(root)
                    .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            Assert.True(
                bounds.Right <= width + 1.0,
                $"{element.GetType().Name} overflowed at width {width}: right {bounds.Right}.");
            Assert.True(
                bounds.Left >= -1.0,
                $"{element.GetType().Name} underflowed at width {width}: left {bounds.Left}.");
        }
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root)
        where T : DependencyObject
    {
        if (root is T typed)
        {
            yield return typed;
        }

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            foreach (T nested in FindVisualChildren<T>(child))
            {
                yield return nested;
            }
        }
    }
}
