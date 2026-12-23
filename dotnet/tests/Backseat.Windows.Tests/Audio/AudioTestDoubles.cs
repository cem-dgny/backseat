using System.Runtime.InteropServices;
using Backseat.Core.Contracts;
using Backseat.Windows.Audio;
using Microsoft.Extensions.Logging;
using NAudio.Wave;

namespace Backseat.Windows.Tests.Audio;

internal sealed class FakeAudioDeviceEnumerator : IAudioDeviceEnumerator
{
    public List<AudioEndpoint> Endpoints { get; } = [];

    public Dictionary<(AudioEndpointFlow Flow, AudioEndpointRole Role), AudioEndpoint?> Defaults { get; } = [];

    public Dictionary<(AudioEndpointFlow Flow, AudioEndpointRole Role), Exception> DefaultErrors { get; } = [];

    public Exception? EnumerateError { get; set; }

    public int EnumerateCalls { get; private set; }

    public IReadOnlyList<AudioEndpoint> Enumerate(AudioEndpointFlow flow)
    {
        EnumerateCalls++;
        if (EnumerateError is not null)
        {
            throw EnumerateError;
        }

        return Endpoints.Where(endpoint => endpoint.Flow == flow).ToList();
    }

    public AudioEndpoint? GetDefault(AudioEndpointFlow flow, AudioEndpointRole role)
    {
        if (DefaultErrors.TryGetValue((flow, role), out Exception? error))
        {
            throw error;
        }

        return Defaults.TryGetValue((flow, role), out AudioEndpoint? endpoint) ? endpoint : null;
    }

    public void Dispose()
    {
    }
}

internal sealed class FakeCaptureStream : IAudioCaptureStream
{
    public FakeCaptureStream(WaveFormat? waveFormat = null)
    {
        WaveFormat = waveFormat ?? WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
    }

    public WaveFormat WaveFormat { get; set; }

    public Exception? StartError { get; set; }

    public int StartCount { get; private set; }

    public int StopCount { get; private set; }

    public bool Disposed { get; private set; }

    public event AudioCaptureDataHandler? DataAvailable;

    public event Action<IAudioCaptureStream, Exception?>? RecordingStopped;

    public void Start()
    {
        if (StartError is not null)
        {
            throw StartError;
        }

        StartCount++;
    }

    public void Stop()
    {
        StopCount++;
    }

    public void Emit(ReadOnlySpan<byte> data)
    {
        DataAvailable?.Invoke(data);
    }

    public void RaiseStopped(Exception? error)
    {
        RecordingStopped?.Invoke(this, error);
    }

    public void Dispose()
    {
        Disposed = true;
    }
}

internal sealed class FakeCaptureStreamFactory : IAudioCaptureStreamFactory
{
    private readonly Queue<FakeCaptureStream> _streams = new();

    public FakeCaptureStreamFactory(params FakeCaptureStream[] streams)
    {
        foreach (FakeCaptureStream stream in streams)
        {
            _streams.Enqueue(stream);
        }
    }

    public List<string?> DeviceIds { get; } = [];

    public int CreateCount => DeviceIds.Count;

    public Exception? CreateError { get; set; }

    public IAudioCaptureStream Create(string? deviceId)
    {
        DeviceIds.Add(deviceId);
        if (CreateError is not null)
        {
            throw CreateError;
        }

        if (_streams.Count == 0)
        {
            throw new InvalidOperationException("No fake capture stream configured.");
        }

        return _streams.Dequeue();
    }
}

internal sealed class FakeOutputSink : IAudioOutputSink
{
    private readonly object _writeLock = new();
    private int _writeCalls;
    private TimeSpan _bufferedDuration;
    private int _faulted;
    private Exception? _faultException;

    public FakeOutputSink(int sampleRate)
    {
        SampleRate = sampleRate;
    }

    public int SampleRate { get; }

    public TimeSpan BufferedDuration
    {
        get
        {
            BufferedRead.Set();
            return _bufferedDuration;
        }
        set => _bufferedDuration = value;
    }

    public bool IsFaulted => Volatile.Read(ref _faulted) != 0;

    public Exception? FaultException => Volatile.Read(ref _faultException);

    public ManualResetEventSlim BufferedRead { get; } = new(false);

    public void RaisePlaybackStopped(Exception? exception)
    {
        Volatile.Write(ref _faultException, exception);
        Interlocked.Exchange(ref _faulted, 1);
    }

    public Exception? StartError { get; set; }

    public Exception? WriteError { get; set; }

    public bool ThrowOnFirstWriteOnly { get; set; }

    public bool BlockFirstWrite { get; set; }

    public int StartCount { get; private set; }

    public int FlushCount { get; private set; }

    public int AbortCount { get; private set; }

    public int DisposeCount { get; private set; }

    public ManualResetEventSlim Started { get; } = new(false);

    public ManualResetEventSlim FirstWriteEntered { get; } = new(false);

    public ManualResetEventSlim FirstWriteRelease { get; } = new(false);

    public ManualResetEventSlim Flushed { get; } = new(false);

    public List<float> Written { get; } = [];

    public List<int> WriteSizes { get; } = [];

    public void Start()
    {
        if (StartError is not null)
        {
            throw StartError;
        }

        StartCount++;
        Started.Set();
    }

    public void Write(ReadOnlySpan<float> samples)
    {
        int call = Interlocked.Increment(ref _writeCalls);
        if (call == 1)
        {
            FirstWriteEntered.Set();
            if (BlockFirstWrite)
            {
                FirstWriteRelease.Wait(TimeSpan.FromSeconds(5));
            }
        }

        if (WriteError is not null && (!ThrowOnFirstWriteOnly || call == 1))
        {
            throw WriteError;
        }

        lock (_writeLock)
        {
            WriteSizes.Add(samples.Length);
            foreach (float sample in samples)
            {
                Written.Add(sample);
            }
        }
    }

    public void Flush()
    {
        FlushCount++;
        Flushed.Set();
    }

    public void Abort()
    {
        AbortCount++;
        FirstWriteRelease.Set();
    }

    public void Dispose()
    {
        DisposeCount++;
        FirstWriteRelease.Set();
    }

    public float[] SnapshotWritten()
    {
        lock (_writeLock)
        {
            return Written.ToArray();
        }
    }
}

internal sealed class FakeOutputSinkFactory : IAudioOutputSinkFactory
{
    private readonly FakeOutputSink? _sink;

    public FakeOutputSinkFactory(FakeOutputSink? sink = null)
    {
        _sink = sink;
    }

    public Queue<FakeOutputSink> PendingSinks { get; } = new();

    public List<string?> DeviceIds { get; } = [];

    public List<int> SampleRates { get; } = [];

    public int CreateCount => DeviceIds.Count;

    public Exception? CreateError { get; set; }

    public IAudioOutputSink Create(string? deviceId, int sampleRate)
    {
        DeviceIds.Add(deviceId);
        SampleRates.Add(sampleRate);
        if (CreateError is not null)
        {
            throw CreateError;
        }

        if (PendingSinks.Count > 0)
        {
            return PendingSinks.Dequeue();
        }

        return _sink ?? new FakeOutputSink(sampleRate);
    }
}

internal sealed class FakeTextToSpeech : ITextToSpeech
{
    private readonly object _callsLock = new();
    private int _synthesizeCalls;

    public string Voice { get; set; } = "af_heart";

    public string ConfiguredDevice { get; set; } = "cpu";

    public string ActiveDevice { get; set; } = "cpu";

    public bool IsReady { get; set; } = true;

    public SpeechPcm Result { get; set; } = new([0.25f, -0.25f], 24000);

    public Exception? SynthesizeError { get; set; }

    public Func<int, SpeechPcm>? SynthesizeHandler { get; set; }

    public IReadOnlyList<VoiceOption> Voices { get; set; } = [];

    public int WarmupCalls { get; private set; }

    public List<(string Text, string Voice, double Speed)> Calls { get; } = [];

    public int SynthesizeCalls => Volatile.Read(ref _synthesizeCalls);

    public void Warmup() => WarmupCalls++;

    public void Warmup(IProgress<double>? progress) => WarmupCalls++;

    public SpeechPcm Synthesize(string text) => SynthesizeWith(text, Voice, 1.0);

    public SpeechPcm SynthesizeWith(string text, string voice, double speed)
    {
        int call = Interlocked.Increment(ref _synthesizeCalls);
        lock (_callsLock)
        {
            Calls.Add((text, voice, speed));
        }

        if (SynthesizeError is not null)
        {
            throw SynthesizeError;
        }

        return SynthesizeHandler is not null ? SynthesizeHandler(call) : Result;
    }

    public IReadOnlyList<VoiceOption> ListVoices() => Voices;
}

internal sealed class TestListLogger : ILogger
{
    private readonly object _lock = new();

    public List<(LogLevel Level, string Message)> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        string message = formatter(state, exception);
        if (exception is not null)
        {
            message = $"{message} {exception.Message}";
        }

        lock (_lock)
        {
            Entries.Add((logLevel, message));
        }
    }

    public bool HasEntry(LogLevel level, string contains)
    {
        lock (_lock)
        {
            return Entries.Any(entry =>
                entry.Level == level &&
                entry.Message.Contains(contains, StringComparison.OrdinalIgnoreCase));
        }
    }
}

internal static class AudioTestSignal
{
    public const int SourceRate = 48000;
    public const int TargetRate = 16000;
    public const int SourceFramesPerBlock = 1440;
    public const int TargetFramesPerBlock = 480;

    public static byte[] FloatStereoBlock(float left, float right, int frames = SourceFramesPerBlock)
    {
        var samples = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            samples[i * 2] = left;
            samples[i * 2 + 1] = right;
        }

        return MemoryMarshal.AsBytes(samples.AsSpan()).ToArray();
    }

    public static byte[] FloatStereoFrames(params (float Left, float Right)[] frames)
    {
        var samples = new float[frames.Length * 2];
        for (int i = 0; i < frames.Length; i++)
        {
            samples[i * 2] = frames[i].Left;
            samples[i * 2 + 1] = frames[i].Right;
        }

        return MemoryMarshal.AsBytes(samples.AsSpan()).ToArray();
    }

    public static byte[] FloatMono(float[] samples) =>
        MemoryMarshal.AsBytes(samples.AsSpan()).ToArray();

    public static byte[] MonoFloatBlock(float value, int frames = 480)
    {
        var samples = new float[frames];
        Array.Fill(samples, value);
        return MemoryMarshal.AsBytes(samples.AsSpan()).ToArray();
    }

    public static float[] SineStereoFrames(int frames, int sampleRate, double frequency, float amplitude)
    {
        var samples = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            float value = amplitude * (float)Math.Sin(2.0 * Math.PI * frequency * i / sampleRate);
            samples[i * 2] = value;
            samples[i * 2 + 1] = value;
        }

        return samples;
    }
}
