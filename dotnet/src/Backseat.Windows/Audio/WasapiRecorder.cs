using System.Diagnostics;
using Backseat.Core.Audio;
using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudioRecorder = NAudio.Wave.WasapiRecorder;
using NAudioRecorderBuilder = NAudio.Wave.WasapiRecorderBuilder;

namespace Backseat.Windows.Audio;

public delegate void AudioCaptureDataHandler(ReadOnlySpan<byte> data);

/// <summary>
/// Testable capture stream seam. Production uses a WASAPI shared-mode
/// recorder with a WaveIn fallback.
/// </summary>
public interface IAudioCaptureStream : IDisposable
{
    WaveFormat WaveFormat { get; }

    event AudioCaptureDataHandler? DataAvailable;

    event Action<IAudioCaptureStream, Exception?>? RecordingStopped;

    void Start();

    void Stop();
}

public interface IAudioCaptureStreamFactory
{
    IAudioCaptureStream Create(string? deviceId);
}

/// <summary>
/// Push-to-talk microphone recorder. Captures device audio, resamples it to
/// 16 kHz mono float32, feeds a pre-roll ring buffer, raises live RMS levels
/// while recording, and enforces max_record_s including pre-roll.
/// </summary>
public sealed class WasapiRecorder : IAudioRecorder, IAudioFrameSource
{
    private readonly AudioConfig _config;
    private readonly ILogger _logger;
    private readonly IAudioDeviceEnumerator _devices;
    private readonly IAudioCaptureStreamFactory? _streamFactory;
    private readonly PreRollAudioBuffer _buffer;
    private readonly object _lifecycleLock = new();
    private readonly object _stateLock = new();
    private readonly float[] _blockBuffer = new float[PreRollAudioBuffer.BlockSize];
    private static readonly int[] RecoveryDelaysMs = [0, 50, 150];

    private IAudioCaptureStream? _stream;
    private AudioResampler? _resampler;
    private volatile bool _streamRunning;
    private volatile bool _disposed;
    private bool _recording;
    private bool _idleMonitoring;
    private int _blockFill;
    private long _recordingStartedTimestamp;

    public WasapiRecorder(
        AudioConfig config,
        ILogger? logger = null,
        IAudioDeviceEnumerator? devices = null,
        IAudioCaptureStreamFactory? streams = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
        _logger = logger ?? NullLogger.Instance;
        _devices = devices ?? new WasapiDeviceEnumerator();
        _streamFactory = streams;
        _buffer = new PreRollAudioBuffer(config);
    }

    public event Action<double, double>? LevelChanged;

    public event AudioFrameHandler? FrameCaptured;

    public event Action<ReadOnlyMemory<short>>? IdleFrameCaptured;

    public void SetIdleFrameMonitoring(bool enabled)
    {
        lock (_stateLock)
        {
            _idleMonitoring = enabled;
        }
    }

    public void StartStream()
    {
        lock (_lifecycleLock)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(WasapiRecorder));
            }

            if (_stream is not null && _streamRunning)
            {
                return;
            }

            if (_stream is not null)
            {
                IAudioCaptureStream stale = _stream;
                _stream = null;
                _streamRunning = false;
                DetachAndDisposeStream(stale);
            }

            string? deviceId = ResolveInputDeviceId(useConfiguredDevice: true);
            IAudioCaptureStream stream = StartNewStream(deviceId);

            _stream = stream;
            _streamRunning = true;
        }
    }

    public void ReloadInputDevice(string inputDevice)
    {
        string normalized = (inputDevice ?? string.Empty).Trim();
        IAudioCaptureStream? stale;
        bool shouldRestart;
        lock (_lifecycleLock)
        {
            _config.InputDevice = normalized;
            if (_disposed)
            {
                return;
            }

            stale = _stream;
            shouldRestart = stale is not null && _streamRunning;
            _stream = null;
            _streamRunning = false;
        }

        if (stale is not null)
        {
            DetachAndDisposeStream(stale);
        }

        lock (_stateLock)
        {
            _recording = false;
            _blockFill = 0;
            _resampler = null;
            _buffer.Reset();
        }

        if (!shouldRestart)
        {
            return;
        }

        try
        {
            StartStream();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_disposed || ex is ObjectDisposedException)
            {
                return;
            }

            _logger.LogWarning(
                ex,
                "Configured input audio device '{Device}' is unavailable; falling back to default input device",
                DescribeInputDevice(normalized));
            StartFallbackStream(normalized);
        }
    }

    private IAudioCaptureStream StartNewStream(string? deviceId)
    {
        if (_streamFactory is not null)
        {
            try
            {
                return PrepareAndStart(_streamFactory.Create(deviceId));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to start audio capture stream");
                throw;
            }
        }

        try
        {
            return PrepareAndStart(new WasapiCaptureStream(deviceId));
        }
        catch (Exception wasapiError)
        {
            _logger.LogWarning(wasapiError, "WASAPI capture failed; falling back to WaveIn");
            try
            {
                return PrepareAndStart(new WaveInCaptureStream());
            }
            catch (Exception fallbackError)
            {
                _logger.LogError(fallbackError, "WaveIn capture fallback failed");
                throw new InvalidOperationException(
                    "Failed to start audio capture input stream.",
                    fallbackError);
            }
        }
    }

    private void StartFallbackStream(string requestedDevice)
    {
        IAudioCaptureStream? stale = null;
        lock (_lifecycleLock)
        {
            if (_disposed || (_stream is not null && _streamRunning))
            {
                return;
            }

            if (_stream is not null)
            {
                stale = _stream;
                _stream = null;
                _streamRunning = false;
            }
        }

        if (stale is not null)
        {
            DetachAndDisposeStream(stale);
        }

        lock (_lifecycleLock)
        {
            if (_disposed || (_stream is not null && _streamRunning))
            {
                return;
            }

            try
            {
                string? deviceId = ResolveInputDeviceId(useConfiguredDevice: false);
                IAudioCaptureStream stream = StartNewStream(deviceId);
                _stream = stream;
                _streamRunning = true;
                _logger.LogInformation(
                    "Reloaded input audio device using the default device after '{Device}' was unavailable",
                    DescribeInputDevice(requestedDevice));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogError(ex, "Failed to start default input audio device after reload");
            }
        }
    }

    private static string DescribeInputDevice(string? device)
    {
        string trimmed = (device ?? string.Empty).Trim();
        return trimmed.Length == 0 ? "Default" : trimmed;
    }

    public void BeginRecording()
    {
        BeginRecordingCore(includePreroll: true);
    }

    public void BeginRecordingWithoutPreroll()
    {
        BeginRecordingCore(includePreroll: false);
    }

    private void BeginRecordingCore(bool includePreroll)
    {
        if (_disposed)
        {
            return;
        }

        if (!_streamRunning || _stream is null)
        {
            if (!TryRestartStream())
            {
                _logger.LogError("Cannot begin recording: audio capture stream is not running and could not be restarted.");
                lock (_stateLock)
                {
                    _recording = false;
                    _blockFill = 0;
                    _buffer.Reset();
                }

                throw new InvalidOperationException(
                    "Audio capture stream is not running and could not be restarted.");
            }
        }

        lock (_stateLock)
        {
            if (_disposed || _recording)
            {
                return;
            }

            if (_blockFill > 0)
            {
                _buffer.PushBlock(_blockBuffer.AsSpan(0, _blockFill));
                _blockFill = 0;
            }

            _recording = true;
            _recordingStartedTimestamp = Stopwatch.GetTimestamp();
            _buffer.BeginRecording(includePreroll);
        }
    }

    public float[] EndRecording()
    {
        lock (_stateLock)
        {
            if (_disposed)
            {
                return [];
            }

            if (_recording)
            {
                if (_blockFill > 0)
                {
                    _buffer.PushBlock(_blockBuffer.AsSpan(0, _blockFill));
                    _blockFill = 0;
                }

                _recording = false;
            }

            return _buffer.EndRecording();
        }
    }

    public void Dispose()
    {
        IAudioCaptureStream? stream;
        lock (_lifecycleLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            stream = _stream;
            _stream = null;
            _streamRunning = false;
        }

        lock (_stateLock)
        {
            _resampler = null;
            _recording = false;
            _blockFill = 0;
            _buffer.Reset();
        }

        if (stream is not null)
        {
            DetachAndDisposeStream(stream);
        }
    }

    private IAudioCaptureStream PrepareAndStart(IAudioCaptureStream stream)
    {
        AudioResampler resampler;
        try
        {
            resampler = new AudioResampler(stream.WaveFormat, PreRollAudioBuffer.SampleRate);
        }
        catch
        {
            stream.Dispose();
            throw;
        }

        stream.DataAvailable += OnCaptureData;
        stream.RecordingStopped += OnCaptureStopped;
        lock (_stateLock)
        {
            _resampler = resampler;
            _blockFill = 0;
        }

        try
        {
            stream.Start();
            return stream;
        }
        catch
        {
            stream.DataAvailable -= OnCaptureData;
            stream.RecordingStopped -= OnCaptureStopped;
            lock (_stateLock)
            {
                if (ReferenceEquals(_resampler, resampler))
                {
                    _resampler = null;
                }
            }

            try
            {
                stream.Dispose();
            }
            catch
            {
            }

            throw;
        }
    }

    private void DetachAndDisposeStream(IAudioCaptureStream stream)
    {
        stream.DataAvailable -= OnCaptureData;
        stream.RecordingStopped -= OnCaptureStopped;
        try
        {
            stream.Stop();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Stopping input stream failed");
        }

        try
        {
            stream.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Disposing input stream failed");
        }
    }

    private void OnCaptureData(ReadOnlySpan<byte> data)
    {
        List<(double Level, double ElapsedSeconds)>? levels = null;
        List<float[]>? frames = null;
        List<short[]>? idleFrames = null;
        lock (_stateLock)
        {
            if (_disposed || _resampler is null)
            {
                return;
            }

            float[] resampled;
            try
            {
                resampled = _resampler.Process(data);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Audio capture resampling failed");
                return;
            }

            int offset = 0;
            while (offset < resampled.Length)
            {
                int take = Math.Min(_blockBuffer.Length - _blockFill, resampled.Length - offset);
                Array.Copy(resampled, offset, _blockBuffer, _blockFill, take);
                _blockFill += take;
                offset += take;
                if (_blockFill == _blockBuffer.Length)
                {
                    PushCompleteBlockLocked(ref levels, ref frames, ref idleFrames);
                    _blockFill = 0;
                }
            }
        }

        if (idleFrames is { Count: > 0 })
        {
            foreach (short[] frame in idleFrames)
            {
                RaiseIdleFrameCaptured(frame);
            }
        }

        if (frames is { Count: > 0 })
        {
            foreach (float[] frame in frames)
            {
                RaiseFrameCaptured(frame);
            }
        }

        if (levels is { Count: > 0 })
        {
            foreach ((double level, double elapsed) in levels)
            {
                RaiseLevelChanged(level, elapsed);
            }
        }
    }

    private void PushCompleteBlockLocked(
        ref List<(double Level, double ElapsedSeconds)>? levels,
        ref List<float[]>? frames,
        ref List<short[]>? idleFrames)
    {
        ReadOnlySpan<float> block = _blockBuffer;
        _buffer.PushBlock(block);
        if (!_recording)
        {
            if (_idleMonitoring)
            {
                short[] idle = new short[block.Length];
                for (int i = 0; i < block.Length; i++)
                {
                    float sample = block[i];
                    idle[i] = float.IsFinite(sample)
                        ? (short)Math.Clamp((int)MathF.Round(sample * 32767f), -32768, 32767)
                        : (short)0;
                }

                idleFrames ??= new List<short[]>(1);
                idleFrames.Add(idle);
            }

            return;
        }

        double elapsed = Stopwatch.GetElapsedTime(_recordingStartedTimestamp).TotalSeconds;
        double level = AudioLevelMeter.ComputeLevel(block);
        levels ??= new List<(double, double)>(1);
        levels.Add((level, elapsed));
        frames ??= new List<float[]>(1);
        frames.Add(block.ToArray());
    }

    private void RaiseIdleFrameCaptured(short[] frame)
    {
        Action<ReadOnlyMemory<short>>? handlers = IdleFrameCaptured;
        if (handlers is null)
        {
            return;
        }

        ReadOnlyMemory<short> block = frame;
        foreach (Action<ReadOnlyMemory<short>> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(block);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Idle audio frame callback failed");
            }
        }
    }

    private void RaiseFrameCaptured(float[] frame)
    {
        AudioFrameHandler? handlers = FrameCaptured;
        if (handlers is null)
        {
            return;
        }

        ReadOnlySpan<float> block = frame;
        foreach (AudioFrameHandler handler in handlers.GetInvocationList())
        {
            try
            {
                handler(block);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Audio frame callback failed");
            }
        }
    }

    private void RaiseLevelChanged(double level, double elapsedSeconds)
    {
        Action<double, double>? handlers = LevelChanged;
        if (handlers is null)
        {
            return;
        }

        foreach (Action<double, double> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(level, elapsedSeconds);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Audio level callback failed");
            }
        }
    }

    private void OnCaptureStopped(IAudioCaptureStream source, Exception? error)
    {
        bool wasActive;
        lock (_lifecycleLock)
        {
            wasActive = !_disposed && ReferenceEquals(_stream, source);
            if (wasActive)
            {
                _stream = null;
                _streamRunning = false;
            }
        }

        if (!wasActive)
        {
            return;
        }

        DetachAndDisposeStream(source);
        lock (_stateLock)
        {
            _recording = false;
            _blockFill = 0;
            _resampler = null;
            _buffer.Reset();
        }

        if (error is not null)
        {
            _logger.LogWarning(error, "Audio capture stream stopped unexpectedly; attempting to restart capture");
        }
        else
        {
            _logger.LogWarning("Audio capture stream stopped unexpectedly; attempting to restart capture");
        }

        if (_disposed)
        {
            return;
        }

        if (TryRestartStream())
        {
            _logger.LogInformation("Audio capture stream restarted after unexpected stop.");
        }
        else
        {
            _logger.LogError("Failed to restart audio capture stream after unexpected stop.");
        }
    }

    private bool TryRestartStream()
    {
        for (int attempt = 0; attempt < RecoveryDelaysMs.Length; attempt++)
        {
            if (_disposed)
            {
                return false;
            }

            if (TryRestartStreamOnce())
            {
                return true;
            }

            if (attempt < RecoveryDelaysMs.Length - 1)
            {
                int delayMs = RecoveryDelaysMs[attempt + 1];
                if (delayMs > 0)
                {
                    Thread.Sleep(delayMs);
                }
            }
        }

        return false;
    }

    private bool TryRestartStreamOnce()
    {
        lock (_lifecycleLock)
        {
            if (_disposed)
            {
                return false;
            }

            if (_stream is not null && _streamRunning)
            {
                return true;
            }

            if (_stream is not null)
            {
                IAudioCaptureStream stale = _stream;
                _stream = null;
                _streamRunning = false;
                DetachAndDisposeStream(stale);
            }

            IAudioCaptureStream? stream = null;
            try
            {
                string? deviceId = ResolveRecoveryDeviceId();
                if (_streamFactory is not null)
                {
                    stream = PrepareAndStart(_streamFactory.Create(deviceId));
                }
                else
                {
                    try
                    {
                        stream = PrepareAndStart(new WasapiCaptureStream(deviceId));
                    }
                    catch (Exception wasapiError)
                    {
                        _logger.LogWarning(wasapiError, "WASAPI capture restart failed; falling back to WaveIn");
                        stream = PrepareAndStart(new WaveInCaptureStream());
                    }
                }

                _stream = stream;
                _streamRunning = true;
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to restart audio capture stream");
                if (stream is not null)
                {
                    DetachAndDisposeStream(stream);
                }

                return false;
            }
        }
    }

    private string? ResolveRecoveryDeviceId()
    {
        if (!string.IsNullOrWhiteSpace(_config.InputDevice))
        {
            try
            {
                return ResolveInputDeviceId(useConfiguredDevice: true);
            }
            catch (Exception ex) when (ex is not ObjectDisposedException)
            {
                _logger.LogWarning(
                    ex,
                    "Configured input audio device '{Device}' is unavailable; retrying with default input device",
                    _config.InputDevice);
            }
        }

        return ResolveInputDeviceId(useConfiguredDevice: false);
    }

    private string? ResolveInputDeviceId(bool useConfiguredDevice)
    {
        string configured = useConfiguredDevice ? (_config.InputDevice ?? "").Trim() : "";
        if (configured.Length > 0)
        {
            IReadOnlyList<AudioEndpoint> endpoints;
            try
            {
                endpoints = _devices.Enumerate(AudioEndpointFlow.Capture);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to enumerate input audio devices");
                throw;
            }

            AudioDeviceSelection selection = WasapiDevices.Resolve(
                endpoints,
                configured,
                AudioEndpointFlow.Capture);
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

    // NAudio 3.4.0 marks WasapiCapture obsolete in favor of WasapiRecorderBuilder.
    internal sealed class WasapiCaptureStream : IAudioCaptureStream
    {
        private readonly MMDeviceEnumerator? _enumerator;
        private readonly MMDevice? _device;
        private readonly NAudioRecorder _recorder;
        private bool _started;
        private bool _disposed;

        public WasapiCaptureStream(string? deviceId)
        {
            var builder = new NAudioRecorderBuilder()
                .WithSharedMode()
                .WithBufferLength(30);
            if (!string.IsNullOrWhiteSpace(deviceId))
            {
                _enumerator = new MMDeviceEnumerator();
                _device = _enumerator.GetDevice(deviceId);
                builder.WithDevice(_device);
            }

            _recorder = builder.Build();
            _recorder.DataAvailable += (buffer, flags, devicePosition, qpcPosition) =>
                DataAvailable?.Invoke(buffer);
            _recorder.RecordingStopped += (sender, args) =>
                RecordingStopped?.Invoke(this, args.Exception);
        }

        public WaveFormat WaveFormat => _recorder.WaveFormat;

        public event AudioCaptureDataHandler? DataAvailable;

        public event Action<IAudioCaptureStream, Exception?>? RecordingStopped;

        public void Start()
        {
            if (_started || _disposed)
            {
                return;
            }

            _recorder.StartRecording();
            _started = true;
        }

        public void Stop()
        {
            if (!_started || _disposed)
            {
                return;
            }

            _started = false;
            _recorder.StopRecording();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                if (_started)
                {
                    _started = false;
                    _recorder.StopRecording();
                }
            }
            catch
            {
            }

            _recorder.Dispose();
            _device?.Dispose();
            _enumerator?.Dispose();
        }
    }

    internal sealed class WaveInCaptureStream : IAudioCaptureStream
    {
        private readonly WaveIn _waveIn;
        private bool _started;
        private bool _disposed;

        public WaveInCaptureStream()
        {
            _waveIn = new WaveIn
            {
                WaveFormat = new WaveFormat(16000, 16, 1),
                BufferMilliseconds = 30,
                NumberOfBuffers = 3,
            };
            _waveIn.DataAvailable += (sender, args) =>
                DataAvailable?.Invoke(args.Buffer.AsSpan(0, args.BytesRecorded));
            _waveIn.RecordingStopped += (sender, args) =>
                RecordingStopped?.Invoke(this, args.Exception);
        }

        public WaveFormat WaveFormat => _waveIn.WaveFormat;

        public event AudioCaptureDataHandler? DataAvailable;

        public event Action<IAudioCaptureStream, Exception?>? RecordingStopped;

        public void Start()
        {
            if (_started || _disposed)
            {
                return;
            }

            _waveIn.StartRecording();
            _started = true;
        }

        public void Stop()
        {
            if (!_started || _disposed)
            {
                return;
            }

            _started = false;
            _waveIn.StopRecording();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                if (_started)
                {
                    _started = false;
                    _waveIn.StopRecording();
                }
            }
            catch
            {
            }

            _waveIn.Dispose();
        }
    }
}
