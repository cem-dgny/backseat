using Backseat.App.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

internal sealed class PocketTtsFakeConfigService : IConfigService
{
    public PocketTtsFakeConfigService(ConfigView view)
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

        FakeConfigService.ApplyPatch(View, patch);
        if (patch.Tts?.Engine is not null)
        {
            View.Tts.Engine = TtsEngineCatalog.NormalizeKey(patch.Tts.Engine);
        }

        if (patch.Tts?.PocketVoice is not null)
        {
            View.Tts.PocketVoice = TtsEngineCatalog.NormalizePocketVoice(patch.Tts.PocketVoice);
        }

        if (patch.Tts?.SupertonicVoice is not null)
        {
            View.Tts.SupertonicVoice = TtsEngineCatalog.NormalizeSupertonicVoice(patch.Tts.SupertonicVoice);
        }

        if (patch.Tts?.SupertonicLanguage is not null)
        {
            View.Tts.SupertonicLanguage = TtsEngineCatalog.NormalizeSupertonicLanguage(patch.Tts.SupertonicLanguage);
        }

        if (patch.Tts?.SupertonicSteps is int steps)
        {
            View.Tts.SupertonicSteps = TtsEngineCatalog.NormalizeSupertonicSteps(steps);
        }

        if (patch.Tts?.ZonosVoice is not null)
        {
            string normalizedVoice = TtsEngineCatalog.NormalizeZonosVoice(patch.Tts.ZonosVoice);
            View.Tts.ZonosVoice = normalizedVoice;
            Config.Tts.ZonosVoice = normalizedVoice;
        }

        if (patch.Tts?.ZonosUseGpu is bool zonosUseGpu)
        {
            View.Tts.ZonosUseGpu = zonosUseGpu;
            Config.Tts.ZonosUseGpu = zonosUseGpu;
        }

        if (patch.Tts?.ZonosIdleUnloadMinutes is int zonosIdleMinutes)
        {
            int normalizedMinutes = TtsEngineCatalog.NormalizeZonosIdleUnloadMinutes(zonosIdleMinutes);
            View.Tts.ZonosIdleUnloadMinutes = normalizedMinutes;
            Config.Tts.ZonosIdleUnloadMinutes = normalizedMinutes;
        }

        if (patch.Tts?.Engine is not null)
        {
            Config.Tts.Engine = TtsEngineCatalog.NormalizeKey(patch.Tts.Engine);
        }

        var restart = new List<string>();
        if (patch.Poe2?.Enabled is not null)
        {
            restart.Add("poe2.enabled");
        }

        if (patch.Poe2?.ClientLogPath is not null)
        {
            restart.Add("poe2.client_log_path");
        }

        if (patch.Stt?.Device is not null)
        {
            restart.Add("stt.device");
        }

        if (patch.Tts?.Device is not null && !TtsEngineCatalog.IsCpuOnly(View.Tts.Engine))
        {
            restart.Add("tts.device");
        }

        return Task.FromResult(new ConfigPatchResult { Config = View, RestartRequired = restart });
    }
}

internal sealed class FakePocketTtsModelManager : IPocketTtsModelManager
{
    public const long TotalCoreBytes = 125_459_750L;

    public PocketTtsModelStatus Status { get; set; } = new(
        PocketTtsDownloadState.NotDownloaded,
        false,
        0,
        TotalCoreBytes,
        0.0,
        []);

    public int EnsureCoreCalls { get; private set; }

    public List<string> EnsureVoiceCalls { get; } = [];

    public int CancelCalls { get; private set; }

    public Func<IProgress<double>?, CancellationToken, Task<PocketTtsModelStatus>>? EnsureCoreHandler { get; set; }

    public Func<string, IProgress<double>?, CancellationToken, Task<string>>? EnsureVoiceHandler { get; set; }

    public PocketTtsModelStatus GetStatus() => Status;

    public Task<PocketTtsModelStatus> EnsureCoreModelsAsync(
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        EnsureCoreCalls++;
        if (EnsureCoreHandler is not null)
        {
            return EnsureCoreHandler(progress, ct);
        }

        progress?.Report(1.0);
        Status = new PocketTtsModelStatus(
            PocketTtsDownloadState.Ready,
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
        return Task.FromResult($"C:\\models\\pocket-tts\\voices\\{voiceId}.safetensors");
    }

    public void CancelActiveDownload()
    {
        CancelCalls++;
    }
}

public sealed class PocketTtsSettingsViewModelTests
{
    private static (
        SettingsViewModel ViewModel,
        PocketTtsFakeConfigService Config,
        FakePocketTtsModelManager ModelManager,
        FakeVoicePreviewService Preview,
        ToastService Toasts) CreateLoaded(
        Action<ConfigView>? configureConfig = null,
        FakePocketTtsModelManager? modelManager = null,
        FakeVoicePreviewService? preview = null,
        IVoiceCatalog? voiceCatalog = null)
    {
        ConfigView cfg = SettingsHarness.CreateConfig(configureConfig);
        var configService = new PocketTtsFakeConfigService(cfg);
        var deviceService = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
        var toasts = SettingsHarness.CreateToasts();
        var manager = modelManager ?? new FakePocketTtsModelManager();
        var voicePreview = preview ?? new FakeVoicePreviewService();
        var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            deviceService,
            voicePreview: voicePreview,
            voiceCatalog: voiceCatalog ?? new FakeVoiceCatalog(),
            autoSaveDebounceDelay: TimeSpan.Zero,
            pocketTtsModelManager: manager);
        vm.EnsureLoadedAsync().GetAwaiter().GetResult();
        return (vm, configService, manager, voicePreview, toasts);
    }

    [Fact]
    public void TtsEngineOptions_and_system_usage_come_from_TtsEngineCatalog()
    {
        (SettingsViewModel vm, _, _, _, ToastService toasts) = CreateLoaded();
        using (toasts)
        using (vm)
        {
            Assert.Same(TtsEngineCatalog.Engines, vm.TtsEngineOptions);
            Assert.Equal(4, vm.TtsEngineOptions.Count);
            Assert.Equal(4, vm.TtsEngineRows.Count);
            Assert.Equal(TtsEngineCatalog.Kokoro, vm.TtsEngine);
            Assert.True(vm.IsKokoroTtsSelected);
            Assert.False(vm.IsPocketTtsSelected);
            Assert.False(vm.ShowPocketTtsStatusPanel);
            Assert.Equal(TtsEngineCatalog.KokoroSystemUsageSummary, vm.SelectedTtsEngineSystemUsageSummary);
            TtsEngineRowViewModel kokoroRow = vm.GetTtsEngineRow(TtsEngineCatalog.Kokoro);
            TtsEngineRowViewModel pocketRow = vm.GetTtsEngineRow(TtsEngineCatalog.PocketTts);
            Assert.Equal("CPU or CUDA GPU", kokoroRow.UsagePrimaryText);
            Assert.Equal("Optional CUDA GPU", kokoroRow.UsageSecondaryText);
            Assert.Equal("~80-320 MB", kokoroRow.SizePrimaryText);
            Assert.Equal("CPU only \u00B7 0 MB GPU VRAM", pocketRow.UsagePrimaryText);
            Assert.Equal("~250-350 MB RAM", pocketRow.UsageSecondaryText);
            Assert.Equal("~132 MB", pocketRow.SizePrimaryText);
            Assert.Equal("+ ~6 MB/voice", pocketRow.SizeSecondaryText);
            Assert.True(pocketRow.ShowDownloadButton);
            Assert.False(pocketRow.ShowInUseBadge);
            Assert.False(pocketRow.ShowUseButton);

            vm.SelectPocketTtsEngineCommand.Execute(null);

            Assert.Equal(TtsEngineCatalog.PocketTts, vm.TtsEngine);
            Assert.False(vm.IsKokoroTtsSelected);
            Assert.True(vm.IsPocketTtsSelected);
            Assert.True(vm.ShowPocketTtsStatusPanel);
            Assert.Equal(TtsEngineCatalog.PocketSystemUsageSummary, vm.SelectedTtsEngineSystemUsageSummary);
            Assert.True(vm.SelectKokoroEngineCommand.CanExecute(null));
            Assert.False(vm.SelectPocketTtsEngineCommand.CanExecute(null));
        }
    }

    [Fact]
    public async Task Switching_engine_saves_live_without_restart_and_preserves_independent_voices()
    {
        (SettingsViewModel vm, PocketTtsFakeConfigService config, _, _, ToastService toasts) = CreateLoaded(
            configureConfig: view =>
            {
                view.Tts.Engine = TtsEngineCatalog.Kokoro;
                view.Tts.Voice = "af_bella";
                view.Tts.PocketVoice = "alba";
            });
        using (toasts)
        using (vm)
        {
            Assert.True(vm.IsTtsSpeedEnabled);
            Assert.True(vm.IsTtsDeviceEnabled);
            Assert.Contains("Kokoro", vm.TtsVoiceDescription, StringComparison.Ordinal);

            vm.TtsEngine = TtsEngineCatalog.PocketTts;
            await vm.FlushPendingSaveAsync();

            Assert.Single(config.Patches);
            Assert.Equal(TtsEngineCatalog.PocketTts, config.Patches[0].Tts?.Engine);
            Assert.False(vm.HasRestartRequired);
            Assert.Empty(vm.RestartRequired);
            Assert.Equal("af_bella", vm.Draft!.Tts.Voice);
            Assert.Equal("alba", vm.PocketTtsVoice);
            Assert.Equal(TtsEngineCatalog.PocketVoices.Count, vm.VoiceOptions.Count);
            Assert.Equal("alba", vm.VoiceOptions[0].Id);
            Assert.Equal("Alba (Warm Female, Default)", vm.VoiceOptions[0].Label);
            Assert.False(vm.IsTtsSpeedEnabled);
            Assert.Equal(
                "Applies to Kokoro-82M, Supertonic 3, and ZONOS3-Mini only. Pocket TTS uses natural voice pacing.",
                vm.TtsSpeedDescription);
            Assert.False(vm.IsTtsDeviceEnabled);
            Assert.Equal(
                "Kyutai Pocket TTS runs on CPU only (0 MB GPU VRAM)",
                vm.TtsActiveDeviceCaption);

            vm.PocketTtsVoice = "marius";
            await vm.FlushPendingSaveAsync();

            Assert.Equal(2, config.Patches.Count);
            Assert.Equal("marius", config.Patches[1].Tts?.PocketVoice);
            Assert.Null(config.Patches[1].Tts?.Voice);
            Assert.False(vm.HasRestartRequired);
            Assert.Equal("af_bella", vm.Draft.Tts.Voice);

            vm.TtsEngine = TtsEngineCatalog.Kokoro;
            await vm.FlushPendingSaveAsync();

            Assert.Equal(3, config.Patches.Count);
            Assert.Equal(TtsEngineCatalog.Kokoro, config.Patches[2].Tts?.Engine);
            Assert.False(vm.HasRestartRequired);
            Assert.Equal("af_bella", vm.TtsVoice);
            Assert.Equal("marius", vm.PocketTtsVoice);
            Assert.True(vm.IsTtsSpeedEnabled);
            Assert.True(vm.IsTtsDeviceEnabled);
            Assert.Contains(vm.VoiceOptions, option => option.Id == "af_bella");
        }
    }

    [Fact]
    public async Task PocketTts_download_lifecycle_handles_progress_cancel_error_and_retry_to_ready()
    {
        var manager = new FakePocketTtsModelManager();
        (SettingsViewModel vm, _, _, _, ToastService toasts) = CreateLoaded(
            configureConfig: view => view.Tts.Engine = TtsEngineCatalog.PocketTts,
            modelManager: manager);
        using (toasts)
        using (vm)
        {
            Assert.True(vm.IsPocketTtsNotDownloaded);
            Assert.Equal("Download (~132 MB)", vm.PocketTtsDownloadButtonLabel);
            Assert.True(vm.CanDownloadPocketTts);
            Assert.False(vm.CanCancelPocketTtsDownload);

            var cancelableDownload = new TaskCompletionSource<PocketTtsModelStatus>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            IProgress<double>? capturedProgress = null;
            manager.EnsureCoreHandler = (progress, ct) =>
            {
                capturedProgress = progress;
                ct.Register(() => cancelableDownload.TrySetCanceled(ct));
                return cancelableDownload.Task;
            };

            Task firstDownload = vm.DownloadPocketTtsCommand.ExecuteAsync();
            Assert.True(vm.IsPocketTtsDownloading);
            Assert.False(vm.CanDownloadPocketTts);
            Assert.True(vm.CanCancelPocketTtsDownload);

            capturedProgress!.Report(0.42);
            Assert.Equal(42, vm.PocketTtsDownloadPercent);
            Assert.Equal(0.42, vm.PocketTtsDownloadProgressFraction, 3);
            Assert.Contains("42%", vm.PocketTtsStatusText, StringComparison.Ordinal);
            Assert.Contains("MB", vm.PocketTtsStatusText, StringComparison.Ordinal);

            vm.CancelPocketTtsDownloadCommand.Execute(null);
            await firstDownload;

            Assert.Equal(1, manager.CancelCalls);
            Assert.True(vm.IsPocketTtsNotDownloaded);
            Assert.False(vm.IsPocketTtsError);

            manager.EnsureCoreHandler = (_, _) =>
                Task.FromException<PocketTtsModelStatus>(new InvalidOperationException("Network unreachable"));
            await vm.DownloadPocketTtsCommand.ExecuteAsync();

            Assert.True(vm.IsPocketTtsError);
            Assert.Equal("Network unreachable", vm.PocketTtsStatusText);
            Assert.Equal("Retry", vm.PocketTtsDownloadButtonLabel);
            Assert.True(vm.CanDownloadPocketTts);
            Assert.Contains(
                toasts.Toasts,
                toast => toast.Kind == ToastKind.Error && toast.Message.Contains("Network unreachable", StringComparison.Ordinal));

            manager.EnsureCoreHandler = null;
            await vm.DownloadPocketTtsCommand.ExecuteAsync();

            TtsEngineRowViewModel pocketRow = vm.GetTtsEngineRow(TtsEngineCatalog.PocketTts);
            Assert.True(vm.IsPocketTtsReady);
            Assert.True(pocketRow.ShowInUseBadge);
            Assert.False(pocketRow.ShowUseButton);
            Assert.Equal("Ready \u00B7 CPU, 0 MB VRAM", vm.PocketTtsStatusText);
            Assert.False(vm.CanDownloadPocketTts);
            Assert.True(vm.CanTestVoice);

            vm.SelectKokoroEngineCommand.Execute(null);
            Assert.True(vm.IsKokoroTtsSelected);
            Assert.False(pocketRow.ShowInUseBadge);
            Assert.True(pocketRow.ShowUseButton);
        }
    }

    [Fact]
    public async Task Voice_preview_passes_selected_engine_and_downloads_missing_pocket_voice_with_inline_feedback()
    {
        var manager = new FakePocketTtsModelManager();
        var preview = new FakeVoicePreviewService();
        (SettingsViewModel vm, _, _, _, ToastService toasts) = CreateLoaded(
            configureConfig: view =>
            {
                view.Tts.Engine = TtsEngineCatalog.Kokoro;
                view.Tts.Voice = "af_bella";
                view.Tts.PocketVoice = "marius";
            },
            modelManager: manager,
            preview: preview);
        using (toasts)
        using (vm)
        {
            await vm.ToggleVoicePreviewAsync();
            Assert.Equal(1, preview.PlayCalls);
            Assert.Equal(TtsEngineCatalog.Kokoro, preview.LastRequest!.Engine);
            Assert.Equal("af_bella", preview.LastRequest.Voice);

            vm.TtsEngine = TtsEngineCatalog.PocketTts;
            await vm.FlushPendingSaveAsync();
            Assert.False(vm.CanTestVoice);
            Assert.Contains("Download Pocket TTS", vm.VoicePreviewHint, StringComparison.Ordinal);

            await vm.DownloadPocketTtsCommand.ExecuteAsync();
            Assert.True(vm.CanTestVoice);

            var voiceDownloadGate = new TaskCompletionSource<string>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            manager.EnsureVoiceHandler = (voiceId, _, _) => voiceDownloadGate.Task;

            Task previewTask = vm.ToggleVoicePreviewAsync();
            Assert.True(vm.IsTestingVoice);
            Assert.Equal("Downloading voice...", vm.VoicePreviewStatus);
            Assert.Equal(["marius"], manager.EnsureVoiceCalls);

            manager.Status = manager.Status with { InstalledVoices = ["marius"] };
            voiceDownloadGate.SetResult("C:\\models\\pocket-tts\\voices\\marius.safetensors");
            await previewTask;

            Assert.Equal(2, preview.PlayCalls);
            Assert.Equal(TtsEngineCatalog.PocketTts, preview.LastRequest!.Engine);
            Assert.Equal("marius", preview.LastRequest.Voice);
            Assert.Equal("Preview complete", vm.VoicePreviewStatus);

            await vm.ToggleVoicePreviewAsync();
            Assert.Single(manager.EnsureVoiceCalls);
            Assert.Equal(3, preview.PlayCalls);
            Assert.Equal(TtsEngineCatalog.PocketTts, preview.LastRequest!.Engine);
        }
    }

    [Fact]
    public async Task Overview_summary_and_engine_status_reflect_pocket_tts_and_kokoro()
    {
        (SettingsViewModel vm, _, _, _, ToastService toasts) = CreateLoaded(
            configureConfig: view =>
            {
                view.Audio.InputDevice = "HyperX QuadCast";
                view.Stt.Device = "cuda";
                view.Tts.Device = "cuda";
                view.Tts.Voice = "af_heart";
                view.Tts.PocketVoice = "alba";
            });
        using (toasts)
        using (vm)
        {
            vm.Update(SettingsHarness.CreateSnapshot(
                engine: SettingsHarness.CreateEngine(ttsReady: true, ttsVoice: "af_heart")));

            Assert.Equal("HyperX QuadCast \u00B7 af_heart \u00B7 CUDA", vm.VoiceAudioSummaryText);
            Assert.Equal("Kokoro TTS \u00B7 CUDA", vm.EngineTtsDescription);
            Assert.Equal("STT: CUDA \u00B7 TTS: CUDA", vm.EngineComputeDevicesText);
            Assert.Contains("Kokoro", vm.EngineHealthSummaryText, StringComparison.Ordinal);

            vm.TtsEngine = TtsEngineCatalog.PocketTts;

            Assert.Equal("HyperX QuadCast \u00B7 Pocket TTS (alba) \u00B7 CPU", vm.VoiceAudioSummaryText);
            Assert.Equal("Kyutai Pocket TTS \u00B7 CPU", vm.EngineTtsDescription);
            Assert.Equal("STT: CUDA \u00B7 TTS: CPU", vm.EngineComputeDevicesText);
            Assert.Contains("Pocket TTS", vm.EngineHealthSummaryText, StringComparison.Ordinal);

            vm.TtsEngine = TtsEngineCatalog.Kokoro;
            await vm.FlushPendingSaveAsync();
            vm.Update(SettingsHarness.CreateSnapshot(
                engine: SettingsHarness.CreateEngine(ttsReady: true, ttsVoice: "alba") with
                {
                    TtsEngine = TtsEngineCatalog.PocketTts,
                    TtsDevice = "cpu",
                }));

            Assert.Equal("Kyutai Pocket TTS \u00B7 CPU", vm.EngineTtsDescription);
            Assert.Equal("STT: CUDA \u00B7 TTS: CPU", vm.EngineComputeDevicesText);
        }
    }

    [Fact]
    public async Task Server_validation_errors_for_tts_engine_and_pocket_voice_surface_and_clear()
    {
        (SettingsViewModel vm, PocketTtsFakeConfigService config, _, _, ToastService toasts) = CreateLoaded();
        using (toasts)
        using (vm)
        {
            config.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
                new ConfigValidationException("tts.engine must be 'kokoro' or 'pocket_tts'"));
            vm.TtsEngine = TtsEngineCatalog.PocketTts;
            await vm.FlushPendingSaveAsync();

            Assert.Contains("tts.engine", vm.TtsEngineError, StringComparison.Ordinal);

            config.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
                new ConfigValidationException("tts.pocket_voice is invalid"));
            vm.PocketTtsVoice = "marius";
            await vm.FlushPendingSaveAsync();

            Assert.Contains("tts.pocket_voice", vm.TtsVoiceError, StringComparison.Ordinal);

            config.PatchHandler = null;
            vm.PocketTtsVoice = "alba";
            await vm.FlushPendingSaveAsync();

            Assert.Null(vm.TtsEngineError);
            Assert.Null(vm.TtsVoiceError);
        }
    }
}
