using Backseat.Core.Audio;
using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Backseat.Speech.Supertonic;

/// <summary>
/// Injectable seam over the 4 Supertonic 3 ONNX graphs. Production uses
/// <see cref="OnnxSupertonicSessionRunner"/>; unit tests inject a deterministic
/// fake with zero model files or network calls.
/// </summary>
public interface ISupertonicSessionRunner : IDisposable
{
    bool IsReady { get; }

    void Load(SupertonicModelPaths paths);

    float PredictDuration(
        long[] textIds,
        float[] textMask,
        SupertonicVoiceStyle style,
        CancellationToken ct);

    float[] EncodeText(
        long[] textIds,
        float[] textMask,
        SupertonicVoiceStyle style,
        CancellationToken ct);

    float[] EstimateVector(
        float[] noisyLatent,
        int latentLen,
        float[] textEmb,
        int textLen,
        float[] textMask,
        float[] latentMask,
        SupertonicVoiceStyle style,
        int currentStep,
        int totalStep,
        CancellationToken ct);

    float[] DecodeVocoder(float[] latent, int latentLen, CancellationToken ct);
}

/// <summary>
/// Pure .NET 10 Supertonic 3 streaming engine. Runs the 4-graph ONNX CPU
/// pipeline (duration_predictor, text_encoder, vector_estimator, vocoder)
/// with a hard 4-thread CPU cap, zero GPU VRAM, sentence-chunk streaming at
/// 44.1 kHz mono float32, native speed scaling, seedable Box-Muller Gaussian
/// latent noise, per-step cancellation checks, and a finite + [-1, 1] sample
/// safety clamp.
/// </summary>
public sealed class SupertonicTextToSpeech : IStreamingTextToSpeech, IDisposable
{
    public const int SampleRate = 44100;
    public const int BaseChunkSize = 512;
    public const int ChunkCompressFactor = 6;
    public const int SamplesPerLatentFrame = BaseChunkSize * ChunkCompressFactor;
    public const int LatentDimension = 24;
    public const int LatentChannels = LatentDimension * ChunkCompressFactor;
    public const int TextEncoderHiddenSize = 256;

    public const double MinSpeed = 0.5;
    public const double MaxSpeed = 2.0;

    public const int DefaultTotalSteps = TtsEngineCatalog.DefaultSupertonicSteps;
    public const int MinTotalSteps = TtsEngineCatalog.MinSupertonicSteps;
    public const int MaxTotalSteps = TtsEngineCatalog.MaxSupertonicSteps;
    public const string DefaultLanguage = TtsEngineCatalog.DefaultSupertonicLanguage;

    public const int MaxChunkLength = SupertonicTextProcessor.DefaultMaxChunkLength;
    public const int CjkMaxChunkLength = SupertonicTextProcessor.CjkMaxChunkLength;

    public const float MinDurationSeconds = 0.1f;
    public const float MaxDurationSeconds = 30.0f;
    public const double ChunkSilenceSeconds = 0.3;
    public const int ChunkSilenceSamples = 13_230;

    public const string WarmupText = "Ready.";

    private readonly AppConfig _config;
    private readonly ISupertonicModelManager _modelManager;
    private readonly ILogger _logger;
    private readonly SupertonicVoiceStyleLoader _voiceStyleLoader;
    private readonly Random _random;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _disposeCts = new();
    private ISupertonicSessionRunner? _runner;
    private SupertonicTextProcessor? _textProcessor;
    private SupertonicVoiceStyle? _activeStyle;
    private string? _activeVoiceId;
    private bool _resourcesLoaded;
    private bool _runnerLoaded;
    private bool _disposed;
    private int _disposeRequested;

    public SupertonicTextToSpeech(
        AppConfig config,
        ISupertonicModelManager? modelManager = null,
        ILogger? logger = null,
        ISupertonicSessionRunner? sessionRunner = null,
        SupertonicVoiceStyleLoader? voiceStyleLoader = null,
        SupertonicTextProcessor? textProcessor = null,
        Func<Random>? randomFactory = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
        _modelManager = modelManager ?? new SupertonicModelStore();
        _logger = logger ?? NullLogger.Instance;
        _voiceStyleLoader = voiceStyleLoader ?? new SupertonicVoiceStyleLoader(_modelManager);
        _runner = sessionRunner;
        _textProcessor = textProcessor;
        _random = (randomFactory ?? (() => new Random()))();
    }

    public string Voice => TtsEngineCatalog.NormalizeSupertonicVoice(_config.Tts.SupertonicVoice);

    public string Language => TtsEngineCatalog.NormalizeSupertonicLanguage(_config.Tts.SupertonicLanguage);

    public int TotalSteps => TtsEngineCatalog.NormalizeSupertonicSteps(_config.Tts.SupertonicSteps);

    public string ConfiguredDevice => "cpu";

    public string ActiveDevice => "cpu";

    public bool IsReady { get; private set; }

    public string ActiveVoiceId => _activeVoiceId ?? string.Empty;

    public IReadOnlyList<VoiceOption> ListVoices() => SupertonicVoiceCatalog.Options;

    /// <summary>Clamps a requested speed into the supported 0.5..2.0 range.</summary>
    public static float ClampSpeed(double speed)
    {
        float value = (float)speed;
        if (float.IsNaN(value))
        {
            value = 1.0f;
        }

        return Math.Clamp(value, (float)MinSpeed, (float)MaxSpeed);
    }

    /// <summary>
    /// Scales the duration predictor output by speed and clamps it to the
    /// 0.1..30.0 second single-chunk safety range (non-finite or non-positive
    /// predictions fall back to 0.1 s).
    /// </summary>
    public static float ScaleDuration(float rawDurationSeconds, double speed)
    {
        if (float.IsNaN(rawDurationSeconds) || rawDurationSeconds <= 0.0f)
        {
            return MinDurationSeconds;
        }

        double scaled = rawDurationSeconds / ClampSpeed(speed);
        if (!double.IsFinite(scaled))
        {
            return MaxDurationSeconds;
        }

        return (float)Math.Clamp(scaled, MinDurationSeconds, MaxDurationSeconds);
    }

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

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
            CancellationToken token = linked.Token;
            RunSynthesisLocked(WarmupText, Voice, _config.Tts.Speed, onChunk: null, progress, token);
            IsReady = true;
            _logger.LogDebug(
                "Supertonic 3 warmup complete (device cpu, voice {Voice}, steps {Steps}).",
                Voice,
                TotalSteps);
        }
    }

    public SpeechPcm Synthesize(string text) =>
        SynthesizeWith(text, Voice, _config.Tts.Speed);

    public SpeechPcm SynthesizeWith(string text, string voice, double speed)
    {
        ThrowIfDisposed();
        lock (_gate)
        {
            ThrowIfDisposed();
            _disposeCts.Token.ThrowIfCancellationRequested();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
            CancellationToken token = linked.Token;
            token.ThrowIfCancellationRequested();
            var samples = new List<float>();
            bool firstChunk = true;
            RunSynthesisLocked(
                text,
                voice,
                speed,
                chunk =>
                {
                    if (chunk.Samples.Length == 0)
                    {
                        return;
                    }

                    if (!firstChunk)
                    {
                        for (int index = 0; index < ChunkSilenceSamples; index++)
                        {
                            samples.Add(0.0f);
                        }
                    }

                    firstChunk = false;
                    samples.AddRange(chunk.Samples);
                },
                progress: null,
                token);
            return new SpeechPcm(samples.ToArray(), SampleRate);
        }
    }

    public void SynthesizeStream(
        string text,
        string voice,
        double speed,
        Action<SpeechPcm> onChunk,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(onChunk);
        ThrowIfDisposed();
        lock (_gate)
        {
            ThrowIfDisposed();
            _disposeCts.Token.ThrowIfCancellationRequested();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _disposeCts.Token);
            CancellationToken token = linked.Token;
            token.ThrowIfCancellationRequested();
            RunSynthesisLocked(text, voice, speed, onChunk, progress: null, token);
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
            _runner?.Dispose();
            _runner = null;
            _activeStyle = null;
            _activeVoiceId = null;
        }

        _disposeCts.Dispose();
    }

    private void RunSynthesisLocked(
        string? text,
        string voice,
        double speed,
        Action<SpeechPcm>? onChunk,
        IProgress<double>? progress,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string cleaned = SpeechTextCleaner.CleanForSpeech(text);
        if (!SpeechTextCleaner.IsSpeakable(cleaned))
        {
            return;
        }

        string language = Language;
        SupertonicTextProcessor processor = EnsureResourcesLocked(progress, token);
        IReadOnlyList<SupertonicTextChunk> chunks = processor.PrepareChunksFromCleaned(cleaned, language);
        if (chunks.Count == 0)
        {
            return;
        }

        SupertonicVoiceStyle style = EnsureVoiceStyleLocked(voice, progress, token);
        ISupertonicSessionRunner runner = _runner!;
        int totalSteps = TotalSteps;
        float clampedSpeed = ClampSpeed(speed);
        foreach (SupertonicTextChunk chunk in chunks)
        {
            token.ThrowIfCancellationRequested();
            float[] wav = SynthesizeChunkLocked(runner, style, chunk, totalSteps, clampedSpeed, token);
            if (wav.Length == 0)
            {
                continue;
            }

            onChunk?.Invoke(new SpeechPcm(wav, SampleRate));
        }
    }

    private SupertonicTextProcessor EnsureResourcesLocked(
        IProgress<double>? progress,
        CancellationToken token)
    {
        if (_resourcesLoaded && _runner is not null && _textProcessor is not null)
        {
            return _textProcessor;
        }

        token.ThrowIfCancellationRequested();
        TtsEngineDownloadStatus status = _modelManager
            .EnsureCoreModelsAsync(progress, token)
            .GetAwaiter()
            .GetResult();
        if (status.State == TtsEngineDownloadState.Error)
        {
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(status.ErrorMessage)
                    ? "Supertonic 3 models are not available."
                    : $"Supertonic 3 models are not available: {status.ErrorMessage}");
        }

        token.ThrowIfCancellationRequested();
        SupertonicModelPaths paths = BuildModelPaths();
        _textProcessor ??= SupertonicTextProcessor.LoadFromFile(paths.UnicodeIndexerPath);
        _runner ??= new OnnxSupertonicSessionRunner(_logger);
        if (!_runnerLoaded)
        {
            _runner.Load(paths);
            _runnerLoaded = true;
        }

        _resourcesLoaded = true;
        return _textProcessor;
    }

    private SupertonicVoiceStyle EnsureVoiceStyleLocked(
        string voice,
        IProgress<double>? progress,
        CancellationToken token)
    {
        string normalized = SupertonicVoiceCatalog.NormalizeVoiceId(voice);
        if (_activeStyle is not null
            && string.Equals(_activeStyle.VoiceId, normalized, StringComparison.Ordinal))
        {
            return _activeStyle;
        }

        token.ThrowIfCancellationRequested();
        SupertonicVoiceStyle style = _voiceStyleLoader
            .EnsureAndLoadAsync(normalized, progress, token)
            .GetAwaiter()
            .GetResult();
        _activeStyle = style;
        _activeVoiceId = normalized;
        return style;
    }

    private float[] SynthesizeChunkLocked(
        ISupertonicSessionRunner runner,
        SupertonicVoiceStyle style,
        SupertonicTextChunk chunk,
        int totalSteps,
        float speed,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        long[] textIds = chunk.TextIds;
        float[] textMask = chunk.TextMask;
        int textLen = textIds.Length;

        float rawDuration = runner.PredictDuration(textIds, textMask, style, token);
        float durationSeconds = ScaleDuration(rawDuration, speed);
        long wavSamples = (long)(durationSeconds * SampleRate);
        int latentLen = (int)((wavSamples + SamplesPerLatentFrame - 1) / SamplesPerLatentFrame);
        if (latentLen <= 0)
        {
            latentLen = 1;
        }

        float[] textEmb = runner.EncodeText(textIds, textMask, style, token)
            ?? throw new InvalidDataException("Supertonic text encoder returned a null embedding.");
        token.ThrowIfCancellationRequested();

        float[] latentMask = new float[latentLen];
        Array.Fill(latentMask, 1.0f);
        float[] noisyLatent = SampleNoisyLatent(latentLen, latentMask, token);

        for (int step = 0; step < totalSteps; step++)
        {
            token.ThrowIfCancellationRequested();
            float[] denoised = runner.EstimateVector(
                noisyLatent,
                latentLen,
                textEmb,
                textLen,
                textMask,
                latentMask,
                style,
                step,
                totalSteps,
                token)
                ?? throw new InvalidDataException("Supertonic vector estimator returned a null latent.");
            if (denoised.Length != noisyLatent.Length)
            {
                throw new InvalidDataException(
                    $"Supertonic vector estimator returned {denoised.Length} values; expected {noisyLatent.Length}.");
            }

            if (!ReferenceEquals(denoised, noisyLatent))
            {
                denoised.AsSpan().CopyTo(noisyLatent);
            }
        }

        token.ThrowIfCancellationRequested();
        float[] rawWav = runner.DecodeVocoder(noisyLatent, latentLen, token)
            ?? throw new InvalidDataException("Supertonic vocoder returned a null waveform.");
        int keep = Math.Clamp((int)(durationSeconds * SampleRate), 0, rawWav.Length);
        float[] trimmed = new float[keep];
        for (int index = 0; index < keep; index++)
        {
            float sample = rawWav[index];
            trimmed[index] = float.IsFinite(sample) ? Math.Clamp(sample, -1.0f, 1.0f) : 0.0f;
        }

        return trimmed;
    }

    private float[] SampleNoisyLatent(int latentLen, float[] latentMask, CancellationToken token)
    {
        float[] noisyLatent = new float[LatentChannels * latentLen];
        for (int channel = 0; channel < LatentChannels; channel++)
        {
            int rowOffset = channel * latentLen;
            for (int t = 0; t < latentLen; t++)
            {
                if ((t & 31) == 0)
                {
                    token.ThrowIfCancellationRequested();
                }

                double u1 = Math.Max(1e-7, 1.0 - _random.NextDouble());
                double u2 = 1.0 - _random.NextDouble();
                double radius = Math.Sqrt(-2.0 * Math.Log(u1));
                double angle = 2.0 * Math.PI * u2;
                float value = (float)(radius * Math.Cos(angle));
                noisyLatent[rowOffset + t] = value * latentMask[t];
            }
        }

        return noisyLatent;
    }

    private SupertonicModelPaths BuildModelPaths()
    {
        string directory = _modelManager is SupertonicModelStore store
            ? store.ModelDirectory
            : SpeechPaths.SupertonicModelsDirectory;
        return SupertonicModelPaths.ForDirectory(directory);
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}

/// <summary>
/// Production ONNX Runtime implementation of the 4-graph Supertonic 3
/// pipeline. Runs strictly on the CPU execution provider with IntraOpNumThreads
/// capped at 4, InterOpNumThreads fixed at 1, and sequential execution mode so
/// fullscreen games keep smooth frame pacing.
/// </summary>
public sealed class OnnxSupertonicSessionRunner : ISupertonicSessionRunner
{
    private const int LatentChannels = SupertonicTextToSpeech.LatentChannels;
    private const int TextEncoderHiddenSize = SupertonicTextToSpeech.TextEncoderHiddenSize;

    private readonly ILogger _logger;
    private InferenceSession? _durationPredictor;
    private InferenceSession? _textEncoder;
    private InferenceSession? _vectorEstimator;
    private InferenceSession? _vocoder;
    private int _disposed;

    public OnnxSupertonicSessionRunner(ILogger? logger = null)
    {
        _logger = logger ?? NullLogger.Instance;
    }

    public bool IsReady =>
        _durationPredictor is not null
        && _textEncoder is not null
        && _vectorEstimator is not null
        && _vocoder is not null;

    internal static SessionOptions CreateCpuSessionOptions()
    {
        var options = new SessionOptions
        {
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
            IntraOpNumThreads = Math.Clamp(Math.Min(Environment.ProcessorCount, 4), 1, 4),
            InterOpNumThreads = 1,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
        };
        try
        {
            options.AppendExecutionProvider_CPU(1);
            return options;
        }
        catch
        {
            options.Dispose();
            throw;
        }
    }

    public void Load(SupertonicModelPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        if (IsReady)
        {
            return;
        }

        EnsureFileExists(paths.DurationPredictorPath);
        EnsureFileExists(paths.TextEncoderPath);
        EnsureFileExists(paths.VectorEstimatorPath);
        EnsureFileExists(paths.VocoderPath);

        SessionOptions options = CreateCpuSessionOptions();
        InferenceSession? durationPredictor = null;
        InferenceSession? textEncoder = null;
        InferenceSession? vectorEstimator = null;
        InferenceSession? vocoder = null;
        try
        {
            durationPredictor = new InferenceSession(paths.DurationPredictorPath, options);
            textEncoder = new InferenceSession(paths.TextEncoderPath, options);
            vectorEstimator = new InferenceSession(paths.VectorEstimatorPath, options);
            vocoder = new InferenceSession(paths.VocoderPath, options);
        }
        catch
        {
            durationPredictor?.Dispose();
            textEncoder?.Dispose();
            vectorEstimator?.Dispose();
            vocoder?.Dispose();
            throw;
        }
        finally
        {
            options.Dispose();
        }

        _durationPredictor = durationPredictor;
        _textEncoder = textEncoder;
        _vectorEstimator = vectorEstimator;
        _vocoder = vocoder;
        _logger.LogInformation(
            "Supertonic 3 ONNX sessions loaded on CPU (intra threads {Intra}, inter threads 1).",
            Math.Clamp(Math.Min(Environment.ProcessorCount, 4), 1, 4));
    }

    public float PredictDuration(
        long[] textIds,
        float[] textMask,
        SupertonicVoiceStyle style,
        CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        ArgumentNullException.ThrowIfNull(textIds);
        ArgumentNullException.ThrowIfNull(textMask);
        ArgumentNullException.ThrowIfNull(style);
        ct.ThrowIfCancellationRequested();
        if (!IsReady)
        {
            throw new InvalidOperationException("Supertonic 3 ONNX sessions are not loaded.");
        }

        int textLen = textIds.Length;
        EnsureConsistentLength(textMask, textLen, nameof(textMask));
        if (textLen == 0)
        {
            return 0.0f;
        }

        var inputs = new List<NamedOnnxValue>(3)
        {
            NamedOnnxValue.CreateFromTensor(
                "text_ids",
                new DenseTensor<long>(textIds, new[] { 1, textLen })),
            NamedOnnxValue.CreateFromTensor(
                "style_dp",
                new DenseTensor<float>(style.Dp, SupertonicVoiceStyle.DpShape)),
            NamedOnnxValue.CreateFromTensor(
                "text_mask",
                new DenseTensor<float>(textMask, new[] { 1, 1, textLen })),
        };

        using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results =
            _durationPredictor!.Run(inputs);
        float[] duration = ReadFloatOutput(
            FindResult(results, "duration"),
            expectedLength: 1,
            "duration");
        return duration[0];
    }

    public float[] EncodeText(
        long[] textIds,
        float[] textMask,
        SupertonicVoiceStyle style,
        CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        ArgumentNullException.ThrowIfNull(textIds);
        ArgumentNullException.ThrowIfNull(textMask);
        ArgumentNullException.ThrowIfNull(style);
        ct.ThrowIfCancellationRequested();
        if (!IsReady)
        {
            throw new InvalidOperationException("Supertonic 3 ONNX sessions are not loaded.");
        }

        int textLen = textIds.Length;
        EnsureConsistentLength(textMask, textLen, nameof(textMask));
        var inputs = new List<NamedOnnxValue>(3)
        {
            NamedOnnxValue.CreateFromTensor(
                "text_ids",
                new DenseTensor<long>(textIds, new[] { 1, textLen })),
            NamedOnnxValue.CreateFromTensor(
                "style_ttl",
                new DenseTensor<float>(style.Ttl, SupertonicVoiceStyle.TtlShape)),
            NamedOnnxValue.CreateFromTensor(
                "text_mask",
                new DenseTensor<float>(textMask, new[] { 1, 1, textLen })),
        };

        using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results =
            _textEncoder!.Run(inputs);
        return ReadFloatOutput(
            FindResult(results, "text_emb"),
            expectedLength: checked(TextEncoderHiddenSize * textLen),
            "text_emb");
    }

    public float[] EstimateVector(
        float[] noisyLatent,
        int latentLen,
        float[] textEmb,
        int textLen,
        float[] textMask,
        float[] latentMask,
        SupertonicVoiceStyle style,
        int currentStep,
        int totalStep,
        CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        ArgumentNullException.ThrowIfNull(noisyLatent);
        ArgumentNullException.ThrowIfNull(textEmb);
        ArgumentNullException.ThrowIfNull(textMask);
        ArgumentNullException.ThrowIfNull(latentMask);
        ArgumentNullException.ThrowIfNull(style);
        ct.ThrowIfCancellationRequested();
        if (!IsReady)
        {
            throw new InvalidOperationException("Supertonic 3 ONNX sessions are not loaded.");
        }

        if (latentLen <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(latentLen));
        }

        if (textLen <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(textLen));
        }

        EnsureConsistentLength(noisyLatent, checked(LatentChannels * latentLen), nameof(noisyLatent));
        EnsureConsistentLength(latentMask, latentLen, nameof(latentMask));
        EnsureConsistentLength(textEmb, checked(TextEncoderHiddenSize * textLen), nameof(textEmb));
        EnsureConsistentLength(textMask, textLen, nameof(textMask));

        var inputs = new List<NamedOnnxValue>(7)
        {
            NamedOnnxValue.CreateFromTensor(
                "noisy_latent",
                new DenseTensor<float>(noisyLatent, new[] { 1, LatentChannels, latentLen })),
            NamedOnnxValue.CreateFromTensor(
                "text_emb",
                new DenseTensor<float>(textEmb, new[] { 1, TextEncoderHiddenSize, textLen })),
            NamedOnnxValue.CreateFromTensor(
                "style_ttl",
                new DenseTensor<float>(style.Ttl, SupertonicVoiceStyle.TtlShape)),
            NamedOnnxValue.CreateFromTensor(
                "text_mask",
                new DenseTensor<float>(textMask, new[] { 1, 1, textLen })),
            NamedOnnxValue.CreateFromTensor(
                "latent_mask",
                new DenseTensor<float>(latentMask, new[] { 1, 1, latentLen })),
            NamedOnnxValue.CreateFromTensor(
                "total_step",
                new DenseTensor<float>(new[] { (float)totalStep }, new[] { 1 })),
            NamedOnnxValue.CreateFromTensor(
                "current_step",
                new DenseTensor<float>(new[] { (float)currentStep }, new[] { 1 })),
        };

        using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results =
            _vectorEstimator!.Run(inputs);
        return ReadFloatOutput(
            FindResult(results, "denoised_latent"),
            expectedLength: checked(LatentChannels * latentLen),
            "denoised_latent");
    }

    public float[] DecodeVocoder(float[] latent, int latentLen, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        ArgumentNullException.ThrowIfNull(latent);
        ct.ThrowIfCancellationRequested();
        if (!IsReady)
        {
            throw new InvalidOperationException("Supertonic 3 ONNX sessions are not loaded.");
        }

        if (latentLen <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(latentLen));
        }

        EnsureConsistentLength(latent, checked(LatentChannels * latentLen), nameof(latent));
        var inputs = new List<NamedOnnxValue>(1)
        {
            NamedOnnxValue.CreateFromTensor(
                "latent",
                new DenseTensor<float>(latent, new[] { 1, LatentChannels, latentLen })),
        };

        using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results =
            _vocoder!.Run(inputs);
        return ReadFloatOutput(
            FindResult(results, "wav_tts"),
            expectedLength: null,
            "wav_tts");
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _durationPredictor?.Dispose();
        _textEncoder?.Dispose();
        _vectorEstimator?.Dispose();
        _vocoder?.Dispose();
        _durationPredictor = null;
        _textEncoder = null;
        _vectorEstimator = null;
        _vocoder = null;
    }

    private static void EnsureFileExists(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Supertonic 3 model file was not found at {path}.", path);
        }
    }

    private static void EnsureConsistentLength(float[] values, int expectedLength, string parameterName)
    {
        if (values.Length != expectedLength)
        {
            throw new ArgumentException(
                $"Expected {expectedLength} values but got {values.Length}.",
                parameterName);
        }
    }

    private static DisposableNamedOnnxValue FindResult(
        IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results,
        string preferredName)
    {
        if (results.Count == 0)
        {
            throw new InvalidDataException("Supertonic 3 ONNX session returned no outputs.");
        }

        foreach (DisposableNamedOnnxValue result in results)
        {
            if (string.Equals(result.Name, preferredName, StringComparison.Ordinal))
            {
                return result;
            }
        }

        return results[0];
    }

    private static float[] ReadFloatOutput(
        DisposableNamedOnnxValue value,
        int? expectedLength,
        string label)
    {
        Tensor<float> tensor = value.AsTensor<float>();
        int length = checked((int)tensor.Length);
        if (expectedLength is int expected && length != expected)
        {
            throw new InvalidDataException(
                $"Supertonic 3 output '{label}' had {length} values; expected {expected}.");
        }

        float[] result = new float[length];
        if (length == 0)
        {
            return result;
        }

        if (tensor is DenseTensor<float> dense)
        {
            dense.Buffer.Span[..length].CopyTo(result);
            return result;
        }

        for (int index = 0; index < length; index++)
        {
            result[index] = tensor.GetValue(index);
        }

        return result;
    }
}
