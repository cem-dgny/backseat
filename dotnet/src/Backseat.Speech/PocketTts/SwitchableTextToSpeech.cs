using Backseat.Core.Contracts;
using Backseat.Speech.Kokoro;
using Backseat.Speech.Supertonic;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Speech.PocketTts;

/// <summary>
/// Routes all text-to-speech calls to the active engine configured in
/// <c>config.Tts.Engine</c>, supports live switching between Kokoro, Pocket
/// TTS, and Supertonic 3 without restart, disposes the engine that becomes
/// inactive to reclaim RAM, and isolates missing-model failures so speaking
/// turns fail soft instead of stranding push-to-talk state.
/// </summary>
public sealed class SwitchableTextToSpeech : IStreamingTextToSpeech, IDisposable
{
    private readonly AppConfig _config;
    private readonly Func<ITextToSpeech> _kokoroFactory;
    private readonly Func<IStreamingTextToSpeech> _pocketFactory;
    private readonly Func<IStreamingTextToSpeech> _supertonicFactory;
    private readonly IPocketTtsModelManager? _pocketModelManager;
    private readonly ISupertonicModelManager? _supertonicModelManager;
    private readonly Func<bool> _isKokoroModelDownloaded;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly object _stateLock = new();
    private readonly HashSet<string> _loggedFailures = new(StringComparer.Ordinal);
    private ITextToSpeech? _kokoro;
    private IStreamingTextToSpeech? _pocket;
    private IStreamingTextToSpeech? _supertonic;
    private string _activeEngineKey;
    private string _lastConfigEngineKey;
    private bool _disposed;
    private int _disposeRequested;

    public SwitchableTextToSpeech(
        AppConfig config,
        Func<ITextToSpeech>? kokoroFactory = null,
        Func<IStreamingTextToSpeech>? pocketFactory = null,
        ILogger? logger = null,
        IPocketTtsModelManager? pocketModelManager = null,
        Func<bool>? isKokoroModelDownloaded = null,
        Func<IStreamingTextToSpeech>? supertonicFactory = null,
        ISupertonicModelManager? supertonicModelManager = null)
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

        _pocketModelManager = pocketModelManager;
        _supertonicModelManager = supertonicModelManager;
        _kokoroFactory = kokoroFactory ?? (() => new KokoroTextToSpeech(config, _logger));
        _pocketFactory = pocketFactory
            ?? (() => new PocketTextToSpeech(config, _pocketModelManager, _logger));
        _supertonicFactory = supertonicFactory
            ?? (() => new SupertonicTextToSpeech(config, _supertonicModelManager, _logger));
        _isKokoroModelDownloaded = isKokoroModelDownloaded ?? DefaultKokoroModelDownloaded;
        _activeEngineKey = TtsEngineCatalog.NormalizeKey(config.Tts.Engine);
        _lastConfigEngineKey = _activeEngineKey;
    }

    public string ActiveEngineKey
    {
        get
        {
            lock (_stateLock)
            {
                return ResolveActiveKeyLocked();
            }
        }
    }

    public string Voice
    {
        get
        {
            lock (_stateLock)
            {
                string key = ResolveActiveKeyLocked();
                ITextToSpeech? engine = GetExistingEngineLocked(key);
                if (engine is not null)
                {
                    return engine.Voice;
                }

                return key switch
                {
                    TtsEngineCatalog.PocketTts => TtsEngineCatalog.NormalizePocketVoice(_config.Tts.PocketVoice),
                    TtsEngineCatalog.Supertonic => TtsEngineCatalog.NormalizeSupertonicVoice(_config.Tts.SupertonicVoice),
                    _ => _config.Tts.Voice,
                };
            }
        }
    }

    public string ConfiguredDevice
    {
        get
        {
            lock (_stateLock)
            {
                string key = ResolveActiveKeyLocked();
                if (TtsEngineCatalog.IsCpuOnly(key))
                {
                    return "cpu";
                }

                return _kokoro is not null
                    ? _kokoro.ConfiguredDevice
                    : SpeechPaths.NormalizeDevice(_config.Tts.Device);
            }
        }
    }

    public string ActiveDevice
    {
        get
        {
            lock (_stateLock)
            {
                string key = ResolveActiveKeyLocked();
                if (TtsEngineCatalog.IsCpuOnly(key))
                {
                    return "cpu";
                }

                return _kokoro?.ActiveDevice ?? "cpu";
            }
        }
    }

    public bool IsReady
    {
        get
        {
            lock (_stateLock)
            {
                string key = ResolveActiveKeyLocked();
                return GetExistingEngineLocked(key)?.IsReady ?? false;
            }
        }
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
        _gate.Wait();
        try
        {
            ThrowIfDisposed();
            string key = ResolveActiveKey();
            ITextToSpeech engine = GetOrCreateEngineLocked(key);
            engine.Warmup(progress);
            ClearFailure(key);
        }
        finally
        {
            _gate.Release();
        }
    }

    public SpeechPcm Synthesize(string text) =>
        SynthesizeWith(text, Voice, _config.Tts.Speed);

    public SpeechPcm SynthesizeWith(string text, string voice, double speed)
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
                SpeechPcm pcm = engine.SynthesizeWith(text, voice, speed);
                ClearFailure(key);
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
        _gate.Wait(cancellationToken);
        try
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            string key = ResolveActiveKey();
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
        _gate.Wait(ct);
        try
        {
            ThrowIfDisposed();
            ct.ThrowIfCancellationRequested();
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
                    return new SpeechPcm(samples.ToArray(), sampleRate);
                }

                SpeechPcm pcm = engine.SynthesizeWith(text, voice, speed);
                ct.ThrowIfCancellationRequested();
                ClearFailure(normalized);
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
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        var toDispose = new List<(ITextToSpeech? Engine, string Key)>(2);
        try
        {
            ThrowIfDisposed();
            lock (_stateLock)
            {
                _activeEngineKey = normalized;
                _lastConfigEngineKey = TtsEngineCatalog.NormalizeKey(_config.Tts.Engine);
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

        if (ShouldWarmInBackground(normalized))
        {
            StartBackgroundWarmup(normalized);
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

        _gate.Wait();
        try
        {
            ITextToSpeech? kokoro;
            IStreamingTextToSpeech? pocket;
            IStreamingTextToSpeech? supertonic;
            bool alreadyDisposed;
            lock (_stateLock)
            {
                alreadyDisposed = _disposed;
                _disposed = true;
                kokoro = _kokoro;
                pocket = _pocket;
                supertonic = _supertonic;
                _kokoro = null;
                _pocket = null;
                _supertonic = null;
            }

            if (!alreadyDisposed)
            {
                DisposeEngine(kokoro, TtsEngineCatalog.Kokoro);
                DisposeEngine(pocket, TtsEngineCatalog.PocketTts);
                DisposeEngine(supertonic, TtsEngineCatalog.Supertonic);
            }
        }
        finally
        {
            _gate.Release();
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

    private void StartBackgroundWarmup(string key)
    {
        CancellationToken token;
        try
        {
            token = _disposeCts.Token;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await _gate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    lock (_stateLock)
                    {
                        if (_disposed)
                        {
                            return;
                        }
                    }

                    ITextToSpeech engine = GetOrCreateEngineLocked(key);
                    engine.Warmup();
                    ClearFailure(key);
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
            catch (Exception ex)
            {
                _logger.LogDebug(
                    ex,
                    "Background warmup for TTS engine '{Engine}' did not complete.",
                    key);
            }
        });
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

    private static string NormalizeEngineKeyOrThrow(string? engineKey)
    {
        if (!TtsEngineCatalog.IsKnown(engineKey))
        {
            throw new ArgumentException(
                $"Unknown TTS engine '{engineKey}'. Expected '{TtsEngineCatalog.Kokoro}', '{TtsEngineCatalog.PocketTts}', or '{TtsEngineCatalog.Supertonic}'.",
                nameof(engineKey));
        }

        return TtsEngineCatalog.NormalizeKey(engineKey);
    }

    private static SpeechPcm EmptyPcm(string? key) => new(
        [],
        DefaultSampleRate(TtsEngineCatalog.NormalizeKey(key)));

    private static int DefaultSampleRate(string key) => key == TtsEngineCatalog.Supertonic
        ? SupertonicTextToSpeech.SampleRate
        : PocketTextToSpeech.SampleRate;

    private void ThrowIfDisposed()
    {
        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }
    }
}
