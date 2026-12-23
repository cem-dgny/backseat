using System.Buffers.Binary;
using System.Reflection;
using Backseat.Core.Audio;
using Backseat.Core.Contracts;
using KokoroSharp;
using KokoroSharp.Core;
using KokoroSharp.Processing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.ML.OnnxRuntime;

namespace Backseat.Speech.Kokoro;

internal interface IKokoroSynthesizer : IDisposable
{
    string ActiveDevice { get; }

    byte[] Synthesize(string text, string voiceName, float speed);
}

/// <summary>
/// Kokoro ONNX text-to-speech engine. Uses KokoroSharp strictly for synthesis,
/// prefers the ONNX Runtime CUDA execution provider, and falls back to CPU when
/// CUDA or cuDNN is unavailable.
/// </summary>
public sealed class KokoroTextToSpeech : ITextToSpeech, IDisposable
{
    public const int SampleRate = 24000;
    public const double MinSpeed = 0.5;
    public const double MaxSpeed = 2.0;
    public const string WarmupText = "Ready.";

    private readonly AppConfig _config;
    private readonly KokoroModelStore? _modelStore;
    private readonly Func<IProgress<double>?, IKokoroSynthesizer>? _synthesizerFactory;
    private readonly bool _autoInstallCudnn;
    private readonly IVoiceCatalog? _voiceCatalog;
    private readonly ILogger _logger;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _disposeCts = new();
    private IKokoroSynthesizer? _synthesizer;
    private volatile string _activeDevice = "cpu";
    private bool _disposed;
    private int _disposeRequested;

    public KokoroTextToSpeech(
        AppConfig config,
        ILogger? logger = null,
        KokoroModelStore? modelStore = null,
        bool autoInstallCudnn = true,
        IVoiceCatalog? voiceCatalog = null)
    {
        ArgumentNullException.ThrowIfNull(config);

        _config = config;
        _logger = logger ?? NullLogger.Instance;
        _modelStore = modelStore;
        _autoInstallCudnn = autoInstallCudnn;
        _voiceCatalog = voiceCatalog;
        ConfiguredDevice = SpeechPaths.NormalizeDevice(config.Tts.Device);
    }

    internal KokoroTextToSpeech(AppConfig config, IKokoroSynthesizer synthesizer, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(synthesizer);

        _config = config;
        _synthesizer = synthesizer;
        _logger = logger ?? NullLogger.Instance;
        ConfiguredDevice = SpeechPaths.NormalizeDevice(config.Tts.Device);
        _activeDevice = synthesizer.ActiveDevice;
    }

    internal KokoroTextToSpeech(
        AppConfig config,
        Func<IProgress<double>?, IKokoroSynthesizer> synthesizerFactory,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(synthesizerFactory);

        _config = config;
        _synthesizerFactory = synthesizerFactory;
        _logger = logger ?? NullLogger.Instance;
        ConfiguredDevice = SpeechPaths.NormalizeDevice(config.Tts.Device);
    }

    public string Voice => _config.Tts.Voice;

    public string ConfiguredDevice { get; }

    public string ActiveDevice => _activeDevice;

    public bool IsReady { get; private set; }

    public IReadOnlyList<VoiceOption> ListVoices() =>
        (_voiceCatalog ?? new KokoroVoiceCatalog(_modelStore)).ListVoices(_config.Tts.Voice);

    public void Warmup() => Warmup(null);

    public void Warmup(IProgress<double>? progress)
    {
        ThrowIfDisposed();
        lock (_gate)
        {
            ThrowIfDisposed();
            if (IsReady)
            {
                return;
            }

            IKokoroSynthesizer synthesizer = EnsureSynthesizerLocked(progress);
            _ = SynthesizeCore(synthesizer, WarmupText, _config.Tts.Voice, _config.Tts.Speed);
            IsReady = true;
            _logger.LogDebug(
                "Kokoro TTS warmup complete (configured {Configured}, active {Active}, voice {Voice}).",
                ConfiguredDevice,
                ActiveDevice,
                Voice);
        }
    }

    public SpeechPcm Synthesize(string text) =>
        SynthesizeWith(text, _config.Tts.Voice, _config.Tts.Speed);

    public SpeechPcm SynthesizeWith(string text, string voice, double speed)
    {
        ThrowIfDisposed();
        lock (_gate)
        {
            ThrowIfDisposed();
            IKokoroSynthesizer synthesizer = EnsureSynthesizerLocked();
            return SynthesizeCore(synthesizer, text, voice, speed);
        }
    }

    /// <summary>
    /// Converts raw 16-bit little-endian mono PCM bytes to normalized float32
    /// samples in [-1.0, 1.0]. A trailing odd byte is ignored.
    /// </summary>
    public static float[] ConvertPcm16ToFloat32(ReadOnlySpan<byte> pcm16)
    {
        int sampleCount = pcm16.Length / 2;
        if (sampleCount == 0)
        {
            return [];
        }

        float[] samples = new float[sampleCount];
        for (int i = 0; i < sampleCount; i++)
        {
            short value = BinaryPrimitives.ReadInt16LittleEndian(pcm16.Slice(i * 2, 2));
            samples[i] = value / 32768f;
        }

        return samples;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeRequested, 1) != 0)
        {
            return;
        }

        try
        {
            _disposeCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _synthesizer?.Dispose();
            _synthesizer = null;
        }

        _disposeCts.Dispose();
    }

    private IKokoroSynthesizer EnsureSynthesizerLocked(IProgress<double>? progress = null)
    {
        if (_synthesizer is not null)
        {
            return _synthesizer;
        }

        ThrowIfDisposed();
        _disposeCts.Token.ThrowIfCancellationRequested();
        IKokoroSynthesizer synthesizer = _synthesizerFactory is not null
            ? _synthesizerFactory(progress)
            : KokoroSharpSynthesizer.Create(
                _config,
                _modelStore,
                _logger,
                _autoInstallCudnn,
                _disposeCts.Token,
                progress);
        _synthesizer = synthesizer;
        _activeDevice = synthesizer.ActiveDevice;
        return synthesizer;
    }

    private SpeechPcm SynthesizeCore(
        IKokoroSynthesizer synthesizer,
        string? text,
        string voice,
        double configuredSpeed)
    {
        string cleaned = SpeechTextCleaner.CleanForSpeech(text).Trim();
        if (!SpeechTextCleaner.IsSpeakable(cleaned))
        {
            return new SpeechPcm([], SampleRate);
        }

        float speed = NormalizeSpeed(configuredSpeed);
        byte[] pcm16 = synthesizer.Synthesize(cleaned, voice, speed);
        return new SpeechPcm(ConvertPcm16ToFloat32(pcm16), SampleRate);
    }

    private float NormalizeSpeed(double configured)
    {
        if (!double.IsFinite(configured))
        {
            _logger.LogWarning("Kokoro TTS speed {Speed} is not finite; using 1.0.", configured);
            return 1.0f;
        }

        if (configured < MinSpeed || configured > MaxSpeed)
        {
            double clamped = Math.Clamp(configured, MinSpeed, MaxSpeed);
            _logger.LogWarning(
                "Kokoro TTS speed {Speed} is outside {Min}..{Max}; using {Clamped}.",
                configured,
                MinSpeed,
                MaxSpeed,
                clamped);
            return (float)clamped;
        }

        return (float)configured;
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}

internal sealed class KokoroSharpSynthesizer : IKokoroSynthesizer
{
    private const string FallbackVoiceName = "af_heart";

    private static readonly object VoiceLoadGate = new();

    private readonly KokoroWavSynthesizer? _synthesizer;
    private readonly SessionOptions? _sessionOptions;
    private readonly ILogger _logger;
    private readonly object _voiceLock = new();
    private readonly Dictionary<string, KokoroVoice> _voiceCache = new(StringComparer.Ordinal);
    private readonly Func<string, KokoroVoice> _lookupVoice;
    private readonly Func<IReadOnlyList<KokoroVoice>> _voicesProvider;
    private bool _disposed;

    private KokoroSharpSynthesizer(
        KokoroWavSynthesizer synthesizer,
        SessionOptions sessionOptions,
        string activeDevice,
        ILogger logger)
    {
        _synthesizer = synthesizer;
        _sessionOptions = sessionOptions;
        _logger = logger;
        _lookupVoice = static name => KokoroVoiceManager.GetVoice(name);
        _voicesProvider = static () => KokoroVoiceManager.Voices;
        ActiveDevice = activeDevice;
    }

    internal KokoroSharpSynthesizer(
        ILogger logger,
        Func<string, KokoroVoice> lookupVoice,
        Func<IReadOnlyList<KokoroVoice>> voicesProvider)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(lookupVoice);
        ArgumentNullException.ThrowIfNull(voicesProvider);

        _logger = logger;
        _lookupVoice = lookupVoice;
        _voicesProvider = voicesProvider;
        ActiveDevice = "cpu";
    }

    public string ActiveDevice { get; }

    public static KokoroSharpSynthesizer Create(
        AppConfig config,
        KokoroModelStore? modelStore,
        ILogger logger,
        bool autoInstallCudnn,
        CancellationToken cancellationToken = default,
        IProgress<double>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(logger);

        cancellationToken.ThrowIfCancellationRequested();
        bool wantCuda = CudaRuntimeBootstrap.RequiresCudnn9(config.Tts.Device);
        KokoroModelStore store = modelStore ?? new KokoroModelStore(logger: logger);
        KokoroModelPaths paths = store.EnsureModels(cancellationToken, progress);
        cancellationToken.ThrowIfCancellationRequested();
        EnsureVoicesLoaded(paths.VoicesDirectory, logger);

        if (wantCuda)
        {
            CudaRuntimeBootstrap.Initialize(includeCudnn: true);
            bool cudaProviderAvailable;
            try
            {
                cudaProviderAvailable = KokoroProviderProbe.HasCudaProvider(
                    OrtEnv.Instance().GetAvailableProviders());
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Kokoro TTS could not query ONNX Runtime available providers.");
                cudaProviderAvailable = false;
            }

            if (!cudaProviderAvailable)
            {
                KokoroProviderProbe.ResolveActiveDevice(
                    requestedCuda: true,
                    cudaProviderAvailable: false,
                    activeProviders: null,
                    logger,
                    paths.ModelPath);
            }
            else
            {
                if (autoInstallCudnn)
                {
                    CudaRuntimeDiscovery discovery = CudaRuntimeBootstrap.Discover(CudaDiscoveryEnvironment.FromProcess());
                    if (!discovery.CudnnAvailable)
                    {
                        logger.LogInformation(
                            "cuDNN 9 was not found; attempting first-run install into {TargetDirectory}.",
                            SpeechPaths.Cudnn9RuntimeDirectory);
                        bool installed = CudaRuntimeBootstrap
                            .EnsureCudnn9Async(cancellationToken, logger: logger)
                            .GetAwaiter()
                            .GetResult();
                        if (installed)
                        {
                            CudaRuntimeBootstrap.Initialize(includeCudnn: true);
                        }
                        else
                        {
                            logger.LogWarning(
                                "cuDNN 9 install did not complete; Kokoro TTS will try CUDA and fall back to CPU if unavailable.");
                        }
                    }
                }

                SessionOptions? cudaOptions = null;
                KokoroWavSynthesizer? cudaSynth = null;
                bool transferred = false;
                try
                {
                    cudaOptions = CreateSessionOptions(useCuda: true);
                    cancellationToken.ThrowIfCancellationRequested();
                    cudaSynth = KokoroWavSynthesizer.LoadModel(paths.ModelPath, cudaOptions);

                    // OnnxRuntime 1.32 returns null OrtEpDevice entries from
                    // GetEpDeviceForInputs() for CUDA sessions, so rely on
                    // CUDAExecutionProvider availability plus a successful CUDA
                    // session load, and only treat a non-empty non-CUDA provider
                    // list as a real CPU fallback.
                    IReadOnlyList<string>? activeProviders = KokoroProviderProbe.TryGetActiveProviders(
                        cudaSynth,
                        out IReadOnlyList<string> providers)
                        ? providers
                        : null;
                    string activeDevice = KokoroProviderProbe.ResolveActiveDevice(
                        requestedCuda: true,
                        cudaProviderAvailable: true,
                        activeProviders,
                        logger,
                        paths.ModelPath);
                    if (activeDevice == "cuda")
                    {
                        transferred = true;
                        return new KokoroSharpSynthesizer(cudaSynth, cudaOptions, activeDevice, logger);
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    logger.LogWarning(
                        ex,
                        "Kokoro TTS requested CUDA but CUDA/cuDNN initialization failed; falling back to CPU. Check the CUDA 13.1 and cuDNN 9 install.");
                }
                finally
                {
                    if (!transferred)
                    {
                        cudaSynth?.Dispose();
                        cudaOptions?.Dispose();
                    }
                }
            }
        }

        SessionOptions cpuOptions = CreateSessionOptions(useCuda: false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            KokoroWavSynthesizer cpuSynth = KokoroWavSynthesizer.LoadModel(paths.ModelPath, cpuOptions);
            logger.LogInformation("Kokoro TTS loaded on CPU from {ModelPath}.", paths.ModelPath);
            return new KokoroSharpSynthesizer(cpuSynth, cpuOptions, "cpu", logger);
        }
        catch
        {
            cpuOptions.Dispose();
            throw;
        }
    }

    public byte[] Synthesize(string text, string voiceName, float speed)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        KokoroWavSynthesizer synthesizer = _synthesizer
            ?? throw new InvalidOperationException("Kokoro synthesizer is not loaded.");
        KokoroVoice voice = ResolveVoice(voiceName);
        return synthesizer.Synthesize(
            text,
            voice,
            new KokoroTTSPipelineConfig { Speed = speed });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _synthesizer?.Dispose();
        _sessionOptions?.Dispose();
    }

    private static void EnsureVoicesLoaded(string voicesDirectory, ILogger logger)
    {
        lock (VoiceLoadGate)
        {
            if (KokoroVoiceManager.Voices.Count == 0)
            {
                KokoroVoiceManager.LoadVoicesFromPath(voicesDirectory);
                logger.LogInformation(
                    "Loaded {VoiceCount} Kokoro voices from {VoicesDirectory}.",
                    KokoroVoiceManager.Voices.Count,
                    voicesDirectory);
            }
        }
    }

    internal KokoroVoice ResolveVoice(string voiceName)
    {
        lock (_voiceLock)
        {
            if (_voiceCache.TryGetValue(voiceName, out KokoroVoice? cached))
            {
                return cached;
            }

            KokoroVoice? resolved = null;
            try
            {
                resolved = _lookupVoice(voiceName);
            }
            catch (InvalidOperationException)
            {
            }

            if (resolved is null)
            {
                IReadOnlyList<KokoroVoice> loaded = _voicesProvider();
                KokoroVoice? fallback = null;
                foreach (KokoroVoice candidate in loaded)
                {
                    if (string.Equals(candidate.Name, FallbackVoiceName, StringComparison.Ordinal))
                    {
                        fallback = candidate;
                        break;
                    }
                }

                fallback ??= loaded.Count > 0 ? loaded[0] : null;
                if (fallback is null)
                {
                    throw new InvalidOperationException(
                        "No Kokoro voices are loaded. Check the Kokoro voices directory.");
                }

                _logger.LogWarning(
                    "Kokoro voice '{Voice}' was not found; falling back to '{Fallback}'.",
                    voiceName,
                    fallback.Name);
                resolved = fallback;
            }

            _voiceCache[voiceName] = resolved;
            return resolved;
        }
    }

    private static SessionOptions CreateSessionOptions(bool useCuda)
    {
        var options = new SessionOptions
        {
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
        };
        try
        {
            if (useCuda)
            {
                options.AppendExecutionProvider_CUDA(0);
            }

            options.AppendExecutionProvider_CPU(1);
        }
        catch
        {
            options.Dispose();
            throw;
        }

        return options;
    }
}

internal static class KokoroProviderProbe
{
    public const string CudaProviderName = "CUDAExecutionProvider";

    public static bool HasCudaProvider(IReadOnlyList<string>? availableProviders)
    {
        if (availableProviders is null)
        {
            return false;
        }

        foreach (string? provider in availableProviders)
        {
            if (string.Equals(provider, CudaProviderName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static bool TryGetActiveProviders(
        object synthesizer,
        out IReadOnlyList<string> providers)
    {
        providers = [];
        if (synthesizer is null)
        {
            return false;
        }

        try
        {
            FieldInfo? modelField = FindField(synthesizer.GetType(), "model");
            object? model = modelField?.GetValue(synthesizer);
            if (model is null)
            {
                return false;
            }

            FieldInfo? sessionField = FindField(model.GetType(), "session");
            if (sessionField?.GetValue(model) is not InferenceSession session)
            {
                return false;
            }

            IReadOnlyList<string> names = ExtractProviderNames(session.GetEpDeviceForInputs());
            providers = names;
            return names.Count > 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal static IReadOnlyList<string> ExtractProviderNames(IReadOnlyList<OrtEpDevice?>? devices)
    {
        if (devices is null || devices.Count == 0)
        {
            return [];
        }

        var names = new List<string>(devices.Count);
        foreach (OrtEpDevice? device in devices)
        {
            if (device is null)
            {
                continue;
            }

            string? name = device.EpName;
            if (!string.IsNullOrWhiteSpace(name)
                && !names.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                names.Add(name);
            }
        }

        return names;
    }

    public static string ResolveActiveDevice(
        bool requestedCuda,
        bool cudaProviderAvailable,
        IReadOnlyList<string>? activeProviders,
        ILogger logger,
        string modelPath)
    {
        ArgumentNullException.ThrowIfNull(logger);

        if (!requestedCuda)
        {
            logger.LogInformation("Kokoro TTS loaded on CPU from {ModelPath}.", modelPath);
            return "cpu";
        }

        if (!cudaProviderAvailable)
        {
            logger.LogWarning(
                "Kokoro TTS requested CUDA but ONNX Runtime does not provide {CudaProvider} for {ModelPath}; falling back to CPU. Check the CUDA 13.1 and cuDNN 9 install.",
                CudaProviderName,
                modelPath);
            return "cpu";
        }

        if (activeProviders is not null && activeProviders.Count > 0)
        {
            if (HasCudaProvider(activeProviders))
            {
                logger.LogInformation("Kokoro TTS loaded on CUDA device 0 from {ModelPath}.", modelPath);
                return "cuda";
            }

            logger.LogWarning(
                "Kokoro TTS requested CUDA but ONNX Runtime session active providers are [{Providers}]; falling back to CPU.",
                string.Join(", ", activeProviders));
            return "cpu";
        }

        // OnnxRuntime 1.32 returns null OrtEpDevice entries from
        // GetEpDeviceForInputs() for CUDA sessions. The session already loaded
        // with CUDAExecutionProvider available and appended, so an empty/null
        // provider probe is not evidence of a CPU fallback.
        logger.LogInformation("Kokoro TTS loaded on CUDA device 0 from {ModelPath}.", modelPath);
        return "cuda";
    }

    private static FieldInfo? FindField(Type type, string name)
    {
        const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        for (Type? current = type; current is not null; current = current.BaseType)
        {
            FieldInfo? field = current.GetField(name, Flags);
            if (field is not null)
            {
                return field;
            }
        }

        return null;
    }
}
