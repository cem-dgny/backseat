using Backseat.Core.Audio;
using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Windows.Audio;

/// <summary>
/// Live microphone RMS monitor, confirmation chime player, and voice preview
/// player for the Settings testers. Mic capture reuses the recorder's 16 kHz
/// mono path; chime and preview playback create short-lived players targeting
/// the selected output device without mutating shared configuration.
/// </summary>
public sealed class AudioTestService : IAudioTestService, IVoicePreviewService
{
    private const string DisposedMessage = "The audio test service is disposed.";
    private const string ChimeCue = "gear_saved";
    private static readonly TimeSpan ChimePlaybackGrace = TimeSpan.FromSeconds(2);

    private readonly ILogger _logger;
    private readonly IAudioDeviceEnumerator _devices;
    private readonly bool _ownsDevices;
    private readonly IAudioCaptureStreamFactory? _captureStreams;
    private readonly IAudioOutputSinkFactory? _outputSinks;
    private readonly ITextToSpeech? _textToSpeech;
    private readonly IVoiceActivityDetector? _vad;
    private readonly Func<string, string, string, double, CancellationToken, SpeechPcm>? _synthesizeWithEngine;
    private readonly object _micLock = new();
    private readonly object _chimeLock = new();
    private readonly object _previewLock = new();
    private readonly SemaphoreSlim _chimeSemaphore = new(1, 1);
    private readonly SemaphoreSlim _previewSemaphore = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();

    private MicSession? _mic;
    private long _micGeneration;
    private WasapiPlayer? _activeChime;
    private CancellationTokenSource? _previewCts;
    private WasapiPlayer? _activePreview;
    private long _previewGeneration;
    private volatile bool _disposed;

    public AudioTestService(
        ILogger? logger = null,
        IAudioDeviceEnumerator? devices = null,
        IAudioCaptureStreamFactory? captureStreams = null,
        IAudioOutputSinkFactory? outputSinks = null,
        ITextToSpeech? textToSpeech = null,
        IVoiceActivityDetector? vad = null,
        Func<string, string, string, double, CancellationToken, SpeechPcm>? synthesizeWithEngine = null)
    {
        _logger = logger ?? NullLogger.Instance;
        _ownsDevices = devices is null;
        _devices = devices ?? new WasapiDeviceEnumerator();
        _captureStreams = captureStreams;
        _outputSinks = outputSinks;
        _textToSpeech = textToSpeech;
        _vad = vad;
        _synthesizeWithEngine = synthesizeWithEngine;
    }

    public bool CanPreview =>
        !_disposed && _textToSpeech is not null && _textToSpeech.IsReady;

    public bool IsMicTestRunning
    {
        get
        {
            lock (_micLock)
            {
                return _mic is not null;
            }
        }
    }

    public void StartMicTest(string? inputDeviceName, Action<float> onLevel, Action<string> onError) =>
        StartMicTest(inputDeviceName, onLevel, onError, onSpeechProbability: null);

    public void StartMicTest(
        string? inputDeviceName,
        Action<float> onLevel,
        Action<string> onError,
        Action<float?>? onSpeechProbability)
    {
        ArgumentNullException.ThrowIfNull(onLevel);
        ArgumentNullException.ThrowIfNull(onError);

        StopMicTest();

        long token = 0;
        bool disposed;
        lock (_micLock)
        {
            disposed = _disposed;
            if (!disposed)
            {
                token = ++_micGeneration;
            }
        }

        if (disposed)
        {
            NotifyError(onError, DisposedMessage);
            return;
        }

        string? deviceId;
        try
        {
            deviceId = ResolveInputDeviceId(inputDeviceName);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Failed to resolve microphone test input device");
            if (IsTokenCurrent(token))
            {
                NotifyError(onError, ErrorMessage(ex, "Could not open microphone."));
            }

            return;
        }

        bool vadResetFailed = false;
        if (_vad is { IsReady: true })
        {
            try
            {
                _vad.Reset();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                vadResetFailed = true;
                _logger.LogWarning(ex, "Resetting voice activity detector for mic test failed");
            }
        }

        bool production = _captureStreams is null;
        for (int attempt = 0; ; attempt++)
        {
            IAudioCaptureStream? stream = null;
            MicSession? session = null;
            try
            {
                stream = production && attempt > 0
                    ? new WasapiRecorder.WaveInCaptureStream()
                    : CreateCaptureStream(deviceId);
                var resampler = new AudioResampler(stream.WaveFormat, PreRollAudioBuffer.SampleRate);
                session = new MicSession(
                    this,
                    stream,
                    resampler,
                    onLevel,
                    onError,
                    vadResetFailed ? null : onSpeechProbability,
                    token);
                stream.DataAvailable += session.HandleData;
                stream.RecordingStopped += session.HandleStopped;

                bool aborted;
                lock (_micLock)
                {
                    aborted = _disposed || _micGeneration != token;
                    if (!aborted)
                    {
                        session.Active = true;
                        _mic = session;
                    }
                }

                if (aborted)
                {
                    CleanupSession(session);
                    return;
                }

                try
                {
                    stream.Start();
                    return;
                }
                catch (Exception startError) when (startError is not OutOfMemoryException)
                {
                    if (production && attempt == 0)
                    {
                        _logger.LogWarning(startError, "WASAPI capture failed during mic test; falling back to WaveIn");
                        bool wasCurrent = DetachSession(session);
                        CleanupSession(session);
                        if (wasCurrent && !_disposed && IsTokenCurrent(token))
                        {
                            continue;
                        }

                        return;
                    }

                    _logger.LogWarning(startError, "Failed to start microphone test stream");
                    FailSession(session, startError);
                    return;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (session is not null)
                {
                    DetachSession(session);
                    CleanupSession(session);
                }
                else if (stream is not null)
                {
                    DisposeStream(stream);
                }

                if (production && attempt == 0)
                {
                    _logger.LogWarning(ex, "WASAPI capture failed during mic test; falling back to WaveIn");
                    if (!_disposed && IsTokenCurrent(token))
                    {
                        continue;
                    }

                    return;
                }

                _logger.LogWarning(ex, "Failed to start microphone test");
                if (IsTokenCurrent(token))
                {
                    NotifyError(onError, ErrorMessage(ex, "Could not open microphone."));
                }

                return;
            }
        }
    }

    public void StopMicTest()
    {
        MicSession? session;
        lock (_micLock)
        {
            session = _mic;
            _mic = null;
            if (session is not null)
            {
                session.Active = false;
            }

            _micGeneration++;
        }

        if (session is not null)
        {
            CleanupSession(session);
        }
    }

    public async Task<VoicePreviewResult> PlayPreviewAsync(
        VoicePreviewRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (_textToSpeech is null)
        {
            return new VoicePreviewResult(false, false, "Voice preview is unavailable.");
        }

        if (string.IsNullOrWhiteSpace(request.Voice))
        {
            return new VoicePreviewResult(false, false, "Choose a voice before testing.");
        }

        string voice = request.Voice.Trim();
        if (!double.IsFinite(request.Speed)
            || request.Speed < VoicePreviewDefaults.MinSpeed
            || request.Speed > VoicePreviewDefaults.MaxSpeed)
        {
            return new VoicePreviewResult(false, false, "TTS speed must be between 0.5 and 2.0.");
        }

        if (!double.IsFinite(request.Volume)
            || request.Volume < WasapiPlayer.MinVolume
            || request.Volume > WasapiPlayer.MaxVolume)
        {
            return new VoicePreviewResult(false, false, "TTS volume must be between 0.0 and 2.0.");
        }

        string text = string.IsNullOrWhiteSpace(request.Text)
            ? VoicePreviewDefaults.SampleText
            : request.Text;
        string? explicitEngine = string.IsNullOrWhiteSpace(request.Engine)
            ? null
            : request.Engine.Trim();
        bool useEngineSynthesis = explicitEngine is not null && _synthesizeWithEngine is not null;

        if (_disposed)
        {
            return new VoicePreviewResult(false, false, DisposedMessage);
        }

        if (!_textToSpeech.IsReady)
        {
            return new VoicePreviewResult(false, false, "Voice is still loading. Try again once TTS is ready.");
        }

        if (!useEngineSynthesis && !IsPreviewVoiceInstalled(_textToSpeech, voice))
        {
            return new VoicePreviewResult(false, false, $"Voice '{voice}' is not installed.");
        }

        StopPreview();

        ITextToSpeech tts = _textToSpeech;
        CancellationTokenSource linked;
        long generation;
        lock (_previewLock)
        {
            if (_disposed)
            {
                return new VoicePreviewResult(false, false, DisposedMessage);
            }

            generation = ++_previewGeneration;
            try
            {
                linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeCts.Token);
            }
            catch (ObjectDisposedException)
            {
                return new VoicePreviewResult(false, false, DisposedMessage);
            }

            _previewCts = linked;
        }

        using (linked)
        {
            bool acquired = false;
            try
            {
                try
                {
                    await _previewSemaphore.WaitAsync(linked.Token).ConfigureAwait(false);
                    acquired = true;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException)
                {
                    return new VoicePreviewResult(false, true);
                }
                catch (ObjectDisposedException)
                {
                    return new VoicePreviewResult(false, true);
                }

                if (ct.IsCancellationRequested)
                {
                    ct.ThrowIfCancellationRequested();
                }

                if (linked.IsCancellationRequested)
                {
                    return new VoicePreviewResult(false, true);
                }

                SpeechPcm pcm;
                try
                {
                    double speed = request.Speed;
                    if (useEngineSynthesis)
                    {
                        Func<string, string, string, double, CancellationToken, SpeechPcm>
                            synthesizeWithEngine = _synthesizeWithEngine!;
                        string engineKey = explicitEngine!;
                        pcm = await Task.Run(
                            () =>
                            {
                                linked.Token.ThrowIfCancellationRequested();
                                return synthesizeWithEngine(engineKey, text, voice, speed, linked.Token);
                            },
                            linked.Token).ConfigureAwait(false);
                    }
                    else
                    {
                        pcm = await Task.Run(
                            () =>
                            {
                                linked.Token.ThrowIfCancellationRequested();
                                return tts.SynthesizeWith(text, voice, speed);
                            },
                            linked.Token).ConfigureAwait(false);
                    }

                    linked.Token.ThrowIfCancellationRequested();
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException)
                {
                    return new VoicePreviewResult(false, true);
                }
                catch (ObjectDisposedException) when (_disposed)
                {
                    return new VoicePreviewResult(false, true);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _logger.LogWarning(ex, "Voice preview synthesis failed");
                    return new VoicePreviewResult(
                        false,
                        false,
                        $"Could not synthesize the voice preview: {ex.Message}");
                }

                if (pcm is null || pcm.Samples.Length == 0)
                {
                    return new VoicePreviewResult(false, false, "Voice preview produced no audio.");
                }

                WasapiPlayer? player = null;
                try
                {
                    string? deviceId = ResolveOutputDeviceId(request.OutputDevice);
                    player = new WasapiPlayer(
                        new AudioConfig(),
                        _logger,
                        pcm.SampleRate,
                        _devices,
                        _outputSinks,
                        deviceId);
                    player.SetVolume(request.Volume);
                    lock (_previewLock)
                    {
                        if (_disposed || generation != _previewGeneration)
                        {
                            return new VoicePreviewResult(false, true);
                        }

                        _activePreview = player;
                    }

                    TimeSpan timeout = TimeSpan.FromSeconds(pcm.Samples.Length / (double)pcm.SampleRate)
                        + ChimePlaybackGrace;
                    player.Start();
                    player.Enqueue(pcm);
                    bool completed = await player.WaitUntilDoneAsync(timeout, linked.Token)
                        .ConfigureAwait(false);
                    if (linked.IsCancellationRequested)
                    {
                        if (ct.IsCancellationRequested)
                        {
                            ct.ThrowIfCancellationRequested();
                        }

                        return new VoicePreviewResult(false, true);
                    }

                    if (!completed)
                    {
                        _logger.LogWarning(
                            "Voice preview playback timed out after {Seconds:0.#}s",
                            timeout.TotalSeconds);
                        return new VoicePreviewResult(false, false, "Voice preview timed out.");
                    }

                    return new VoicePreviewResult(true);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException)
                {
                    try
                    {
                        player?.Cancel();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Cancelling voice preview player failed");
                    }

                    return new VoicePreviewResult(false, true);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _logger.LogWarning(ex, "Voice preview playback failed");
                    return new VoicePreviewResult(
                        false,
                        false,
                        $"Could not play the voice preview: {ex.Message}");
                }
                finally
                {
                    lock (_previewLock)
                    {
                        if (ReferenceEquals(_activePreview, player))
                        {
                            _activePreview = null;
                        }
                    }

                    if (player is not null)
                    {
                        try
                        {
                            player.Close();
                        }
                        catch (Exception ex)
                        {
                            _logger.LogDebug(ex, "Closing voice preview player failed");
                        }
                    }
                }
            }
            finally
            {
                lock (_previewLock)
                {
                    if (ReferenceEquals(_previewCts, linked))
                    {
                        _previewCts = null;
                    }
                }

                if (acquired)
                {
                    try
                    {
                        _previewSemaphore.Release();
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                }
            }
        }
    }

    private bool IsPreviewVoiceInstalled(ITextToSpeech tts, string voice)
    {
        IReadOnlyList<VoiceOption> voices;
        try
        {
            voices = tts.ListVoices();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Could not list installed voices for voice preview");
            return true;
        }

        if (voices is null || voices.Count == 0)
        {
            return true;
        }

        foreach (VoiceOption option in voices)
        {
            if (option is not null
                && string.Equals(option.Id?.Trim(), voice, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public void StopPreview()
    {
        CancellationTokenSource? cts;
        WasapiPlayer? player;
        lock (_previewLock)
        {
            _previewGeneration++;
            cts = _previewCts;
            _previewCts = null;
            player = _activePreview;
            _activePreview = null;
        }

        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        if (player is not null)
        {
            try
            {
                player.Cancel();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Cancelling voice preview playback failed");
            }
        }
    }

    public async Task PlayTestChimeAsync(string? outputDeviceName, double volume, CancellationToken ct = default)
    {
        double clamped = ChimeSynth.ClampVolume(volume);
        if (clamped <= 0.0)
        {
            return;
        }

        CancellationTokenSource linked;
        lock (_chimeLock)
        {
            if (_disposed)
            {
                return;
            }

            linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeCts.Token);
        }

        using (linked)
        {
            bool acquired = false;
            try
            {
                try
                {
                    await _chimeSemaphore.WaitAsync(linked.Token).ConfigureAwait(false);
                    acquired = true;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }

                if (ct.IsCancellationRequested)
                {
                    ct.ThrowIfCancellationRequested();
                }

                SpeechPcm pcm = ChimeSynth.SynthesizeSpeechCue(ChimeCue, clamped);
                if (pcm.Samples.Length == 0)
                {
                    return;
                }

                pcm = pcm with { ApplyTtsVolume = false };
                TimeSpan timeout = TimeSpan.FromSeconds(pcm.Samples.Length / (double)pcm.SampleRate)
                    + ChimePlaybackGrace;
                WasapiPlayer? player = null;
                try
                {
                    string? deviceId = ResolveOutputDeviceId(outputDeviceName);
                    player = new WasapiPlayer(
                        new AudioConfig(),
                        _logger,
                        ChimeSynth.SampleRate,
                        _devices,
                        _outputSinks,
                        deviceId);
                    lock (_chimeLock)
                    {
                        if (_disposed)
                        {
                            return;
                        }

                        _activeChime = player;
                    }

                    player.Start();
                    player.Enqueue(pcm);
                    bool completed = await player.WaitUntilDoneAsync(timeout, linked.Token)
                        .ConfigureAwait(false);
                    if (!completed && !linked.Token.IsCancellationRequested)
                    {
                        _logger.LogWarning(
                            "Audio test chime playback timed out after {Seconds:0.#}s",
                            timeout.TotalSeconds);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _logger.LogWarning(ex, "Audio test chime playback failed");
                }
                finally
                {
                    lock (_chimeLock)
                    {
                        if (ReferenceEquals(_activeChime, player))
                        {
                            _activeChime = null;
                        }
                    }

                    if (player is not null)
                    {
                        try
                        {
                            player.Close();
                        }
                        catch (Exception ex)
                        {
                            _logger.LogDebug(ex, "Closing chime player failed");
                        }
                    }
                }
            }
            finally
            {
                if (acquired)
                {
                    try
                    {
                        _chimeSemaphore.Release();
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                }
            }
        }
    }

    public void Dispose()
    {
        MicSession? session;
        lock (_micLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            session = _mic;
            _mic = null;
            if (session is not null)
            {
                session.Active = false;
            }

            _micGeneration++;
        }

        StopPreview();

        lock (_chimeLock)
        {
            _activeChime?.Cancel();
            try
            {
                _disposeCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        if (session is not null)
        {
            CleanupSession(session);
        }

        try
        {
            _chimeSemaphore.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            _previewSemaphore.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            _disposeCts.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }

        if (_ownsDevices)
        {
            try
            {
                _devices.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Disposing audio device enumerator failed");
            }
        }
    }

    private string? ResolveInputDeviceId(string? inputDeviceName)
    {
        string trimmed = (inputDeviceName ?? string.Empty).Trim();
        if (trimmed.Length > 0)
        {
            IReadOnlyList<AudioEndpoint> endpoints = _devices.Enumerate(AudioEndpointFlow.Capture);
            AudioDeviceSelection selection = WasapiDevices.Resolve(endpoints, trimmed, AudioEndpointFlow.Capture);
            return selection.Endpoint?.Id;
        }

        foreach (AudioEndpointRole role in new[]
                 {
                     AudioEndpointRole.Communications,
                     AudioEndpointRole.Console,
                 })
        {
            try
            {
                AudioEndpoint? endpoint = _devices.GetDefault(AudioEndpointFlow.Capture, role);
                if (!WasapiDevices.IsUnusableEndpoint(endpoint))
                {
                    return endpoint!.Id;
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not resolve default input endpoint for {Role}", role);
            }
        }

        return null;
    }

    private string? ResolveOutputDeviceId(string? outputDeviceName)
    {
        string trimmed = (outputDeviceName ?? string.Empty).Trim();
        if (trimmed.Length > 0)
        {
            IReadOnlyList<AudioEndpoint> endpoints = _devices.Enumerate(AudioEndpointFlow.Render);
            AudioDeviceSelection selection = WasapiDevices.Resolve(endpoints, trimmed, AudioEndpointFlow.Render);
            return selection.Endpoint?.Id;
        }

        foreach (AudioEndpointRole role in new[]
                 {
                     AudioEndpointRole.Communications,
                     AudioEndpointRole.Console,
                 })
        {
            try
            {
                AudioEndpoint? endpoint = _devices.GetDefault(AudioEndpointFlow.Render, role);
                if (!WasapiDevices.IsUnusableEndpoint(endpoint))
                {
                    return endpoint!.Id;
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not resolve default output endpoint for {Role}", role);
            }
        }

        return null;
    }

    private IAudioCaptureStream CreateCaptureStream(string? deviceId)
    {
        if (_captureStreams is not null)
        {
            return _captureStreams.Create(deviceId);
        }

        return new WasapiRecorder.WasapiCaptureStream(deviceId);
    }

    private void ProcessData(MicSession session, ReadOnlySpan<byte> data)
    {
        List<(Action<float> OnLevel, float Level, Action<float?>? OnSpeech, float? Probability)>? blocks = null;
        lock (_micLock)
        {
            if (!IsSessionActiveLocked(session))
            {
                return;
            }

            float[] resampled;
            try
            {
                resampled = session.Resampler.Process(data);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Mic test resampling failed");
                return;
            }

            int offset = 0;
            while (offset < resampled.Length)
            {
                int room = session.BlockBuffer.Length - session.BlockFill;
                if (room <= 0)
                {
                    session.BlockFill = 0;
                    room = session.BlockBuffer.Length;
                }

                int take = Math.Min(room, resampled.Length - offset);
                Array.Copy(resampled, offset, session.BlockBuffer, session.BlockFill, take);
                session.BlockFill += take;
                offset += take;

                if (session.BlockFill == session.BlockBuffer.Length)
                {
                    session.BlockFill = 0;
                    if (!IsSessionActiveLocked(session))
                    {
                        return;
                    }

                    double rms = AudioLevelMeter.ComputeRms(session.BlockBuffer);
                    float level = double.IsFinite(rms) ? (float)Math.Clamp(rms, 0.0, 1.0) : 0f;
                    float? probability = null;
                    Action<float?>? onSpeech = null;
                    if (_vad is { IsReady: true } && session.OnSpeechProbability is not null)
                    {
                        onSpeech = session.OnSpeechProbability;
                        ConvertBlockToPcm16(session.BlockBuffer, session.Pcm16Buffer);
                        try
                        {
                            float? raw = _vad.EvaluateFrame(session.Pcm16Buffer);
                            if (raw is float p && float.IsFinite(p))
                            {
                                probability = Math.Clamp(p, 0f, 1f);
                            }
                        }
                        catch (Exception ex) when (ex is not OutOfMemoryException)
                        {
                            _logger.LogWarning(ex, "Mic test voice activity evaluation failed");
                        }
                    }

                    blocks ??= new List<(Action<float>, float, Action<float?>?, float?)>(1);
                    blocks.Add((session.OnLevel, level, onSpeech, probability));
                }
            }
        }

        if (blocks is null)
        {
            return;
        }

        foreach ((Action<float> onLevel, float level, Action<float?>? onSpeech, float? probability) in blocks)
        {
            if (!IsSessionActive(session))
            {
                return;
            }

            try
            {
                onLevel(level);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Mic test level callback failed");
            }

            if (onSpeech is null)
            {
                continue;
            }

            if (!IsSessionActive(session))
            {
                return;
            }

            try
            {
                onSpeech(probability);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Mic test speech probability callback failed");
            }
        }
    }

    private static void ConvertBlockToPcm16(float[] source, short[] destination)
    {
        for (int i = 0; i < source.Length; i++)
        {
            float sample = source[i];
            destination[i] = float.IsFinite(sample)
                ? (short)Math.Clamp((int)MathF.Round(sample * 32767f), -32768, 32767)
                : (short)0;
        }
    }

    private void ProcessStopped(MicSession session, Exception? error)
    {
        Action<string>? onError = null;
        string? message = null;
        lock (_micLock)
        {
            if (!IsSessionActiveLocked(session))
            {
                return;
            }

            session.Active = false;
            _mic = null;
            _micGeneration++;
            if (error is not null)
            {
                onError = session.OnError;
                message = ErrorMessage(error, "Microphone stopped unexpectedly.");
            }
        }

        CleanupSession(session);
        if (onError is not null)
        {
            NotifyError(onError, message!);
        }
    }

    private void FailSession(MicSession session, Exception error)
    {
        string message = ErrorMessage(error, "Could not open microphone.");
        Action<string>? onError = null;
        lock (_micLock)
        {
            if (ReferenceEquals(_mic, session) && session.Active && !_disposed)
            {
                _mic = null;
                session.Active = false;
                _micGeneration++;
                onError = session.OnError;
            }
        }

        CleanupSession(session);
        if (onError is not null)
        {
            NotifyError(onError, message);
        }
    }

    private bool DetachSession(MicSession session)
    {
        lock (_micLock)
        {
            if (ReferenceEquals(_mic, session))
            {
                _mic = null;
                session.Active = false;
                return true;
            }
        }

        session.Active = false;
        return false;
    }

    private bool IsSessionActive(MicSession session)
    {
        lock (_micLock)
        {
            return IsSessionActiveLocked(session);
        }
    }

    private bool IsSessionActiveLocked(MicSession session) =>
        !_disposed &&
        session.Active &&
        ReferenceEquals(_mic, session) &&
        session.Generation == _micGeneration;

    private bool IsTokenCurrent(long token)
    {
        lock (_micLock)
        {
            return !_disposed && _micGeneration == token;
        }
    }

    private void CleanupSession(MicSession session)
    {
        try
        {
            session.Stream.DataAvailable -= session.HandleData;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Detaching mic test data handler failed");
        }

        try
        {
            session.Stream.RecordingStopped -= session.HandleStopped;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Detaching mic test stopped handler failed");
        }

        try
        {
            session.Stream.Stop();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Stopping microphone test stream failed");
        }

        DisposeStream(session.Stream);
    }

    private void DisposeStream(IAudioCaptureStream stream)
    {
        try
        {
            stream.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Disposing microphone test stream failed");
        }
    }

    private void NotifyError(Action<string> onError, string message)
    {
        try
        {
            onError(message);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Mic test error callback failed");
        }
    }

    private static string ErrorMessage(Exception error, string fallback)
    {
        string message = (error.Message ?? string.Empty).Trim();
        return message.Length > 0 ? message : fallback;
    }

    private sealed class MicSession
    {
        private readonly AudioTestService _owner;

        public MicSession(
            AudioTestService owner,
            IAudioCaptureStream stream,
            AudioResampler resampler,
            Action<float> onLevel,
            Action<string> onError,
            Action<float?>? onSpeechProbability,
            long generation)
        {
            _owner = owner;
            Stream = stream;
            Resampler = resampler;
            OnLevel = onLevel;
            OnError = onError;
            OnSpeechProbability = onSpeechProbability;
            Generation = generation;
        }

        public long Generation { get; }

        public IAudioCaptureStream Stream { get; }

        public AudioResampler Resampler { get; }

        public Action<float> OnLevel { get; }

        public Action<string> OnError { get; }

        public Action<float?>? OnSpeechProbability { get; }

        public float[] BlockBuffer { get; } = new float[PreRollAudioBuffer.BlockSize];

        public short[] Pcm16Buffer { get; } = new short[PreRollAudioBuffer.BlockSize];

        public int BlockFill;

        public volatile bool Active;

        public void HandleData(ReadOnlySpan<byte> data) => _owner.ProcessData(this, data);

        public void HandleStopped(IAudioCaptureStream source, Exception? error) =>
            _owner.ProcessStopped(this, error);
    }
}
