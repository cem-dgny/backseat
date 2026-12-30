using System.Runtime.InteropServices;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class ZonosSettingsViewModelTests
{
    [Fact]
    public async Task Zonos_row_exposes_all_states_gpu_toggle_idle_unload_and_27_voices()
    {
        var manager = new FakeZonosModelManager
        {
            AreWeightsInstalled = false,
            IsServerBinaryInstalled = false,
            Status = new TtsEngineDownloadStatus(
                TtsEngineDownloadState.NotDownloaded,
                false,
                0,
                FakeZonosModelManager.TotalCoreBytes,
                0.0,
                []),
        };
        string? copied = null;
        var config = new PocketTtsFakeConfigService(SettingsHarness.CreateConfig());
        var devices = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
        using ToastService toasts = SettingsHarness.CreateToasts();
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            config,
            devices,
            voicePreview: new FakeVoicePreviewService(),
            voiceCatalog: new FakeVoiceCatalog(),
            autoSaveDebounceDelay: TimeSpan.Zero,
            zonosModelManager: manager,
            copyToClipboard: text => copied = text);

        await vm.EnsureLoadedAsync();

        Assert.Equal(4, vm.TtsEngineRows.Count);
        TtsEngineRowViewModel row = vm.GetTtsEngineRow(TtsEngineCatalog.Zonos);
        Assert.Equal("Studio Natural (ZONOS3-Mini)", row.DisplayName);
        Assert.Equal("Most natural human-like speech (27 preset voices)", row.ShortTagline);
        Assert.Equal("Studio \u00b7 CPU (0 VRAM) \u00b7 Opt-in CUDA", row.UsagePrimaryText);
        Assert.Equal("~1.06 GB", row.SizePrimaryText);
        Assert.True(row.IsDownloadable);
        Assert.True(row.ShowDownloadButton);
        Assert.False(row.ShowInUseBadge);
        Assert.False(row.ShowSidecarMissingButton);
        Assert.False(vm.ShowZonosOptionsCard);
        Assert.False(row.IsSetupStepsExpanded);
        Assert.False(row.ShowSetupStepsPanel);
        Assert.Equal("Setup steps", row.SetupStepsToggleLabel);

        // Select ZONOS3-Mini while not downloaded
        vm.TtsEngine = TtsEngineCatalog.Zonos;
        await vm.FlushPendingSaveAsync();

        Assert.True(vm.IsZonosSelected);
        Assert.True(vm.IsCuratedVoiceEngineSelected);
        Assert.False(vm.IsTtsDeviceEnabled);
        Assert.True(vm.IsTtsSpeedEnabled);
        Assert.Equal(27, vm.VoiceOptions.Count);
        Assert.Equal("savannah", vm.ActiveCuratedVoiceId);
        Assert.True(vm.ShowZonosOptionsCard);
        Assert.False(row.IsSetupStepsExpanded);
        Assert.False(row.ShowSetupStepsPanel);
        Assert.False(vm.ZonosUseGpu);
        Assert.Equal(5, vm.ZonosIdleUnloadMinutes);
        Assert.Equal(TtsEngineCatalog.ZonosCpuSystemUsageSummary, vm.SelectedTtsEngineSystemUsageSummary);
        Assert.DoesNotContain("Apache-2.0", vm.SelectedTtsEngineSystemUsageSummary, StringComparison.Ordinal);
        Assert.DoesNotContain("Apache-2.0", vm.CuratedVoiceToolTip, StringComparison.Ordinal);
        Assert.DoesNotContain("Apache-2.0", vm.TtsVoiceDescription, StringComparison.Ordinal);
        Assert.Equal(
            "ZONOS3-Mini preset voice (27 preset voices, default Savannah).",
            vm.TtsVoiceDescription);

        // Weights installed, sidecar binary missing
        manager.AreWeightsInstalled = true;
        manager.IsServerBinaryInstalled = false;
        manager.Status = new TtsEngineDownloadStatus(
            TtsEngineDownloadState.Ready,
            true,
            FakeZonosModelManager.TotalCoreBytes,
            FakeZonosModelManager.TotalCoreBytes,
            1.0,
            ["savannah"]);
        vm.RefreshZonosModelStatus();

        Assert.True(row.IsReady);
        Assert.True(row.IsSidecarMissing);
        Assert.True(row.ShowSidecarMissingButton);
        Assert.True(row.ShowSidecarMissingCaption);
        Assert.False(row.ShowInUseBadge);
        Assert.False(vm.CanTestVoice);
        Assert.Equal("Extra setup required", row.StatusText);
        Assert.DoesNotContain("Sidecar needed", row.StatusText, StringComparison.Ordinal);
        Assert.DoesNotContain("Build engine", row.StatusText, StringComparison.Ordinal);
        Assert.DoesNotContain("powershell", row.StatusText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Setup steps", row.SetupStepsToggleLabel);
        Assert.False(row.IsSetupStepsExpanded);
        Assert.False(row.ShowSetupStepsPanel);
        Assert.Contains("powershell", row.SetupCommandText, StringComparison.OrdinalIgnoreCase);

        // Setup steps stay collapsed until the player explicitly opens them, then toggle closed again.
        row.ToggleSetupStepsCommand.Execute(null);
        Assert.True(row.IsSetupStepsExpanded);
        Assert.True(row.ShowSetupStepsPanel);
        Assert.Equal("Hide setup steps", row.SetupStepsToggleLabel);
        row.ToggleSetupStepsCommand.Execute(null);
        Assert.False(row.IsSetupStepsExpanded);
        Assert.False(row.ShowSetupStepsPanel);
        Assert.Equal("Setup steps", row.SetupStepsToggleLabel);

        row.SidecarMissingCommand.Execute(null);
        Assert.Contains("zonos3-server.exe", vm.VoicePreviewStatus, StringComparison.Ordinal);

        vm.CopyZonosBuildCommandCommand.Execute(null);
        Assert.Equal(TtsEngineCatalog.ZonosBuildCommand, copied);
        Assert.Equal("Copied", vm.ZonosCopyBuildCommandLabel);

        // Sidecar installed -> Ready + In use
        manager.IsServerBinaryInstalled = true;
        vm.RefreshZonosModelStatus();
        Assert.False(row.IsSidecarMissing);
        Assert.True(row.ShowInUseBadge);
        Assert.True(row.ShowReadyCaption);
        Assert.False(row.ShowSetupStepsPanel);
        Assert.Equal("Ready \u00b7 CPU, 0 MB VRAM, 44.1 kHz", row.StatusText);
        Assert.DoesNotContain("Apache-2.0", row.StatusText, StringComparison.Ordinal);

        // GPU toggle flips usage summary live and persists via patch
        vm.ZonosUseGpu = true;
        await vm.FlushPendingSaveAsync();
        Assert.Equal("Studio \u00b7 CUDA (~1.2 GB VRAM)", row.UsagePrimaryText);
        Assert.Equal(TtsEngineCatalog.ZonosGpuSystemUsageSummary, vm.SelectedTtsEngineSystemUsageSummary);
        Assert.Equal("Ready \u00b7 CUDA (~1.2 GB VRAM, CPU fallback)", row.StatusText);
        Assert.Contains(config.Patches, p => p.Tts?.ZonosUseGpu == true);

        // Idle unload selector updates config
        vm.ZonosIdleUnloadOptionValue = "10";
        await vm.FlushPendingSaveAsync();
        Assert.Equal(10, vm.ZonosIdleUnloadMinutes);
        Assert.Contains(config.Patches, p => p.Tts?.ZonosIdleUnloadMinutes == 10);

        // Picking a voice that is not yet downloaded triggers EnsureVoiceAsync
        vm.ZonosVoice = "cillian";
        await vm.FlushPendingSaveAsync();
        bool ensured = await WaitUntilAsync(() => manager.EnsuredVoices.Contains("cillian"), TimeSpan.FromSeconds(2));
        Assert.True(ensured);
    }

    [Fact]
    public async Task Kokoro_active_with_zonos_weights_and_missing_sidecar_keeps_setup_quiet_and_collapsed_until_requested()
    {
        var manager = new FakeZonosModelManager
        {
            AreWeightsInstalled = true,
            IsServerBinaryInstalled = false,
            Status = new TtsEngineDownloadStatus(
                TtsEngineDownloadState.Ready,
                true,
                FakeZonosModelManager.TotalCoreBytes,
                FakeZonosModelManager.TotalCoreBytes,
                1.0,
                ["savannah"]),
        };
        var config = new PocketTtsFakeConfigService(SettingsHarness.CreateConfig());
        config.Config.Tts.Engine = TtsEngineCatalog.Kokoro;
        var devices = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
        using ToastService toasts = SettingsHarness.CreateToasts();
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            config,
            devices,
            voicePreview: new FakeVoicePreviewService(),
            voiceCatalog: new FakeVoiceCatalog(),
            autoSaveDebounceDelay: TimeSpan.Zero,
            zonosModelManager: manager);

        await vm.EnsureLoadedAsync();
        TtsEngineRowViewModel zonosRow = vm.GetTtsEngineRow(TtsEngineCatalog.Zonos);

        foreach (string engine in new[]
                 {
                     TtsEngineCatalog.Kokoro,
                     TtsEngineCatalog.PocketTts,
                     TtsEngineCatalog.Supertonic,
                 })
        {
            vm.TtsEngine = engine;
            await vm.FlushPendingSaveAsync();

            Assert.False(vm.IsZonosSelected);
            Assert.False(vm.ShowZonosOptionsCard);
            Assert.True(zonosRow.IsSidecarMissing);
            Assert.Equal("Extra setup required", zonosRow.StatusText);
            Assert.DoesNotContain("Sidecar needed", zonosRow.StatusText, StringComparison.Ordinal);
            Assert.DoesNotContain("Build engine", zonosRow.StatusText, StringComparison.Ordinal);
            Assert.DoesNotContain("powershell", zonosRow.StatusText, StringComparison.OrdinalIgnoreCase);
            Assert.True(zonosRow.ShowSidecarMissingButton);
            Assert.Equal("Setup steps", zonosRow.SetupStepsToggleLabel);
            Assert.False(zonosRow.IsSetupStepsExpanded);
            Assert.False(zonosRow.ShowSetupStepsPanel);
        }

        // Toggling on demand reveals the technical setup command, and toggling again collapses it.
        zonosRow.ToggleSetupStepsCommand.Execute(null);
        Assert.True(zonosRow.IsSetupStepsExpanded);
        Assert.True(zonosRow.ShowSetupStepsPanel);
        Assert.Equal("Hide setup steps", zonosRow.SetupStepsToggleLabel);
        Assert.Equal(TtsEngineCatalog.ZonosBuildCommand, zonosRow.SetupCommandText);

        zonosRow.ToggleSetupStepsCommand.Execute(null);
        Assert.False(zonosRow.IsSetupStepsExpanded);
        Assert.False(zonosRow.ShowSetupStepsPanel);
        Assert.Equal("Setup steps", zonosRow.SetupStepsToggleLabel);

        // Selecting Studio Natural reveals its options card but keeps setup steps collapsed by default.
        vm.TtsEngine = TtsEngineCatalog.Zonos;
        await vm.FlushPendingSaveAsync();
        Assert.True(vm.IsZonosSelected);
        Assert.True(vm.ShowZonosOptionsCard);
        Assert.False(zonosRow.IsSetupStepsExpanded);
        Assert.False(zonosRow.ShowSetupStepsPanel);

        // Installing the sidecar clears the extra setup state and collapses any expanded panel.
        zonosRow.ToggleSetupStepsCommand.Execute(null);
        Assert.True(zonosRow.ShowSetupStepsPanel);
        manager.IsServerBinaryInstalled = true;
        vm.RefreshZonosModelStatus();
        Assert.False(zonosRow.IsSidecarMissing);
        Assert.False(zonosRow.ShowSetupStepsPanel);
        Assert.False(zonosRow.IsSetupStepsExpanded);
        Assert.True(zonosRow.ShowInUseBadge);
    }

    [Fact]
    public async Task SettingsServiceAdapter_fires_zonos_options_callback_for_gpu_and_idle_changes()
    {
        var inner = new PocketTtsFakeConfigService(SettingsHarness.CreateConfig());
        inner.Config.Tts.Engine = TtsEngineCatalog.Zonos;
        inner.Config.Tts.ZonosUseGpu = false;
        inner.Config.Tts.ZonosIdleUnloadMinutes = 5;

        var calls = new List<(bool UseGpu, int IdleMinutes)>();
        using var adapter = new SettingsServiceAdapter(
            inner,
            onZonosOptionsChanged: (useGpu, idleMinutes, _) =>
            {
                calls.Add((useGpu, idleMinutes));
                return Task.CompletedTask;
            });

        ConfigPatchResult gpuResult = await adapter.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { ZonosUseGpu = true },
        });
        Assert.Empty(gpuResult.RestartRequired);

        ConfigPatchResult idleResult = await adapter.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { ZonosIdleUnloadMinutes = 15 },
        });
        Assert.Empty(idleResult.RestartRequired);

        Assert.Equal([(true, 5), (true, 15)], calls);
    }

    [Fact]
    public async Task SettingsServiceAdapter_fires_zonos_options_callback_for_inactive_engine_and_simultaneous_switch()
    {
        var inner = new PocketTtsFakeConfigService(SettingsHarness.CreateConfig());
        inner.Config.Tts.Engine = TtsEngineCatalog.Kokoro;
        inner.Config.Tts.ZonosUseGpu = false;
        inner.Config.Tts.ZonosIdleUnloadMinutes = 5;

        var calls = new List<(bool UseGpu, int IdleMinutes)>();
        var engineSwitches = new List<string>();
        using var adapter = new SettingsServiceAdapter(
            inner,
            onTtsEngineChanged: (engine, _) =>
            {
                engineSwitches.Add(engine);
                return Task.CompletedTask;
            },
            onZonosOptionsChanged: (useGpu, idleMinutes, _) =>
            {
                calls.Add((useGpu, idleMinutes));
                return Task.CompletedTask;
            });

        // (a) Patching Zonos options while Kokoro is active still notifies callback.
        await adapter.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { ZonosIdleUnloadMinutes = 10 },
        });
        Assert.Equal([(false, 10)], calls);
        Assert.Empty(engineSwitches);

        // (b) Patching Engine = "zonos" + ZonosUseGpu = true together invokes both callbacks.
        await adapter.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Engine = TtsEngineCatalog.Zonos, ZonosUseGpu = true },
        });
        Assert.Equal([TtsEngineCatalog.Zonos], engineSwitches);
        Assert.Equal([(false, 10), (true, 10)], calls);
    }

    [Fact]
    public async Task Zonos_voice_ensure_cancels_stale_download_clears_status_and_handles_errors_and_dispose()
    {
        var voiceAGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var voiceBGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken voiceAToken = default;
        var startedVoices = new List<string>();

        var manager = new FakeZonosModelManager
        {
            AreWeightsInstalled = true,
            IsServerBinaryInstalled = true,
            Status = new TtsEngineDownloadStatus(
                TtsEngineDownloadState.Ready,
                true,
                FakeZonosModelManager.TotalCoreBytes,
                FakeZonosModelManager.TotalCoreBytes,
                1.0,
                ["savannah", "imogen"]),
            EnsureVoiceHandler = (voiceId, _, ct) =>
            {
                startedVoices.Add(voiceId);
                if (voiceId == "cillian")
                {
                    voiceAToken = ct;
                    ct.Register(() => voiceAGate.TrySetCanceled(ct));
                    return voiceAGate.Task;
                }

                if (voiceId == "jett")
                {
                    ct.Register(() => voiceBGate.TrySetCanceled(ct));
                    return voiceBGate.Task;
                }

                return Task.FromResult($@"C:\temp\voices\{voiceId}.safetensors");
            },
        };

        var config = new PocketTtsFakeConfigService(SettingsHarness.CreateConfig());
        config.Config.Tts.Engine = TtsEngineCatalog.Zonos;
        var devices = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
        using ToastService toasts = SettingsHarness.CreateToasts();
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            config,
            devices,
            voicePreview: new FakeVoicePreviewService(),
            voiceCatalog: new FakeVoiceCatalog(),
            autoSaveDebounceDelay: TimeSpan.Zero,
            zonosModelManager: manager);

        await vm.EnsureLoadedAsync();
        vm.TtsEngine = TtsEngineCatalog.Zonos;
        await vm.FlushPendingSaveAsync();

        // 1. Voice A in-flight -> switch to Voice B cancels Voice A and suppresses stale callback.
        vm.ZonosVoice = "cillian";
        Assert.True(await WaitUntilAsync(() => startedVoices.Contains("cillian"), TimeSpan.FromSeconds(2)));
        Assert.Equal("Downloading voice cillian...", vm.VoicePreviewStatus);

        vm.ZonosVoice = "jett";
        Assert.True(await WaitUntilAsync(() => startedVoices.Contains("jett"), TimeSpan.FromSeconds(2)));
        Assert.True(voiceAToken.IsCancellationRequested);
        voiceAGate.TrySetResult(@"C:\temp\voices\cillian.safetensors");
        await Task.Delay(30);
        Assert.Equal("Downloading voice jett...", vm.VoicePreviewStatus);

        // 2. Active Voice B error surfaces cleanly.
        voiceBGate.TrySetException(new InvalidOperationException("network down"));
        Assert.True(await WaitUntilAsync(
            () => (vm.VoicePreviewError ?? string.Empty).Contains("jett", StringComparison.Ordinal),
            TimeSpan.FromSeconds(2)));
        Assert.Equal(string.Empty, vm.VoicePreviewStatus);

        // 3. Voice C in-flight -> switch to already-installed voice cancels Voice C and clears downloading status.
        var voiceCGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken voiceCToken = default;
        manager.EnsureVoiceHandler = (voiceId, _, ct) =>
        {
            if (voiceId == "morgana")
            {
                voiceCToken = ct;
                ct.Register(() => voiceCGate.TrySetCanceled(ct));
                return voiceCGate.Task;
            }

            return Task.FromResult($@"C:\temp\voices\{voiceId}.safetensors");
        };
        vm.ZonosVoice = "morgana";
        Assert.True(await WaitUntilAsync(() => voiceCToken.CanBeCanceled, TimeSpan.FromSeconds(2)));
        Assert.Equal("Downloading voice morgana...", vm.VoicePreviewStatus);

        vm.ZonosVoice = "imogen"; // already in InstalledVoices
        Assert.True(voiceCToken.IsCancellationRequested);
        Assert.Equal(string.Empty, vm.VoicePreviewStatus);

        // 4. Stale error from cancelled download is suppressed.
        var staleErrGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken staleToken = default;
        manager.EnsureVoiceHandler = (_, _, ct) =>
        {
            staleToken = ct;
            return staleErrGate.Task;
        };
        string? priorError = vm.VoicePreviewError;
        vm.ZonosVoice = "rupert";
        Assert.True(await WaitUntilAsync(() => staleToken.CanBeCanceled, TimeSpan.FromSeconds(2)));
        vm.TtsEngine = TtsEngineCatalog.Kokoro; // cancels & clears status
        Assert.True(staleToken.IsCancellationRequested);
        Assert.Equal(string.Empty, vm.VoicePreviewStatus);
        staleErrGate.TrySetException(new InvalidOperationException("stale boom"));
        await Task.Delay(30);
        Assert.Equal(priorError, vm.VoicePreviewError);
        Assert.DoesNotContain("stale boom", vm.VoicePreviewError ?? string.Empty, StringComparison.Ordinal);

        // 5. Dispose during in-flight EnsureVoiceAsync cancels cleanly with zero ObjectDisposedException.
        var disposeGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken disposeToken = default;
        manager.EnsureVoiceHandler = (_, _, ct) =>
        {
            disposeToken = ct;
            return disposeGate.Task;
        };
        vm.TtsEngine = TtsEngineCatalog.Zonos;
        vm.ZonosVoice = "sakura";
        Assert.True(await WaitUntilAsync(() => disposeToken.CanBeCanceled, TimeSpan.FromSeconds(2)));
        vm.Dispose();
        Assert.True(disposeToken.IsCancellationRequested);
        disposeGate.TrySetResult(@"C:\temp\voices\sakura.safetensors");
        await Task.Delay(30);
    }

    [Fact]
    public async Task Zonos_core_download_progress_cancel_error_copy_com_exception_and_section_reset()
    {
        var manager = new FakeZonosModelManager
        {
            AreWeightsInstalled = false,
            IsServerBinaryInstalled = false,
        };
        bool throwCom = false;
        var config = new PocketTtsFakeConfigService(SettingsHarness.CreateConfig());
        var devices = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
        using ToastService toasts = SettingsHarness.CreateToasts();
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            config,
            devices,
            voicePreview: new FakeVoicePreviewService(),
            voiceCatalog: new FakeVoiceCatalog(),
            autoSaveDebounceDelay: TimeSpan.Zero,
            zonosModelManager: manager,
            copyToClipboard: _ =>
            {
                if (throwCom)
                {
                    throw new COMException("Clipboard busy");
                }
            });

        await vm.EnsureLoadedAsync();
        vm.OpenSection(SettingsSection.VoiceAndAudio);
        vm.TtsEngine = TtsEngineCatalog.Zonos;
        await vm.FlushPendingSaveAsync();

        TtsEngineRowViewModel row = vm.GetTtsEngineRow(TtsEngineCatalog.Zonos);

        // Core download progress + cancel
        var dlGate = new TaskCompletionSource<TtsEngineDownloadStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        IProgress<double>? progress = null;
        manager.EnsureCoreHandler = (p, ct) =>
        {
            progress = p;
            ct.Register(() => dlGate.TrySetCanceled(ct));
            return dlGate.Task;
        };
        Task dlTask = vm.DownloadZonosCommand.ExecuteAsync();
        progress!.Report(0.35);
        Assert.True(row.IsDownloading);
        Assert.Equal(35, row.DownloadPercent);
        vm.CancelZonosDownloadCommand.Execute(null);
        await dlTask;
        Assert.True(row.IsNotDownloaded);

        // Core download error
        manager.EnsureCoreHandler = (_, _) => Task.FromException<TtsEngineDownloadStatus>(new InvalidOperationException("disk full"));
        await vm.DownloadZonosCommand.ExecuteAsync();
        Assert.True(row.IsError);
        Assert.Contains("disk full", row.StatusText, StringComparison.Ordinal);

        // ToggleVoicePreviewAsync when sidecar missing surfaces hint cleanly.
        manager.AreWeightsInstalled = true;
        manager.IsServerBinaryInstalled = false;
        manager.Status = new TtsEngineDownloadStatus(
            TtsEngineDownloadState.Ready,
            true,
            FakeZonosModelManager.TotalCoreBytes,
            FakeZonosModelManager.TotalCoreBytes,
            1.0,
            ["savannah"]);
        vm.RefreshZonosModelStatus();
        await vm.ToggleVoicePreviewAsync();
        Assert.Contains("zonos3-server.exe", vm.VoicePreviewStatus, StringComparison.Ordinal);

        // Copy command success resets to "Copy command" on section change.
        vm.CopyZonosBuildCommandCommand.Execute(null);
        Assert.Equal("Copied", vm.ZonosCopyBuildCommandLabel);
        vm.OpenSection(SettingsSection.Overview);
        Assert.Equal("Copy command", vm.ZonosCopyBuildCommandLabel);

        // Copy command COMException handled cleanly without throwing.
        throwCom = true;
        vm.CopyZonosBuildCommandCommand.Execute(null);
        Assert.Equal("Copy command", vm.ZonosCopyBuildCommandLabel);
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> predicate, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (predicate())
            {
                return true;
            }

            await Task.Delay(10);
        }

        return predicate();
    }

    private sealed class FakeZonosModelManager : IZonosModelManager
    {
        public const long TotalCoreBytes = 1_115_922_128L;

        public string EngineKey => TtsEngineCatalog.Zonos;

        public bool IsServerBinaryInstalled { get; set; }

        public bool AreWeightsInstalled { get; set; }

        public string ServerExecutablePath => @"C:\temp\zonos3-server.exe";

        public string ModelsDirectory => @"C:\temp\zonos3-mini";

        public TtsEngineDownloadStatus Status { get; set; } = new(
            TtsEngineDownloadState.NotDownloaded,
            false,
            0,
            TotalCoreBytes,
            0.0,
            []);

        public List<string> EnsuredVoices { get; } = [];

        public Func<IProgress<double>?, CancellationToken, Task<TtsEngineDownloadStatus>>? EnsureCoreHandler { get; set; }

        public Func<string, IProgress<double>?, CancellationToken, Task<string>>? EnsureVoiceHandler { get; set; }

        public TtsEngineDownloadStatus GetStatus() => Status;

        public Task<TtsEngineDownloadStatus> EnsureCoreModelsAsync(
            IProgress<double>? progress = null,
            CancellationToken ct = default) =>
            EnsureCoreHandler is not null
                ? EnsureCoreHandler(progress, ct)
                : Task.FromResult(Status);

        public Task<string> EnsureVoiceAsync(
            string voiceId,
            IProgress<double>? progress = null,
            CancellationToken ct = default)
        {
            EnsuredVoices.Add(voiceId);
            return EnsureVoiceHandler is not null
                ? EnsureVoiceHandler(voiceId, progress, ct)
                : Task.FromResult($@"C:\temp\voices\{voiceId}.safetensors");
        }

        public void CancelActiveDownload() { }
    }
}
