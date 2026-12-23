using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Backseat.Speech.Vad;

public sealed class SileroVoiceActivityDetector : IVoiceActivityDetector, IDisposable
{
    public const int SampleRate = 16000;
    public const int FrameSamples = 512;
    public const int ContextSamples = 64;
    public const int InputSamples = FrameSamples + ContextSamples;
    public const int StateLength = 2 * 1 * 128;

    private readonly SileroVadModelStore _modelStore;
    private readonly ILogger _logger;
    private readonly Func<string, ISileroVadRunner> _runnerFactory;
    private readonly SemaphoreSlim _readySemaphore = new(1, 1);
    private readonly object _gate = new();
    private readonly float[] _state = new float[StateLength];
    private readonly float[] _context = new float[ContextSamples];
    private readonly float[] _input = new float[InputSamples];
    private readonly float[] _pending = new float[FrameSamples];
    private int _pendingCount;
    private float? _lastProbability;
    private ISileroVadRunner? _runner;
    private volatile bool _isReady;
    private volatile bool _disposed;

    public SileroVoiceActivityDetector(
        SileroVadModelStore? modelStore = null,
        ILogger? logger = null)
        : this(
            modelStore ?? new SileroVadModelStore(logger: logger),
            logger,
            static path => new OnnxSileroVadRunner(path))
    {
    }

    internal SileroVoiceActivityDetector(
        SileroVadModelStore modelStore,
        ILogger? logger,
        Func<string, ISileroVadRunner> runnerFactory)
    {
        _modelStore = modelStore ?? throw new ArgumentNullException(nameof(modelStore));
        _logger = logger ?? NullLogger.Instance;
        _runnerFactory = runnerFactory ?? throw new ArgumentNullException(nameof(runnerFactory));
    }

    public bool IsReady => _isReady && !_disposed;

    public string ActiveEngine => IsReady ? "silero_vad" : "rms";

    public float? EvaluateFrame(ReadOnlySpan<short> pcm16k)
    {
        if (!IsReady)
        {
            return null;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return null;
            }

            ISileroVadRunner? runner = _runner;
            if (runner is null)
            {
                return null;
            }

            foreach (short sample in pcm16k)
            {
                _pending[_pendingCount++] = sample / 32768f;
                if (_pendingCount == FrameSamples)
                {
                    Array.Copy(_context, 0, _input, 0, ContextSamples);
                    Array.Copy(_pending, 0, _input, ContextSamples, FrameSamples);
                    _pendingCount = 0;

                    float raw = runner.Evaluate(_input, _state);
                    _lastProbability = float.IsFinite(raw) ? Math.Clamp(raw, 0f, 1f) : 0f;
                    Array.Copy(_input, FrameSamples, _context, 0, ContextSamples);
                }
            }

            return _lastProbability;
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            Array.Clear(_state);
            Array.Clear(_context);
            Array.Clear(_pending);
            _pendingCount = 0;
            _lastProbability = null;
        }
    }

    public Task<bool> EnsureReadyAsync(IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (IsReady)
        {
            return Task.FromResult(true);
        }

        if (_disposed)
        {
            return Task.FromResult(false);
        }

        return EnsureReadyCoreAsync(progress, ct);
    }

    public void Dispose()
    {
        ISileroVadRunner? runner;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _isReady = false;
            runner = _runner;
            _runner = null;
            Array.Clear(_state);
            Array.Clear(_context);
            Array.Clear(_pending);
            _pendingCount = 0;
            _lastProbability = null;
        }

        if (runner is not null)
        {
            try
            {
                runner.Dispose();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogDebug(ex, "Disposing Silero VAD runner failed");
            }
        }
    }

    private async Task<bool> EnsureReadyCoreAsync(IProgress<double>? progress, CancellationToken ct)
    {
        bool acquired = false;
        ISileroVadRunner? candidate = null;
        try
        {
            await _readySemaphore.WaitAsync(ct).ConfigureAwait(false);
            acquired = true;

            if (_disposed)
            {
                return false;
            }

            if (IsReady)
            {
                return true;
            }

            string path = await _modelStore.EnsureModelAsync(progress, ct).ConfigureAwait(false);
            if (_disposed)
            {
                return false;
            }

            candidate = _runnerFactory(path);
            long bytes = 0;
            try
            {
                bytes = new FileInfo(path).Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                // Best effort size for logging.
            }

            lock (_gate)
            {
                if (_disposed)
                {
                    return false;
                }

                if (_isReady)
                {
                    return true;
                }

                candidate.Evaluate(new float[InputSamples], new float[StateLength]);
                Array.Clear(_state);
                Array.Clear(_context);
                Array.Clear(_pending);
                _pendingCount = 0;
                _lastProbability = null;
                _runner = candidate;
                candidate = null;
                _isReady = true;
            }

            _logger.LogInformation("Silero VAD ready ({Path}, {Bytes} bytes)", path, bytes);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Silero VAD unavailable; tap mode will use RMS fallback");
            return false;
        }
        finally
        {
            if (candidate is not null)
            {
                try
                {
                    candidate.Dispose();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _logger.LogDebug(ex, "Disposing Silero VAD runner failed");
                }
            }

            if (acquired)
            {
                try
                {
                    _readySemaphore.Release();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }
    }
}

internal interface ISileroVadRunner : IDisposable
{
    /// <summary>
    /// Runs one 576-float window (64 context + 512 new samples) with the current
    /// 256-float RNN state, mutates state with stateN, and returns output[0].
    /// Called only while the detector gate is held.
    /// </summary>
    float Evaluate(float[] input576, float[] state256);
}

internal sealed class OnnxSileroVadRunner : ISileroVadRunner
{
    private static readonly string[] OutputNames = ["output", "stateN"];

    private readonly InferenceSession _session;
    private int _disposed;

    public OnnxSileroVadRunner(string modelPath)
    {
        var options = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            IntraOpNumThreads = 1,
            InterOpNumThreads = 1,
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
        };
        try
        {
            _session = new InferenceSession(modelPath, options);
        }
        finally
        {
            options.Dispose();
        }
    }

    public float Evaluate(float[] input576, float[] state256)
    {
        var inputs = new List<NamedOnnxValue>(3)
        {
            NamedOnnxValue.CreateFromTensor(
                "input",
                new DenseTensor<float>(
                    input576,
                    new[] { 1, SileroVoiceActivityDetector.InputSamples })),
            NamedOnnxValue.CreateFromTensor(
                "state",
                new DenseTensor<float>(state256, new[] { 2, 1, 128 })),
            NamedOnnxValue.CreateFromTensor(
                "sr",
                new DenseTensor<long>(
                    new long[] { SileroVoiceActivityDetector.SampleRate },
                    Array.Empty<int>())),
        };

        using var results = _session.Run(inputs, OutputNames);
        float probability = 0f;
        Tensor<float>? stateN = null;
        foreach (DisposableNamedOnnxValue result in results)
        {
            if (result.Name == "output")
            {
                probability = result.AsTensor<float>().GetValue(0);
            }
            else if (result.Name == "stateN")
            {
                stateN = result.AsTensor<float>();
            }
        }

        if (stateN is not null)
        {
            for (int i = 0; i < state256.Length; i++)
            {
                state256[i] = stateN.GetValue(i);
            }
        }

        return probability;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _session.Dispose();
        }
    }
}
