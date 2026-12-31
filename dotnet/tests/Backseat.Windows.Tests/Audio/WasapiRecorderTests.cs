using Backseat.Core.Audio;
using Backseat.Core.Contracts;
using Backseat.Windows.Audio;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Windows.Tests.Audio;

public sealed class WasapiRecorderTests
{
    private static readonly TimeSpan SlowCiTimeout = TimeSpan.FromSeconds(15);

    [Fact]
    public void PreRoll_counts_toward_max_record_duration()
    {
        var config = new AudioConfig { PrerollMs = 150, MaxRecordS = 1 };
        var stream = new FakeCaptureStream();
        var factory = new FakeCaptureStreamFactory(stream);
        using var recorder = new WasapiRecorder(config, streams: factory);
        recorder.StartStream();

        for (int i = 0; i < 5; i++)
        {
            stream.Emit(AudioTestSignal.FloatStereoBlock(0.1f, 0.1f));
        }

        recorder.BeginRecording();
        for (int i = 0; i < 100; i++)
        {
            stream.Emit(AudioTestSignal.FloatStereoBlock(0.2f, 0.2f));
        }

        float[] audio = recorder.EndRecording();

        Assert.Equal(16000, audio.Length);
        Assert.All(audio[4..2300], sample => Assert.InRange(sample, 0.09f, 0.11f));
        Assert.All(audio[2500..], sample => Assert.InRange(sample, 0.19f, 0.21f));
    }

    [Fact]
    public void Raises_clamped_rms_levels_and_survives_callback_exceptions()
    {
        var config = new AudioConfig { PrerollMs = 0, MaxRecordS = 2 };
        var stream = new FakeCaptureStream(NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(stream);
        var logger = new TestListLogger();
        using var recorder = new WasapiRecorder(config, logger, streams: factory);
        var levels = new List<(double Level, double Elapsed)>();
        recorder.LevelChanged += (_, _) => throw new InvalidOperationException("UI callback failed");
        recorder.LevelChanged += (level, elapsed) => levels.Add((level, elapsed));
        recorder.StartStream();
        recorder.BeginRecording();

        stream.Emit(AudioTestSignal.MonoFloatBlock(0.1f));
        stream.Emit(AudioTestSignal.MonoFloatBlock(0.5f));
        float[] audio = recorder.EndRecording();

        Assert.Equal(2, levels.Count);
        Assert.InRange(levels[0].Level, 0.35, 0.45);
        Assert.InRange(levels[1].Level, 0.95, 1.0);
        Assert.True(levels[0].Elapsed >= 0.0);
        Assert.True(levels[1].Elapsed >= levels[0].Elapsed);
        Assert.NotEmpty(audio);
        Assert.True(logger.HasEntry(LogLevel.Warning, "Audio level callback failed"));
    }

    [Fact]
    public void StartStream_resolves_configured_input_device_name()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Endpoints.Add(new AudioEndpoint
        {
            Id = "mic-42",
            Name = "USB Microphone",
            HostApiName = WasapiDevices.DefaultHostApiName,
            Flow = AudioEndpointFlow.Capture,
        });
        var stream = new FakeCaptureStream();
        var factory = new FakeCaptureStreamFactory(stream);
        var config = new AudioConfig { InputDevice = "  usb microphone  " };
        using var recorder = new WasapiRecorder(config, devices: devices, streams: factory);

        recorder.StartStream();
        recorder.StartStream();

        Assert.Equal(1, factory.CreateCount);
        Assert.Equal("mic-42", factory.DeviceIds[0]);
        Assert.Equal(1, stream.StartCount);
    }

    [Fact]
    public void StartStream_uses_communications_default_input_device()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var endpoint = new AudioEndpoint
        {
            Id = "default-mic",
            Name = "Default Mic",
            HostApiName = WasapiDevices.DefaultHostApiName,
            Flow = AudioEndpointFlow.Capture,
        };
        devices.Defaults[(AudioEndpointFlow.Capture, AudioEndpointRole.Communications)] = endpoint;
        var stream = new FakeCaptureStream();
        var factory = new FakeCaptureStreamFactory(stream);
        using var recorder = new WasapiRecorder(new AudioConfig(), devices: devices, streams: factory);

        recorder.StartStream();

        Assert.Equal("default-mic", factory.DeviceIds[0]);
    }

    [Fact]
    public void StartStream_throws_clear_error_when_configured_device_is_missing()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Endpoints.Add(new AudioEndpoint
        {
            Id = "mic-1",
            Name = "USB Microphone",
            HostApiName = WasapiDevices.DefaultHostApiName,
            Flow = AudioEndpointFlow.Capture,
        });
        var factory = new FakeCaptureStreamFactory();
        var config = new AudioConfig { InputDevice = "Missing Mic" };
        using var recorder = new WasapiRecorder(config, devices: devices, streams: factory);

        var error = Assert.Throws<AudioDeviceNotFoundException>(() => { recorder.StartStream(); });

        Assert.Equal(
            "No input audio device matching 'Missing Mic'. Available input devices: USB Microphone",
            error.Message);
        Assert.Equal(0, factory.CreateCount);
    }

    [Fact]
    public void Lifecycle_methods_are_safe_before_start_and_after_dispose()
    {
        var config = new AudioConfig();
        var stream = new FakeCaptureStream();
        var factory = new FakeCaptureStreamFactory(stream);
        var recorder = new WasapiRecorder(config, streams: factory);

        Assert.Empty(recorder.EndRecording());
        recorder.BeginRecording();
        Assert.Empty(recorder.EndRecording());

        recorder.Dispose();
        recorder.Dispose();
        Assert.Throws<ObjectDisposedException>(() => { recorder.StartStream(); });
    }

    [Fact]
    public void Stream_stop_with_error_resets_recording_state_and_restarts_capture()
    {
        var config = new AudioConfig { PrerollMs = 0, MaxRecordS = 2 };
        var first = new FakeCaptureStream(NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var restarted = new FakeCaptureStream(NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(first, restarted);
        var logger = new TestListLogger();
        using var recorder = new WasapiRecorder(config, logger, streams: factory);
        recorder.StartStream();
        recorder.BeginRecording();
        first.Emit(AudioTestSignal.MonoFloatBlock(0.2f));

        first.RaiseStopped(new InvalidOperationException("device disconnected"));

        Assert.Empty(recorder.EndRecording());
        Assert.True(first.Disposed);
        Assert.Equal(2, factory.CreateCount);
        Assert.Equal(1, restarted.StartCount);
        Assert.True(logger.HasEntry(LogLevel.Warning, "Audio capture stream stopped unexpectedly"));
        Assert.True(logger.HasEntry(LogLevel.Information, "Audio capture stream restarted"));

        recorder.BeginRecording();
        restarted.Emit(AudioTestSignal.MonoFloatBlock(0.3f));
        Assert.Equal(AudioTestSignal.TargetFramesPerBlock, recorder.EndRecording().Length);
    }

    [Fact]
    public void Unexpected_stop_while_idle_restarts_stream_and_captures_next_take()
    {
        var config = new AudioConfig { PrerollMs = 0, MaxRecordS = 2 };
        var first = new FakeCaptureStream(NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var restarted = new FakeCaptureStream(NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(first, restarted);
        var logger = new TestListLogger();
        using var recorder = new WasapiRecorder(config, logger, streams: factory);
        recorder.StartStream();
        first.Emit(AudioTestSignal.MonoFloatBlock(0.1f));

        first.RaiseStopped(null);

        Assert.True(first.Disposed);
        Assert.Equal(2, factory.CreateCount);
        Assert.Equal(1, restarted.StartCount);
        Assert.True(logger.HasEntry(LogLevel.Warning, "Audio capture stream stopped unexpectedly"));

        recorder.BeginRecording();
        restarted.Emit(AudioTestSignal.MonoFloatBlock(0.4f));
        float[] captured = recorder.EndRecording();
        Assert.Equal(AudioTestSignal.TargetFramesPerBlock, captured.Length);
        Assert.All(captured, sample => Assert.InRange(sample, 0.39f, 0.41f));
    }

    [Fact]
    public void BeginRecording_restarts_stopped_stream_before_capturing()
    {
        var config = new AudioConfig { PrerollMs = 0, MaxRecordS = 2 };
        var first = new FakeCaptureStream(NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var restarted = new FakeCaptureStream(NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(first, restarted);
        var logger = new TestListLogger();
        using var recorder = new WasapiRecorder(config, logger, streams: factory);
        recorder.StartStream();
        factory.CreateError = new IOException("device still unplugged");
        first.RaiseStopped(new InvalidOperationException("unplugged"));
        Assert.True(first.Disposed);
        Assert.True(logger.HasEntry(LogLevel.Error, "Failed to restart audio capture stream after unexpected stop"));

        factory.CreateError = null;
        recorder.BeginRecording();
        restarted.Emit(AudioTestSignal.MonoFloatBlock(0.4f));
        float[] captured = recorder.EndRecording();

        Assert.Equal(1, restarted.StartCount);
        Assert.Equal(AudioTestSignal.TargetFramesPerBlock, captured.Length);
        Assert.All(captured, sample => Assert.InRange(sample, 0.39f, 0.41f));
    }

    [Fact]
    public void BeginRecording_throws_and_logs_when_capture_stream_cannot_start()
    {
        var config = new AudioConfig { PrerollMs = 0, MaxRecordS = 2 };
        var factory = new FakeCaptureStreamFactory { CreateError = new IOException("no input device") };
        var logger = new TestListLogger();
        using var recorder = new WasapiRecorder(config, logger, streams: factory);

        var error = Assert.Throws<InvalidOperationException>(() => recorder.BeginRecording());

        Assert.Equal("Audio capture stream is not running and could not be restarted.", error.Message);
        Assert.Empty(recorder.EndRecording());
        Assert.True(logger.HasEntry(LogLevel.Error, "Cannot begin recording"));
    }

    [Fact]
    public void BeginRecording_throws_when_stopped_stream_cannot_be_restarted()
    {
        var config = new AudioConfig { PrerollMs = 0, MaxRecordS = 2 };
        var first = new FakeCaptureStream(NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(first);
        var logger = new TestListLogger();
        using var recorder = new WasapiRecorder(config, logger, streams: factory);
        recorder.StartStream();
        first.RaiseStopped(new InvalidOperationException("device disconnected"));
        Assert.True(first.Disposed);
        Assert.True(logger.HasEntry(LogLevel.Error, "Failed to restart audio capture stream after unexpected stop"));

        var error = Assert.Throws<InvalidOperationException>(() => recorder.BeginRecording());

        Assert.Equal("Audio capture stream is not running and could not be restarted.", error.Message);
        Assert.Empty(recorder.EndRecording());
        Assert.True(logger.HasEntry(LogLevel.Error, "Cannot begin recording"));
    }

    [Fact]
    public void FrameCaptured_emits_480_sample_blocks_only_while_recording()
    {
        var config = new AudioConfig { PrerollMs = 0, MaxRecordS = 2 };
        var stream = new FakeCaptureStream(NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(stream);
        using var recorder = new WasapiRecorder(config, streams: factory);
        var frames = new List<float[]>();
        recorder.FrameCaptured += span => frames.Add(span.ToArray());
        recorder.StartStream();

        stream.Emit(AudioTestSignal.MonoFloatBlock(0.25f));
        Assert.Empty(frames);

        recorder.BeginRecording();
        stream.Emit(AudioTestSignal.MonoFloatBlock(0.1f));
        stream.Emit(AudioTestSignal.MonoFloatBlock(0.5f, frames: 960));

        Assert.Equal(3, frames.Count);
        Assert.All(frames, frame => Assert.Equal(AudioTestSignal.TargetFramesPerBlock, frame.Length));
        Assert.All(frames[0], sample => Assert.InRange(sample, 0.09f, 0.11f));
        Assert.All(frames[1], sample => Assert.InRange(sample, 0.49f, 0.51f));
        Assert.All(frames[2], sample => Assert.InRange(sample, 0.49f, 0.51f));

        recorder.EndRecording();
        stream.Emit(AudioTestSignal.MonoFloatBlock(0.2f));
        Assert.Equal(3, frames.Count);
    }

    [Fact]
    public async Task FrameCaptured_runs_outside_state_lock()
    {
        var config = new AudioConfig { PrerollMs = 0, MaxRecordS = 2 };
        var stream = new FakeCaptureStream(NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(stream);
        using var recorder = new WasapiRecorder(config, streams: factory);
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim(false);
        recorder.FrameCaptured += _ =>
        {
            entered.TrySetResult(true);
            release.Wait(SlowCiTimeout);
        };
        recorder.StartStream();
        recorder.BeginRecording();

        Task emitTask = Task.Factory.StartNew(
            () => stream.Emit(AudioTestSignal.MonoFloatBlock(0.1f)),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        try
        {
            await entered.Task.WaitAsync(SlowCiTimeout);
            Task<float[]> endTask = Task.Factory.StartNew(
                recorder.EndRecording,
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
            await endTask.WaitAsync(SlowCiTimeout);
        }
        finally
        {
            release.Set();
            await emitTask.WaitAsync(SlowCiTimeout);
        }
    }

    [Fact]
    public void FrameCaptured_catches_handler_exceptions_and_continues_other_handlers()
    {
        var config = new AudioConfig { PrerollMs = 0, MaxRecordS = 2 };
        var stream = new FakeCaptureStream(NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(stream);
        var logger = new TestListLogger();
        using var recorder = new WasapiRecorder(config, logger, streams: factory);
        var seen = new List<float>();
        recorder.FrameCaptured += _ => throw new InvalidOperationException("frame callback failed");
        recorder.FrameCaptured += span => seen.Add(span[0]);
        recorder.StartStream();
        recorder.BeginRecording();

        stream.Emit(AudioTestSignal.MonoFloatBlock(0.3f));
        recorder.EndRecording();

        Assert.Single(seen);
        Assert.InRange(seen[0], 0.29f, 0.31f);
        Assert.True(logger.HasEntry(LogLevel.Warning, "Audio frame callback failed"));
    }

    [Fact]
    public void ReloadInputDevice_switches_to_new_device_and_disposes_old_stream()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Endpoints.Add(new AudioEndpoint
        {
            Id = "mic-old",
            Name = "Old Mic",
            HostApiName = WasapiDevices.DefaultHostApiName,
            Flow = AudioEndpointFlow.Capture,
        });
        devices.Endpoints.Add(new AudioEndpoint
        {
            Id = "mic-new",
            Name = "New Mic",
            HostApiName = WasapiDevices.DefaultHostApiName,
            Flow = AudioEndpointFlow.Capture,
        });
        var first = new FakeCaptureStream(NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var second = new FakeCaptureStream(NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(first, second);
        var config = new AudioConfig { InputDevice = "Old Mic" };
        using var recorder = new WasapiRecorder(config, devices: devices, streams: factory);

        recorder.StartStream();
        Assert.Equal("mic-old", factory.DeviceIds[0]);

        recorder.ReloadInputDevice("  New Mic  ");

        Assert.Equal("New Mic", config.InputDevice);
        Assert.True(first.Disposed);
        Assert.Equal(1, first.StopCount);
        Assert.Equal(2, factory.CreateCount);
        Assert.Equal("mic-new", factory.DeviceIds[1]);
        Assert.Equal(1, second.StartCount);

        recorder.BeginRecording();
        second.Emit(AudioTestSignal.MonoFloatBlock(0.4f));
        float[] captured = recorder.EndRecording();

        Assert.Equal(AudioTestSignal.TargetFramesPerBlock, captured.Length);
        Assert.All(captured, sample => Assert.InRange(sample, 0.39f, 0.41f));
    }

    [Fact]
    public void ReloadInputDevice_when_not_started_updates_config_without_opening_stream()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Endpoints.Add(new AudioEndpoint
        {
            Id = "mic-new",
            Name = "New Mic",
            HostApiName = WasapiDevices.DefaultHostApiName,
            Flow = AudioEndpointFlow.Capture,
        });
        var stream = new FakeCaptureStream(NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(stream);
        var config = new AudioConfig();
        using var recorder = new WasapiRecorder(config, devices: devices, streams: factory);

        recorder.ReloadInputDevice("New Mic");

        Assert.Equal("New Mic", config.InputDevice);
        Assert.Equal(0, factory.CreateCount);

        recorder.StartStream();

        Assert.Equal(1, factory.CreateCount);
        Assert.Equal("mic-new", factory.DeviceIds[0]);
    }

    [Fact]
    public void ReloadInputDevice_missing_device_warns_and_falls_back_to_default()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Endpoints.Add(new AudioEndpoint
        {
            Id = "mic-old",
            Name = "Old Mic",
            HostApiName = WasapiDevices.DefaultHostApiName,
            Flow = AudioEndpointFlow.Capture,
        });
        devices.Defaults[(AudioEndpointFlow.Capture, AudioEndpointRole.Communications)] =
            new AudioEndpoint
            {
                Id = "default-mic",
                Name = "Default Mic",
                HostApiName = WasapiDevices.DefaultHostApiName,
                Flow = AudioEndpointFlow.Capture,
            };
        var first = new FakeCaptureStream(NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var fallback = new FakeCaptureStream(NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(first, fallback);
        var logger = new TestListLogger();
        var config = new AudioConfig { InputDevice = "Old Mic" };
        using var recorder = new WasapiRecorder(config, logger, devices: devices, streams: factory);
        recorder.StartStream();

        recorder.ReloadInputDevice("Missing Mic");

        Assert.True(first.Disposed);
        Assert.Equal(2, factory.CreateCount);
        Assert.Equal("default-mic", factory.DeviceIds[1]);
        Assert.Equal(1, fallback.StartCount);
        Assert.Equal("Missing Mic", config.InputDevice);
        Assert.True(logger.HasEntry(LogLevel.Warning, "unavailable; falling back to default input device"));
        Assert.True(logger.HasEntry(LogLevel.Information, "Reloaded input audio device using the default device"));
    }

    [Fact]
    public void ReloadInputDevice_while_recording_clears_state_and_allows_new_recording()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Endpoints.Add(new AudioEndpoint
        {
            Id = "mic-old",
            Name = "Old Mic",
            HostApiName = WasapiDevices.DefaultHostApiName,
            Flow = AudioEndpointFlow.Capture,
        });
        devices.Endpoints.Add(new AudioEndpoint
        {
            Id = "mic-new",
            Name = "New Mic",
            HostApiName = WasapiDevices.DefaultHostApiName,
            Flow = AudioEndpointFlow.Capture,
        });
        var first = new FakeCaptureStream(NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var second = new FakeCaptureStream(NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(first, second);
        using var recorder = new WasapiRecorder(
            new AudioConfig { PrerollMs = 0, MaxRecordS = 2, InputDevice = "Old Mic" },
            devices: devices,
            streams: factory);
        recorder.StartStream();
        recorder.BeginRecording();
        first.Emit(AudioTestSignal.MonoFloatBlock(0.2f));

        recorder.ReloadInputDevice("New Mic");

        Assert.Empty(recorder.EndRecording());
        recorder.BeginRecording();
        second.Emit(AudioTestSignal.MonoFloatBlock(0.5f));
        float[] captured = recorder.EndRecording();

        Assert.Equal(AudioTestSignal.TargetFramesPerBlock, captured.Length);
        Assert.All(captured, sample => Assert.InRange(sample, 0.49f, 0.51f));
    }

    [Fact]
    public void IdleFrameCaptured_emits_480_sample_pcm16_blocks_only_when_enabled_and_not_recording()
    {
        var config = new AudioConfig { PrerollMs = 0, MaxRecordS = 2 };
        var stream = new FakeCaptureStream(NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(stream);
        using var recorder = new WasapiRecorder(config, streams: factory);
        var idleFrames = new List<short[]>();
        recorder.IdleFrameCaptured += frame => idleFrames.Add(frame.ToArray());
        recorder.StartStream();

        stream.Emit(AudioTestSignal.MonoFloatBlock(0.25f));
        Assert.Empty(idleFrames);

        recorder.SetIdleFrameMonitoring(true);
        stream.Emit(AudioTestSignal.MonoFloatBlock(0.25f));

        short[] idle = Assert.Single(idleFrames);
        Assert.Equal(AudioTestSignal.TargetFramesPerBlock, idle.Length);
        Assert.All(idle, sample => Assert.InRange(sample, 8180, 8200));

        recorder.BeginRecording();
        stream.Emit(AudioTestSignal.MonoFloatBlock(0.5f));
        Assert.Single(idleFrames);
        recorder.EndRecording();

        stream.Emit(AudioTestSignal.MonoFloatBlock(0.1f));
        Assert.Equal(2, idleFrames.Count);
        Assert.Equal(AudioTestSignal.TargetFramesPerBlock, idleFrames[1].Length);
        Assert.All(idleFrames[1], sample => Assert.InRange(sample, 3268, 3288));

        recorder.SetIdleFrameMonitoring(false);
        stream.Emit(AudioTestSignal.MonoFloatBlock(0.2f));
        Assert.Equal(2, idleFrames.Count);
    }

    [Fact]
    public void IdleFrameCaptured_survives_handler_exceptions_and_continues_other_handlers()
    {
        var config = new AudioConfig { PrerollMs = 0, MaxRecordS = 2 };
        var stream = new FakeCaptureStream(NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(stream);
        var logger = new TestListLogger();
        using var recorder = new WasapiRecorder(config, logger, streams: factory);
        var seen = new List<short>();
        recorder.IdleFrameCaptured += _ => throw new InvalidOperationException("idle callback failed");
        recorder.IdleFrameCaptured += frame => seen.Add(frame.Span[0]);
        recorder.StartStream();
        recorder.SetIdleFrameMonitoring(true);

        stream.Emit(AudioTestSignal.MonoFloatBlock(0.3f));

        Assert.Single(seen);
        Assert.InRange(seen[0], 9824, 9844);
        Assert.True(logger.HasEntry(LogLevel.Warning, "Idle audio frame callback failed"));
    }

    [Fact]
    public void BeginRecordingWithoutPreroll_excludes_recorder_preroll_audio()
    {
        var config = new AudioConfig { PrerollMs = 150, MaxRecordS = 2 };
        var stream = new FakeCaptureStream(NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(stream);
        using var recorder = new WasapiRecorder(config, streams: factory);
        recorder.StartStream();

        for (int i = 0; i < 5; i++)
        {
            stream.Emit(AudioTestSignal.MonoFloatBlock(0.1f));
        }

        recorder.BeginRecordingWithoutPreroll();
        stream.Emit(AudioTestSignal.MonoFloatBlock(0.4f));
        stream.Emit(AudioTestSignal.MonoFloatBlock(0.4f));
        float[] captured = recorder.EndRecording();

        Assert.Equal(2 * AudioTestSignal.TargetFramesPerBlock, captured.Length);
        Assert.All(captured, sample => Assert.InRange(sample, 0.39f, 0.41f));
    }
}
