using System.Diagnostics;
using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Backseat.Speech.PocketTts;

/// <summary>Exact file paths for the 4-graph Pocket TTS ONNX bundle.</summary>
public sealed record PocketTtsModelPaths(
    string ModelDirectory,
    string BundleJsonPath,
    string TokenizerModelPath,
    string TextConditionerPath,
    string FlowLmMainPath,
    string FlowLmFlowPath,
    string MimiDecoderPath)
{
    public static PocketTtsModelPaths Create(string modelDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelDirectory);
        string full = Path.GetFullPath(modelDirectory);
        return new PocketTtsModelPaths(
            full,
            Path.Combine(full, "bundle.json"),
            Path.Combine(full, "tokenizer.model"),
            Path.Combine(full, "text_conditioner.onnx"),
            Path.Combine(full, "flow_lm_main_int8.onnx"),
            Path.Combine(full, "flow_lm_flow_int8.onnx"),
            Path.Combine(full, "mimi_decoder_int8.onnx"));
    }
}

/// <summary>Result of one autoregressive Flow LM frame step.</summary>
public sealed record PocketTtsFrameOutput(
    float[] Conditioning,
    float EosLogit,
    float[] Latent);

/// <summary>
/// Injectable seam over the 4 ONNX graphs and reusable KV state. Production
/// code uses <see cref="OnnxPocketTtsSessionRunner"/>; unit tests can provide a
/// deterministic fake with no model files or network calls.
/// </summary>
public interface IPocketTtsSessionRunner : IDisposable
{
    bool IsReady { get; }

    string ActiveVoice { get; }

    void Load(PocketTtsModelPaths paths);

    void SetVoiceState(PocketVoiceState voiceState);

    void BeginTextChunk(IReadOnlyList<int> tokenIds, CancellationToken cancellationToken);

    PocketTtsFrameOutput StepFrame(ReadOnlyMemory<float> sequence, CancellationToken cancellationToken);

    float[] DecodeLatents(IReadOnlyList<float[]> latents, CancellationToken cancellationToken);
}

/// <summary>
/// Pure .NET 10 Pocket TTS streaming engine. Runs the 4-graph ONNX CPU
/// pipeline (text_conditioner, flow_lm_main, flow_lm_flow, mimi_decoder) with a
/// hard CPU thread cap, zero CUDA calls, reusable scratch KV state, BOS NaN
/// frame, EOS stopping, max-frame guard, adaptive first-chunk streaming, and
/// prompt cancellation.
/// </summary>
public sealed class PocketTextToSpeech : IStreamingTextToSpeech, IDisposable
{
    public const int SampleRate = 24000;
    public const int SamplesPerFrame = 1920;
    public const double FramesPerSecond = 12.5;
    public const int LatentDimension = 32;
    public const int ConditioningDimension = 1024;
    public const int MaxTokensPerChunk = PocketTtsTokenizer.DefaultMaxTokensPerChunk;
    public const int MaxAudioFrames = 375;
    public const float EosThreshold = -4.0f;
    public const float Temperature = 0.7f;
    public const int LsdSteps = 1;
    public const string WarmupText = "Ready.";
    public const int FirstChunkFrames = 2;
    public const int LowHeadroomFrames = 3;
    public const int MaxBatchFrames = 12;
    public const double MinPlaybackHeadroomSeconds = 0.20;

    private readonly AppConfig _config;
    private readonly IPocketTtsModelManager _modelManager;
    private readonly ILogger _logger;
    private readonly PocketVoiceStateLoader _voiceStateLoader;
    private readonly Func<double> _clockSeconds;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _disposeCts = new();
    private IPocketTtsSessionRunner? _runner;
    private PocketTtsTokenizer? _tokenizer;
    private bool _resourcesLoaded;
    private bool _runnerLoaded;
    private string? _activeVoiceId;
    private PocketVoiceState? _activeVoiceState;
    private bool _disposed;
    private int _disposeRequested;

    public PocketTextToSpeech(
        AppConfig config,
        IPocketTtsModelManager? modelManager = null,
        ILogger? logger = null,
        IPocketTtsSessionRunner? sessionRunner = null,
        PocketTtsTokenizer? tokenizer = null)
        : this(
            config,
            modelManager,
            logger,
            sessionRunner,
            tokenizer,
            voiceStateLoader: null,
            clockSeconds: null)
    {
    }

    internal PocketTextToSpeech(
        AppConfig config,
        IPocketTtsModelManager? modelManager,
        ILogger? logger,
        IPocketTtsSessionRunner? sessionRunner,
        PocketTtsTokenizer? tokenizer,
        PocketVoiceStateLoader? voiceStateLoader,
        Func<double>? clockSeconds)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
        _modelManager = modelManager ?? new PocketTtsModelStore();
        _logger = logger ?? NullLogger.Instance;
        _voiceStateLoader = voiceStateLoader ?? new PocketVoiceStateLoader(_modelManager);
        _runner = sessionRunner;
        _tokenizer = tokenizer;
        _clockSeconds = clockSeconds ?? DefaultClockSeconds;
    }

    public string Voice => TtsEngineCatalog.NormalizePocketVoice(_config.Tts.PocketVoice);

    public string ConfiguredDevice => "cpu";

    public string ActiveDevice => "cpu";

    public bool IsReady { get; private set; }

    public string ActiveVoiceId => _activeVoiceId ?? string.Empty;

    public IReadOnlyList<VoiceOption> ListVoices() => PocketVoiceCatalog.Options;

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
            RunSynthesisLocked(WarmupText, Voice, onChunk: null, progress, token);
            IsReady = true;
            _logger.LogDebug(
                "Pocket TTS warmup complete (device cpu, voice {Voice}).",
                Voice);
        }
    }

    public SpeechPcm Synthesize(string text) =>
        SynthesizeWith(text, Voice, _config.Tts.Speed);

    public SpeechPcm SynthesizeWith(string text, string voice, double speed)
    {
        ThrowIfDisposed();
        var samples = new List<float>();
        SynthesizeStream(
            text,
            voice,
            speed,
            chunk =>
            {
                if (chunk.Samples.Length > 0)
                {
                    samples.AddRange(chunk.Samples);
                }
            },
            CancellationToken.None);
        return new SpeechPcm(samples.ToArray(), SampleRate);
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
            RunSynthesisLocked(text, voice, onChunk, progress: null, token);
        }
    }

    /// <summary>
    /// Frame safety cap for one text chunk:
    /// Min(375, ceil((tokenCount / 3 + 2) * 12.5)).
    /// </summary>
    public static int ComputeFrameLimit(int tokenCount)
    {
        if (tokenCount <= 0)
        {
            return 0;
        }

        double frames = Math.Ceiling((tokenCount / 3.0 + 2.0) * FramesPerSecond);
        return Math.Min(MaxAudioFrames, (int)frames);
    }

    /// <summary>Frames to keep generating after the first EOS logit above -4.0.</summary>
    public static int ComputeFramesAfterEos(int wordCount) =>
        (wordCount <= 4 ? 3 : 1) + 2;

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
            _tokenizer = null;
            _activeVoiceState = null;
            _activeVoiceId = null;
        }

        _disposeCts.Dispose();
    }

    private void RunSynthesisLocked(
        string? text,
        string voice,
        Action<SpeechPcm>? onChunk,
        IProgress<double>? progress,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string prepared = PocketTtsTokenizer.PreparePromptText(text);
        if (prepared.Length == 0)
        {
            return;
        }

        EnsureResourcesLocked(progress, token);
        PocketTtsTokenizer tokenizer = _tokenizer!;
        IReadOnlyList<PocketTtsTextChunk> chunks = tokenizer.PrepareChunks(text);
        if (chunks.Count == 0)
        {
            return;
        }

        EnsureVoiceStateLocked(voice, progress, token);
        IPocketTtsSessionRunner runner = _runner!;
        foreach (PocketTtsTextChunk chunk in chunks)
        {
            token.ThrowIfCancellationRequested();
            RunChunkLocked(runner, chunk, onChunk, token);
        }
    }

    private void EnsureResourcesLocked(IProgress<double>? progress, CancellationToken token)
    {
        if (_resourcesLoaded && _tokenizer is not null && _runner is not null)
        {
            return;
        }

        token.ThrowIfCancellationRequested();
        PocketTtsModelStatus status = _modelManager
            .EnsureCoreModelsAsync(progress, token)
            .GetAwaiter()
            .GetResult();
        if (status.State == PocketTtsDownloadState.Error)
        {
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(status.ErrorMessage)
                    ? "Pocket TTS models are not available."
                    : $"Pocket TTS models are not available: {status.ErrorMessage}");
        }

        token.ThrowIfCancellationRequested();
        PocketTtsModelPaths paths = BuildModelPaths();
        _tokenizer ??= new PocketTtsTokenizer(paths.TokenizerModelPath);
        _runner ??= new OnnxPocketTtsSessionRunner(_logger);
        if (!_runnerLoaded)
        {
            _runner.Load(paths);
            _runnerLoaded = true;
        }

        _resourcesLoaded = true;
    }

    private void EnsureVoiceStateLocked(
        string voice,
        IProgress<double>? progress,
        CancellationToken token)
    {
        string normalized = TtsEngineCatalog.NormalizePocketVoice(voice);
        if (_activeVoiceState is not null
            && string.Equals(_activeVoiceState.VoiceId, normalized, StringComparison.Ordinal))
        {
            return;
        }

        token.ThrowIfCancellationRequested();
        PocketVoiceState state = _voiceStateLoader
            .EnsureAndLoadAsync(normalized, progress, token)
            .GetAwaiter()
            .GetResult();
        IPocketTtsSessionRunner runner = _runner
            ?? throw new InvalidOperationException("Pocket TTS session runner is not loaded.");
        runner.SetVoiceState(state);
        _activeVoiceState = state;
        _activeVoiceId = normalized;
    }

    private PocketTtsModelPaths BuildModelPaths()
    {
        string directory = _modelManager is PocketTtsModelStore store
            ? store.ModelDirectory
            : SpeechPaths.PocketTtsModelsDirectory;
        return PocketTtsModelPaths.Create(directory);
    }

    private void RunChunkLocked(
        IPocketTtsSessionRunner runner,
        PocketTtsTextChunk chunk,
        Action<SpeechPcm>? onChunk,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        runner.BeginTextChunk(chunk.TokenIds, token);

        int frameLimit = ComputeFrameLimit(chunk.TokenCount);
        int framesAfterEos = ComputeFramesAfterEos(chunk.WordCount);
        var pending = new List<float[]>(MaxBatchFrames);
        int? eosStep = null;
        float[]? previousLatent = null;
        bool firstChunkEmitted = false;
        double emittedSeconds = 0.0;
        double firstEmitClock = 0.0;

        for (int step = 0; step < frameLimit; step++)
        {
            token.ThrowIfCancellationRequested();
            ReadOnlyMemory<float> sequence = step == 0
                ? CreateBosFrame()
                : previousLatent!;
            PocketTtsFrameOutput output = runner.StepFrame(sequence, token);
            float[] latent = output.Latent
                ?? throw new InvalidOperationException("Pocket TTS frame runner returned a null latent.");
            if (latent.Length != LatentDimension)
            {
                throw new InvalidOperationException(
                    $"Pocket TTS latent must have {LatentDimension} values, got {latent.Length}.");
            }

            previousLatent = latent;
            pending.Add(latent);
            if (!eosStep.HasValue && output.EosLogit > EosThreshold)
            {
                eosStep = step;
            }

            bool eosReached = eosStep.HasValue && step >= eosStep.Value + framesAfterEos;
            bool lastFrame = eosReached || step == frameLimit - 1;
            int flushCount = ChooseFlushCount(
                pending.Count,
                firstChunkEmitted,
                lastFrame,
                emittedSeconds,
                firstEmitClock);

            if (flushCount > 0)
            {
                token.ThrowIfCancellationRequested();
                float[] audio = runner.DecodeLatents(
                    pending.GetRange(0, flushCount),
                    token);
                pending.RemoveRange(0, flushCount);
                if (audio.Length > 0)
                {
                    if (!firstChunkEmitted)
                    {
                        firstChunkEmitted = true;
                        firstEmitClock = _clockSeconds();
                    }

                    emittedSeconds += audio.Length / (double)SampleRate;
                    onChunk?.Invoke(new SpeechPcm(audio, SampleRate));
                }
            }

            if (lastFrame)
            {
                break;
            }
        }

        if (pending.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            float[] audio = runner.DecodeLatents(pending, token);
            pending.Clear();
            if (audio.Length > 0)
            {
                onChunk?.Invoke(new SpeechPcm(audio, SampleRate));
            }
        }
    }

    private int ChooseFlushCount(
        int pendingCount,
        bool firstChunkEmitted,
        bool lastFrame,
        double emittedSeconds,
        double firstEmitClock)
    {
        if (!firstChunkEmitted)
        {
            if (pendingCount >= FirstChunkFrames)
            {
                return FirstChunkFrames;
            }

            return lastFrame ? pendingCount : 0;
        }

        if (lastFrame)
        {
            return pendingCount;
        }

        double elapsedPlaybackSeconds = Math.Max(0.0, _clockSeconds() - firstEmitClock);
        double headroom = emittedSeconds - elapsedPlaybackSeconds;
        if (headroom < MinPlaybackHeadroomSeconds && pendingCount >= 1)
        {
            return Math.Min(pendingCount, LowHeadroomFrames);
        }

        return pendingCount >= MaxBatchFrames ? MaxBatchFrames : 0;
    }

    private static float[] CreateBosFrame()
    {
        float[] frame = new float[LatentDimension];
        Array.Fill(frame, float.NaN);
        return frame;
    }

    private static double DefaultClockSeconds() =>
        Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}

/// <summary>
/// Production ONNX Runtime implementation of the 4-graph Pocket TTS pipeline.
/// Runs strictly on the CPU execution provider with IntraOpNumThreads capped at
/// 4 and InterOpNumThreads fixed at 1. Reuses one scratch KV buffer set and one
/// Mimi state set across chunks.
/// </summary>
internal sealed class OnnxPocketTtsSessionRunner : IPocketTtsSessionRunner
{
    private const int FlowMainStateCount = PocketVoiceState.StateCount;
    private const int MimiStateCount = 56;
    private const int SamplesPerFrame = PocketTextToSpeech.SamplesPerFrame;
    private const int LatentDimension = PocketTextToSpeech.LatentDimension;
    private const int ConditioningDimension = PocketTextToSpeech.ConditioningDimension;
    private const int TargetCacheLength = PocketVoiceState.TargetCacheLength;
    private const int CacheInnerLength = PocketVoiceState.CacheInnerLength;
    private const float Temperature = PocketTextToSpeech.Temperature;
    private const int LsdSteps = PocketTextToSpeech.LsdSteps;
    private const int DefaultRandomSeed = 1337;

    private readonly ILogger _logger;
    private readonly Random _random = new(DefaultRandomSeed);

    private InferenceSession? _textConditioner;
    private InferenceSession? _flowLmMain;
    private InferenceSession? _flowLmFlow;
    private InferenceSession? _mimiDecoder;
    private string _textConditionerInputName = "token_ids";
    private string _sequenceInputName = "sequence";
    private string _textEmbeddingsInputName = "text_embeddings";
    private string _flowCInputName = "c";
    private string _flowSInputName = "s";
    private string _flowTInputName = "t";
    private string _flowXInputName = "x";
    private string _mimiLatentInputName = "latent";
    private string[] _flowStateInputNames = [];
    private string[] _mimiStateInputNames = [];
    private PocketTtsMimiState[] _mimiStates = [];
    private PocketTtsMimiState[] _mimiInitialStates = [];
    private float[][] _scratchCaches = [];
    private float[][] _currentEnds = [];
    private long[][] _steps = [];
    private PocketVoiceState? _voiceState;
    private int _voiceLength;
    private long[] _voiceOffsets = [];
    private int _dirtyEnd;
    private bool _needsFullReset = true;
    private bool _chunkStarted;
    private int _disposed;

    public OnnxPocketTtsSessionRunner(ILogger? logger = null)
    {
        _logger = logger ?? NullLogger.Instance;
    }

    public bool IsReady =>
        _textConditioner is not null
        && _flowLmMain is not null
        && _flowLmFlow is not null
        && _mimiDecoder is not null;

    public string ActiveVoice => _voiceState?.VoiceId ?? string.Empty;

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

    public void Load(PocketTtsModelPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        if (IsReady)
        {
            return;
        }

        EnsureFileExists(paths.TextConditionerPath);
        EnsureFileExists(paths.FlowLmMainPath);
        EnsureFileExists(paths.FlowLmFlowPath);
        EnsureFileExists(paths.MimiDecoderPath);

        SessionOptions options = CreateCpuSessionOptions();
        InferenceSession? textConditioner = null;
        InferenceSession? flowLmMain = null;
        InferenceSession? flowLmFlow = null;
        InferenceSession? mimiDecoder = null;
        try
        {
            textConditioner = new InferenceSession(paths.TextConditionerPath, options);
            flowLmMain = new InferenceSession(paths.FlowLmMainPath, options);
            flowLmFlow = new InferenceSession(paths.FlowLmFlowPath, options);
            mimiDecoder = new InferenceSession(paths.MimiDecoderPath, options);
        }
        catch
        {
            textConditioner?.Dispose();
            flowLmMain?.Dispose();
            flowLmFlow?.Dispose();
            mimiDecoder?.Dispose();
            throw;
        }
        finally
        {
            options.Dispose();
        }

        _textConditioner = textConditioner;
        _flowLmMain = flowLmMain;
        _flowLmFlow = flowLmFlow;
        _mimiDecoder = mimiDecoder;

        _textConditionerInputName = ResolveInputName(
            _textConditioner,
            "token_ids",
            "token_ids",
            "input_ids");
        _sequenceInputName = ResolveInputName(_flowLmMain, "sequence", "sequence");
        _textEmbeddingsInputName = ResolveInputName(
            _flowLmMain,
            "text_embeddings",
            "text_embed",
            "text_emb");
        _flowCInputName = ResolveInputName(_flowLmFlow, "c", "conditioning");
        _flowSInputName = ResolveInputName(_flowLmFlow, "s");
        _flowTInputName = ResolveInputName(_flowLmFlow, "t");
        _flowXInputName = ResolveInputName(_flowLmFlow, "x");
        _mimiLatentInputName = ResolveInputName(
            _mimiDecoder,
            "latent",
            "latent");
        _flowStateInputNames = CollectStateNames(_flowLmMain, FlowMainStateCount);

        InitializeFlowStateBuffers();
        InitializeMimiStates(paths.BundleJsonPath);
        _logger.LogInformation(
            "Pocket TTS ONNX sessions loaded on CPU (intra threads {Intra}, inter threads {Inter}).",
            Math.Clamp(Math.Min(Environment.ProcessorCount, 4), 1, 4),
            1);
    }

    public void SetVoiceState(PocketVoiceState voiceState)
    {
        ArgumentNullException.ThrowIfNull(voiceState);
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        _voiceState = voiceState;
        _voiceLength = voiceState.CacheLength;
        _voiceOffsets = voiceState.LayerOffsets.ToArray();
        _needsFullReset = true;
        _dirtyEnd = voiceState.CacheLength;
        _chunkStarted = false;
    }

    public void BeginTextChunk(IReadOnlyList<int> tokenIds, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        ArgumentNullException.ThrowIfNull(tokenIds);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsReady || _voiceState is null)
        {
            throw new InvalidOperationException(
                "Pocket TTS session runner is not ready or has no voice state loaded.");
        }

        _chunkStarted = false;
        ResetFlowScratch(cancellationToken);
        ResetMimiStates();

        long[] ids = new long[tokenIds.Count];
        for (int index = 0; index < tokenIds.Count; index++)
        {
            ids[index] = tokenIds[index];
        }

        float[] embeddings;
        var tokenInput = new List<NamedOnnxValue>(1)
        {
            NamedOnnxValue.CreateFromTensor(
                _textConditionerInputName,
                new DenseTensor<long>(ids, new[] { 1, ids.Length })),
        };
        using (IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results =
                   _textConditioner!.Run(tokenInput))
        {
            embeddings = ReadFloatArray(
                results[0],
                checked(ids.Length * ConditioningDimension));
        }

        cancellationToken.ThrowIfCancellationRequested();
        _ = RunFlowMain(Array.Empty<float>(), embeddings, cancellationToken);
        _dirtyEnd = Math.Min(TargetCacheLength, _voiceLength + ids.Length + 1);
        _chunkStarted = true;
    }

    public PocketTtsFrameOutput StepFrame(
        ReadOnlyMemory<float> sequence,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (!_chunkStarted)
        {
            throw new InvalidOperationException("BeginTextChunk must be called before StepFrame.");
        }

        if (sequence.Length != LatentDimension)
        {
            throw new ArgumentException(
                $"Pocket TTS sequence frame must have {LatentDimension} values, got {sequence.Length}.",
                nameof(sequence));
        }

        PocketTtsMainResult main = RunFlowMain(
            sequence.ToArray(),
            Array.Empty<float>(),
            cancellationToken);
        _dirtyEnd = Math.Min(TargetCacheLength, _dirtyEnd + 1);
        float[] latent = RunFlowStep(main.Conditioning, cancellationToken);
        return new PocketTtsFrameOutput(main.Conditioning, main.EosLogit, latent);
    }

    public float[] DecodeLatents(
        IReadOnlyList<float[]> latents,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        ArgumentNullException.ThrowIfNull(latents);
        cancellationToken.ThrowIfCancellationRequested();
        if (latents.Count == 0)
        {
            return [];
        }

        if (!IsReady)
        {
            throw new InvalidOperationException("Pocket TTS Mimi decoder is not loaded.");
        }

        int frameCount = latents.Count;
        float[] flat = new float[checked(frameCount * LatentDimension)];
        for (int frame = 0; frame < frameCount; frame++)
        {
            float[] latent = latents[frame]
                ?? throw new ArgumentException($"Pocket TTS latent {frame} is null.", nameof(latents));
            if (latent.Length != LatentDimension)
            {
                throw new ArgumentException(
                    $"Pocket TTS latent {frame} must have {LatentDimension} values, got {latent.Length}.",
                    nameof(latents));
            }

            latent.AsSpan().CopyTo(flat.AsSpan(frame * LatentDimension, LatentDimension));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var inputs = new List<NamedOnnxValue>(1 + _mimiStates.Length)
        {
            NamedOnnxValue.CreateFromTensor(
                _mimiLatentInputName,
                new DenseTensor<float>(flat, new[] { 1, frameCount, LatentDimension })),
        };
        foreach (PocketTtsMimiState state in _mimiStates)
        {
            inputs.Add(state.CreateNamedValue());
        }

        using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results =
            _mimiDecoder!.Run(inputs);
        if (results.Count < 1 + _mimiStates.Length)
        {
            throw new InvalidDataException(
                $"Pocket TTS Mimi decoder returned {results.Count} outputs; expected {1 + _mimiStates.Length}.");
        }

        float[] audio = ReadFloatArray(results[0], checked(frameCount * SamplesPerFrame));
        for (int index = 0; index < _mimiStates.Length; index++)
        {
            _mimiStates[index].CopyFrom(results[1 + index]);
        }

        return audio;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _textConditioner?.Dispose();
        _flowLmMain?.Dispose();
        _flowLmFlow?.Dispose();
        _mimiDecoder?.Dispose();
        _textConditioner = null;
        _flowLmMain = null;
        _flowLmFlow = null;
        _mimiDecoder = null;
        _scratchCaches = [];
        _currentEnds = [];
        _steps = [];
        _mimiStates = [];
        _mimiInitialStates = [];
        _voiceState = null;
        _voiceOffsets = [];
    }

    private void InitializeFlowStateBuffers()
    {
        int cacheLength = checked(2 * TargetCacheLength * CacheInnerLength);
        _scratchCaches = new float[PocketVoiceState.LayerCount][];
        _currentEnds = new float[PocketVoiceState.LayerCount][];
        _steps = new long[PocketVoiceState.LayerCount][];
        for (int layer = 0; layer < PocketVoiceState.LayerCount; layer++)
        {
            var cache = new float[cacheLength];
            cache.AsSpan().Fill(float.NaN);
            _scratchCaches[layer] = cache;
            _currentEnds[layer] = [];
            _steps[layer] = new long[1];
        }

        _needsFullReset = true;
    }

    private void InitializeMimiStates(string? bundleJsonPath)
    {
        _mimiStateInputNames = CollectStateNames(_mimiDecoder!, MimiStateCount);
        Dictionary<string, MimiManifestEntry>? manifest = TryReadMimiManifest(bundleJsonPath);
        _mimiStates = new PocketTtsMimiState[MimiStateCount];
        _mimiInitialStates = new PocketTtsMimiState[MimiStateCount];
        for (int index = 0; index < MimiStateCount; index++)
        {
            string name = _mimiStateInputNames[index];
            NodeMetadata metadata = _mimiDecoder!.InputMetadata[name];
            Type elementType = metadata.ElementType;
            if (elementType != typeof(float)
                && elementType != typeof(long)
                && elementType != typeof(bool))
            {
                throw new InvalidDataException(
                    $"Pocket TTS Mimi state '{name}' has unsupported element type {elementType}.");
            }

            long[] shape = ResolveMimiShape(name, metadata.Dimensions, manifest);
            _mimiInitialStates[index] = new PocketTtsMimiState(name, elementType, shape);
            _mimiStates[index] = PocketTtsMimiState.CreateWorkingCopy(_mimiInitialStates[index]);
        }
    }

    private static long[] ResolveMimiShape(
        string name,
        int[]? metadataDimensions,
        Dictionary<string, MimiManifestEntry>? manifest)
    {
        if (manifest is not null
            && manifest.TryGetValue(name, out MimiManifestEntry? entry)
            && entry.Shape.Length > 0)
        {
            return entry.Shape;
        }

        if (metadataDimensions is null || metadataDimensions.Length == 0)
        {
            return [1];
        }

        long[] shape = new long[metadataDimensions.Length];
        for (int index = 0; index < metadataDimensions.Length; index++)
        {
            int dimension = metadataDimensions[index];
            shape[index] = dimension < 0 ? 1 : dimension;
        }

        return shape;
    }

    private static Dictionary<string, MimiManifestEntry>? TryReadMimiManifest(string? bundleJsonPath)
    {
        if (string.IsNullOrWhiteSpace(bundleJsonPath) || !File.Exists(bundleJsonPath))
        {
            return null;
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(bundleJsonPath));
            System.Text.Json.JsonElement? manifestElement = FindManifest(document.RootElement);
            if (manifestElement is null)
            {
                return null;
            }

            var result = new Dictionary<string, MimiManifestEntry>(StringComparer.Ordinal);
            ParseManifest(manifestElement.Value, result);
            return result.Count > 0 ? result : null;
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or System.Text.Json.JsonException
            or InvalidDataException)
        {
            return null;
        }
    }

    private static System.Text.Json.JsonElement? FindManifest(System.Text.Json.JsonElement root)
    {
        if (root.ValueKind != System.Text.Json.JsonValueKind.Object)
        {
            return null;
        }

        foreach (System.Text.Json.JsonProperty property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, "mimi_state_manifest", StringComparison.OrdinalIgnoreCase)
                || string.Equals(property.Name, "mimi_state_manifest_v2", StringComparison.OrdinalIgnoreCase))
            {
                return property.Value;
            }
        }

        foreach (System.Text.Json.JsonProperty property in root.EnumerateObject())
        {
            if (property.Value.ValueKind != System.Text.Json.JsonValueKind.Object)
            {
                continue;
            }

            System.Text.Json.JsonElement? nested = FindManifest(property.Value);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private static void ParseManifest(
        System.Text.Json.JsonElement manifest,
        Dictionary<string, MimiManifestEntry> result)
    {
        if (manifest.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            foreach (System.Text.Json.JsonProperty property in manifest.EnumerateObject())
            {
                if (TryReadShape(property.Value, out long[] shape))
                {
                    result[property.Name] = new MimiManifestEntry(shape);
                }
            }

            return;
        }

        if (manifest.ValueKind != System.Text.Json.JsonValueKind.Array)
        {
            return;
        }

        int index = 0;
        foreach (System.Text.Json.JsonElement item in manifest.EnumerateArray())
        {
            string name = $"state_{index}";
            if (item.ValueKind == System.Text.Json.JsonValueKind.Object
                && item.TryGetProperty("name", out System.Text.Json.JsonElement nameElement)
                && nameElement.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                name = nameElement.GetString() ?? name;
            }

            if (TryReadShape(item, out long[] shape))
            {
                result[name] = new MimiManifestEntry(shape);
            }

            index++;
        }
    }

    private static bool TryReadShape(System.Text.Json.JsonElement element, out long[] shape)
    {
        shape = [];
        if (element.ValueKind != System.Text.Json.JsonValueKind.Object)
        {
            return false;
        }

        if (!element.TryGetProperty("shape", out System.Text.Json.JsonElement shapeElement)
            || shapeElement.ValueKind != System.Text.Json.JsonValueKind.Array)
        {
            return false;
        }

        var dims = new List<long>(shapeElement.GetArrayLength());
        foreach (System.Text.Json.JsonElement dim in shapeElement.EnumerateArray())
        {
            if (dim.ValueKind != System.Text.Json.JsonValueKind.Number
                || !dim.TryGetInt64(out long value)
                || value < 0)
            {
                return false;
            }

            dims.Add(value);
        }

        shape = dims.ToArray();
        return true;
    }

    private PocketTtsMainResult RunFlowMain(
        float[] sequence,
        float[] textEmbeddings,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int sequenceFrames = sequence.Length == 0
            ? 0
            : sequence.Length / LatentDimension;
        if (sequence.Length % LatentDimension != 0)
        {
            throw new ArgumentException("Pocket TTS sequence length must be a multiple of 32.", nameof(sequence));
        }

        int textTokens = textEmbeddings.Length / ConditioningDimension;
        if (textEmbeddings.Length % ConditioningDimension != 0)
        {
            throw new ArgumentException("Pocket TTS text embeddings length must be a multiple of 1024.", nameof(textEmbeddings));
        }

        var inputs = new List<NamedOnnxValue>(2 + FlowMainStateCount)
        {
            NamedOnnxValue.CreateFromTensor(
                _sequenceInputName,
                new DenseTensor<float>(
                    sequence,
                    new[] { 1, sequenceFrames, LatentDimension })),
            NamedOnnxValue.CreateFromTensor(
                _textEmbeddingsInputName,
                new DenseTensor<float>(
                    textEmbeddings,
                    new[] { 1, textTokens, ConditioningDimension })),
        };

        for (int layer = 0; layer < PocketVoiceState.LayerCount; layer++)
        {
            int baseIndex = 3 * layer;
            inputs.Add(NamedOnnxValue.CreateFromTensor(
                _flowStateInputNames[baseIndex],
                new DenseTensor<float>(
                    _scratchCaches[layer],
                    new[] { 2, 1, TargetCacheLength, 16, 64 })));
            inputs.Add(NamedOnnxValue.CreateFromTensor(
                _flowStateInputNames[baseIndex + 1],
                new DenseTensor<float>(
                    _currentEnds[layer],
                    new[] { _currentEnds[layer].Length })));
            inputs.Add(NamedOnnxValue.CreateFromTensor(
                _flowStateInputNames[baseIndex + 2],
                new DenseTensor<long>(
                    _steps[layer],
                    new[] { 1 })));
        }

        using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results =
            _flowLmMain!.Run(inputs);
        if (results.Count < 2 + FlowMainStateCount)
        {
            throw new InvalidDataException(
                $"Pocket TTS Flow LM returned {results.Count} outputs; expected {2 + FlowMainStateCount}.");
        }

        float[] conditioning = ReadFloatArray(results[0], ConditioningDimension);
        float[] eos = ReadFloatArray(results[1], 1);
        for (int layer = 0; layer < PocketVoiceState.LayerCount; layer++)
        {
            int baseOutput = 2 + 3 * layer;
            CopyFloatTensorInto(results[baseOutput], _scratchCaches[layer]);
            _currentEnds[layer] = ReadFloatArrayDynamic(results[baseOutput + 1]);
            CopyLongTensorInto(results[baseOutput + 2], _steps[layer]);
        }

        return new PocketTtsMainResult(conditioning, eos[0]);
    }

    private float[] RunFlowStep(float[] conditioning, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        float scale = MathF.Sqrt(Temperature);
        float[] x = new float[LatentDimension];
        for (int index = 0; index < x.Length; index++)
        {
            x[index] = NextGaussian() * scale;
        }

        for (int stepIndex = 0; stepIndex < LsdSteps; stepIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            float s = stepIndex / (float)LsdSteps;
            float t = (stepIndex + 1) / (float)LsdSteps;
            float dt = 1.0f / LsdSteps;
            var inputs = new List<NamedOnnxValue>(4)
            {
                NamedOnnxValue.CreateFromTensor(
                    _flowCInputName,
                    new DenseTensor<float>(
                        conditioning,
                        new[] { 1, ConditioningDimension })),
                NamedOnnxValue.CreateFromTensor(
                    _flowSInputName,
                    new DenseTensor<float>(new[] { s }, new[] { 1, 1 })),
                NamedOnnxValue.CreateFromTensor(
                    _flowTInputName,
                    new DenseTensor<float>(new[] { t }, new[] { 1, 1 })),
                NamedOnnxValue.CreateFromTensor(
                    _flowXInputName,
                    new DenseTensor<float>(x, new[] { 1, LatentDimension })),
            };

            using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results =
                _flowLmFlow!.Run(inputs);
            float[] flow = ReadFloatArray(results[0], LatentDimension);
            for (int index = 0; index < x.Length; index++)
            {
                x[index] += flow[index] * dt;
            }
        }

        return x;
    }

    private float NextGaussian()
    {
        double u1 = 1.0 - _random.NextDouble();
        double u2 = _random.NextDouble();
        double radius = Math.Sqrt(-2.0 * Math.Log(u1));
        double angle = 2.0 * Math.PI * u2;
        return (float)(radius * Math.Cos(angle));
    }

    private void ResetFlowScratch(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PocketVoiceState voiceState = _voiceState
            ?? throw new InvalidOperationException("Pocket TTS voice state is not loaded.");
        int voiceLength = Math.Min(_voiceLength, TargetCacheLength);
        if (_needsFullReset)
        {
            for (int layer = 0; layer < PocketVoiceState.LayerCount; layer++)
            {
                _scratchCaches[layer].AsSpan().Fill(float.NaN);
            }

            _needsFullReset = false;
        }
        else if (_dirtyEnd > voiceLength)
        {
            for (int layer = 0; layer < PocketVoiceState.LayerCount; layer++)
            {
                SafetensorsReader.ClearCacheRange(
                    _scratchCaches[layer],
                    TargetCacheLength,
                    voiceLength,
                    _dirtyEnd);
            }
        }

        for (int layer = 0; layer < PocketVoiceState.LayerCount; layer++)
        {
            voiceState.CopyLayerCachePrefix(layer, _scratchCaches[layer], TargetCacheLength);
            _currentEnds[layer] = [];
            _steps[layer][0] = _voiceOffsets[layer];
        }

        _dirtyEnd = voiceLength;
    }

    private void ResetMimiStates()
    {
        for (int index = 0; index < _mimiStates.Length; index++)
        {
            _mimiStates[index].ResetFrom(_mimiInitialStates[index]);
        }
    }

    private static string ResolveInputName(
        InferenceSession session,
        string preferred,
        params string[] fragments)
    {
        if (session.InputMetadata.ContainsKey(preferred))
        {
            return preferred;
        }

        foreach (string name in session.InputMetadata.Keys)
        {
            foreach (string fragment in fragments)
            {
                if (name.Contains(fragment, StringComparison.OrdinalIgnoreCase))
                {
                    return name;
                }
            }
        }

        return preferred;
    }

    private static string[] CollectStateNames(InferenceSession session, int expectedCount)
    {
        var names = new List<(string Name, int Index)>();
        foreach (string name in session.InputMetadata.Keys)
        {
            if (!name.StartsWith("state_", StringComparison.Ordinal))
            {
                continue;
            }

            if (int.TryParse(name["state_".Length..], out int index))
            {
                names.Add((name, index));
            }
        }

        if (names.Count == 0)
        {
            string[] fallback = new string[expectedCount];
            for (int index = 0; index < expectedCount; index++)
            {
                fallback[index] = $"state_{index}";
            }

            return fallback;
        }

        names.Sort(static (left, right) => left.Index.CompareTo(right.Index));
        if (names.Count != expectedCount)
        {
            throw new InvalidDataException(
                $"Pocket TTS model exposes {names.Count} state inputs; expected {expectedCount}.");
        }

        string[] result = new string[expectedCount];
        for (int index = 0; index < expectedCount; index++)
        {
            result[index] = names[index].Name;
        }

        return result;
    }

    private static void EnsureFileExists(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Pocket TTS model file was not found at {path}.", path);
        }
    }

    private static float[] ReadFloatArray(DisposableNamedOnnxValue value, int expectedLength)
    {
        Tensor<float> tensor = value.AsTensor<float>();
        if (tensor.Length != expectedLength)
        {
            throw new InvalidDataException(
                $"Pocket TTS output '{value.Name}' had {tensor.Length} values; expected {expectedLength}.");
        }

        float[] result = new float[expectedLength];
        if (expectedLength == 0)
        {
            return result;
        }

        if (tensor is DenseTensor<float> dense)
        {
            dense.Buffer.Span[..expectedLength].CopyTo(result);
            return result;
        }

        for (int index = 0; index < expectedLength; index++)
        {
            result[index] = tensor.GetValue(index);
        }

        return result;
    }

    private static float[] ReadFloatArrayDynamic(DisposableNamedOnnxValue value)
    {
        Tensor<float> tensor = value.AsTensor<float>();
        int length = checked((int)tensor.Length);
        if (length == 0)
        {
            return [];
        }

        float[] result = new float[length];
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

    private static void CopyFloatTensorInto(DisposableNamedOnnxValue value, float[] destination)
    {
        Tensor<float> tensor = value.AsTensor<float>();
        if (tensor.Length != destination.Length)
        {
            throw new InvalidDataException(
                $"Pocket TTS state output '{value.Name}' had {tensor.Length} values; expected {destination.Length}.");
        }

        if (destination.Length == 0)
        {
            return;
        }

        if (tensor is DenseTensor<float> dense)
        {
            dense.Buffer.Span[..destination.Length].CopyTo(destination);
            return;
        }

        for (int index = 0; index < destination.Length; index++)
        {
            destination[index] = tensor.GetValue(index);
        }
    }

    private static void CopyLongTensorInto(DisposableNamedOnnxValue value, long[] destination)
    {
        Tensor<long> tensor = value.AsTensor<long>();
        if (tensor.Length != destination.Length)
        {
            throw new InvalidDataException(
                $"Pocket TTS state output '{value.Name}' had {tensor.Length} values; expected {destination.Length}.");
        }

        if (destination.Length == 0)
        {
            return;
        }

        if (tensor is DenseTensor<long> dense)
        {
            dense.Buffer.Span[..destination.Length].CopyTo(destination);
            return;
        }

        for (int index = 0; index < destination.Length; index++)
        {
            destination[index] = tensor.GetValue(index);
        }
    }

    private readonly record struct PocketTtsMainResult(float[] Conditioning, float EosLogit);

    private sealed record MimiManifestEntry(long[] Shape);

    private sealed class PocketTtsMimiState
    {
        public PocketTtsMimiState(string name, Type elementType, long[] shape)
        {
            Name = name;
            ElementType = elementType;
            Shape = shape;
            long count = 1;
            foreach (long dimension in shape)
            {
                count = checked(count * dimension);
            }

            Length = count > int.MaxValue
                ? throw new InvalidDataException(
                    $"Pocket TTS Mimi state '{name}' element count {count} exceeds in-memory range.")
                : (int)count;
            if (ElementType == typeof(float))
            {
                FloatData = new float[Length];
            }
            else if (ElementType == typeof(long))
            {
                LongData = new long[Length];
            }
            else if (ElementType == typeof(bool))
            {
                BoolData = new bool[Length];
                BoolData.AsSpan().Fill(true);
            }
        }

        public string Name { get; }

        public Type ElementType { get; }

        public long[] Shape { get; }

        public int Length { get; }

        public float[]? FloatData { get; private set; }

        public long[]? LongData { get; private set; }

        public bool[]? BoolData { get; private set; }

        public static PocketTtsMimiState CreateWorkingCopy(PocketTtsMimiState initial)
        {
            var copy = new PocketTtsMimiState(initial.Name, initial.ElementType, initial.Shape);
            copy.ResetFrom(initial);
            return copy;
        }

        public void ResetFrom(PocketTtsMimiState initial)
        {
            if (ElementType == typeof(float))
            {
                initial.FloatData.AsSpan().CopyTo(FloatData);
            }
            else if (ElementType == typeof(long))
            {
                initial.LongData.AsSpan().CopyTo(LongData);
            }
            else
            {
                initial.BoolData.AsSpan().CopyTo(BoolData);
            }
        }

        public NamedOnnxValue CreateNamedValue()
        {
            if (ElementType == typeof(float))
            {
                return NamedOnnxValue.CreateFromTensor(
                    Name,
                    new DenseTensor<float>(FloatData!, Shape.Select(static dim => (int)dim).ToArray()));
            }

            if (ElementType == typeof(long))
            {
                return NamedOnnxValue.CreateFromTensor(
                    Name,
                    new DenseTensor<long>(LongData!, Shape.Select(static dim => (int)dim).ToArray()));
            }

            return NamedOnnxValue.CreateFromTensor(
                Name,
                new DenseTensor<bool>(BoolData!, Shape.Select(static dim => (int)dim).ToArray()));
        }

        public void CopyFrom(DisposableNamedOnnxValue value)
        {
            if (Length == 0)
            {
                return;
            }

            if (ElementType == typeof(float))
            {
                CopyFloat(value, FloatData!);
            }
            else if (ElementType == typeof(long))
            {
                CopyLong(value, LongData!);
            }
            else
            {
                CopyBool(value, BoolData!);
            }
        }

        private void CopyFloat(DisposableNamedOnnxValue value, float[] destination)
        {
            Tensor<float> tensor = value.AsTensor<float>();
            if (tensor.Length != destination.Length)
            {
                throw new InvalidDataException(
                    $"Pocket TTS Mimi state '{Name}' had {tensor.Length} values; expected {destination.Length}.");
            }

            if (tensor is DenseTensor<float> dense)
            {
                dense.Buffer.Span[..destination.Length].CopyTo(destination);
                return;
            }

            for (int index = 0; index < destination.Length; index++)
            {
                destination[index] = tensor.GetValue(index);
            }
        }

        private void CopyLong(DisposableNamedOnnxValue value, long[] destination)
        {
            Tensor<long> tensor = value.AsTensor<long>();
            if (tensor.Length != destination.Length)
            {
                throw new InvalidDataException(
                    $"Pocket TTS Mimi state '{Name}' had {tensor.Length} values; expected {destination.Length}.");
            }

            if (tensor is DenseTensor<long> dense)
            {
                dense.Buffer.Span[..destination.Length].CopyTo(destination);
                return;
            }

            for (int index = 0; index < destination.Length; index++)
            {
                destination[index] = tensor.GetValue(index);
            }
        }

        private void CopyBool(DisposableNamedOnnxValue value, bool[] destination)
        {
            Tensor<bool> tensor = value.AsTensor<bool>();
            if (tensor.Length != destination.Length)
            {
                throw new InvalidDataException(
                    $"Pocket TTS Mimi state '{Name}' had {tensor.Length} values; expected {destination.Length}.");
            }

            if (tensor is DenseTensor<bool> dense)
            {
                dense.Buffer.Span[..destination.Length].CopyTo(destination);
                return;
            }

            for (int index = 0; index < destination.Length; index++)
            {
                destination[index] = tensor.GetValue(index);
            }
        }
    }
}
