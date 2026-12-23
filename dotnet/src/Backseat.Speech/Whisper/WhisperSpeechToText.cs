using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace Backseat.Speech.Whisper;

internal interface IWhisperEngine : IDisposable
{
    string ActiveDevice { get; }

    void Warmup(string language, int beamSize);

    string Transcribe(float[] audio16kMono, string language, int beamSize, string prompt);
}

/// <summary>
/// Whisper.net speech-to-text engine with CUDA preference and explicit CPU
/// fallback, backed by <see cref="WhisperModelStore"/>.
/// </summary>
public sealed class WhisperSpeechToText : ISpeechToText, IDisposable
{
    public const int SampleRate = 16000;
    public const int MinAudioSamples = 1600;
    internal const double SilenceRmsThreshold = 0.002;
    internal const float SilencePeakThreshold = 0.01f;

    private readonly SttConfig _config;
    private readonly WhisperModelStore? _modelStore;
    private readonly Func<IProgress<double>?, IWhisperEngine>? _engineFactory;
    private IWhisperEngine? _engine;
    private readonly ILogger _logger;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _disposeCts = new();
    private volatile string _activeDevice = "cpu";
    private bool _disposed;
    private int _disposeRequested;

    public WhisperSpeechToText(AppConfig config, ILogger? logger = null, WhisperModelStore? modelStore = null)
    {
        ArgumentNullException.ThrowIfNull(config);

        _config = config.Stt;
        _logger = logger ?? NullLogger.Instance;
        _modelStore = modelStore;
        ModelName = config.Stt.Model;
        ConfiguredDevice = SpeechPaths.NormalizeDevice(config.Stt.Device);
    }

    internal WhisperSpeechToText(SttConfig config, IWhisperEngine engine, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(engine);

        _config = config;
        _engine = engine;
        _logger = logger ?? NullLogger.Instance;
        ModelName = config.Model;
        ConfiguredDevice = SpeechPaths.NormalizeDevice(config.Device);
        _activeDevice = engine.ActiveDevice;
    }

    internal WhisperSpeechToText(
        SttConfig config,
        Func<IProgress<double>?, IWhisperEngine> engineFactory,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(engineFactory);

        _config = config;
        _engineFactory = engineFactory;
        _logger = logger ?? NullLogger.Instance;
        ModelName = config.Model;
        ConfiguredDevice = SpeechPaths.NormalizeDevice(config.Device);
    }

    public string ModelName { get; }

    public string ConfiguredDevice { get; }

    public string ActiveDevice => _activeDevice;

    public bool IsReady { get; private set; }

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

            IWhisperEngine engine = EnsureEngineLocked(progress);
            WarmupCore(engine);
        }
    }

    public string Transcribe(float[] audio16kMono, string initialPrompt)
    {
        ThrowIfDisposed();
        if (audio16kMono is null || audio16kMono.Length < MinAudioSamples)
        {
            return "";
        }

        if (IsSilent(audio16kMono))
        {
            _logger.LogDebug("Skipping Whisper decode for silent audio.");
            return "";
        }

        lock (_gate)
        {
            ThrowIfDisposed();
            IWhisperEngine engine = EnsureEngineLocked();
            if (!IsReady)
            {
                WarmupCore(engine);
            }

            string prompt = initialPrompt?.Trim() ?? "";
            string result = engine.Transcribe(audio16kMono, Language, BeamSize, prompt);
            return result.Trim();
        }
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
            _engine?.Dispose();
            _engine = null;
        }

        _disposeCts.Dispose();
    }

    private string Language => _config.Language?.Trim() ?? "";

    private int BeamSize => _config.BeamSize > 1 ? _config.BeamSize : 1;

    private IWhisperEngine EnsureEngineLocked(IProgress<double>? progress = null)
    {
        if (_engine is not null)
        {
            return _engine;
        }

        ThrowIfDisposed();
        IWhisperEngine engine;
        if (_engineFactory is not null)
        {
            engine = _engineFactory(progress);
        }
        else
        {
            WhisperModelStore store = _modelStore ?? new WhisperModelStore(logger: _logger);
            engine = new WhisperNetEngine(_config, store, _logger, _disposeCts.Token, progress);
        }

        _engine = engine;
        _activeDevice = engine.ActiveDevice;
        return engine;
    }

    private void WarmupCore(IWhisperEngine engine)
    {
        _disposeCts.Token.ThrowIfCancellationRequested();
        engine.Warmup(Language, BeamSize);
        IsReady = true;
        _logger.LogDebug(
            "Whisper STT warmup complete for '{Model}' (configured {Configured}, active {Active}).",
            ModelName,
            ConfiguredDevice,
            ActiveDevice);
    }

    private static bool IsSilent(float[] samples)
    {
        double sumSquares = 0;
        float peak = 0f;
        int finiteCount = 0;
        foreach (float sample in samples)
        {
            if (!float.IsFinite(sample))
            {
                finiteCount++;
                continue;
            }

            double magnitude = Math.Abs(sample);
            if (magnitude > peak)
            {
                peak = (float)magnitude;
            }

            sumSquares += sample * sample;
            finiteCount++;
        }

        if (finiteCount == 0)
        {
            return true;
        }

        double rms = Math.Sqrt(sumSquares / finiteCount);
        return rms < SilenceRmsThreshold && peak < SilencePeakThreshold;
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}

internal sealed class WhisperNetEngine : IWhisperEngine
{
    private static readonly object RuntimeGate = new();

    private readonly WhisperFactory _factory;
    private readonly ILogger _logger;
    private readonly CancellationToken _cancellationToken;
    private bool _disposed;

    public WhisperNetEngine(
        SttConfig config,
        WhisperModelStore modelStore,
        ILogger logger,
        CancellationToken cancellationToken = default,
        IProgress<double>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(modelStore);
        ArgumentNullException.ThrowIfNull(logger);

        _logger = logger;
        _cancellationToken = cancellationToken;
        cancellationToken.ThrowIfCancellationRequested();
        bool wantCuda = CudaRuntimeBootstrap.IsCudaDevice(config.Device);

        string modelPath = modelStore.EnsureModel(config.Model, cancellationToken, progress);
        cancellationToken.ThrowIfCancellationRequested();
        _logger.LogInformation(
            "Loading Whisper model '{Model}' from {Path} (configured device: {Device}).",
            config.Model,
            modelPath,
            wantCuda ? "cuda" : "cpu");

        WhisperFactory? factory = null;
        string activeDevice = "cpu";
        if (wantCuda)
        {
            // Whisper.net only needs the CUDA 13 runtime DLLs; cuDNN 9 is
            // required solely by Kokoro's ONNX Runtime CUDA provider.
            CudaRuntimeBootstrap.Initialize(includeCudnn: false);
            try
            {
                lock (RuntimeGate)
                {
                    RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Cuda, RuntimeLibrary.Cpu];
                    RuntimeOptions.LoadedLibrary = null;
                    factory = WhisperFactory.FromPath(modelPath, new WhisperFactoryOptions
                    {
                        UseGpu = true,
                        GpuDevice = 0,
                    });
                }

                RuntimeLibrary? loaded = RuntimeOptions.LoadedLibrary;
                if (loaded == RuntimeLibrary.Cuda)
                {
                    activeDevice = "cuda";
                }
                else
                {
                    activeDevice = "cpu";
                    _logger.LogWarning(
                        "Whisper STT requested CUDA but loaded runtime '{LoadedLibrary}'; running on CPU. Check the CUDA 13 runtime DLLs ({Dlls}).",
                        loaded?.ToString() ?? "none",
                        string.Join(", ", CudaRuntimeBootstrap.RequiredCuda13Dlls));
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Whisper STT CUDA initialization failed; falling back to CPU runtime.");
                factory?.Dispose();
                factory = null;
                activeDevice = "cpu";

                lock (RuntimeGate)
                {
                    RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Cpu];
                    RuntimeOptions.LoadedLibrary = null;
                    factory = WhisperFactory.FromPath(modelPath, new WhisperFactoryOptions
                    {
                        UseGpu = false,
                        GpuDevice = 0,
                    });
                }
            }
        }
        else
        {
            lock (RuntimeGate)
            {
                RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Cpu];
                RuntimeOptions.LoadedLibrary = null;
                factory = WhisperFactory.FromPath(modelPath, new WhisperFactoryOptions
                {
                    UseGpu = false,
                    GpuDevice = 0,
                });
            }
        }

        _factory = factory;
        ActiveDevice = activeDevice;
        _logger.LogInformation(
            "Whisper STT loaded runtime '{LoadedLibrary}' for model '{Model}' (active device: {ActiveDevice}). Runtime info: {RuntimeInfo}",
            RuntimeOptions.LoadedLibrary?.ToString() ?? "none",
            config.Model,
            ActiveDevice,
            WhisperFactory.GetRuntimeInfo());
    }

    public string ActiveDevice { get; }

    public void Warmup(string language, int beamSize)
    {
        ThrowIfDisposed();
        _cancellationToken.ThrowIfCancellationRequested();
        float[] silence = new float[WhisperSpeechToText.SampleRate];
        using WhisperProcessor processor = BuildProcessor(language, beamSize, prompt: "");
        _ = Drain(processor, silence);
    }

    public string Transcribe(float[] audio16kMono, string language, int beamSize, string prompt)
    {
        ThrowIfDisposed();
        _cancellationToken.ThrowIfCancellationRequested();
        using WhisperProcessor processor = BuildProcessor(language, beamSize, prompt);
        return Drain(processor, audio16kMono);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _factory.Dispose();
    }

    private WhisperProcessor BuildProcessor(string language, int beamSize, string prompt)
    {
        WhisperProcessorBuilder builder = _factory.CreateBuilder();
        if (!string.IsNullOrWhiteSpace(language))
        {
            builder = builder.WithLanguage(language);
        }

        if (beamSize > 1)
        {
            builder = builder.WithBeamSearchSamplingStrategy(strategy => strategy.WithBeamSize(beamSize));
        }
        else
        {
            builder = builder.WithGreedySamplingStrategy();
        }

        builder = builder.WithNoContext();
        if (!string.IsNullOrWhiteSpace(prompt))
        {
            builder = builder.WithPrompt(prompt);
        }

        return builder.Build();
    }

    private static string Drain(WhisperProcessor processor, float[] samples)
    {
        var parts = new List<string>();
        IAsyncEnumerator<SegmentData> enumerator = processor.ProcessAsync(samples).GetAsyncEnumerator();
        try
        {
            while (enumerator.MoveNextAsync().AsTask().GetAwaiter().GetResult())
            {
                string text = enumerator.Current.Text?.Trim() ?? "";
                if (text.Length > 0)
                {
                    parts.Add(text);
                }
            }
        }
        finally
        {
            enumerator.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        return string.Join(' ', parts).Trim();
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}
