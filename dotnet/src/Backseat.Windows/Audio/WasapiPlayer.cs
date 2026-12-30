using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Backseat.Core.Audio;
using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudioPlayer = NAudio.Wave.WasapiPlayer;
using NAudioPlayerBuilder = NAudio.Wave.WasapiPlayerBuilder;

namespace Backseat.Windows.Audio;

/// <summary>
/// Testable output sink seam. The worker owns the sink once started.
/// </summary>
public interface IAudioOutputSink : IDisposable
{
    int SampleRate { get; }

    TimeSpan BufferedDuration { get; }

    bool IsFaulted { get; }

    Exception? FaultException { get; }

    void Start();

    void Write(ReadOnlySpan<float> samples);

    void Flush();

    void Abort();
}

public interface IAudioOutputSinkFactory
{
    IAudioOutputSink Create(string? deviceId, int sampleRate);
}

/// <summary>
/// Dedicated-worker PCM player with generation-based barge-in cancellation.
/// Enqueued SpeechPcm chunks are normalized to the sink sample rate and
/// written in 480-frame slices. Cancel bumps the generation, drops queued
/// stale chunks, and flushes the device buffer from the worker thread.
/// </summary>
public sealed class WasapiPlayer : IAudioPlayer
{
    public const int DefaultSampleRate = 24000;
    public const int WriteFrames = 480;
    public const double MinVolume = 0.0;
    public const double MaxVolume = 2.0;
    public const double SoftKneeThreshold = 0.85;
    public const double SoftKneeCeiling = 0.99;

    private static readonly TimeSpan QueueTakeTimeout = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan DeviceDrainWindow = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan MaxBuffered = TimeSpan.FromMilliseconds(80);
    private static readonly TimeSpan DrainThreshold = TimeSpan.FromMilliseconds(2);
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan WriteStallTimeout = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan JoinTimeout = TimeSpan.FromSeconds(1);

    private readonly AudioConfig _config;
    private readonly ILogger _logger;
    private readonly IAudioDeviceEnumerator _devices;
    private readonly IAudioOutputSinkFactory _sinks;
    private readonly int _sampleRate;
    private readonly bool _hasResolvedOutputDeviceId;
    private readonly string? _resolvedOutputDeviceId;
    private readonly PlaybackGenerationGate _gate = new();
    private readonly object _lifecycleLock = new();
    private readonly object _sinkLock = new();

    private Thread? _worker;
    private IAudioOutputSink? _sink;
    private int _reloadRequested;
    private double _volume = 1.0;
    private volatile bool _closing;
    private bool _closed;

    public WasapiPlayer(
        AudioConfig config,
        ILogger? logger = null,
        int sampleRate = DefaultSampleRate,
        IAudioDeviceEnumerator? devices = null,
        IAudioOutputSinkFactory? sinks = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (sampleRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleRate));
        }

        _config = config;
        _logger = logger ?? NullLogger.Instance;
        _sampleRate = sampleRate;
        _devices = devices ?? new WasapiDeviceEnumerator();
        _sinks = sinks ?? new DefaultAudioOutputSinkFactory(_logger);
    }

    internal WasapiPlayer(
        AudioConfig config,
        ILogger? logger,
        int sampleRate,
        IAudioDeviceEnumerator? devices,
        IAudioOutputSinkFactory? sinks,
        string? resolvedOutputDeviceId)
        : this(config, logger, sampleRate, devices, sinks)
    {
        _hasResolvedOutputDeviceId = true;
        _resolvedOutputDeviceId = resolvedOutputDeviceId;
    }

    public void Start()
    {
        lock (_lifecycleLock)
        {
            if (_closed)
            {
                return;
            }

            if (_worker is { IsAlive: true })
            {
                return;
            }

            _closing = false;
            var worker = new Thread(WorkerLoop)
            {
                IsBackground = true,
                Name = "WasapiPlayer",
            };
            _worker = worker;
            worker.Start();
        }
    }

    public void Enqueue(SpeechPcm pcm)
    {
        if (pcm is null || pcm.Samples.Length == 0)
        {
            return;
        }

        if (pcm.SampleRate <= 0)
        {
            _logger.LogWarning("Ignoring audio chunk with invalid sample rate {SampleRate}", pcm.SampleRate);
            return;
        }

        _gate.Enqueue(pcm);
    }

    public void Cancel() => _gate.Cancel();

    public double Volume
    {
        get => Volatile.Read(ref _volume);
        set => SetVolume(value);
    }

    public void SetVolume(double volume)
    {
        double clamped = double.IsFinite(volume)
            ? Math.Clamp(volume, MinVolume, MaxVolume)
            : 1.0;
        Volatile.Write(ref _volume, clamped);
    }

    public Task<bool> WaitUntilDoneAsync(TimeSpan? timeout = null, CancellationToken ct = default) =>
        _gate.WaitUntilDoneAsync(timeout, ct);

    public void Close()
    {
        Thread? worker;
        lock (_lifecycleLock)
        {
            if (!_closed)
            {
                _closed = true;
                _closing = true;
                _gate.Close();
            }

            worker = _worker;
            _worker = null;
        }

        if (worker is null || worker == Thread.CurrentThread)
        {
            return;
        }

        if (!worker.Join(JoinTimeout))
        {
            TryAbortSink();
            if (!worker.Join(JoinTimeout))
            {
                _logger.LogWarning("Audio worker did not exit; leaking output stream");
            }
        }
    }

    public void Dispose() => Close();

    public void ReloadOutputDevice(string outputDevice)
    {
        string normalized = (outputDevice ?? string.Empty).Trim();
        _config.OutputDevice = normalized;
        bool workerRunning;
        lock (_lifecycleLock)
        {
            workerRunning = !_closed && _worker is { IsAlive: true };
        }

        if (workerRunning)
        {
            Interlocked.Exchange(ref _reloadRequested, 1);
        }

        _logger.LogInformation(
            "Reloading output audio device to '{Device}'",
            DescribeOutputDevice(normalized));
    }

    private void WorkerLoop()
    {
        IAudioOutputSink? sink = null;
        long lastWriteTimestamp = 0;
        long lastWriteGeneration = -1;
        try
        {
            sink = TryCreateRecoverySink();
            while (!_closing && !_gate.IsClosed)
            {
                if (ConsumeReloadRequested())
                {
                    sink = ReplaceReloadedSink(sink);
                    lastWriteGeneration = -1;
                }

                PlaybackChunk chunk;
                try
                {
                    if (!_gate.TryTake(QueueTakeTimeout, out chunk))
                    {
                        continue;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Audio player dequeue failed");
                    break;
                }

                if (ConsumeReloadRequested())
                {
                    sink = ReplaceReloadedSink(sink);
                    lastWriteGeneration = -1;
                }

                long current = _gate.CurrentGeneration;
                if (lastWriteGeneration != -1 &&
                    lastWriteGeneration != current &&
                    Stopwatch.GetElapsedTime(lastWriteTimestamp) < DeviceDrainWindow)
                {
                    FlushSink(sink, ref lastWriteGeneration);
                }

                if (chunk.Pcm is null || chunk.Generation != current)
                {
                    continue;
                }

                try
                {
                    if (sink is null)
                    {
                        sink = TryCreateRecoverySink();
                        if (sink is null)
                        {
                            continue;
                        }
                    }

                    if (sink.IsFaulted)
                    {
                        sink = ReplaceFaultedSink(sink, "faulted");
                        lastWriteGeneration = -1;
                        if (sink is null)
                        {
                            continue;
                        }
                    }

                    try
                    {
                        ChunkOutcome outcome = PlayChunk(sink, chunk, ref lastWriteTimestamp, ref lastWriteGeneration);
                        if (outcome is ChunkOutcome.Faulted or ChunkOutcome.Stalled)
                        {
                            string reason = outcome == ChunkOutcome.Stalled
                                ? "stalled while buffering"
                                : "faulted";
                            sink = ReplaceFaultedSink(sink, reason);
                            lastWriteGeneration = -1;
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Audio output write failed");
                        if (sink is not null && sink.IsFaulted)
                        {
                            sink = ReplaceFaultedSink(sink, "faulted");
                            lastWriteGeneration = -1;
                        }
                    }
                }
                finally
                {
                    _gate.Complete(chunk.Generation);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Audio player worker failed");
        }
        finally
        {
            if (sink is not null)
            {
                DisposeSink(sink);
                lock (_sinkLock)
                {
                    if (ReferenceEquals(_sink, sink))
                    {
                        _sink = null;
                    }
                }
            }
        }
    }

    private IAudioOutputSink? TryCreateAndStartSink(bool useConfiguredDevice = true)
    {
        string? deviceId;
        try
        {
            deviceId = ResolveOutputDeviceId(useConfiguredDevice);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to resolve output audio device");
            return null;
        }

        IAudioOutputSink? sink = null;
        try
        {
            sink = _sinks.Create(deviceId, _sampleRate);
            sink.Start();
            lock (_sinkLock)
            {
                _sink = sink;
            }

            return sink;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to start audio output device");
            DisposeSink(sink);
            return null;
        }
    }

    private IAudioOutputSink? TryCreateRecoverySink()
    {
        IAudioOutputSink? sink = TryCreateAndStartSink(useConfiguredDevice: true);
        if (sink is not null)
        {
            return sink;
        }

        if (string.IsNullOrWhiteSpace(_config.OutputDevice))
        {
            return null;
        }

        _logger.LogWarning(
            "Configured output audio device '{Device}' is unavailable; retrying with the default output device.",
            _config.OutputDevice);
        return TryCreateAndStartSink(useConfiguredDevice: false);
    }

    private bool ConsumeReloadRequested() =>
        Interlocked.Exchange(ref _reloadRequested, 0) != 0;

    private IAudioOutputSink? ReplaceReloadedSink(IAudioOutputSink? current)
    {
        if (current is not null)
        {
            DisposeSink(current);
            lock (_sinkLock)
            {
                if (ReferenceEquals(_sink, current))
                {
                    _sink = null;
                }
            }
        }

        IAudioOutputSink? next = TryCreateRecoverySink();
        if (next is not null)
        {
            _logger.LogInformation(
                "Reloaded output audio device to '{Device}'",
                DescribeOutputDevice(_config.OutputDevice));
        }

        return next;
    }

    private static string DescribeOutputDevice(string? device)
    {
        string trimmed = (device ?? string.Empty).Trim();
        return trimmed.Length == 0 ? "Default" : trimmed;
    }

    private IAudioOutputSink? ReplaceFaultedSink(IAudioOutputSink dead, string reason)
    {
        Exception? fault = dead.FaultException;
        if (fault is not null)
        {
            _logger.LogWarning(fault, "Audio output sink {Reason}; recreating output sink", reason);
        }
        else
        {
            _logger.LogWarning("Audio output sink {Reason}; recreating output sink", reason);
        }

        DisposeSink(dead);
        lock (_sinkLock)
        {
            if (ReferenceEquals(_sink, dead))
            {
                _sink = null;
            }
        }

        return TryCreateRecoverySink();
    }

    private void DisposeSink(IAudioOutputSink? sink)
    {
        if (sink is null)
        {
            return;
        }

        try
        {
            sink.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Disposing audio output sink failed");
        }
    }

    private ChunkOutcome PlayChunk(
        IAudioOutputSink sink,
        PlaybackChunk chunk,
        ref long lastWriteTimestamp,
        ref long lastWriteGeneration)
    {
        SpeechPcm pcm = chunk.Pcm!;
        float[] samples = pcm.SampleRate == sink.SampleRate
            ? pcm.Samples
            : AudioResampler.ResampleMono(pcm.Samples, pcm.SampleRate, sink.SampleRate);
        double gain = pcm.ApplyTtsVolume ? Volume : 1.0;
        long generation = chunk.Generation;
        int offset = 0;
        while (offset < samples.Length)
        {
            if (ShouldStop(generation))
            {
                return ChunkOutcome.Stopped;
            }

            ChunkOutcome waitOutcome = WaitForBufferRoom(sink, generation);
            if (waitOutcome != ChunkOutcome.Completed)
            {
                return waitOutcome;
            }

            int count = Math.Min(WriteFrames, samples.Length - offset);
            WriteSamples(sink, samples, offset, count, gain);
            offset += count;
            lastWriteTimestamp = Stopwatch.GetTimestamp();
            lastWriteGeneration = generation;

            if (sink.IsFaulted)
            {
                return ChunkOutcome.Faulted;
            }
        }

        long drainStart = Stopwatch.GetTimestamp();
        while (!ShouldStop(generation) && !sink.IsFaulted && sink.BufferedDuration > DrainThreshold)
        {
            if (Stopwatch.GetElapsedTime(drainStart) > DrainTimeout)
            {
                _logger.LogDebug("Audio output drain timed out; continuing");
                break;
            }

            Thread.Sleep(5);
        }

        if (sink.IsFaulted)
        {
            return ChunkOutcome.Faulted;
        }

        return ShouldStop(generation) ? ChunkOutcome.Stopped : ChunkOutcome.Completed;
    }

    private static void WriteSamples(
        IAudioOutputSink sink,
        float[] samples,
        int offset,
        int count,
        double gain)
    {
        if (gain == 1.0)
        {
            bool clean = true;
            for (int i = 0; i < count; i++)
            {
                float sample = samples[offset + i];
                if (!float.IsFinite(sample) || sample < -1f || sample > 1f)
                {
                    clean = false;
                    break;
                }
            }

            if (clean)
            {
                sink.Write(samples.AsSpan(offset, count));
                return;
            }

            Span<float> sanitized = stackalloc float[count];
            for (int i = 0; i < count; i++)
            {
                float sample = samples[offset + i];
                sanitized[i] = float.IsFinite(sample) ? Math.Clamp(sample, -1f, 1f) : 0f;
            }

            sink.Write(sanitized);
            return;
        }

        Span<float> buffer = stackalloc float[count];
        for (int i = 0; i < count; i++)
        {
            buffer[i] = ProcessSample(samples[offset + i], gain);
        }

        sink.Write(buffer);
    }

    private static float ProcessSample(float sample, double gain)
    {
        if (!float.IsFinite(sample))
        {
            return 0f;
        }

        double scaled = sample * gain;
        if (!double.IsFinite(scaled))
        {
            return 0f;
        }

        if (gain <= 1.0)
        {
            return (float)Math.Clamp(scaled, -1.0, 1.0);
        }

        double magnitude = Math.Abs(scaled);
        double limited = magnitude <= SoftKneeThreshold
            ? magnitude
            : SoftKneeThreshold
                + ((SoftKneeCeiling - SoftKneeThreshold)
                    * Math.Tanh((magnitude - SoftKneeThreshold) / (SoftKneeCeiling - SoftKneeThreshold)));
        return (float)(scaled < 0.0 ? -limited : limited);
    }

    private ChunkOutcome WaitForBufferRoom(IAudioOutputSink sink, long generation)
    {
        if (ShouldStop(generation))
        {
            return ChunkOutcome.Stopped;
        }

        if (sink.IsFaulted)
        {
            return ChunkOutcome.Faulted;
        }

        long stallStart = Stopwatch.GetTimestamp();
        TimeSpan lastBuffered = sink.BufferedDuration;
        while (true)
        {
            if (ShouldStop(generation))
            {
                return ChunkOutcome.Stopped;
            }

            if (sink.IsFaulted)
            {
                return ChunkOutcome.Faulted;
            }

            TimeSpan buffered = sink.BufferedDuration;
            if (buffered <= MaxBuffered)
            {
                return ChunkOutcome.Completed;
            }

            if (buffered < lastBuffered)
            {
                lastBuffered = buffered;
                stallStart = Stopwatch.GetTimestamp();
            }
            else if (Stopwatch.GetElapsedTime(stallStart) >= WriteStallTimeout)
            {
                return ChunkOutcome.Stalled;
            }

            Thread.Sleep(5);
        }
    }

    private enum ChunkOutcome
    {
        Completed,
        Stopped,
        Faulted,
        Stalled,
    }

    private bool ShouldStop(long generation) =>
        _closing || _gate.IsClosed || !_gate.IsCurrent(generation);

    private void FlushSink(IAudioOutputSink? sink, ref long lastWriteGeneration)
    {
        if (sink is not null)
        {
            try
            {
                sink.Flush();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Flushing audio output failed");
            }
        }

        lastWriteGeneration = -1;
    }

    private void TryAbortSink()
    {
        IAudioOutputSink? sink;
        lock (_sinkLock)
        {
            sink = _sink;
        }

        if (sink is null)
        {
            return;
        }

        try
        {
            sink.Abort();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Aborting audio output sink failed");
        }
    }

    private string? ResolveOutputDeviceId(bool useConfiguredDevice)
    {
        if (_hasResolvedOutputDeviceId)
        {
            return _resolvedOutputDeviceId;
        }

        string configured = useConfiguredDevice ? (_config.OutputDevice ?? "").Trim() : "";
        if (configured.Length > 0)
        {
            IReadOnlyList<AudioEndpoint> endpoints = _devices.Enumerate(AudioEndpointFlow.Render);
            AudioDeviceSelection selection = WasapiDevices.Resolve(
                endpoints,
                configured,
                AudioEndpointFlow.Render);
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

    private sealed class DefaultAudioOutputSinkFactory : IAudioOutputSinkFactory
    {
        private readonly ILogger _logger;

        public DefaultAudioOutputSinkFactory(ILogger logger)
        {
            _logger = logger;
        }

        public IAudioOutputSink Create(string? deviceId, int sampleRate) =>
            new FallbackAudioOutputSink(deviceId, sampleRate, _logger);
    }

    private sealed class FallbackAudioOutputSink : IAudioOutputSink
    {
        private readonly string? _deviceId;
        private readonly int _sampleRate;
        private readonly ILogger _logger;
        private IAudioOutputSink? _active;

        public FallbackAudioOutputSink(string? deviceId, int sampleRate, ILogger logger)
        {
            _deviceId = deviceId;
            _sampleRate = sampleRate;
            _logger = logger;
        }

        public int SampleRate => _sampleRate;

        public TimeSpan BufferedDuration => _active?.BufferedDuration ?? TimeSpan.Zero;

        public bool IsFaulted => _active?.IsFaulted ?? false;

        public Exception? FaultException => _active?.FaultException;

        public void Start()
        {
            if (_active is not null)
            {
                return;
            }

            try
            {
                var wasapi = new WasapiOutputSink(_deviceId, _sampleRate, _logger);
                wasapi.Start();
                _active = wasapi;
                return;
            }
            catch (Exception wasapiError)
            {
                _logger.LogWarning(wasapiError, "WASAPI playback failed; falling back to WaveOut");
            }

            try
            {
                var waveOut = new WaveOutOutputSink(_sampleRate, _logger);
                waveOut.Start();
                _active = waveOut;
            }
            catch (Exception fallbackError)
            {
                _logger.LogError(fallbackError, "WaveOut playback fallback failed");
                throw;
            }
        }

        public void Write(ReadOnlySpan<float> samples) =>
            RequireActive().Write(samples);

        public void Flush() => _active?.Flush();

        public void Abort()
        {
            try
            {
                _active?.Abort();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Aborting fallback output sink failed");
            }
        }

        public void Dispose()
        {
            IAudioOutputSink? active = _active;
            _active = null;
            if (active is null)
            {
                return;
            }

            try
            {
                active.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Disposing fallback output sink failed");
            }
        }

        private IAudioOutputSink RequireActive() =>
            _active ?? throw new InvalidOperationException("Audio output sink is not started.");
    }

    // NAudio 3.4.0 marks WasapiOut obsolete in favor of WasapiPlayerBuilder.
    private sealed class WasapiOutputSink : IAudioOutputSink
    {
        private readonly string? _deviceId;
        private readonly int _sampleRate;
        private readonly ILogger _logger;
        private MMDeviceEnumerator? _enumerator;
        private MMDevice? _device;
        private NAudioPlayer? _player;
        private BufferedWaveProvider? _buffer;
        private volatile bool _disposed;
        private int _faulted;
        private Exception? _faultException;
        private int _intentionalStops;

        public WasapiOutputSink(string? deviceId, int sampleRate, ILogger logger)
        {
            _deviceId = deviceId;
            _sampleRate = sampleRate;
            _logger = logger;
        }

        public int SampleRate => _sampleRate;

        public TimeSpan BufferedDuration => _buffer?.BufferedDuration ?? TimeSpan.Zero;

        public bool IsFaulted => Volatile.Read(ref _faulted) != 0;

        public Exception? FaultException => Volatile.Read(ref _faultException);

        public void Start()
        {
            if (_player is not null)
            {
                return;
            }

            var format = WaveFormat.CreateIeeeFloatWaveFormat(_sampleRate, 1);
            var buffer = new BufferedWaveProvider(format, TimeSpan.FromSeconds(2))
            {
                DiscardOnBufferOverflow = true,
            };
            var builder = new NAudioPlayerBuilder()
                .WithSharedMode()
                .WithLatency(100);
            if (!string.IsNullOrWhiteSpace(_deviceId))
            {
                _enumerator = new MMDeviceEnumerator();
                _device = _enumerator.GetDevice(_deviceId);
                builder.WithDevice(_device);
            }

            NAudioPlayer player = builder.Build();
            player.PlaybackStopped += OnPlaybackStopped;
            try
            {
                player.Init(buffer);
                _buffer = buffer;
                _player = player;
                player.Play();
            }
            catch
            {
                _player = null;
                _buffer = null;
                player.PlaybackStopped -= OnPlaybackStopped;
                player.Dispose();
                _device?.Dispose();
                _device = null;
                _enumerator?.Dispose();
                _enumerator = null;
                throw;
            }
        }

        public void Write(ReadOnlySpan<float> samples)
        {
            if (IsFaulted)
            {
                throw new InvalidOperationException("Audio output sink is faulted.");
            }

            BufferedWaveProvider buffer = _buffer ??
                throw new InvalidOperationException("Audio output sink is not started.");
            buffer.AddSamples(MemoryMarshal.AsBytes(samples));
        }

        public void Flush()
        {
            if (_buffer is null || _player is null || IsFaulted)
            {
                return;
            }

            Interlocked.Increment(ref _intentionalStops);
            try
            {
                _buffer.ClearBuffer();
                _player.Stop();
                _player.Play();
            }
            finally
            {
                Interlocked.Decrement(ref _intentionalStops);
            }
        }

        public void Abort()
        {
            if (_player is null)
            {
                return;
            }

            Interlocked.Increment(ref _intentionalStops);
            try
            {
                _player.Stop();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Aborting WASAPI output failed");
            }
            finally
            {
                Interlocked.Decrement(ref _intentionalStops);
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            NAudioPlayer? player = _player;
            _player = null;
            _buffer = null;
            if (player is not null)
            {
                player.PlaybackStopped -= OnPlaybackStopped;
                try
                {
                    if (player.PlaybackState != PlaybackState.Stopped)
                    {
                        player.Stop();
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Stopping WASAPI output failed");
                }

                try
                {
                    player.Dispose();
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Disposing WASAPI output failed");
                }
            }

            _device?.Dispose();
            _device = null;
            _enumerator?.Dispose();
            _enumerator = null;
        }

        private void Fault(Exception? exception, string message)
        {
            if (Interlocked.Exchange(ref _faulted, 1) != 0)
            {
                return;
            }

            Volatile.Write(ref _faultException, exception);
            if (exception is not null)
            {
                _logger.LogWarning(exception, message);
            }
            else
            {
                _logger.LogWarning(message);
            }
        }

        private void OnPlaybackStopped(object? sender, StoppedEventArgs args)
        {
            if (args.Exception is not null)
            {
                Fault(args.Exception, "WASAPI playback stopped with an error");
                return;
            }

            if (_disposed || Volatile.Read(ref _intentionalStops) > 0)
            {
                return;
            }

            NAudioPlayer? player = _player;
            if (player is not null && player.PlaybackState == PlaybackState.Playing)
            {
                return;
            }

            Fault(null, "WASAPI playback stopped unexpectedly");
        }
    }

    private sealed class WaveOutOutputSink : IAudioOutputSink
    {
        private readonly int _sampleRate;
        private readonly ILogger _logger;
        private byte[] _scratch = new byte[WriteFrames * 2];
        private WaveOut? _waveOut;
        private BufferedWaveProvider? _buffer;
        private volatile bool _disposed;
        private int _faulted;
        private Exception? _faultException;
        private int _intentionalStops;

        public WaveOutOutputSink(int sampleRate, ILogger logger)
        {
            _sampleRate = sampleRate;
            _logger = logger;
        }

        public int SampleRate => _sampleRate;

        public TimeSpan BufferedDuration => _buffer?.BufferedDuration ?? TimeSpan.Zero;

        public bool IsFaulted => Volatile.Read(ref _faulted) != 0;

        public Exception? FaultException => Volatile.Read(ref _faultException);

        public void Start()
        {
            if (_waveOut is not null)
            {
                return;
            }

            var format = new WaveFormat(_sampleRate, 16, 1);
            var buffer = new BufferedWaveProvider(format, TimeSpan.FromSeconds(2))
            {
                DiscardOnBufferOverflow = true,
            };
            var waveOut = new WaveOut
            {
                BufferMilliseconds = 100,
                NumberOfBuffers = 3,
            };
            waveOut.PlaybackStopped += OnPlaybackStopped;
            try
            {
                waveOut.Init(buffer);
                _buffer = buffer;
                _waveOut = waveOut;
                waveOut.Play();
            }
            catch
            {
                _waveOut = null;
                _buffer = null;
                waveOut.PlaybackStopped -= OnPlaybackStopped;
                waveOut.Dispose();
                throw;
            }
        }

        public void Write(ReadOnlySpan<float> samples)
        {
            if (IsFaulted)
            {
                throw new InvalidOperationException("Audio output sink is faulted.");
            }

            BufferedWaveProvider buffer = _buffer ??
                throw new InvalidOperationException("Audio output sink is not started.");
            int required = samples.Length * 2;
            if (_scratch.Length < required)
            {
                _scratch = new byte[required];
            }

            for (int i = 0; i < samples.Length; i++)
            {
                float value = float.IsFinite(samples[i]) ? Math.Clamp(samples[i], -1f, 1f) : 0f;
                short pcm = (short)Math.Round(value * 32767.0);
                BinaryPrimitives.WriteInt16LittleEndian(_scratch.AsSpan(i * 2, 2), pcm);
            }

            buffer.AddSamples(_scratch.AsSpan(0, required));
        }

        public void Flush()
        {
            if (_buffer is null || _waveOut is null || IsFaulted)
            {
                return;
            }

            Interlocked.Increment(ref _intentionalStops);
            try
            {
                _buffer.ClearBuffer();
                _waveOut.Stop();
                _waveOut.Play();
            }
            finally
            {
                Interlocked.Decrement(ref _intentionalStops);
            }
        }

        public void Abort()
        {
            if (_waveOut is null)
            {
                return;
            }

            Interlocked.Increment(ref _intentionalStops);
            try
            {
                _waveOut.Stop();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Aborting WaveOut output failed");
            }
            finally
            {
                Interlocked.Decrement(ref _intentionalStops);
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            WaveOut? waveOut = _waveOut;
            _waveOut = null;
            _buffer = null;
            if (waveOut is not null)
            {
                waveOut.PlaybackStopped -= OnPlaybackStopped;
                try
                {
                    if (waveOut.PlaybackState != PlaybackState.Stopped)
                    {
                        waveOut.Stop();
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Stopping WaveOut output failed");
                }

                try
                {
                    waveOut.Dispose();
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Disposing WaveOut output failed");
                }
            }
        }

        private void Fault(Exception? exception, string message)
        {
            if (Interlocked.Exchange(ref _faulted, 1) != 0)
            {
                return;
            }

            Volatile.Write(ref _faultException, exception);
            if (exception is not null)
            {
                _logger.LogWarning(exception, message);
            }
            else
            {
                _logger.LogWarning(message);
            }
        }

        private void OnPlaybackStopped(object? sender, StoppedEventArgs args)
        {
            if (args.Exception is not null)
            {
                Fault(args.Exception, "WaveOut playback stopped with an error");
                return;
            }

            if (_disposed || Volatile.Read(ref _intentionalStops) > 0)
            {
                return;
            }

            WaveOut? waveOut = _waveOut;
            if (waveOut is not null && waveOut.PlaybackState == PlaybackState.Playing)
            {
                return;
            }

            Fault(null, "WaveOut playback stopped unexpectedly");
        }
    }
}
