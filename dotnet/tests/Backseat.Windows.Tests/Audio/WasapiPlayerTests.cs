using Backseat.Core.Contracts;
using Backseat.Windows.Audio;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Windows.Tests.Audio;

public sealed class WasapiPlayerTests
{
    private static readonly TimeSpan SlowCiTimeout = TimeSpan.FromSeconds(15);

    private static AudioEndpoint Render(string id, string name) => new()
    {
        Id = id,
        Name = name,
        HostApiName = WasapiDevices.DefaultHostApiName,
        Flow = AudioEndpointFlow.Render,
    };

    [Fact]
    public async Task Plays_chunk_in_480_frame_slices_and_completes_wait()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Defaults[(AudioEndpointFlow.Render, AudioEndpointRole.Communications)] = Render("out-default", "Desk Speakers");
        var sink = new FakeOutputSink(24000);
        var factory = new FakeOutputSinkFactory(sink);
        using var player = new WasapiPlayer(new AudioConfig(), sampleRate: 24000, devices: devices, sinks: factory);
        float[] samples = Enumerable.Range(0, 1000).Select(i => (i % 10) / 10f).ToArray();
        player.Start();

        player.Enqueue(new SpeechPcm(samples, 24000));

        Assert.True(await player.WaitUntilDoneAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(samples, sink.SnapshotWritten());
        Assert.Equal([480, 480, 40], sink.WriteSizes);
        Assert.Equal(24000, factory.SampleRates[0]);
        Assert.Equal("out-default", factory.DeviceIds[0]);
        Assert.Equal(1, sink.StartCount);
    }

    [Fact]
    public async Task Resamples_arbitrary_input_sample_rate_to_sink_rate()
    {
        var sink = new FakeOutputSink(24000);
        var factory = new FakeOutputSinkFactory(sink);
        using var player = new WasapiPlayer(new AudioConfig(), sampleRate: 24000, sinks: factory);
        var samples = new float[2400];
        Array.Fill(samples, 0.25f);
        player.Start();

        player.Enqueue(new SpeechPcm(samples, 48000));

        Assert.True(await player.WaitUntilDoneAsync(TimeSpan.FromSeconds(2)));
        float[] written = sink.SnapshotWritten();
        Assert.Equal(1200, written.Length);
        Assert.All(written[4..^4], sample => Assert.InRange(sample, 0.22f, 0.28f));
        Assert.All(sink.WriteSizes, size => Assert.InRange(size, 1, 480));
    }

    [Fact]
    public async Task Cancel_drops_stale_chunks_flushes_device_and_allows_new_audio()
    {
        var sink = new FakeOutputSink(24000)
        {
            BlockFirstWrite = true,
        };
        var factory = new FakeOutputSinkFactory(sink);
        using var player = new WasapiPlayer(new AudioConfig(), sampleRate: 24000, sinks: factory);
        var activeSamples = new float[24000];
        Array.Fill(activeSamples, 0.1f);
        var staleSamples = new float[4800];
        Array.Fill(staleSamples, 0.9f);
        player.Start();
        player.Enqueue(new SpeechPcm(activeSamples, 24000));
        Assert.True(sink.FirstWriteEntered.Wait(TimeSpan.FromSeconds(2)));

        player.Enqueue(new SpeechPcm(staleSamples, 24000));
        player.Cancel();
        sink.FirstWriteRelease.Set();

        Assert.True(await player.WaitUntilDoneAsync(TimeSpan.FromSeconds(2)));
        Assert.True(sink.Flushed.Wait(TimeSpan.FromSeconds(2)));
        float[] afterCancel = sink.SnapshotWritten();
        Assert.DoesNotContain(afterCancel, sample => Math.Abs(sample - 0.9f) < 1e-3f);
        Assert.True(afterCancel.Length < activeSamples.Length);

        var freshSamples = new float[480];
        Array.Fill(freshSamples, 0.5f);
        player.Enqueue(new SpeechPcm(freshSamples, 24000));
        Assert.True(await player.WaitUntilDoneAsync(TimeSpan.FromSeconds(2)));
        Assert.Contains(sink.SnapshotWritten(), sample => Math.Abs(sample - 0.5f) < 1e-3f);
    }

    [Fact]
    public async Task WaitUntilDone_returns_false_on_timeout_then_true_after_write()
    {
        var sink = new FakeOutputSink(24000)
        {
            BlockFirstWrite = true,
        };
        var factory = new FakeOutputSinkFactory(sink);
        using var player = new WasapiPlayer(new AudioConfig(), sampleRate: 24000, sinks: factory);
        var samples = new float[2400];
        Array.Fill(samples, 0.2f);
        player.Start();
        player.Enqueue(new SpeechPcm(samples, 24000));
        Assert.True(sink.FirstWriteEntered.Wait(TimeSpan.FromSeconds(2)));

        Assert.False(await player.WaitUntilDoneAsync(TimeSpan.FromMilliseconds(30)));

        sink.FirstWriteRelease.Set();
        Assert.True(await player.WaitUntilDoneAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(samples.Length, sink.SnapshotWritten().Length);
    }

    [Fact]
    public async Task Write_failure_drops_chunk_and_worker_continues()
    {
        var sink = new FakeOutputSink(24000)
        {
            WriteError = new IOException("write failed"),
            ThrowOnFirstWriteOnly = true,
        };
        var factory = new FakeOutputSinkFactory(sink);
        var logger = new TestListLogger();
        using var player = new WasapiPlayer(new AudioConfig(), logger, 24000, sinks: factory);
        var bad = new float[480];
        Array.Fill(bad, 0.3f);
        var good = new float[480];
        Array.Fill(good, 0.7f);
        player.Start();

        player.Enqueue(new SpeechPcm(bad, 24000));
        Assert.True(await player.WaitUntilDoneAsync(TimeSpan.FromSeconds(2)));
        Assert.True(logger.HasEntry(LogLevel.Warning, "Audio output write failed"));

        player.Enqueue(new SpeechPcm(good, 24000));
        Assert.True(await player.WaitUntilDoneAsync(TimeSpan.FromSeconds(2)));
        Assert.Contains(sink.SnapshotWritten(), sample => Math.Abs(sample - 0.7f) < 1e-3f);
    }

    [Fact]
    public async Task Configured_output_device_name_is_resolved()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Endpoints.Add(Render("spk-2", "Desk Speakers"));
        var sink = new FakeOutputSink(24000);
        var factory = new FakeOutputSinkFactory(sink);
        var config = new AudioConfig { OutputDevice = "desk speakers" };
        using var player = new WasapiPlayer(config, sampleRate: 24000, devices: devices, sinks: factory);
        player.Start();

        player.Enqueue(new SpeechPcm([0.1f], 24000));

        Assert.True(await player.WaitUntilDoneAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal("spk-2", factory.DeviceIds[0]);
    }

    [Fact]
    public async Task Missing_configured_device_warns_and_falls_back_to_default()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Endpoints.Add(Render("spk-1", "Desk Speakers"));
        devices.Defaults[(AudioEndpointFlow.Render, AudioEndpointRole.Communications)] =
            Render("spk-default", "Default Speakers");
        var sink = new FakeOutputSink(24000);
        var factory = new FakeOutputSinkFactory(sink);
        var logger = new TestListLogger();
        var config = new AudioConfig { OutputDevice = "Missing Output" };
        using var player = new WasapiPlayer(config, logger, 24000, devices, factory);
        player.Start();

        player.Enqueue(new SpeechPcm([0.1f], 24000));

        Assert.True(await player.WaitUntilDoneAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(1, factory.CreateCount);
        Assert.Equal("spk-default", factory.DeviceIds[0]);
        Assert.NotEmpty(sink.SnapshotWritten());
        Assert.True(logger.HasEntry(LogLevel.Warning, "No output audio device matching 'Missing Output'"));
        Assert.True(logger.HasEntry(LogLevel.Warning, "retrying with the default output device"));
    }

    [Fact]
    public async Task Close_is_idempotent_and_disposes_sink()
    {
        var sink = new FakeOutputSink(24000);
        var factory = new FakeOutputSinkFactory(sink);
        var player = new WasapiPlayer(new AudioConfig(), sampleRate: 24000, sinks: factory);

        player.Start();
        player.Start();
        Assert.True(sink.Started.Wait(TimeSpan.FromSeconds(2)));
        player.Close();
        player.Close();
        player.Dispose();
        player.Start();

        Assert.Equal(1, factory.CreateCount);
        Assert.Equal(1, sink.DisposeCount);
        Assert.True(await player.WaitUntilDoneAsync(TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task Close_aborts_wedged_sink_so_worker_can_exit()
    {
        var sink = new FakeOutputSink(24000)
        {
            BlockFirstWrite = true,
        };
        var factory = new FakeOutputSinkFactory(sink);
        var player = new WasapiPlayer(new AudioConfig(), sampleRate: 24000, sinks: factory);
        var samples = new float[4800];
        Array.Fill(samples, 0.1f);
        player.Start();
        player.Enqueue(new SpeechPcm(samples, 24000));
        Assert.True(sink.FirstWriteEntered.Wait(TimeSpan.FromSeconds(2)));

        player.Close();

        Assert.True(sink.AbortCount >= 1);
        Assert.Equal(1, sink.DisposeCount);
        Assert.True(await player.WaitUntilDoneAsync(TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task Empty_audio_is_ignored()
    {
        var sink = new FakeOutputSink(24000);
        var factory = new FakeOutputSinkFactory(sink);
        using var player = new WasapiPlayer(new AudioConfig(), sampleRate: 24000, sinks: factory);
        player.Start();

        player.Enqueue(new SpeechPcm([], 24000));

        Assert.True(await player.WaitUntilDoneAsync(TimeSpan.FromMilliseconds(50)));
        Assert.Empty(sink.SnapshotWritten());
    }
    [Fact]
    public async Task Sink_fault_during_playback_recreates_sink_and_completes_chunk_promptly()
    {
        var dead = new GatedFaultSink(24000);
        var fresh = new FakeOutputSink(24000);
        var factory = new SequenceSinkFactory(dead, fresh);
        var logger = new TestListLogger();
        using var player = new WasapiPlayer(new AudioConfig(), logger, 24000, sinks: factory);
        player.Start();
        var samples = new float[480 * 3];
        Array.Fill(samples, 0.25f);

        player.Enqueue(new SpeechPcm(samples, 24000));
        await dead.SecondBufferedReadEntered.WaitAsync(SlowCiTimeout);
        try
        {
            dead.RaisePlaybackStopped(new IOException("audio device disconnected"));
        }
        finally
        {
            dead.ReleaseSecondBufferedRead();
        }

        Assert.True(await player.WaitUntilDoneAsync(SlowCiTimeout));
        Assert.False(
            dead.BufferedReadAfterFault,
            "Worker read BufferedDuration after fault instead of observing IsFaulted.");
        Assert.True(dead.DisposeCount >= 1);
        Assert.Equal(2, factory.CreateCount);
        Assert.True(logger.HasEntry(LogLevel.Warning, "recreating output sink"));

        var next = new float[480];
        Array.Fill(next, 0.5f);
        player.Enqueue(new SpeechPcm(next, 24000));
        Assert.True(await player.WaitUntilDoneAsync(SlowCiTimeout));
        Assert.Contains(fresh.SnapshotWritten(), sample => Math.Abs(sample - 0.5f) < 1e-3f);
    }

    [Fact]
    public async Task Sink_stall_without_playback_stopped_times_out_and_recreates_sink()
    {
        var stalled = new FakeOutputSink(24000)
        {
            BufferedDuration = TimeSpan.FromMilliseconds(500),
        };
        var fresh = new FakeOutputSink(24000);
        var factory = new FakeOutputSinkFactory();
        factory.PendingSinks.Enqueue(stalled);
        factory.PendingSinks.Enqueue(fresh);
        var logger = new TestListLogger();
        using var player = new WasapiPlayer(new AudioConfig(), logger, 24000, sinks: factory);
        player.Start();
        Assert.True(stalled.Started.Wait(TimeSpan.FromSeconds(2)));
        var samples = new float[480 * 2];
        Array.Fill(samples, 0.2f);
        var stopwatch = Stopwatch.StartNew();

        player.Enqueue(new SpeechPcm(samples, 24000));

        Assert.True(await player.WaitUntilDoneAsync(TimeSpan.FromSeconds(5)));
        Assert.True(stopwatch.Elapsed >= TimeSpan.FromMilliseconds(1400));
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(4));
        Assert.True(stalled.DisposeCount >= 1);
        Assert.Equal(2, factory.CreateCount);
        Assert.True(logger.HasEntry(LogLevel.Warning, "stalled while buffering"));
    }

    [Fact]
    public async Task Faulted_sink_recovery_falls_back_to_default_device_when_configured_device_vanishes()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Endpoints.Add(Render("spk-1", "Desk Speakers"));
        var dead = new FakeOutputSink(24000)
        {
            BufferedDuration = TimeSpan.FromMilliseconds(500),
        };
        var fresh = new FakeOutputSink(24000);
        var factory = new FakeOutputSinkFactory();
        factory.PendingSinks.Enqueue(dead);
        factory.PendingSinks.Enqueue(fresh);
        var config = new AudioConfig { OutputDevice = "Desk Speakers" };
        using var player = new WasapiPlayer(config, sampleRate: 24000, devices: devices, sinks: factory);
        player.Start();
        Assert.True(dead.Started.Wait(TimeSpan.FromSeconds(2)));
        devices.Endpoints.Clear();

        player.Enqueue(new SpeechPcm(new float[480 * 2], 24000));
        Assert.True(dead.BufferedRead.Wait(TimeSpan.FromSeconds(2)));
        dead.RaisePlaybackStopped(new IOException("device removed"));

        Assert.True(await player.WaitUntilDoneAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(2, factory.CreateCount);
        Assert.Equal("spk-1", factory.DeviceIds[0]);
        Assert.Null(factory.DeviceIds[1]);
    }

    [Fact]
    public async Task ReloadOutputDevice_recreates_sink_and_plays_queued_chunk_on_new_device()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Endpoints.Add(Render("spk-old", "Old Speakers"));
        devices.Endpoints.Add(Render("spk-new", "New Speakers"));
        var oldSink = new FakeOutputSink(24000);
        var newSink = new FakeOutputSink(24000);
        var factory = new FakeOutputSinkFactory();
        factory.PendingSinks.Enqueue(oldSink);
        factory.PendingSinks.Enqueue(newSink);
        var logger = new TestListLogger();
        var config = new AudioConfig { OutputDevice = "Old Speakers" };
        using var player = new WasapiPlayer(config, logger, 24000, devices, factory);
        player.Start();
        Assert.True(oldSink.Started.Wait(TimeSpan.FromSeconds(2)));
        Assert.Equal(1, factory.CreateCount);
        Assert.Equal("spk-old", factory.DeviceIds[0]);

        player.ReloadOutputDevice("New Speakers");
        var samples = new float[480];
        Array.Fill(samples, 0.5f);
        player.Enqueue(new SpeechPcm(samples, 24000));

        Assert.True(await player.WaitUntilDoneAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal("New Speakers", config.OutputDevice);
        Assert.Equal(2, factory.CreateCount);
        Assert.Equal("spk-new", factory.DeviceIds[1]);
        Assert.True(oldSink.DisposeCount >= 1);
        Assert.Contains(newSink.SnapshotWritten(), sample => Math.Abs(sample - 0.5f) < 1e-3f);
        Assert.True(logger.HasEntry(LogLevel.Information, "Reloading output audio device to 'New Speakers'"));
        Assert.True(logger.HasEntry(LogLevel.Information, "Reloaded output audio device to 'New Speakers'"));
    }

    [Fact]
    public async Task ReloadOutputDevice_to_missing_device_falls_back_to_default()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Endpoints.Add(Render("spk-old", "Old Speakers"));
        devices.Defaults[(AudioEndpointFlow.Render, AudioEndpointRole.Communications)] =
            Render("spk-default", "Default Speakers");
        var oldSink = new FakeOutputSink(24000);
        var defaultSink = new FakeOutputSink(24000);
        var factory = new FakeOutputSinkFactory();
        factory.PendingSinks.Enqueue(oldSink);
        factory.PendingSinks.Enqueue(defaultSink);
        var logger = new TestListLogger();
        var config = new AudioConfig { OutputDevice = "Old Speakers" };
        using var player = new WasapiPlayer(config, logger, 24000, devices, factory);
        player.Start();
        Assert.True(oldSink.Started.Wait(TimeSpan.FromSeconds(2)));

        player.ReloadOutputDevice("Missing Output");
        player.Enqueue(new SpeechPcm([0.25f], 24000));

        Assert.True(await player.WaitUntilDoneAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal("Missing Output", config.OutputDevice);
        Assert.Equal(2, factory.CreateCount);
        Assert.Equal("spk-default", factory.DeviceIds[1]);
        Assert.True(oldSink.DisposeCount >= 1);
        Assert.NotEmpty(defaultSink.SnapshotWritten());
        Assert.True(logger.HasEntry(LogLevel.Warning, "No output audio device matching 'Missing Output'"));
        Assert.True(logger.HasEntry(LogLevel.Warning, "retrying with the default output device"));
    }

    [Fact]
    public void ReloadOutputDevice_before_start_uses_new_device_for_initial_sink()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Endpoints.Add(Render("spk-old", "Old Speakers"));
        devices.Endpoints.Add(Render("spk-new", "New Speakers"));
        var sink = new FakeOutputSink(24000);
        var factory = new FakeOutputSinkFactory(sink);
        var config = new AudioConfig { OutputDevice = "Old Speakers" };
        using var player = new WasapiPlayer(config, sampleRate: 24000, devices: devices, sinks: factory);

        player.ReloadOutputDevice("New Speakers");
        player.Start();

        Assert.True(sink.Started.Wait(TimeSpan.FromSeconds(2)));
        Assert.Equal("New Speakers", config.OutputDevice);
        Assert.Equal(1, factory.CreateCount);
        Assert.Equal("spk-new", factory.DeviceIds[0]);
    }

    private sealed class GatedFaultSink(int sampleRate) : IAudioOutputSink
    {
        private readonly TaskCompletionSource<bool> _secondBufferedReadEntered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim _releaseSecondRead = new(false);
        private int _bufferedReads;
        private int _faulted;
        private Exception? _faultException;
        private int _disposed;
        private int _bufferedReadAfterFault;

        public int SampleRate => sampleRate;

        public Task SecondBufferedReadEntered => _secondBufferedReadEntered.Task;

        public bool BufferedReadAfterFault => Volatile.Read(ref _bufferedReadAfterFault) != 0;

        public int DisposeCount => Volatile.Read(ref _disposed);

        public TimeSpan BufferedDuration
        {
            get
            {
                int call = Interlocked.Increment(ref _bufferedReads);
                if (Volatile.Read(ref _faulted) != 0)
                {
                    Interlocked.Exchange(ref _bufferedReadAfterFault, 1);
                    throw new InvalidOperationException(
                        "Worker read BufferedDuration after the sink faulted instead of observing IsFaulted.");
                }

                if (call == 1)
                {
                    return TimeSpan.FromMilliseconds(500);
                }

                if (call == 2)
                {
                    _secondBufferedReadEntered.TrySetResult(true);
                    _releaseSecondRead.Wait(TimeSpan.FromSeconds(5));
                    return TimeSpan.FromMilliseconds(500);
                }

                return TimeSpan.FromMilliseconds(500);
            }
        }

        public bool IsFaulted => Volatile.Read(ref _faulted) != 0;

        public Exception? FaultException => Volatile.Read(ref _faultException);

        public void RaisePlaybackStopped(Exception? exception)
        {
            Volatile.Write(ref _faultException, exception);
            Interlocked.Exchange(ref _faulted, 1);
        }

        public void ReleaseSecondBufferedRead() => _releaseSecondRead.Set();

        public void Start()
        {
        }

        public void Write(ReadOnlySpan<float> samples)
        {
        }

        public void Flush()
        {
        }

        public void Abort()
        {
        }

        public void Dispose() => Interlocked.Increment(ref _disposed);
    }

    private sealed class SequenceSinkFactory : IAudioOutputSinkFactory
    {
        private readonly Queue<IAudioOutputSink> _pending;

        public SequenceSinkFactory(params IAudioOutputSink[] sinks)
        {
            _pending = new Queue<IAudioOutputSink>(sinks);
        }

        public int CreateCount { get; private set; }

        public IAudioOutputSink Create(string? deviceId, int sampleRate)
        {
            CreateCount++;
            if (_pending.Count == 0)
            {
                throw new InvalidOperationException("No sequence sink configured.");
            }

            return _pending.Dequeue();
        }
    }

}
