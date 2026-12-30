using Backseat.Core.Contracts;
using Backseat.Speech.Kokoro;
using Backseat.Speech.Supertonic;
using Backseat.Speech.Zonos;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Speech.PocketTts;

/// <summary>
/// Snapshot broadcast whenever the active TTS engine readiness or warmup error
/// changes, including asynchronous background warmup completion and failure.
/// </summary>
public sealed record TtsEngineStateChange(string EngineKey, bool IsReady, string? WarmupError);

/// <summary>
/// Consistent point-in-time snapshot of the active TTS engine state, read under
/// one lock so callers never mix fields from two concurrent engine switches.
/// </summary>
public sealed record TtsEngineRuntimeSnapshot(
    string EngineKey,
    string Voice,
    string ConfiguredDevice,
    string ActiveDevice,
    bool IsReady,
    string? WarmupError);

/// <summary>
/// Routes all text-to-speech calls to the active engine configured in
/// <c>config.Tts.Engine</c>, supports live switching between Kokoro, Pocket
/// TTS, Supertonic 3, and ZONOS3-Mini without restart, disposes the engine that
/// becomes inactive to reclaim RAM/VRAM, and isolates missing-model failures
/// so speaking turns fail soft instead of stranding push-to-talk state.
/// </summary>
public sealed class SwitchableTextToSpeech : IStreamingTextToSpeech, IDisposable
{
    private readonly AppConfig _config;
    private readonly Func<ITextToSpeech> _kokoroFactory;
    private readonly Func<IStreamingTextToSpeech> _pocketFactory;
    private readonly Func<IStreamingTextToSpeech> _supertonicFactory;
    private readonly Func<IStreamingTextToSpeech> _zonosFactory;
    private readonly bool _ownsZonosInstance;
    private readonly IPocketTtsModelManager? _pocketModelManager;
    private readonly ISupertonicModelManager? _supertonicModelManager;
    private readonly IZonosModelManager? _zonosModelManager;
    private readonly Func<bool> _isKokoroModelDownloaded;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly object _stateLock = new();
    private readonly HashSet<string> _loggedFailures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _warmupErrors = new(StringComparer.Ordinal);
    private ITextToSpeech? _kokoro;
    private IStreamingTextToSpeech? _pocket;
    private IStreamingTextToSpeech? _supertonic;
    private IStreamingTextToSpeech? _zonos;
    private Task? _pendingZonosStopTask;
    private CancellationTokenSource? _backgroundWarmupCts;
    private string? _backgroundWarmupKey;
    private long _engineGeneration;
    private long _switchRequestVersion;
    private string _activeEngineKey;
    private string _lastConfigEngineKey;
    private bool _disposed;
    private int _disposeRequested;

    private const string ZonosShuttingDownMessage =
        "Previous ZONOS3-Mini voice server is still shutting down; try again in a moment.";

    public SwitchableTextToSpeech(
        AppConfig config,
        Func<ITextToSpeech>? kokoroFactory = null,
        Func<IStreamingTextToSpeech>? pocketFactory = null,
        ILogger? logger = null,
        IPocketTtsModelManager? pocketModelManager = null,
        Func<bool>? isKokoroModelDownloaded = null,
        Func<IStreamingTextToSpeech>? supertonicFactory = null,
        ISupertonicModelManager? supertonicModelManager = null,
        Func<IStreamingTextToSpeech>? zonosFactory = null,
        IZonosModelManager? zonosModelManager = null,
        bool ownsZonosInstance = true)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
        _logger = logger ?? NullLogger.Instance;
        if (pocketModelManager is null && pocketFactory is null)
        {
            pocketModelManager = new PocketTtsModelStore();
        }

        if (supertonicModelManager is null && supertonicFactory is null)
        {
            supertonicModelManager = new SupertonicModelStore();
        }

        if (zonosModelManager is null && zonosFactory is null)
        {
            zonosModelManager = new ZonosModelStore(logger: _logger);
        }

        _pocketModelManager = pocketModelManager;
        _supertonicModelManager = supertonicModelManager;
        _zonosModelManager = zonosModelManager;
        _kokoroFactory = kokoroFactory ?? (() => new KokoroTextToSpeech(config, _logger));
        _pocketFactory = pocketFactory
            ?? (() => new PocketTextToSpeech(config, _pocketModelManager, _logger));
        _supertonicFactory = supertonicFactory
            ?? (() => new SupertonicTextToSpeech(config, _supertonicModelManager, _logger));
        _zonosFactory = zonosFactory
            ?? (() => CreateDefaultZonosEngine(config, _zonosModelManager, _logger));
        _ownsZonosInstance = ownsZonosInstance;
        _isKokoroModelDownloaded = isKokoroModelDownloaded ?? DefaultKokoroModelDownloaded;
        _activeEngineKey = TtsEngineCatalog.NormalizeKey(config.Tts.Engine);
        _lastConfigEngineKey = _activeEngineKey;
    }

    /// <summary>
    /// Raised after an engine switch, a background or explicit warmup finishes,
    /// or a warmup fails. Handlers must treat it as a "refresh current state"
    /// signal; payloads are snapshots and may be superseded by a newer switch.
    /// </summary>
    public event Action<TtsEngineStateChange>? StateChanged;

    internal TimeSpan ZonosStopWaitTimeout { get; set; } = TimeSpan.FromSeconds(5);

    internal Action<Func<Task>>? BackgroundWorkScheduler { get; set; }

    public TtsEngineRuntimeSnapshot GetRuntimeSnapshot()
    {
        lock (_stateLock)
        {
            return CreateRuntimeSnapshotLocked();
        }
    }

    public string ActiveEngineKey => GetRuntimeSnapshot().EngineKey;

    public string Voice => GetRuntimeSnapshot().Voice;

    public string ConfiguredDevice => GetRuntimeSnapshot().ConfiguredDevice;

    public string ActiveDevice => GetRuntimeSnapshot().ActiveDevice;

    public bool IsReady => GetRuntimeSnapshot().IsReady;

    /// <summary>
    /// Last warmup error for the active engine, or null when the engine has not
    /// failed. Cleared on the next switch to the engine or a successful warmup.
    /// </summary>
    public string? WarmupError => GetRuntimeSnapshot().WarmupError;

    private TtsEngineRuntimeSnapshot CreateRuntimeSnapshotLocked()
    {
        string key = ResolveActiveKeyLocked();
        ITextToSpeech? engine = GetExistingEngineLocked(key);
        if (engine is not null)
        {
            return BuildSnapshotLocked(key, engine);
        }

        return BuildSnapshotLocked(key, null);
    }

    private TtsEngineRuntimeSnapshot BuildSnapshotLocked(string key, ITextToSpeech? engine)
    {
        bool hasError = _warmupErrors.TryGetValue(key, out string? error)
            && !string.IsNullOrWhiteSpace(error);
        string voice = engine is not null
            ? engine.Voice
            : key switch
            {
                TtsEngineCatalog.PocketTts => TtsEngineCatalog.NormalizePocketVoice(_config.Tts.PocketVoice),
                TtsEngineCatalog.Supertonic => TtsEngineCatalog.NormalizeSupertonicVoice(_config.Tts.SupertonicVoice),
                TtsEngineCatalog.Zonos => TtsEngineCatalog.NormalizeZonosVoice(_config.Tts.ZonosVoice),
                _ => _config.Tts.Voice,
            };

        string configuredDevice;
        string activeDevice;
        if (TtsEngineCatalog.IsCpuOnly(key))
        {
            configuredDevice = "cpu";
            activeDevice = "cpu";
        }
        else if (key == TtsEngineCatalog.Zonos)
        {
            string fallbackDevice = _config.Tts.ZonosUseGpu ? "cuda" : "cpu";
            configuredDevice = _zonos is not null ? _zonos.ConfiguredDevice : fallbackDevice;
            activeDevice = _zonos is not null ? _zonos.ActiveDevice : fallbackDevice;
        }
        else
        {
            configuredDevice = _kokoro is not null
                ? _kokoro.ConfiguredDevice
                : SpeechPaths.NormalizeDevice(_config.Tts.Device);
            activeDevice = _kokoro?.ActiveDevice ?? "cpu";
        }

        bool isReady = !hasError && (engine?.IsReady ?? false);
        return new TtsEngineRuntimeSnapshot(
            key,
            voice,
            configuredDevice,
            activeDevice,
            isReady,
            hasError ? error : null);
    }

    public IReadOnlyList<VoiceOption> ListVoices()
    {
        ThrowIfDisposed();
        _gate.Wait();
        try
        {
            ThrowIfDisposed();
            string key = ResolveActiveKey();
            try
            {
                ITextToSpeech engine = GetOrCreateEngineLocked(key);
                IReadOnlyList<VoiceOption> voices = engine.ListVoices();
                ClearFailure(key);
                return voices;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                RecordFailure(key, "listing voices", ex);
                return key switch
                {
                    TtsEngineCatalog.PocketTts => PocketVoiceCatalog.Options,
                    TtsEngineCatalog.Supertonic => SupertonicVoiceCatalog.Options,
                    TtsEngineCatalog.Zonos => ZonosVoiceCatalog.Options,
                    _ => [],
                };
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Warmup() => Warmup(null);

    public void Warmup(IProgress<double>? progress)
    {
        ThrowIfDisposed();
        bool stateChanged = false;
        _gate.Wait();
        try
        {
            ThrowIfDisposed();
            string key = ResolveActiveKey();
            try
            {
                ITextToSpeech engine = GetOrCreateEngineLocked(key);
                engine.Warmup(progress);
                ClearFailure(key);
                ClearWarmupError(key);
                stateChanged = true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                RecordWarmupFailure(key, ex);
                stateChanged = true;
                throw;
            }
        }
        finally
        {
            _gate.Release();
            if (stateChanged)
            {
                PublishStateChanged();
            }
        }
    }

    public SpeechPcm Synthesize(string text) =>
        SynthesizeWith(text, Voice, _config.Tts.Speed);

    public SpeechPcm SynthesizeWith(string text, string voice, double speed)
    {
        ThrowIfDisposed();
        bool stateChanged = false;
        _gate.Wait();
        try
        {
            ThrowIfDisposed();
            string key = ResolveActiveKey();
            bool wasReady = IsReady;
            try
            {
                ITextToSpeech engine = GetOrCreateEngineLocked(key);
                SpeechPcm pcm = engine.SynthesizeWith(text, voice, speed);
                ClearFailure(key);
                bool clearedError = ClearWarmupError(key);
                stateChanged = clearedError || (!wasReady && IsReady);
                return pcm;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                RecordFailure(key, "synthesis", ex);
                return EmptyPcm(key);
            }
        }
        finally
        {
            _gate.Release();
            if (stateChanged)
            {
                PublishStateChanged();
            }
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
        bool stateChanged = false;
        _gate.Wait(cancellationToken);
        try
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            string key = ResolveActiveKey();
            bool wasReady = IsReady;
            try
            {
                ITextToSpeech engine = GetOrCreateEngineLocked(key);
                if (engine is IStreamingTextToSpeech streaming)
                {
                    streaming.SynthesizeStream(text, voice, speed, onChunk, cancellationToken);
                }
                else
                {
                    SpeechPcm pcm = engine.SynthesizeWith(text, voice, speed);
                    if (pcm.Samples.Length > 0)
                    {
                        onChunk(pcm);
                    }
                }

                ClearFailure(key);
                bool clearedError = ClearWarmupError(key);
                stateChanged = clearedError || (!wasReady && IsReady);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                RecordFailure(key, "streaming synthesis", ex);
            }
        }
        finally
        {
            _gate.Release();
            if (stateChanged)
            {
                PublishStateChanged();
            }
        }
    }

    /// <summary>
    /// Synthesizes with an explicit engine without changing the active engine.
    /// Intended for Settings Test voice previews of the draft engine and voice.
    /// </summary>
    public SpeechPcm SynthesizeWithEngine(
        string engineKey,
        string text,
        string voice,
        double speed,
        CancellationToken ct = default)
    {
        string normalized = NormalizeEngineKeyOrThrow(engineKey);
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        bool stateChanged = false;
        _gate.Wait(ct);
        try
        {
            ThrowIfDisposed();
            ct.ThrowIfCancellationRequested();
            bool wasReady = IsReady;
            try
            {
                ITextToSpeech engine = GetOrCreateEngineLocked(normalized);
                if (engine is IStreamingTextToSpeech streaming)
                {
                    var samples = new List<float>();
                    int sampleRate = DefaultSampleRate(normalized);
                    streaming.SynthesizeStream(
                        text,
                        voice,
                        speed,
                        chunk =>
                        {
                            if (chunk.Samples.Length > 0)
                            {
                                if (samples.Count == 0)
                                {
                                    sampleRate = chunk.SampleRate;
                                }

                                samples.AddRange(chunk.Samples);
                            }
                        },
                        ct);
                    ClearFailure(normalized);
                    bool clearedStreamError = ClearWarmupError(normalized);
                    stateChanged = clearedStreamError || (!wasReady && IsReady);
                    return new SpeechPcm(samples.ToArray(), sampleRate);
                }

                SpeechPcm pcm = engine.SynthesizeWith(text, voice, speed);
                ct.ThrowIfCancellationRequested();
                ClearFailure(normalized);
                bool clearedError = ClearWarmupError(normalized);
                stateChanged = clearedError || (!wasReady && IsReady);
                return pcm;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                RecordFailure(normalized, "preview synthesis", ex);
                return EmptyPcm(normalized);
            }
        }
        finally
        {
            _gate.Release();
            if (stateChanged)
            {
                PublishStateChanged();
            }
        }
    }

    /// <summary>
    /// Updates ZONOS3-Mini compute mode and idle auto-unload timeout live.
    /// If the sidecar is already running and the compute mode changed, the
    /// sidecar stops cleanly so the next speaking turn uses the new mode.
    /// </summary>
    public async Task ReconfigureZonosAsync(
        bool useGpu,
        int idleUnloadMinutes,
        CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposeRequested) != 0)
        {
            return;
        }

        ZonosComputeMode computeMode = useGpu
            ? ZonosComputeMode.CudaWithCpuFallback
            : ZonosComputeMode.CpuOnly;
        TimeSpan idleTimeout = TimeSpan.FromMinutes(
            TtsEngineCatalog.NormalizeZonosIdleUnloadMinutes(idleUnloadMinutes));

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposeRequested) != 0)
            {
                return;
            }

            ZonosTextToSpeech? zonos;
            lock (_stateLock)
            {
                if (_disposed)
                {
                    return;
                }

                zonos = _zonos as ZonosTextToSpeech;
            }

            if (zonos is not null)
            {
                await zonos.ReconfigureAsync(computeMode, idleTimeout, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Switches the active engine key, disposes the engine that became
    /// inactive outside any active synthesis, and starts a non-blocking warmup
    /// when the target engine's model is already on disk.
    /// </summary>
    public async Task SwitchEngineAsync(string engineKey, CancellationToken ct = default)
    {
        string normalized = NormalizeEngineKeyOrThrow(engineKey);
        ThrowIfDisposed();
        long requestVersion = Interlocked.Increment(ref _switchRequestVersion);

        // Cancel any queued background warmup for a different engine so a stale
        // warmup cannot claim the gate after this switch and cannot create an
        // inactive engine instance.
        lock (_stateLock)
        {
            if (requestVersion == Volatile.Read(ref _switchRequestVersion)
                && _backgroundWarmupCts is not null
                && !string.Equals(_backgroundWarmupKey, normalized, StringComparison.Ordinal))
            {
                CancelBackgroundWarmupLocked();
            }
        }

        if (normalized == TtsEngineCatalog.Zonos)
        {
            Task? pendingStop = null;
            lock (_stateLock)
            {
                if (_zonos is null && _pendingZonosStopTask is { IsCompleted: false })
                {
                    pendingStop = _pendingZonosStopTask;
                }
            }

            if (pendingStop is not null)
            {
                await WaitForPendingZonosStopAsync(pendingStop).ConfigureAwait(false);
            }
        }

        if (requestVersion != Volatile.Read(ref _switchRequestVersion))
        {
            return;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        var toDispose = new List<(ITextToSpeech? Engine, string Key)>(3);
        long generation;
        bool zonosStartBlocked = false;
        try
        {
            ThrowIfDisposed();
            if (requestVersion != Volatile.Read(ref _switchRequestVersion))
            {
                return;
            }

            lock (_stateLock)
            {
                _activeEngineKey = normalized;
                _lastConfigEngineKey = TtsEngineCatalog.NormalizeKey(_config.Tts.Engine);
                generation = ++_engineGeneration;
                _warmupErrors.Remove(normalized);
                if (normalized != TtsEngineCatalog.Kokoro && _kokoro is not null)
                {
                    toDispose.Add((_kokoro, TtsEngineCatalog.Kokoro));
                    _kokoro = null;
                }

                if (normalized != TtsEngineCatalog.PocketTts && _pocket is not null)
                {
                    toDispose.Add((_pocket, TtsEngineCatalog.PocketTts));
                    _pocket = null;
                }

                if (normalized != TtsEngineCatalog.Supertonic && _supertonic is not null)
                {
                    toDispose.Add((_supertonic, TtsEngineCatalog.Supertonic));
                    _supertonic = null;
                }

                if (normalized != TtsEngineCatalog.Zonos && _zonos is not null)
                {
                    IStreamingTextToSpeech zonosToStop = _zonos;
                    _zonos = null;
                    _pendingZonosStopTask = StopAndDisposeZonosInBackground(
                        zonosToStop,
                        _pendingZonosStopTask,
                        _ownsZonosInstance);
                }
                else if (normalized == TtsEngineCatalog.Zonos
                    && _zonos is null
                    && _pendingZonosStopTask is not null)
                {
                    if (_pendingZonosStopTask.IsCompleted)
                    {
                        _pendingZonosStopTask = null;
                    }
                    else
                    {
                        _warmupErrors[TtsEngineCatalog.Zonos] = ZonosShuttingDownMessage;
                        zonosStartBlocked = true;
                    }
                }
            }

            foreach ((ITextToSpeech? engine, string key) in toDispose)
            {
                DisposeEngine(engine, key);
            }

            toDispose.Clear();
        }
        finally
        {
            _gate.Release();
        }

        PublishStateChanged();
        if (!zonosStartBlocked && ShouldWarmInBackground(normalized))
        {
            StartBackgroundWarmup(normalized, generation);
        }
    }

    private async Task WaitForPendingZonosStopAsync(Task pendingStop)
    {
        try
        {
            await pendingStop.WaitAsync(ZonosStopWaitTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _logger.LogWarning(
                "Previous ZONOS3-Mini stop task did not finish within {Seconds:0.#} seconds; refusing to start an overlapping sidecar.",
                ZonosStopWaitTimeout.TotalSeconds);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(
                ex,
                "Previous ZONOS3-Mini stop task failed before restart.");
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

        Task? pendingZonosStop = null;
        _gate.Wait();
        try
        {
            ITextToSpeech? kokoro;
            IStreamingTextToSpeech? pocket;
            IStreamingTextToSpeech? supertonic;
            IStreamingTextToSpeech? zonos;
            bool alreadyDisposed;
            lock (_stateLock)
            {
                alreadyDisposed = _disposed;
                _disposed = true;
                kokoro = _kokoro;
                pocket = _pocket;
                supertonic = _supertonic;
                zonos = _zonos;
                pendingZonosStop = _pendingZonosStopTask;
                _kokoro = null;
                _pocket = null;
                _supertonic = null;
                _zonos = null;
                _pendingZonosStopTask = null;
            }

            if (!alreadyDisposed)
            {
                DisposeEngine(kokoro, TtsEngineCatalog.Kokoro);
                DisposeEngine(pocket, TtsEngineCatalog.PocketTts);
                DisposeEngine(supertonic, TtsEngineCatalog.Supertonic);
                if (zonos is not null)
                {
                    if (_ownsZonosInstance)
                    {
                        DisposeEngine(zonos, TtsEngineCatalog.Zonos);
                    }
                    else if (zonos is ZonosTextToSpeech zonosTts)
                    {
                        try
                        {
                            zonosTts.StopAsync().Wait(TimeSpan.FromSeconds(5));
                        }
                        catch (Exception ex) when (ex is not OutOfMemoryException)
                        {
                            _logger.LogWarning(ex, "Failed to stop injected ZONOS3-Mini instance during disposal.");
                        }
                    }
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        if (pendingZonosStop is not null)
        {
            try
            {
                pendingZonosStop.Wait(TimeSpan.FromSeconds(5));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "Pending ZONOS3-Mini stop task did not complete cleanly during disposal.");
            }
        }

        _disposeCts.Dispose();
    }

    private string ResolveActiveKey()
    {
        lock (_stateLock)
        {
            return ResolveActiveKeyLocked();
        }
    }

    private string ResolveActiveKeyLocked()
    {
        string configKey = TtsEngineCatalog.NormalizeKey(_config.Tts.Engine);
        if (!string.Equals(configKey, _lastConfigEngineKey, StringComparison.Ordinal))
        {
            _lastConfigEngineKey = configKey;
            _activeEngineKey = configKey;
        }

        return _activeEngineKey;
    }

    private ITextToSpeech? GetExistingEngineLocked(string key) => key switch
    {
        TtsEngineCatalog.PocketTts => _pocket,
        TtsEngineCatalog.Supertonic => _supertonic,
        TtsEngineCatalog.Zonos => _zonos,
        _ => _kokoro,
    };

    private ITextToSpeech GetOrCreateEngineLocked(string key)
    {
        if (key == TtsEngineCatalog.PocketTts)
        {
            lock (_stateLock)
            {
                if (_pocket is not null)
                {
                    return _pocket;
                }
            }

            IStreamingTextToSpeech created = _pocketFactory();
            lock (_stateLock)
            {
                _pocket = created;
            }

            return created;
        }

        if (key == TtsEngineCatalog.Supertonic)
        {
            lock (_stateLock)
            {
                if (_supertonic is not null)
                {
                    return _supertonic;
                }
            }

            IStreamingTextToSpeech created = _supertonicFactory();
            lock (_stateLock)
            {
                _supertonic = created;
            }

            return created;
        }

        if (key == TtsEngineCatalog.Zonos)
        {
            Task? pendingStop;
            lock (_stateLock)
            {
                if (_zonos is not null)
                {
                    return _zonos;
                }

                pendingStop = _pendingZonosStopTask;
            }

            if (pendingStop is not null)
            {
                if (!pendingStop.IsCompleted)
                {
                    throw new InvalidOperationException(ZonosShuttingDownMessage);
                }

                lock (_stateLock)
                {
                    if (ReferenceEquals(_pendingZonosStopTask, pendingStop))
                    {
                        _pendingZonosStopTask = null;
                    }
                }
            }

            IStreamingTextToSpeech created = _zonosFactory();
            lock (_stateLock)
            {
                _zonos = created;
            }

            return created;
        }

        lock (_stateLock)
        {
            if (_kokoro is not null)
            {
                return _kokoro;
            }
        }

        ITextToSpeech kokoro = _kokoroFactory();
        lock (_stateLock)
        {
            _kokoro = kokoro;
        }

        return kokoro;
    }

    private bool ShouldWarmInBackground(string key)
    {
        if (key == TtsEngineCatalog.PocketTts)
        {
            IPocketTtsModelManager? manager = _pocketModelManager;
            if (manager is null)
            {
                return false;
            }

            try
            {
                PocketTtsModelStatus status = manager.GetStatus();
                if (status.State != PocketTtsDownloadState.Ready)
                {
                    return false;
                }

                string voice = TtsEngineCatalog.NormalizePocketVoice(_config.Tts.PocketVoice);
                return status.InstalledVoices.Contains(voice, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        if (key == TtsEngineCatalog.Supertonic)
        {
            ISupertonicModelManager? manager = _supertonicModelManager;
            if (manager is not null)
            {
                try
                {
                    TtsEngineDownloadStatus status = manager.GetStatus();
                    if (status.State != TtsEngineDownloadState.Ready)
                    {
                        return false;
                    }

                    string voice = TtsEngineCatalog.NormalizeSupertonicVoice(_config.Tts.SupertonicVoice);
                    return status.InstalledVoices.Contains(voice, StringComparer.OrdinalIgnoreCase);
                }
                catch (Exception)
                {
                    return false;
                }
            }

            lock (_stateLock)
            {
                return _supertonic is not null && !_supertonic.IsReady;
            }
        }

        if (key == TtsEngineCatalog.Zonos)
        {
            IZonosModelManager? manager = _zonosModelManager;
            if (manager is null)
            {
                return false;
            }

            try
            {
                return manager.AreWeightsInstalled && manager.IsServerBinaryInstalled;
            }
            catch (Exception)
            {
                return false;
            }
        }

        lock (_stateLock)
        {
            if (_kokoro is not null)
            {
                return !_kokoro.IsReady;
            }
        }

        return _isKokoroModelDownloaded();
    }

    private bool DefaultKokoroModelDownloaded()
    {
        try
        {
            var store = new KokoroModelStore(logger: _logger);
            return KokoroModelStore.IsUsable(store.ModelPath);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void StartBackgroundWarmup(string key, long generation)
    {
        CancellationToken disposeToken;
        try
        {
            disposeToken = _disposeCts.Token;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        CancellationTokenSource warmupCts;
        try
        {
            warmupCts = CancellationTokenSource.CreateLinkedTokenSource(disposeToken);
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        lock (_stateLock)
        {
            if (_disposed)
            {
                warmupCts.Dispose();
                return;
            }

            _backgroundWarmupCts = warmupCts;
            _backgroundWarmupKey = key;
        }

        Action<Func<Task>> schedule = BackgroundWorkScheduler
            ?? (static work => { _ = Task.Run(work); });
        schedule(async () =>
        {
            bool publishState = false;
            try
            {
                await _gate.WaitAsync(warmupCts.Token).ConfigureAwait(false);
                try
                {
                    bool current;
                    lock (_stateLock)
                    {
                        current = !_disposed
                            && generation == _engineGeneration
                            && string.Equals(_activeEngineKey, key, StringComparison.Ordinal);
                    }

                    if (!current)
                    {
                        return;
                    }

                    ITextToSpeech engine = GetOrCreateEngineLocked(key);
                    engine.Warmup();
                    ClearFailure(key);
                    ClearWarmupError(key);
                    lock (_stateLock)
                    {
                        publishState = !_disposed
                            && generation == _engineGeneration
                            && string.Equals(_activeEngineKey, key, StringComparison.Ordinal);
                    }
                }
                finally
                {
                    _gate.Release();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                bool current;
                lock (_stateLock)
                {
                    current = !_disposed
                        && generation == _engineGeneration
                        && string.Equals(_activeEngineKey, key, StringComparison.Ordinal);
                    if (current)
                    {
                        _warmupErrors[key] = DescribeWarmupFailure(ex);
                    }
                }

                publishState = current;
                _logger.LogWarning(
                    ex,
                    "Background warmup for TTS engine '{Engine}' failed; voice preview will stay unavailable until the engine starts.",
                    key);
            }
            finally
            {
                lock (_stateLock)
                {
                    if (ReferenceEquals(_backgroundWarmupCts, warmupCts))
                    {
                        _backgroundWarmupCts = null;
                        _backgroundWarmupKey = null;
                    }
                }

                warmupCts.Dispose();
                if (publishState)
                {
                    PublishStateChanged();
                }
            }
        });
    }

    private void CancelBackgroundWarmupLocked()
    {
        CancellationTokenSource? cts = _backgroundWarmupCts;
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void PublishStateChanged()
    {
        TtsEngineStateChange change;
        lock (_stateLock)
        {
            if (_disposed || Volatile.Read(ref _disposeRequested) != 0)
            {
                return;
            }

            TtsEngineRuntimeSnapshot snapshot = CreateRuntimeSnapshotLocked();
            change = new TtsEngineStateChange(
                snapshot.EngineKey,
                snapshot.IsReady,
                snapshot.WarmupError);
        }

        if (Volatile.Read(ref _disposeRequested) != 0)
        {
            return;
        }

        Action<TtsEngineStateChange>? handler = StateChanged;
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(change);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "TTS engine state change observer failed.");
        }
    }

    private void RecordWarmupFailure(string key, Exception ex)
    {
        lock (_stateLock)
        {
            _warmupErrors[key] = DescribeWarmupFailure(ex);
        }
    }

    private bool ClearWarmupError(string key)
    {
        lock (_stateLock)
        {
            return _warmupErrors.Remove(key);
        }
    }

    private static string DescribeWarmupFailure(Exception ex)
    {
        string message = (ex.Message ?? string.Empty).Trim();
        return message.Length > 0 ? message : ex.GetType().Name;
    }

    private void DisposeEngine(ITextToSpeech? engine, string key)
    {
        if (engine is null)
        {
            return;
        }

        try
        {
            if (engine is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to dispose TTS engine '{Engine}' cleanly.", key);
        }
    }

    private void RecordFailure(string key, string operation, Exception ex)
    {
        string failureKey = $"{key}|{ex.GetType().Name}|{ex.Message}";
        bool shouldLog;
        lock (_stateLock)
        {
            shouldLog = _loggedFailures.Add(failureKey);
        }

        if (shouldLog)
        {
            _logger.LogWarning(
                ex,
                "TTS engine '{Engine}' failed during {Operation}; skipping audio. {Message}",
                key,
                operation,
                ex.Message);
        }
        else
        {
            _logger.LogDebug(
                ex,
                "TTS engine '{Engine}' failed during {Operation} again.",
                key,
                operation);
        }
    }

    private void ClearFailure(string key)
    {
        lock (_stateLock)
        {
            _loggedFailures.RemoveWhere(
                entry => entry.StartsWith(key + "|", StringComparison.Ordinal));
        }
    }

    private Task StopAndDisposeZonosInBackground(
        IStreamingTextToSpeech zonos,
        Task? previousStopTask,
        bool disposeInstance)
    {
        return Task.Run(async () =>
        {
            if (previousStopTask is not null)
            {
                try
                {
                    await previousStopTask.ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _logger.LogWarning(ex, "Prior ZONOS3-Mini stop task failed.");
                }
            }

            try
            {
                if (zonos is ZonosTextToSpeech zonosTts)
                {
                    await zonosTts.StopAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "Failed to stop ZONOS3-Mini sidecar after switching TTS engine.");
            }
            finally
            {
                if (disposeInstance)
                {
                    DisposeEngine(zonos, TtsEngineCatalog.Zonos);
                }
            }
        });
    }

    private static IStreamingTextToSpeech CreateDefaultZonosEngine(
        AppConfig config,
        IZonosModelManager? modelManager,
        ILogger logger)
    {
        var options = new ZonosServerOptions(
            modelsDirectory: modelManager?.ModelsDirectory,
            serverExecutablePath: modelManager?.ServerExecutablePath,
            computeMode: config.Tts.ZonosUseGpu
                ? ZonosComputeMode.CudaWithCpuFallback
                : ZonosComputeMode.CpuOnly,
            idleUnloadTimeout: TimeSpan.FromMinutes(
                TtsEngineCatalog.NormalizeZonosIdleUnloadMinutes(config.Tts.ZonosIdleUnloadMinutes)));
        ZonosModelStore? store = modelManager as ZonosModelStore;
        var processManager = new ZonosServerProcessManager(options, logger: logger);
        return new ZonosTextToSpeech(
            options,
            store,
            processManager,
            logger: logger,
            defaultVoice: TtsEngineCatalog.NormalizeZonosVoice(config.Tts.ZonosVoice),
            defaultSpeed: config.Tts.Speed);
    }

    private static string NormalizeEngineKeyOrThrow(string? engineKey)
    {
        if (!TtsEngineCatalog.IsKnown(engineKey))
        {
            throw new ArgumentException(
                $"Unknown TTS engine '{engineKey}'. Expected '{TtsEngineCatalog.Kokoro}', '{TtsEngineCatalog.PocketTts}', '{TtsEngineCatalog.Supertonic}', or '{TtsEngineCatalog.Zonos}'.",
                nameof(engineKey));
        }

        return TtsEngineCatalog.NormalizeKey(engineKey);
    }

    private static SpeechPcm EmptyPcm(string? key) => new(
        [],
        DefaultSampleRate(TtsEngineCatalog.NormalizeKey(key)));

    private static int DefaultSampleRate(string key) => key switch
    {
        TtsEngineCatalog.Supertonic => SupertonicTextToSpeech.SampleRate,
        TtsEngineCatalog.Zonos => ZonosTextToSpeech.SampleRate,
        _ => PocketTextToSpeech.SampleRate,
    };

    private void ThrowIfDisposed()
    {
        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }
    }
}
