using System.Net;
using System.Net.Http;
using System.Reflection;
using Backseat.Core.Audio;
using Backseat.Core.Contracts;
using Backseat.Speech;
using Backseat.Speech.PocketTts;
using Backseat.Speech.Zonos;
using Xunit;

namespace Backseat.Windows.Tests.Speech;

public sealed class ZonosWave2RoutingTests
{
    private static readonly TimeSpan SlowCiTimeout = TimeSpan.FromSeconds(15);

    [Fact]
    public void TtsEngineCatalog_zonos_voices_match_ZonosVoiceCatalog_one_to_one()
    {
        Assert.Equal(ZonosVoiceCatalog.Voices.Count, TtsEngineCatalog.ZonosVoices.Count);
        for (int i = 0; i < ZonosVoiceCatalog.Voices.Count; i++)
        {
            TtsVoiceDescriptor speech = ZonosVoiceCatalog.Voices[i];
            TtsVoiceDescriptor core = TtsEngineCatalog.ZonosVoices[i];
            Assert.Equal(speech.Id, core.Id);
            Assert.Equal(speech.Label, core.Label);
            Assert.Equal(speech.License, core.License);
            Assert.Equal(speech.IsDefault, core.IsDefault);
            Assert.Equal(speech.ApproxDownloadBytes, core.ApproxDownloadBytes);
        }
    }

    [Fact]
    public void CudaRuntimeBootstrap_does_not_require_cudnn9_for_zonos()
    {
        Assert.False(CudaRuntimeBootstrap.RequiresCudnn9("cuda", TtsEngineCatalog.Zonos));
        Assert.False(CudaRuntimeBootstrap.RequiresCudaRuntime("cpu", "cuda", TtsEngineCatalog.Zonos));
        Assert.True(CudaRuntimeBootstrap.RequiresCudaRuntime("cuda", "cpu", TtsEngineCatalog.Zonos));
        Assert.True(CudaRuntimeBootstrap.RequiresCudnn9("cuda", TtsEngineCatalog.Kokoro));
    }

    [Fact]
    public async Task SwitchableTextToSpeech_routes_zonos_and_disposes_when_switching_away()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.Zonos;
        config.Tts.ZonosVoice = "cillian";
        config.Tts.ZonosUseGpu = false;

        var fakeZonos = new FakeStreamingTts("cillian", "cpu", "cpu", ZonosTextToSpeech.SampleRate);
        var fakeKokoro = new FakeStreamingTts("af_heart", "cuda", "cuda", 24000);
        var fakeZonosModels = new FakeZonosModelManager
        {
            AreWeightsInstalled = true,
            IsServerBinaryInstalled = true,
        };

        using var switcher = new SwitchableTextToSpeech(
            config,
            kokoroFactory: () => fakeKokoro,
            pocketFactory: () => new FakeStreamingTts("alba", "cpu", "cpu", 24000),
            supertonicFactory: () => new FakeStreamingTts("F1", "cpu", "cpu", 44100),
            zonosFactory: () => fakeZonos,
            zonosModelManager: fakeZonosModels,
            isKokoroModelDownloaded: () => false);

        Assert.Equal(TtsEngineCatalog.Zonos, switcher.ActiveEngineKey);
        Assert.Equal("cillian", switcher.Voice);
        Assert.Equal("cpu", switcher.ConfiguredDevice);
        Assert.Equal("cpu", switcher.ActiveDevice);

        SpeechPcm pcm = switcher.Synthesize("Hello exile");
        Assert.Equal(ZonosTextToSpeech.SampleRate, pcm.SampleRate);
        Assert.Equal(1, fakeZonos.SynthesizeCalls);

        config.Tts.Engine = TtsEngineCatalog.Kokoro;
        await switcher.SwitchEngineAsync(TtsEngineCatalog.Kokoro);

        // Background stop+dispose finishes promptly.
        bool disposed = await WaitUntilAsync(() => fakeZonos.Disposed, TimeSpan.FromSeconds(2));
        Assert.True(disposed);
        Assert.Equal(TtsEngineCatalog.Kokoro, switcher.ActiveEngineKey);
    }

    [Fact]
    public async Task SwitchableTextToSpeech_ReconfigureZonosAsync_noops_when_null_and_serializes_with_active_synthesis()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.Kokoro;

        using var emptySwitcher = new SwitchableTextToSpeech(
            config,
            kokoroFactory: () => new FakeStreamingTts("af_heart", "cuda", "cuda", 24000),
            pocketFactory: () => new FakeStreamingTts("alba", "cpu", "cpu", 24000),
            supertonicFactory: () => new FakeStreamingTts("F1", "cpu", "cpu", 44100),
            zonosFactory: () => new FakeStreamingTts("savannah", "cpu", "cpu", 44100),
            zonosModelManager: new FakeZonosModelManager(),
            isKokoroModelDownloaded: () => false);

        // No-op when _zonos has not been created yet.
        await emptySwitcher.ReconfigureZonosAsync(useGpu: true, idleUnloadMinutes: 10);

        string tempDir = Path.Combine(Path.GetTempPath(), $"backseat-zonos-ser-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string exePath = Path.Combine(tempDir, "zonos3-server.exe");
            File.WriteAllBytes(exePath, [1, 2, 3, 4]);
            config.Tts.Engine = TtsEngineCatalog.Zonos;
            config.Tts.ZonosUseGpu = false;

            var streamEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseStream = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var speechHandler = new DelayedPcmHandler(streamEntered, releaseStream);
            using var healthHandler = new AlwaysOkHandler();
            var options = new ZonosServerOptions(
                modelsDirectory: tempDir,
                serverExecutablePath: exePath,
                computeMode: ZonosComputeMode.CpuOnly,
                idleUnloadTimeout: TimeSpan.FromMinutes(5));
            var launcher = new FakeLauncher();
            var store = CreatePopulatedStore(options);
            var processManager = new ZonosServerProcessManager(
                options,
                launcher: launcher,
                healthHandler: healthHandler,
                portAllocator: () => 29461,
                delayAsync: static (_, token) => Task.Delay(5, token),
                stopGracePeriod: TimeSpan.FromMilliseconds(50));
            var zonos = new ZonosTextToSpeech(
                options,
                store,
                processManager,
                httpHandler: speechHandler,
                defaultVoice: "savannah");

            using var switcher = new SwitchableTextToSpeech(
                config,
                kokoroFactory: () => new FakeStreamingTts("af_heart", "cuda", "cuda", 24000),
                pocketFactory: () => new FakeStreamingTts("alba", "cpu", "cpu", 24000),
                supertonicFactory: () => new FakeStreamingTts("F1", "cpu", "cpu", 44100),
                zonosFactory: () => zonos,
                zonosModelManager: store,
                isKokoroModelDownloaded: () => false);

            var chunks = new List<SpeechPcm>();
            Task synthesisTask = Task.Run(() =>
                switcher.SynthesizeStream("Hello world", "savannah", 1.0, chunks.Add, CancellationToken.None));

            await streamEntered.Task.WaitAsync(SlowCiTimeout);
            Assert.True(processManager.IsRunning);

            // ReconfigureZonosAsync must wait for _gate until active synthesis finishes.
            Task reconfTask = Task.CompletedTask;
            try
            {
                // The call parks synchronously at the gate held by active synthesis.
                reconfTask = switcher.ReconfigureZonosAsync(useGpu: true, idleUnloadMinutes: 15);
                Assert.False(reconfTask.IsCompleted);
                Assert.True(processManager.IsRunning);
            }
            finally
            {
                releaseStream.TrySetResult();
            }

            await synthesisTask.WaitAsync(SlowCiTimeout);
            await reconfTask.WaitAsync(SlowCiTimeout);

            Assert.False(processManager.IsRunning);
            Assert.Equal("cuda", processManager.ConfiguredDevice);
            Assert.Equal(TimeSpan.FromMinutes(15), processManager.IdleUnloadTimeout);
            Assert.NotEmpty(chunks);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SwitchableTextToSpeech_rapid_zonos_kokoro_zonos_never_overlaps_live_sidecar_processes()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"backseat-zonos-overlap-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string exePath = Path.Combine(tempDir, "zonos3-server.exe");
            File.WriteAllBytes(exePath, [1, 2, 3, 4]);

            var config = new AppConfig();
            config.Tts.Engine = TtsEngineCatalog.Zonos;
            var launcher = new OverlapTrackingLauncher(stopDelayMs: 80);
            int nextPort = 29500;
            var options = new ZonosServerOptions(
                modelsDirectory: tempDir,
                serverExecutablePath: exePath,
                computeMode: ZonosComputeMode.CpuOnly,
                idleUnloadTimeout: TimeSpan.FromMinutes(5));
            using var store = CreatePopulatedStore(options);
            using var healthHandler = new AlwaysOkHandler();
            using var speechHandler = new ImmediatePcmHandler();

            using var switcher = new SwitchableTextToSpeech(
                config,
                kokoroFactory: () => new FakeStreamingTts("af_heart", "cuda", "cuda", 24000),
                pocketFactory: () => new FakeStreamingTts("alba", "cpu", "cpu", 24000),
                supertonicFactory: () => new FakeStreamingTts("F1", "cpu", "cpu", 44100),
                zonosFactory: () =>
                {
                    var pm = new ZonosServerProcessManager(
                        options,
                        launcher: launcher,
                        healthHandler: healthHandler,
                        portAllocator: () => Interlocked.Increment(ref nextPort),
                        delayAsync: static (_, token) => Task.Delay(5, token),
                        stopGracePeriod: TimeSpan.FromMilliseconds(200));
                    return new ZonosTextToSpeech(
                        options,
                        store,
                        pm,
                        httpHandler: speechHandler,
                        defaultVoice: "savannah");
                },
                zonosModelManager: store,
                isKokoroModelDownloaded: () => false);

            // Start first ZONOS3 sidecar.
            SpeechPcm first = switcher.Synthesize("First turn");
            Assert.NotEmpty(first.Samples);
            Assert.Equal(1, launcher.StartCount);
            Assert.Equal(1, launcher.ActiveCount);

            // Rapidly switch zonos -> kokoro -> zonos and synthesize immediately.
            config.Tts.Engine = TtsEngineCatalog.Kokoro;
            await switcher.SwitchEngineAsync(TtsEngineCatalog.Kokoro);
            config.Tts.Engine = TtsEngineCatalog.Zonos;
            await switcher.SwitchEngineAsync(TtsEngineCatalog.Zonos);
            SpeechPcm second = switcher.Synthesize("Second turn");
            Assert.NotEmpty(second.Samples);

            Assert.Equal(2, launcher.StartCount);
            Assert.Equal(1, launcher.MaxConcurrentActive);
            Assert.True(launcher.Handles[0].StopOrKillCount >= 1);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SwitchableTextToSpeech_injected_zonos_instance_is_stopped_not_disposed_on_switch_away()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.Zonos;
        var fakeZonos = new FakeStreamingTts("savannah", "cpu", "cpu", ZonosTextToSpeech.SampleRate);

        using var switcher = new SwitchableTextToSpeech(
            config,
            kokoroFactory: () => new FakeStreamingTts("af_heart", "cuda", "cuda", 24000),
            pocketFactory: () => new FakeStreamingTts("alba", "cpu", "cpu", 24000),
            supertonicFactory: () => new FakeStreamingTts("F1", "cpu", "cpu", 44100),
            zonosFactory: () => fakeZonos,
            zonosModelManager: new FakeZonosModelManager(),
            isKokoroModelDownloaded: () => false,
            ownsZonosInstance: false);

        _ = switcher.Synthesize("First");
        config.Tts.Engine = TtsEngineCatalog.Kokoro;
        await switcher.SwitchEngineAsync(TtsEngineCatalog.Kokoro);
        await PendingZonosStopTask(switcher).WaitAsync(SlowCiTimeout);
        Assert.False(fakeZonos.Disposed);

        config.Tts.Engine = TtsEngineCatalog.Zonos;
        await switcher.SwitchEngineAsync(TtsEngineCatalog.Zonos);
        _ = switcher.Synthesize("Second");
        Assert.Equal(2, fakeZonos.SynthesizeCalls);
        Assert.False(fakeZonos.Disposed);
    }

    [Fact]
    public void SwitchableTextToSpeech_forwards_SynthesizeStream_barge_in_and_fails_soft_when_sidecar_missing()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.Zonos;

        // 1. Barge-in cancellation propagates OperationCanceledException.
        var fakeZonos = new FakeStreamingTts("savannah", "cpu", "cpu", ZonosTextToSpeech.SampleRate);
        using (var switcher = new SwitchableTextToSpeech(
            config,
            kokoroFactory: () => new FakeStreamingTts("af_heart", "cuda", "cuda", 24000),
            pocketFactory: () => new FakeStreamingTts("alba", "cpu", "cpu", 24000),
            supertonicFactory: () => new FakeStreamingTts("F1", "cpu", "cpu", 44100),
            zonosFactory: () => fakeZonos,
            zonosModelManager: new FakeZonosModelManager(),
            isKokoroModelDownloaded: () => false))
        {
            var received = new List<SpeechPcm>();
            switcher.SynthesizeStream("Hello", "savannah", 1.0, received.Add, CancellationToken.None);
            Assert.Single(received);
            Assert.Equal(ZonosTextToSpeech.SampleRate, received[0].SampleRate);

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.Throws<OperationCanceledException>(() =>
                switcher.SynthesizeStream("Cancelled", "savannah", 1.0, received.Add, cts.Token));
        }

        // 2. Missing sidecar binary fails soft (returns empty PCM, does not throw).
        string tempDir = Path.Combine(Path.GetTempPath(), $"backseat-zonos-missing-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var options = new ZonosServerOptions(
                modelsDirectory: tempDir,
                serverExecutablePath: Path.Combine(tempDir, "missing-zonos3-server.exe"));
            using var store = CreatePopulatedStore(options);
            using var zonos = new ZonosTextToSpeech(options, store);
            using var switcher = new SwitchableTextToSpeech(
                config,
                kokoroFactory: () => new FakeStreamingTts("af_heart", "cuda", "cuda", 24000),
                pocketFactory: () => new FakeStreamingTts("alba", "cpu", "cpu", 24000),
                supertonicFactory: () => new FakeStreamingTts("F1", "cpu", "cpu", 44100),
                zonosFactory: () => zonos,
                zonosModelManager: store,
                isKokoroModelDownloaded: () => false);

            SpeechPcm pcm = switcher.Synthesize("Should fail soft");
            Assert.Empty(pcm.Samples);
            Assert.Equal(ZonosTextToSpeech.SampleRate, pcm.SampleRate);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ZonosServerProcessManager_reconfigure_updates_idle_timeout_without_restart_and_stops_on_gpu_toggle()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"backseat-zonos-reconf-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string exePath = Path.Combine(tempDir, "zonos3-server.exe");
            File.WriteAllBytes(exePath, [1, 2, 3, 4]);

            var options = new ZonosServerOptions(
                modelsDirectory: tempDir,
                serverExecutablePath: exePath,
                computeMode: ZonosComputeMode.CpuOnly,
                idleUnloadTimeout: TimeSpan.FromMinutes(5));

            var launcher = new FakeLauncher();
            using var healthHandler = new AlwaysOkHandler();
            await using var manager = new ZonosServerProcessManager(
                options,
                launcher: launcher,
                healthHandler: healthHandler,
                portAllocator: () => 29451,
                delayAsync: static (_, token) => Task.Delay(5, token),
                stopGracePeriod: TimeSpan.FromMilliseconds(50));

            _ = await manager.EnsureStartedAsync();
            Assert.True(manager.IsRunning);
            Assert.Equal("cpu", manager.ConfiguredDevice);
            Assert.Equal(1, launcher.StartCount);

            // Changing only idle timeout keeps the running process alive.
            await manager.ReconfigureAsync(ZonosComputeMode.CpuOnly, TimeSpan.FromMinutes(10));
            Assert.True(manager.IsRunning);
            Assert.Equal(TimeSpan.FromMinutes(10), manager.IdleUnloadTimeout);
            Assert.Equal(1, launcher.StartCount);

            // Toggling CPU -> CUDA stops the running process so the next start passes --gpu.
            await manager.ReconfigureAsync(ZonosComputeMode.CudaWithCpuFallback, TimeSpan.FromMinutes(2));
            Assert.False(manager.IsRunning);
            Assert.Equal("cuda", manager.ConfiguredDevice);
            Assert.Equal(TimeSpan.FromMinutes(2), manager.IdleUnloadTimeout);
            Assert.Equal(1, launcher.Handles[0].StopOrKillCount);

            _ = await manager.EnsureStartedAsync();
            Assert.True(manager.IsRunning);
            Assert.Equal(2, launcher.StartCount);
            Assert.Contains("--gpu", launcher.LastRequest!.Arguments);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(10);
        }

        return condition();
    }

    private static Task PendingZonosStopTask(SwitchableTextToSpeech switcher)
    {
        FieldInfo field = typeof(SwitchableTextToSpeech).GetField(
            "_pendingZonosStopTask",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (Task?)field.GetValue(switcher) ?? Task.CompletedTask;
    }

    private sealed class FakeStreamingTts(string voice, string configured, string active, int sampleRate)
        : IStreamingTextToSpeech, IDisposable
    {
        public string Voice => voice;

        public string ConfiguredDevice => configured;

        public string ActiveDevice => active;

        public bool IsReady => true;

        public int SynthesizeCalls { get; private set; }

        public bool Disposed { get; private set; }

        public void Warmup() { }

        public SpeechPcm Synthesize(string text)
        {
            SynthesizeCalls++;
            return new SpeechPcm([0.1f, -0.1f], sampleRate);
        }

        public SpeechPcm SynthesizeWith(string text, string voiceId, double speed) => Synthesize(text);

        public void SynthesizeStream(
            string text,
            string voiceId,
            double speed,
            Action<SpeechPcm> onChunk,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            onChunk(Synthesize(text));
        }

        public IReadOnlyList<VoiceOption> ListVoices() => ZonosVoiceCatalog.Options;

        public void Dispose() => Disposed = true;
    }

    private sealed class FakeZonosModelManager : IZonosModelManager
    {
        public string EngineKey => TtsEngineCatalog.Zonos;

        public bool IsServerBinaryInstalled { get; set; }

        public bool AreWeightsInstalled { get; set; }

        public string ServerExecutablePath => @"C:\temp\zonos3-server.exe";

        public string ModelsDirectory => @"C:\temp\zonos3-mini";

        public TtsEngineDownloadStatus GetStatus() => new(
            AreWeightsInstalled ? TtsEngineDownloadState.Ready : TtsEngineDownloadState.NotDownloaded,
            AreWeightsInstalled,
            0,
            1_000_000,
            AreWeightsInstalled ? 1.0 : 0.0,
            []);

        public Task<TtsEngineDownloadStatus> EnsureCoreModelsAsync(
            IProgress<double>? progress = null,
            CancellationToken ct = default) => Task.FromResult(GetStatus());

        public Task<string> EnsureVoiceAsync(
            string voiceId,
            IProgress<double>? progress = null,
            CancellationToken ct = default) => Task.FromResult(@"C:\temp\voice.safetensors");

        public void CancelActiveDownload() { }
    }

    private sealed class AlwaysOkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
    }

    private sealed class FakeLauncher : IZonosProcessLauncher
    {
        public int StartCount => Handles.Count;

        public ZonosServerLaunchRequest? LastRequest { get; private set; }

        public List<FakeProcessHandle> Handles { get; } = [];

        public IZonosProcessHandle Start(ZonosServerLaunchRequest request)
        {
            LastRequest = request;
            var handle = new FakeProcessHandle();
            Handles.Add(handle);
            return handle;
        }
    }

    private sealed class FakeProcessHandle : IZonosProcessHandle
    {
        private readonly TaskCompletionSource _exitTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Id => 1234;

        public bool HasExited { get; private set; }

        public string StandardErrorTail => string.Empty;

        public int StopOrKillCount { get; private set; }

        public bool TryGracefulStop()
        {
            StopOrKillCount++;
            HasExited = true;
            _exitTcs.TrySetResult();
            return true;
        }

        public void Kill()
        {
            StopOrKillCount++;
            HasExited = true;
            _exitTcs.TrySetResult();
        }

        public Task WaitForExitAsync(CancellationToken cancellationToken) =>
            _exitTcs.Task.WaitAsync(cancellationToken);

        public void Dispose() { }
    }

    private static ZonosModelStore CreatePopulatedStore(ZonosServerOptions options)
    {
        var ggufDir = Path.Combine(options.ModelsDirectory, "gguf");
        var voicesDir = Path.Combine(options.ModelsDirectory, "voices");
        Directory.CreateDirectory(ggufDir);
        Directory.CreateDirectory(voicesDir);

        var coreArtifacts = new List<ZonosModelArtifact>
        {
            new("gguf/backbone-ptq.gguf", "https://huggingface.co/Zyphra/ZONOS3-Mini/resolve/main/gguf/backbone-ptq.gguf", null, 4, null),
            new("gguf/zac-keep2.gguf", "https://huggingface.co/Zyphra/ZONOS3-Mini/resolve/main/gguf/zac-keep2.gguf", null, 4, null),
            new("gguf/steer.gguf", "https://huggingface.co/Zyphra/ZONOS3-Mini/resolve/main/gguf/steer.gguf", null, 4, null),
        };
        foreach (ZonosModelArtifact artifact in coreArtifacts)
        {
            File.WriteAllBytes(Path.Combine(options.ModelsDirectory, artifact.RelativePath.Replace('/', Path.DirectorySeparatorChar)), [1, 2, 3, 4]);
        }

        byte[] voiceBytes = ZonosSyntheticVoice.BuildSafetensors("savannah");
        var voiceArtifacts = new Dictionary<string, ZonosModelArtifact>(StringComparer.OrdinalIgnoreCase)
        {
            ["savannah"] = new(
                "voices/Savannah.safetensors",
                "https://huggingface.co/Zyphra/ZONOS3-Mini/resolve/main/voices/Savannah.safetensors",
                null,
                voiceBytes.Length,
                null),
        };
        File.WriteAllBytes(Path.Combine(voicesDir, "Savannah.safetensors"), voiceBytes);

        return new ZonosModelStore(options, coreArtifacts, voiceArtifacts);
    }

    private sealed class ImmediatePcmHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(ZonosTestFactory.PcmResponse([ZonosTestFactory.PcmFloat32(0.25f, -0.25f)]));
    }

    private sealed class DelayedPcmHandler(
        TaskCompletionSource entered,
        TaskCompletionSource release) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(cancellationToken);
            return ZonosTestFactory.PcmResponse([ZonosTestFactory.PcmFloat32(0.25f, -0.25f)]);
        }
    }

    private sealed class OverlapTrackingLauncher(int stopDelayMs) : IZonosProcessLauncher
    {
        private int _activeCount;
        private int _maxConcurrent;

        public int StartCount => Handles.Count;

        public int ActiveCount => Volatile.Read(ref _activeCount);

        public int MaxConcurrentActive => Volatile.Read(ref _maxConcurrent);

        public List<TrackedProcessHandle> Handles { get; } = [];

        public IZonosProcessHandle Start(ZonosServerLaunchRequest request)
        {
            int active = Interlocked.Increment(ref _activeCount);
            int currentMax;
            while (active > (currentMax = Volatile.Read(ref _maxConcurrent)))
            {
                if (Interlocked.CompareExchange(ref _maxConcurrent, active, currentMax) == currentMax)
                {
                    break;
                }
            }

            var handle = new TrackedProcessHandle(Handles.Count + 1, stopDelayMs, () => Interlocked.Decrement(ref _activeCount));
            Handles.Add(handle);
            return handle;
        }
    }

    private sealed class TrackedProcessHandle(int id, int stopDelayMs, Action onExited) : IZonosProcessHandle
    {
        private readonly TaskCompletionSource _exitTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _exited;

        public int Id => id;

        public bool HasExited => Volatile.Read(ref _exited) != 0;

        public string StandardErrorTail => string.Empty;

        public int StopOrKillCount { get; private set; }

        public bool TryGracefulStop()
        {
            StopOrKillCount++;
            _ = Task.Run(async () =>
            {
                await Task.Delay(stopDelayMs);
                MarkExited();
            });
            return true;
        }

        public void Kill()
        {
            StopOrKillCount++;
            MarkExited();
        }

        public Task WaitForExitAsync(CancellationToken cancellationToken) =>
            _exitTcs.Task.WaitAsync(cancellationToken);

        public void Dispose() => MarkExited();

        private void MarkExited()
        {
            if (Interlocked.Exchange(ref _exited, 1) == 0)
            {
                onExited();
                _exitTcs.TrySetResult();
            }
        }
    }
}
