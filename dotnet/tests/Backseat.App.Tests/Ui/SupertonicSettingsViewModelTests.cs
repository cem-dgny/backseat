using Backseat.App.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

internal sealed class FakeSupertonicModelManager : ISupertonicModelManager
{
    public const long TotalCoreBytes = 398_376_209L;

    public string EngineKey => TtsEngineCatalog.Supertonic;

    public TtsEngineDownloadStatus Status { get; set; } = new(
        TtsEngineDownloadState.NotDownloaded,
        false,
        0,
        TotalCoreBytes,
        0.0,
        []);

    public int EnsureCoreCalls { get; private set; }

    public List<string> EnsureVoiceCalls { get; } = [];

    public int CancelCalls { get; private set; }

    public Func<IProgress<double>?, CancellationToken, Task<TtsEngineDownloadStatus>>? EnsureCoreHandler { get; set; }

    public Func<string, IProgress<double>?, CancellationToken, Task<string>>? EnsureVoiceHandler { get; set; }

    public TtsEngineDownloadStatus GetStatus() => Status;

    public Task<TtsEngineDownloadStatus> EnsureCoreModelsAsync(
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        EnsureCoreCalls++;
        if (EnsureCoreHandler is not null)
        {
            return EnsureCoreHandler(progress, ct);
        }

        progress?.Report(1.0);
        Status = new TtsEngineDownloadStatus(
            TtsEngineDownloadState.Ready,
            true,
            TotalCoreBytes,
            TotalCoreBytes,
            1.0,
            Status.InstalledVoices);
        return Task.FromResult(Status);
    }

    public Task<string> EnsureVoiceAsync(
        string voiceId,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        EnsureVoiceCalls.Add(voiceId);
        if (EnsureVoiceHandler is not null)
        {
            return EnsureVoiceHandler(voiceId, progress, ct);
        }

        var installed = new List<string>(Status.InstalledVoices);
        if (!installed.Contains(voiceId, StringComparer.OrdinalIgnoreCase))
        {
            installed.Add(voiceId);
        }

        Status = Status with { InstalledVoices = installed };
        progress?.Report(1.0);
        return Task.FromResult($"C:\\models\\supertonic-3\\voice_styles\\{voiceId}.json");
    }

    public void CancelActiveDownload()
    {
        CancelCalls++;
    }
}

public sealed class SupertonicSettingsViewModelTests
{
    private static (
        SettingsViewModel ViewModel,
        PocketTtsFakeConfigService Config,
        FakePocketTtsModelManager PocketManager,
        FakeSupertonicModelManager SupertonicManager,
        FakeVoicePreviewService Preview,
        ToastService Toasts) CreateLoaded(
        Action<ConfigView>? configureConfig = null,
        FakePocketTtsModelManager? pocketManager = null,
        FakeSupertonicModelManager? supertonicManager = null,
        FakeVoicePreviewService? preview = null,
        IVoiceCatalog? voiceCatalog = null)
    {
        ConfigView cfg = SettingsHarness.CreateConfig(configureConfig);
        var configService = new PocketTtsFakeConfigService(cfg);
        var deviceService = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
        var toasts = SettingsHarness.CreateToasts();
        var pocket = pocketManager ?? new FakePocketTtsModelManager();
        var supertonic = supertonicManager ?? new FakeSupertonicModelManager();
        var voicePreview = preview ?? new FakeVoicePreviewService();
        var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            deviceService,
            voicePreview: voicePreview,
            voiceCatalog: voiceCatalog ?? new FakeVoiceCatalog(),
            autoSaveDebounceDelay: TimeSpan.Zero,
            pocketTtsModelManager: pocket,
            supertonicModelManager: supertonic);
        vm.EnsureLoadedAsync().GetAwaiter().GetResult();
        return (vm, configService, pocket, supertonic, voicePreview, toasts);
    }

    [Fact]
    public void Reusable_TtsEngineRows_includes_kokoro_pocket_and_supertonic_with_expected_metadata()
    {
        (SettingsViewModel vm, _, _, _, _, ToastService toasts) = CreateLoaded();
        using (toasts)
        using (vm)
        {
            Assert.Equal(4, vm.TtsEngineRows.Count);
            Assert.Equal(
                [TtsEngineCatalog.Kokoro, TtsEngineCatalog.PocketTts, TtsEngineCatalog.Supertonic, TtsEngineCatalog.Zonos],
                vm.TtsEngineRows.Select(static row => row.EngineKey).ToArray());

            TtsEngineRowViewModel supertonicRow = vm.GetTtsEngineRow(TtsEngineCatalog.Supertonic);
            Assert.Equal("Supertonic 3", supertonicRow.DisplayName);
            Assert.Equal("CPU only \u00B7 0 MB GPU VRAM", supertonicRow.UsagePrimaryText);
            Assert.Equal("~550-750 MB RAM", supertonicRow.UsageSecondaryText);
            Assert.Equal("~398 MB", supertonicRow.SizePrimaryText);
            Assert.Equal("+ ~0.3 MB/voice", supertonicRow.SizeSecondaryText);
            Assert.True(supertonicRow.IsDownloadable);
            Assert.True(supertonicRow.ShowDownloadButton);
            Assert.False(supertonicRow.ShowInUseBadge);
            Assert.False(supertonicRow.ShowUseButton);
            Assert.Equal("Download (~398 MB)", supertonicRow.DownloadButtonLabel);
            Assert.Equal(TtsEngineCatalog.DefaultSupertonicVoice, vm.SupertonicVoice);
            Assert.Equal("F1", vm.SupertonicVoice);
            Assert.Equal(TtsEngineCatalog.DefaultSupertonicSteps, vm.SupertonicSteps);
            Assert.Equal(5, vm.SupertonicSteps);
            Assert.Equal("F1 (Calm Steady Female, Default)", vm.SupertonicVoiceOptions.Single(v => v.Id == "F1").Label);
            Assert.Equal(10, vm.SupertonicVoiceOptions.Count);
        }
    }

    [Fact]
    public async Task Switching_across_all_three_engines_preserves_independent_voices_and_controls()
    {
        (SettingsViewModel vm, PocketTtsFakeConfigService config, _, _, _, ToastService toasts) = CreateLoaded(
            configureConfig: view =>
            {
                view.Tts.Engine = TtsEngineCatalog.Kokoro;
                view.Tts.Voice = "af_bella";
                view.Tts.PocketVoice = "alba";
                view.Tts.SupertonicVoice = "F1";
            });
        using (toasts)
        using (vm)
        {
            Assert.True(vm.IsTtsSpeedEnabled);
            Assert.True(vm.IsTtsDeviceEnabled);

            vm.TtsEngine = TtsEngineCatalog.Supertonic;
            await vm.FlushPendingSaveAsync();

            Assert.True(vm.IsSupertonicSelected);
            Assert.False(vm.IsKokoroTtsSelected);
            Assert.False(vm.IsPocketTtsSelected);
            Assert.True(vm.IsCuratedVoiceEngineSelected);
            Assert.False(vm.HasRestartRequired);
            Assert.Equal(TtsEngineCatalog.SupertonicSystemUsageSummary, vm.SelectedTtsEngineSystemUsageSummary);
            Assert.Equal(10, vm.VoiceOptions.Count);
            Assert.Equal("F1", vm.ActiveCuratedVoiceId);
            Assert.True(vm.IsTtsSpeedEnabled);
            Assert.Equal("Adjusts speaking pace for Kokoro-82M, Supertonic 3, and ZONOS3-Mini.", vm.TtsSpeedDescription);
            Assert.False(vm.IsTtsDeviceEnabled);
            Assert.Equal("Supertonic 3 runs on CPU only (0 MB GPU VRAM)", vm.TtsActiveDeviceCaption);

            vm.SupertonicVoice = "M3";
            await vm.FlushPendingSaveAsync();
            Assert.Equal("M3", vm.SupertonicVoice);
            Assert.Equal("af_bella", vm.Draft!.Tts.Voice);
            Assert.Equal("alba", vm.Draft.Tts.PocketVoice);
            Assert.Null(config.Patches.Last().Tts?.Voice);
            Assert.Null(config.Patches.Last().Tts?.PocketVoice);

            vm.TtsEngine = TtsEngineCatalog.PocketTts;
            await vm.FlushPendingSaveAsync();
            Assert.False(vm.IsTtsSpeedEnabled);
            Assert.False(vm.IsTtsDeviceEnabled);
            vm.PocketTtsVoice = "marius";
            await vm.FlushPendingSaveAsync();

            vm.TtsEngine = TtsEngineCatalog.Kokoro;
            await vm.FlushPendingSaveAsync();
            Assert.True(vm.IsTtsSpeedEnabled);
            Assert.True(vm.IsTtsDeviceEnabled);

            Assert.Equal("af_bella", vm.TtsVoice);
            Assert.Equal("marius", vm.PocketTtsVoice);
            Assert.Equal("M3", vm.SupertonicVoice);
            Assert.False(vm.HasRestartRequired);
        }
    }

    [Fact]
    public async Task Supertonic_download_lifecycle_handles_all_four_states_cancel_and_retry()
    {
        var manager = new FakeSupertonicModelManager();
        (SettingsViewModel vm, _, _, _, _, ToastService toasts) = CreateLoaded(
            configureConfig: view => view.Tts.Engine = TtsEngineCatalog.Supertonic,
            supertonicManager: manager);
        using (toasts)
        using (vm)
        {
            TtsEngineRowViewModel row = vm.GetTtsEngineRow(TtsEngineCatalog.Supertonic);
            Assert.True(vm.IsSupertonicNotDownloaded);
            Assert.True(row.ShowDownloadButton);
            Assert.True(row.ShowNotDownloadedCaption);
            Assert.True(vm.CanDownloadSupertonic);
            Assert.False(vm.CanCancelSupertonicDownload);

            var gate = new TaskCompletionSource<TtsEngineDownloadStatus>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            IProgress<double>? capturedProgress = null;
            manager.EnsureCoreHandler = (progress, ct) =>
            {
                capturedProgress = progress;
                ct.Register(() => gate.TrySetCanceled(ct));
                return gate.Task;
            };

            Task firstDownload = row.DownloadCommand.ExecuteAsync();
            Assert.True(vm.IsSupertonicDownloading);
            Assert.True(row.ShowCancelButton);
            Assert.True(row.ShowDownloadingPanel);
            Assert.False(vm.CanDownloadSupertonic);
            Assert.True(vm.CanCancelSupertonicDownload);

            capturedProgress!.Report(0.42);
            Assert.Equal(42, vm.SupertonicDownloadPercent);
            Assert.Equal(0.42, vm.SupertonicDownloadProgressFraction, 3);
            Assert.Contains("42%", vm.SupertonicStatusText, StringComparison.Ordinal);
            Assert.Contains("398 MB", vm.SupertonicStatusText, StringComparison.Ordinal);

            row.CancelDownloadCommand.Execute(null);
            await firstDownload;

            Assert.Equal(1, manager.CancelCalls);
            Assert.True(vm.IsSupertonicNotDownloaded);
            Assert.False(vm.IsSupertonicError);

            manager.EnsureCoreHandler = (_, _) =>
                Task.FromException<TtsEngineDownloadStatus>(new InvalidOperationException("Mirror timeout"));
            await row.DownloadCommand.ExecuteAsync();

            Assert.True(vm.IsSupertonicError);
            Assert.True(row.ShowRetryButton);
            Assert.True(row.ShowErrorCaption);
            Assert.Equal("Mirror timeout", vm.SupertonicStatusText);
            Assert.Equal("Retry", vm.SupertonicDownloadButtonLabel);
            Assert.Contains(
                toasts.Toasts,
                toast => toast.Kind == ToastKind.Error && toast.Message.Contains("Mirror timeout", StringComparison.Ordinal));

            manager.EnsureCoreHandler = null;
            await row.DownloadCommand.ExecuteAsync();

            Assert.True(vm.IsSupertonicReady);
            Assert.True(row.ShowInUseBadge);
            Assert.False(row.ShowUseButton);
            Assert.True(row.ShowReadyCaption);
            Assert.Equal("Ready \u00B7 CPU, 0 MB VRAM, 44.1 kHz", vm.SupertonicStatusText);
            Assert.DoesNotContain("OpenRAIL-M", vm.SupertonicStatusText, StringComparison.Ordinal);
            Assert.Contains("44.1 kHz", vm.SupertonicStatusText, StringComparison.Ordinal);
            Assert.True(vm.CanTestVoice);

            vm.SelectKokoroEngineCommand.Execute(null);
            Assert.True(vm.IsKokoroTtsSelected);
            Assert.False(row.ShowInUseBadge);
            Assert.True(row.ShowUseButton);

            manager.Status = manager.Status with { State = TtsEngineDownloadState.Error, CoreFilesPresent = false, ErrorMessage = "Disk error" };
            vm.RefreshSupertonicModelStatus();
            Assert.True(vm.IsSupertonicError);
            Assert.Equal("Disk error", vm.SupertonicStatusText);
        }
    }

    [Fact]
    public async Task Supertonic_steps_persist_and_reset_to_defaults_restores_F1_and_5()
    {
        (SettingsViewModel vm, PocketTtsFakeConfigService config, _, _, _, ToastService toasts) = CreateLoaded();
        using (toasts)
        using (vm)
        {
            Assert.False(vm.CanResetVoiceAndAudio);

            vm.TtsEngine = TtsEngineCatalog.Supertonic;
            vm.SupertonicVoice = "F4";
            vm.SupertonicSteps = 10;
            await vm.FlushPendingSaveAsync();

            Assert.Equal("F4", config.View.Tts.SupertonicVoice);
            Assert.Equal(10, config.View.Tts.SupertonicSteps);
            Assert.Equal("10", vm.SupertonicStepsOptionValue);
            Assert.True(vm.CanResetVoiceAndAudio);

            await ((AsyncRelayCommand)vm.ResetVoiceAndAudioCommand).ExecuteAsync();
            await vm.FlushPendingSaveAsync();

            Assert.Equal(TtsEngineCatalog.Kokoro, vm.TtsEngine);
            Assert.Equal("F1", vm.SupertonicVoice);
            Assert.Equal(5, vm.SupertonicSteps);
            Assert.Equal("5", vm.SupertonicStepsOptionValue);
            Assert.False(vm.CanResetVoiceAndAudio);
        }
    }

    [Fact]
    public async Task Voice_preview_passes_supertonic_engine_voice_and_speed_and_fetches_missing_voice()
    {
        var manager = new FakeSupertonicModelManager();
        var preview = new FakeVoicePreviewService();
        (SettingsViewModel vm, _, _, _, _, ToastService toasts) = CreateLoaded(
            configureConfig: view =>
            {
                view.Tts.Engine = TtsEngineCatalog.Supertonic;
                view.Tts.SupertonicVoice = "F3";
                view.Tts.Speed = 1.25;
            },
            supertonicManager: manager,
            preview: preview);
        using (toasts)
        using (vm)
        {
            Assert.False(vm.CanTestVoice);
            Assert.Contains("Download Supertonic 3", vm.VoicePreviewHint, StringComparison.Ordinal);

            await vm.DownloadSupertonicCommand.ExecuteAsync();
            Assert.True(vm.CanTestVoice);

            // Speed validation applies to Supertonic too.
            vm.TtsSpeedText = "3.0";
            Assert.False(vm.CanTestVoice);
            Assert.Equal("Fix TTS speed to preview.", vm.VoicePreviewHint);

            vm.TtsSpeedText = "1.25";
            Assert.True(vm.CanTestVoice);

            await vm.ToggleVoicePreviewAsync();
            Assert.Equal(["F3"], manager.EnsureVoiceCalls);
            Assert.Equal(1, preview.PlayCalls);
            Assert.Equal(TtsEngineCatalog.Supertonic, preview.LastRequest!.Engine);
            Assert.Equal("F3", preview.LastRequest.Voice);
            Assert.Equal(1.25, preview.LastRequest.Speed, 3);
            Assert.Equal("Preview complete", vm.VoicePreviewStatus);

            await vm.ToggleVoicePreviewAsync();
            Assert.Single(manager.EnsureVoiceCalls);
            Assert.Equal(2, preview.PlayCalls);
        }
    }

    [Fact]
    public async Task Overview_summary_and_engine_status_reflect_supertonic_and_server_errors()
    {
        (SettingsViewModel vm, PocketTtsFakeConfigService config, _, _, _, ToastService toasts) = CreateLoaded(
            configureConfig: view =>
            {
                view.Audio.InputDevice = "HyperX QuadCast";
                view.Stt.Device = "cuda";
                view.Tts.Device = "cuda";
                view.Tts.Engine = TtsEngineCatalog.Supertonic;
                view.Tts.SupertonicVoice = "F1";
            });
        using (toasts)
        using (vm)
        {
            vm.Update(SettingsHarness.CreateSnapshot(
                engine: SettingsHarness.CreateEngine(ttsReady: true, ttsVoice: "F1") with
                {
                    TtsEngine = TtsEngineCatalog.Supertonic,
                    TtsDevice = "cpu",
                }));

            Assert.Equal("HyperX QuadCast \u00B7 Supertonic 3 (F1) \u00B7 CPU", vm.VoiceAudioSummaryText);
            Assert.Equal("Supertonic 3 \u00B7 CPU", vm.EngineTtsDescription);
            Assert.Equal("STT: CUDA \u00B7 TTS: CPU", vm.EngineComputeDevicesText);
            Assert.Contains("Supertonic 3", vm.EngineHealthSummaryText, StringComparison.Ordinal);

            config.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
                new ConfigValidationException("tts.supertonic_voice is invalid"));
            vm.SupertonicVoice = "M2";
            await vm.FlushPendingSaveAsync();
            Assert.Contains("tts.supertonic_voice", vm.TtsVoiceError, StringComparison.Ordinal);

            config.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
                new ConfigValidationException("tts.supertonic_steps must be between 3 and 20"));
            vm.SupertonicSteps = 8;
            await vm.FlushPendingSaveAsync();
            Assert.Contains("tts.supertonic_steps", vm.SupertonicStepsError, StringComparison.Ordinal);

            config.PatchHandler = null;
            vm.SupertonicSteps = 5;
            await vm.FlushPendingSaveAsync();
            Assert.Null(vm.TtsVoiceError);
            Assert.Null(vm.SupertonicStepsError);
        }
    }
}
