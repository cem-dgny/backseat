using Backseat.Core.Audio;
using Backseat.Core.Contracts;
using Backseat.Windows.Audio;
using Microsoft.Extensions.Logging;
using NAudio.Wave;
using Xunit;

namespace Backseat.Windows.Tests.Audio;

public sealed class AudioTestServiceTests
{
    private static AudioEndpoint Endpoint(
        string id,
        string name,
        AudioEndpointFlow flow,
        string hostApi = WasapiDevices.DefaultHostApiName) => new()
        {
            Id = id,
            Name = name,
            HostApiName = hostApi,
            Flow = flow,
        };

    [Fact]
    public void StartMicTest_uses_communications_default_reports_rms_blocks_and_clamps()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Defaults[(AudioEndpointFlow.Capture, AudioEndpointRole.Communications)] =
            Endpoint("default-mic", "Default Mic", AudioEndpointFlow.Capture);
        var stream = new FakeCaptureStream(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(stream);
        using var service = new AudioTestService(devices: devices, captureStreams: factory);
        var levels = new List<float>();
        var errors = new List<string>();

        service.StartMicTest(null, levels.Add, errors.Add);

        Assert.True(service.IsMicTestRunning);
        Assert.Equal(["default-mic"], factory.DeviceIds);
        Assert.Equal(1, stream.StartCount);

        stream.Emit(AudioTestSignal.MonoFloatBlock(0.25f));
        Assert.Single(levels);
        Assert.InRange(levels[0], 0.24f, 0.26f);

        stream.Emit(AudioTestSignal.MonoFloatBlock(0.5f, frames: 240));
        Assert.Single(levels);
        stream.Emit(AudioTestSignal.MonoFloatBlock(0.5f, frames: 240));
        Assert.Equal(2, levels.Count);
        Assert.InRange(levels[1], 0.49f, 0.51f);

        stream.Emit(AudioTestSignal.MonoFloatBlock(5.0f));
        Assert.Equal(1.0f, levels[2]);

        stream.Emit(AudioTestSignal.MonoFloatBlock(float.NaN));
        Assert.Equal(0.0f, levels[3]);

        Assert.Empty(errors);
        service.StopMicTest();
        Assert.False(service.IsMicTestRunning);
        Assert.Equal(1, stream.StopCount);
        Assert.True(stream.Disposed);
    }

    [Fact]
    public void StartMicTest_resolves_named_input_device_case_insensitively()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Endpoints.Add(Endpoint("mic-1", "USB Microphone", AudioEndpointFlow.Capture));
        devices.Endpoints.Add(Endpoint("mic-2", "Desk Mic", AudioEndpointFlow.Capture));
        var stream = new FakeCaptureStream();
        var factory = new FakeCaptureStreamFactory(stream);
        using var service = new AudioTestService(devices: devices, captureStreams: factory);

        service.StartMicTest("  usb microphone ", _ => { }, _ => { });

        Assert.Equal(["mic-1"], factory.DeviceIds);
        Assert.True(service.IsMicTestRunning);
    }

    [Fact]
    public void StartMicTest_reports_unknown_named_device_without_throwing()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Endpoints.Add(Endpoint("mic-1", "USB Microphone", AudioEndpointFlow.Capture));
        var factory = new FakeCaptureStreamFactory();
        using var service = new AudioTestService(devices: devices, captureStreams: factory);
        var errors = new List<string>();

        service.StartMicTest("Missing Mic", _ => { }, errors.Add);

        Assert.False(service.IsMicTestRunning);
        Assert.Single(errors);
        Assert.Equal(
            "No input audio device matching 'Missing Mic'. Available input devices: USB Microphone",
            errors[0]);
        Assert.Equal(0, factory.CreateCount);
    }

    [Fact]
    public void StartMicTest_falls_back_from_communications_to_console_default()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Defaults[(AudioEndpointFlow.Capture, AudioEndpointRole.Console)] =
            Endpoint("console-mic", "Console Mic", AudioEndpointFlow.Capture);
        var stream = new FakeCaptureStream();
        var factory = new FakeCaptureStreamFactory(stream);
        using var service = new AudioTestService(devices: devices, captureStreams: factory);

        service.StartMicTest("", _ => { }, _ => { });

        Assert.Equal(["console-mic"], factory.DeviceIds);
        Assert.True(service.IsMicTestRunning);
    }

    [Fact]
    public void StartMicTest_skips_default_endpoint_when_communications_lookup_throws()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.DefaultErrors[(AudioEndpointFlow.Capture, AudioEndpointRole.Communications)] =
            new InvalidOperationException("no endpoint");
        devices.Defaults[(AudioEndpointFlow.Capture, AudioEndpointRole.Console)] =
            Endpoint("console-mic", "Console Mic", AudioEndpointFlow.Capture);
        var stream = new FakeCaptureStream();
        var factory = new FakeCaptureStreamFactory(stream);
        using var service = new AudioTestService(devices: devices, captureStreams: factory);

        service.StartMicTest(null, _ => { }, _ => { });

        Assert.Equal(["console-mic"], factory.DeviceIds);
    }

    [Fact]
    public void StartMicTest_uses_null_device_id_when_no_default_exists()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var stream = new FakeCaptureStream();
        var factory = new FakeCaptureStreamFactory(stream);
        using var service = new AudioTestService(devices: devices, captureStreams: factory);

        service.StartMicTest(null, _ => { }, _ => { });

        Assert.Equal([null], factory.DeviceIds);
        Assert.True(service.IsMicTestRunning);
    }

    [Fact]
    public void StartMicTest_reports_stream_create_failure_without_throwing()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var factory = new FakeCaptureStreamFactory { CreateError = new IOException("capture open failed") };
        var logger = new TestListLogger();
        using var service = new AudioTestService(logger, devices, factory);
        var errors = new List<string>();

        service.StartMicTest(null, _ => { }, errors.Add);

        Assert.False(service.IsMicTestRunning);
        Assert.Equal(["capture open failed"], errors);
        Assert.True(logger.HasEntry(LogLevel.Warning, "Failed to start microphone test"));
    }

    [Fact]
    public void StartMicTest_reports_stream_start_failure_and_cleans_up_stream()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var stream = new FakeCaptureStream { StartError = new UnauthorizedAccessException("mic busy") };
        var factory = new FakeCaptureStreamFactory(stream);
        using var service = new AudioTestService(devices: devices, captureStreams: factory);
        var errors = new List<string>();

        service.StartMicTest(null, _ => { }, errors.Add);

        Assert.False(service.IsMicTestRunning);
        Assert.Equal(["mic busy"], errors);
        Assert.True(stream.Disposed);
        Assert.Equal(0, stream.StartCount);
    }

    [Fact]
    public void StartMicTest_uses_fallback_message_when_error_message_is_empty()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var factory = new FakeCaptureStreamFactory { CreateError = new Exception(string.Empty) };
        using var service = new AudioTestService(devices: devices, captureStreams: factory);
        var errors = new List<string>();

        service.StartMicTest(null, _ => { }, errors.Add);

        Assert.Equal(["Could not open microphone."], errors);
    }

    [Fact]
    public void StartMicTest_reports_resampler_format_failure_and_disposes_stream()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var stream = new FakeCaptureStream(new WaveFormat(16000, 12, 4));
        var factory = new FakeCaptureStreamFactory(stream);
        using var service = new AudioTestService(devices: devices, captureStreams: factory);
        var errors = new List<string>();

        service.StartMicTest(null, _ => { }, errors.Add);

        Assert.False(service.IsMicTestRunning);
        Assert.Single(errors);
        Assert.True(stream.Disposed);
    }

    [Fact]
    public void RecordingStopped_with_error_calls_onError_once_and_stops()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var stream = new FakeCaptureStream(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(stream);
        using var service = new AudioTestService(devices: devices, captureStreams: factory);
        var errors = new List<string>();
        service.StartMicTest(null, _ => { }, errors.Add);

        stream.RaiseStopped(new InvalidOperationException("device unplugged"));

        Assert.False(service.IsMicTestRunning);
        Assert.Equal(["device unplugged"], errors);
        Assert.True(stream.Disposed);

        stream.RaiseStopped(new InvalidOperationException("second stop"));
        Assert.Single(errors);
    }

    [Fact]
    public void RecordingStopped_without_error_clears_state_without_onError()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var stream = new FakeCaptureStream();
        var factory = new FakeCaptureStreamFactory(stream);
        using var service = new AudioTestService(devices: devices, captureStreams: factory);
        var errors = new List<string>();
        service.StartMicTest(null, _ => { }, errors.Add);

        stream.RaiseStopped(null);

        Assert.False(service.IsMicTestRunning);
        Assert.Empty(errors);
        Assert.True(stream.Disposed);
    }

    [Fact]
    public void StopMicTest_is_idempotent_detaches_events_and_suppresses_stale_callbacks()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var stream = new FakeCaptureStream(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(stream);
        using var service = new AudioTestService(devices: devices, captureStreams: factory);
        var levels = new List<float>();
        var errors = new List<string>();
        service.StartMicTest(null, levels.Add, errors.Add);

        service.StopMicTest();
        service.StopMicTest();

        Assert.False(service.IsMicTestRunning);
        Assert.Equal(1, stream.StopCount);
        Assert.True(stream.Disposed);

        stream.Emit(AudioTestSignal.MonoFloatBlock(0.5f));
        stream.RaiseStopped(new InvalidOperationException("late stop"));

        Assert.Empty(levels);
        Assert.Empty(errors);
    }

    [Fact]
    public void StartMicTest_stops_previous_test_before_starting_next()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var first = new FakeCaptureStream(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var second = new FakeCaptureStream(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(first, second);
        using var service = new AudioTestService(devices: devices, captureStreams: factory);
        var levels = new List<float>();
        service.StartMicTest(null, levels.Add, _ => { });

        service.StartMicTest(null, levels.Add, _ => { });

        Assert.True(first.Disposed);
        Assert.Equal(1, first.StopCount);
        Assert.Equal(1, second.StartCount);
        Assert.True(service.IsMicTestRunning);

        first.Emit(AudioTestSignal.MonoFloatBlock(0.5f));
        Assert.Empty(levels);
        second.Emit(AudioTestSignal.MonoFloatBlock(0.5f));
        Assert.Single(levels);
    }

    [Fact]
    public void Null_callbacks_throw_argument_null_before_touching_devices()
    {
        var devices = new FakeAudioDeviceEnumerator();
        using var service = new AudioTestService(devices: devices);

        Assert.Throws<ArgumentNullException>(() => service.StartMicTest(null, null!, _ => { }));
        Assert.Throws<ArgumentNullException>(() => service.StartMicTest(null, _ => { }, null!));
        Assert.False(service.IsMicTestRunning);
    }

    [Fact]
    public void Level_callback_may_stop_mic_test_and_gets_no_further_blocks()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var stream = new FakeCaptureStream(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(stream);
        using var service = new AudioTestService(devices: devices, captureStreams: factory);
        int calls = 0;
        service.StartMicTest(
            null,
            _ =>
            {
                calls++;
                service.StopMicTest();
            },
            _ => { });

        stream.Emit(AudioTestSignal.MonoFloatBlock(0.25f, frames: 960));

        Assert.Equal(1, calls);
        Assert.False(service.IsMicTestRunning);
        Assert.True(stream.Disposed);
    }

    [Fact]
    public void Level_callback_stops_mic_test_synchronously_without_holding_lock_or_further_callbacks()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var stream = new FakeCaptureStream(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(stream);
        using var service = new AudioTestService(devices: devices, captureStreams: factory);
        int calls = 0;
        bool lockFree = false;
        service.StartMicTest(
            null,
            _ =>
            {
                calls++;
                service.StopMicTest();
                lockFree = Task.Run(() => service.IsMicTestRunning).Wait(TimeSpan.FromSeconds(2));
            },
            _ => { });

        stream.Emit(AudioTestSignal.MonoFloatBlock(0.25f, frames: 960));
        stream.Emit(AudioTestSignal.MonoFloatBlock(0.5f));

        Assert.Equal(1, calls);
        Assert.True(lockFree);
        Assert.False(service.IsMicTestRunning);
        Assert.Equal(1, stream.StopCount);
        Assert.True(stream.Disposed);
    }

    [Fact]
    public void Error_callback_stops_mic_test_synchronously_without_holding_lock_or_further_callbacks()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var stream = new FakeCaptureStream(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(stream);
        using var service = new AudioTestService(devices: devices, captureStreams: factory);
        int errors = 0;
        bool lockFree = false;
        service.StartMicTest(
            null,
            _ => { },
            _ =>
            {
                errors++;
                service.StopMicTest();
                lockFree = Task.Run(() => service.IsMicTestRunning).Wait(TimeSpan.FromSeconds(2));
            });

        stream.RaiseStopped(new InvalidOperationException("device unplugged"));
        stream.RaiseStopped(new InvalidOperationException("second stop"));
        stream.Emit(AudioTestSignal.MonoFloatBlock(0.5f));

        Assert.Equal(1, errors);
        Assert.True(lockFree);
        Assert.False(service.IsMicTestRunning);
        Assert.True(stream.Disposed);
    }

    [Fact]
    public void Start_failure_error_callback_stops_mic_test_synchronously_without_holding_lock()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var stream = new FakeCaptureStream(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1))
        {
            StartError = new UnauthorizedAccessException("mic busy"),
        };
        var factory = new FakeCaptureStreamFactory(stream);
        using var service = new AudioTestService(devices: devices, captureStreams: factory);
        int errors = 0;
        bool lockFree = false;
        service.StartMicTest(
            null,
            _ => { },
            _ =>
            {
                errors++;
                service.StopMicTest();
                lockFree = Task.Run(() => service.IsMicTestRunning).Wait(TimeSpan.FromSeconds(2));
            });

        Assert.Equal(1, errors);
        Assert.True(lockFree);
        Assert.False(service.IsMicTestRunning);
        Assert.True(stream.Disposed);
    }

    [Fact]
    public void Level_callback_exception_is_logged_and_later_blocks_continue()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var stream = new FakeCaptureStream(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(stream);
        var logger = new TestListLogger();
        using var service = new AudioTestService(logger, devices, factory);
        int calls = 0;
        service.StartMicTest(
            null,
            _ =>
            {
                calls++;
                if (calls == 1)
                {
                    throw new InvalidOperationException("level handler failed");
                }
            },
            _ => { });

        stream.Emit(AudioTestSignal.MonoFloatBlock(0.25f, frames: 960));

        Assert.Equal(2, calls);
        Assert.True(service.IsMicTestRunning);
        Assert.True(logger.HasEntry(LogLevel.Warning, "Mic test level callback failed"));
    }

    [Fact]
    public void Dispose_stops_mic_test_is_idempotent_and_rejects_new_tests()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var stream = new FakeCaptureStream(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(stream);
        var service = new AudioTestService(devices: devices, captureStreams: factory);
        var errors = new List<string>();
        service.StartMicTest(null, _ => { }, errors.Add);

        service.Dispose();
        service.Dispose();

        Assert.False(service.IsMicTestRunning);
        Assert.True(stream.Disposed);
        Assert.Equal(1, stream.StopCount);

        service.StartMicTest(null, _ => { }, errors.Add);
        Assert.False(service.IsMicTestRunning);
        Assert.Contains(DisposedMessage(), errors);
        Assert.Equal(1, factory.CreateCount);
    }

    private static string DisposedMessage() => "The audio test service is disposed.";

    [Fact]
    public async Task PlayTestChimeAsync_resolves_named_output_and_plays_at_draft_volume()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Endpoints.Add(Endpoint("out-1", "Desk Speakers", AudioEndpointFlow.Render));
        var sink = new FakeOutputSink(24000);
        var factory = new FakeOutputSinkFactory(sink);
        using var service = new AudioTestService(devices: devices, outputSinks: factory);

        await service.PlayTestChimeAsync("  desk speakers ", 0.5);

        Assert.Equal(["out-1"], factory.DeviceIds);
        Assert.All(factory.SampleRates, rate => Assert.Equal(24000, rate));
        float[] written = sink.SnapshotWritten();
        Assert.NotEmpty(written);
        Assert.All(written, sample => Assert.InRange(sample, -0.51f, 0.51f));
        Assert.InRange(written.Max(), 0.4f, 0.51f);
        Assert.True(sink.DisposeCount >= 1);
    }

    [Fact]
    public async Task PlayTestChimeAsync_defaults_to_communications_output_when_name_empty()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Defaults[(AudioEndpointFlow.Render, AudioEndpointRole.Communications)] =
            Endpoint("out-default", "Speakers", AudioEndpointFlow.Render);
        var sink = new FakeOutputSink(24000);
        var factory = new FakeOutputSinkFactory(sink);
        using var service = new AudioTestService(devices: devices, outputSinks: factory);

        await service.PlayTestChimeAsync(null, 0.25);

        Assert.Equal(["out-default"], factory.DeviceIds);
        Assert.NotEmpty(sink.SnapshotWritten());
    }

    [Fact]
    public async Task PlayTestChimeAsync_falls_back_to_console_output_when_communications_missing()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Defaults[(AudioEndpointFlow.Render, AudioEndpointRole.Console)] =
            Endpoint("out-console", "Console Speakers", AudioEndpointFlow.Render);
        var sink = new FakeOutputSink(24000);
        var factory = new FakeOutputSinkFactory(sink);
        using var service = new AudioTestService(devices: devices, outputSinks: factory);

        await service.PlayTestChimeAsync("", 0.25);

        Assert.Equal(["out-console"], factory.DeviceIds);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-0.5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public async Task PlayTestChimeAsync_non_positive_or_non_finite_volume_returns_without_playing(double volume)
    {
        var devices = new FakeAudioDeviceEnumerator();
        var factory = new FakeOutputSinkFactory();
        using var service = new AudioTestService(devices: devices, outputSinks: factory);

        await service.PlayTestChimeAsync(null, volume);

        Assert.Equal(0, factory.CreateCount);
    }

    [Fact]
    public async Task PlayTestChimeAsync_clamps_volume_above_one()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var sink = new FakeOutputSink(24000);
        var factory = new FakeOutputSinkFactory(sink);
        using var service = new AudioTestService(devices: devices, outputSinks: factory);

        await service.PlayTestChimeAsync(null, 4.0);

        float[] written = sink.SnapshotWritten();
        Assert.NotEmpty(written);
        Assert.All(written, sample => Assert.InRange(sample, -1.0f, 1.0f));
        Assert.InRange(written.Max(), 0.8f, 1.0f);
    }

    [Fact]
    public async Task PlayTestChimeAsync_swallows_unknown_device_failure_and_logs()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Endpoints.Add(Endpoint("out-1", "Desk Speakers", AudioEndpointFlow.Render));
        var factory = new FakeOutputSinkFactory();
        var logger = new TestListLogger();
        using var service = new AudioTestService(logger, devices, outputSinks: factory);

        await service.PlayTestChimeAsync("Missing Output", 0.5);

        Assert.Equal(0, factory.CreateCount);
        Assert.True(logger.HasEntry(LogLevel.Warning, "Audio test chime playback failed"));
    }

    [Fact]
    public async Task PlayTestChimeAsync_swallows_sink_start_failure_and_logs()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var sink = new FakeOutputSink(24000) { StartError = new IOException("no output device") };
        var factory = new FakeOutputSinkFactory(sink);
        var logger = new TestListLogger();
        using var service = new AudioTestService(logger, devices, outputSinks: factory);

        await service.PlayTestChimeAsync(null, 0.5);

        Assert.True(factory.CreateCount >= 1);
        Assert.True(sink.DisposeCount >= 1);
        Assert.True(logger.HasEntry(LogLevel.Warning, "Failed to start audio output device"));
        Assert.True(logger.HasEntry(LogLevel.Warning, "Failed to resolve output audio device")
            || logger.HasEntry(LogLevel.Warning, "Failed to start audio output device"));
    }

    [Fact]
    public async Task PlayTestChimeAsync_propagates_pre_cancelled_token()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var factory = new FakeOutputSinkFactory();
        using var service = new AudioTestService(devices: devices, outputSinks: factory);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.PlayTestChimeAsync(null, 0.5, cts.Token));

        Assert.Equal(0, factory.CreateCount);
    }

    [Fact]
    public async Task PlayTestChimeAsync_cancellation_while_waiting_for_semaphore_propagates()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var firstSink = new FakeOutputSink(24000) { BlockFirstWrite = true };
        var secondSink = new FakeOutputSink(24000);
        var factory = new FakeOutputSinkFactory();
        factory.PendingSinks.Enqueue(firstSink);
        factory.PendingSinks.Enqueue(secondSink);
        using var service = new AudioTestService(devices: devices, outputSinks: factory);
        Task first = service.PlayTestChimeAsync(null, 0.5);
        try
        {
            Assert.True(firstSink.FirstWriteEntered.Wait(TimeSpan.FromSeconds(2)));
            using var cts = new CancellationTokenSource();
            Task second = service.PlayTestChimeAsync(null, 0.25, cts.Token);
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
            Assert.Equal(1, factory.CreateCount);
        }
        finally
        {
            firstSink.FirstWriteRelease.Set();
        }

        await first.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, factory.CreateCount);
        Assert.Empty(secondSink.SnapshotWritten());
    }

    [Fact]
    public async Task PlayTestChimeAsync_serializes_concurrent_calls()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var firstSink = new FakeOutputSink(24000) { BlockFirstWrite = true };
        var secondSink = new FakeOutputSink(24000);
        var factory = new FakeOutputSinkFactory();
        factory.PendingSinks.Enqueue(firstSink);
        factory.PendingSinks.Enqueue(secondSink);
        using var service = new AudioTestService(devices: devices, outputSinks: factory);
        Task first = service.PlayTestChimeAsync(null, 0.5);
        try
        {
            Assert.True(firstSink.FirstWriteEntered.Wait(TimeSpan.FromSeconds(2)));
            Task second = service.PlayTestChimeAsync(null, 0.25);
            await Task.Delay(100);

            Assert.Equal(1, factory.CreateCount);
            Assert.Equal(0, secondSink.StartCount);

            firstSink.FirstWriteRelease.Set();
            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            firstSink.FirstWriteRelease.Set();
        }

        Assert.Equal(2, factory.CreateCount);
        Assert.Equal(1, secondSink.StartCount);
        Assert.NotEmpty(secondSink.SnapshotWritten());
    }

    [Fact]
    public async Task Dispose_cancels_active_chime_and_is_idempotent()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var sink = new FakeOutputSink(24000) { BlockFirstWrite = true };
        var factory = new FakeOutputSinkFactory(sink);
        var service = new AudioTestService(devices: devices, outputSinks: factory);
        Task play = service.PlayTestChimeAsync(null, 0.5);
        try
        {
            Assert.True(sink.FirstWriteEntered.Wait(TimeSpan.FromSeconds(2)));
            service.Dispose();
            service.Dispose();
        }
        finally
        {
            sink.FirstWriteRelease.Set();
        }

        await play.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void CanPreview_reflects_tts_presence_ready_state_and_disposal()
    {
        using var noTts = new AudioTestService(devices: new FakeAudioDeviceEnumerator());
        var tts = new FakeTextToSpeech { IsReady = false };
        var service = new AudioTestService(devices: new FakeAudioDeviceEnumerator(), textToSpeech: tts);

        Assert.False(noTts.CanPreview);
        Assert.False(service.CanPreview);

        tts.IsReady = true;
        Assert.True(service.CanPreview);

        service.Dispose();
        Assert.False(service.CanPreview);
    }

    [Fact]
    public async Task PlayPreviewAsync_synthesizes_draft_values_and_plays_on_resolved_output()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Endpoints.Add(Endpoint("out-1", "Desk Speakers", AudioEndpointFlow.Render));
        var sink = new FakeOutputSink(24000);
        var factory = new FakeOutputSinkFactory(sink);
        var tts = new FakeTextToSpeech
        {
            Result = new SpeechPcm([0.25f, -0.25f], 24000),
            IsReady = true,
        };
        using var service = new AudioTestService(
            logger: null,
            devices: devices,
            outputSinks: factory,
            textToSpeech: tts);

        VoicePreviewResult result = await service.PlayPreviewAsync(
            new VoicePreviewRequest("   ", "  af_bella  ", 1.25, "  desk speakers "));

        Assert.True(result.Ok);
        Assert.False(result.Cancelled);
        Assert.Equal("", result.Error);
        (string Text, string Voice, double Speed) call = Assert.Single(tts.Calls);
        Assert.Equal(VoicePreviewDefaults.SampleText, call.Text);
        Assert.Equal("af_bella", call.Voice);
        Assert.Equal(1.25, call.Speed);
        Assert.Equal(["out-1"], factory.DeviceIds);
        Assert.Equal([24000], factory.SampleRates);
        Assert.NotEmpty(sink.SnapshotWritten());
        Assert.True(sink.DisposeCount >= 1);
    }

    [Fact]
    public async Task PlayPreviewAsync_uses_request_text_and_default_output_device()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Defaults[(AudioEndpointFlow.Render, AudioEndpointRole.Communications)] =
            Endpoint("out-default", "Speakers", AudioEndpointFlow.Render);
        var sink = new FakeOutputSink(24000);
        var factory = new FakeOutputSinkFactory(sink);
        var tts = new FakeTextToSpeech();
        using var service = new AudioTestService(
            devices: devices,
            outputSinks: factory,
            textToSpeech: tts);

        VoicePreviewResult result = await service.PlayPreviewAsync(
            new VoicePreviewRequest("Custom preview text.", "af_heart", 1.0, null));

        Assert.True(result.Ok);
        Assert.Equal("Custom preview text.", Assert.Single(tts.Calls).Text);
        Assert.Equal(["out-default"], factory.DeviceIds);
    }

    [Fact]
    public async Task PlayPreviewAsync_validates_unavailable_voice_and_speed_without_synthesizing()
    {
        using var noTts = new AudioTestService(devices: new FakeAudioDeviceEnumerator());
        VoicePreviewResult unavailable = await noTts.PlayPreviewAsync(
            new VoicePreviewRequest("Hello.", "af_heart", 1.0));
        Assert.False(unavailable.Ok);
        Assert.False(unavailable.Cancelled);
        Assert.Equal("Voice preview is unavailable.", unavailable.Error);

        var factory = new FakeOutputSinkFactory();
        var tts = new FakeTextToSpeech();
        using var service = new AudioTestService(
            devices: new FakeAudioDeviceEnumerator(),
            outputSinks: factory,
            textToSpeech: tts);

        VoicePreviewResult blankVoice = await service.PlayPreviewAsync(
            new VoicePreviewRequest("Hello.", "   ", 1.0));
        Assert.False(blankVoice.Ok);
        Assert.Equal("Choose a voice before testing.", blankVoice.Error);

        foreach (double speed in new[] { 0.49, 2.01, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            VoicePreviewResult badSpeed = await service.PlayPreviewAsync(
                new VoicePreviewRequest("Hello.", "af_heart", speed));
            Assert.False(badSpeed.Ok);
            Assert.False(badSpeed.Cancelled);
            Assert.Equal("TTS speed must be between 0.5 and 2.0.", badSpeed.Error);
        }

        Assert.Empty(tts.Calls);
        Assert.Equal(0, factory.CreateCount);
    }

    [Fact]
    public async Task PlayPreviewAsync_rejects_unknown_voice_when_installed_voice_list_is_available()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Endpoints.Add(Endpoint("out-1", "Desk Speakers", AudioEndpointFlow.Render));
        var factory = new FakeOutputSinkFactory(new FakeOutputSink(24000));
        var tts = new FakeTextToSpeech
        {
            Voices =
            [
                new VoiceOption("af_heart", "af_heart (Heart, US Female)"),
                new VoiceOption("af_bella", "af_bella (Bella, US Female)"),
            ],
        };
        using var service = new AudioTestService(
            devices: devices,
            outputSinks: factory,
            textToSpeech: tts);

        VoicePreviewResult result = await service.PlayPreviewAsync(
            new VoicePreviewRequest("Hello.", "  missing_voice  ", 1.0));

        Assert.False(result.Ok);
        Assert.False(result.Cancelled);
        Assert.Equal("Voice 'missing_voice' is not installed.", result.Error);
        Assert.Empty(tts.Calls);
        Assert.Equal(0, factory.CreateCount);
    }

    [Fact]
    public async Task PlayPreviewAsync_accepts_installed_voice_case_insensitively_and_skips_empty_catalog()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Endpoints.Add(Endpoint("out-1", "Desk Speakers", AudioEndpointFlow.Render));
        var tts = new FakeTextToSpeech
        {
            Voices = [new VoiceOption("af_bella", "af_bella (Bella, US Female)")],
        };
        using (var service = new AudioTestService(
                   devices: devices,
                   outputSinks: new FakeOutputSinkFactory(new FakeOutputSink(24000)),
                   textToSpeech: tts))
        {
            VoicePreviewResult result = await service.PlayPreviewAsync(
                new VoicePreviewRequest("Hello.", "  AF_BELLA  ", 1.0));

            Assert.True(result.Ok);
            Assert.Equal("", result.Error);
            Assert.Equal("AF_BELLA", Assert.Single(tts.Calls).Voice);
        }

        var devices2 = new FakeAudioDeviceEnumerator();
        devices2.Endpoints.Add(Endpoint("out-2", "Desk Speakers", AudioEndpointFlow.Render));
        var ttsWithoutList = new FakeTextToSpeech();
        using (var service = new AudioTestService(
                   devices: devices2,
                   outputSinks: new FakeOutputSinkFactory(new FakeOutputSink(24000)),
                   textToSpeech: ttsWithoutList))
        {
            VoicePreviewResult result = await service.PlayPreviewAsync(
                new VoicePreviewRequest("Hello.", "custom_voice", 1.0));

            Assert.True(result.Ok);
            Assert.Equal("", result.Error);
            Assert.Equal("custom_voice", Assert.Single(ttsWithoutList.Calls).Voice);
        }
    }

    [Fact]
    public async Task PlayPreviewAsync_returns_not_ready_and_disposed_errors()
    {
        var readyFactory = new FakeOutputSinkFactory();
        var notReady = new FakeTextToSpeech { IsReady = false };
        using (var service = new AudioTestService(
                   devices: new FakeAudioDeviceEnumerator(),
                   outputSinks: readyFactory,
                   textToSpeech: notReady))
        {
            Assert.False(service.CanPreview);
            VoicePreviewResult result = await service.PlayPreviewAsync(
                new VoicePreviewRequest("Hello.", "af_heart", 1.0));

            Assert.False(result.Ok);
            Assert.False(result.Cancelled);
            Assert.Equal("Voice is still loading. Try again once TTS is ready.", result.Error);
            Assert.Empty(notReady.Calls);
            Assert.Equal(0, readyFactory.CreateCount);
        }

        var ready = new FakeTextToSpeech { IsReady = true };
        var disposed = new AudioTestService(
            devices: new FakeAudioDeviceEnumerator(),
            outputSinks: readyFactory,
            textToSpeech: ready);
        disposed.Dispose();

        VoicePreviewResult disposedResult = await disposed.PlayPreviewAsync(
            new VoicePreviewRequest("Hello.", "af_heart", 1.0));

        Assert.False(disposedResult.Ok);
        Assert.False(disposedResult.Cancelled);
        Assert.Equal("The audio test service is disposed.", disposedResult.Error);
        Assert.Empty(ready.Calls);
    }

    [Fact]
    public async Task PlayPreviewAsync_reports_synthesis_failure_no_audio_and_unknown_output()
    {
        var logger = new TestListLogger();
        var failingFactory = new FakeOutputSinkFactory();
        var failingTts = new FakeTextToSpeech
        {
            SynthesizeError = new InvalidOperationException("boom"),
        };
        using (var service = new AudioTestService(
                   logger,
                   new FakeAudioDeviceEnumerator(),
                   outputSinks: failingFactory,
                   textToSpeech: failingTts))
        {
            VoicePreviewResult result = await service.PlayPreviewAsync(
                new VoicePreviewRequest("Hello.", "af_heart", 1.0));

            Assert.False(result.Ok);
            Assert.False(result.Cancelled);
            Assert.Equal("Could not synthesize the voice preview: boom", result.Error);
            Assert.Equal(0, failingFactory.CreateCount);
            Assert.True(logger.HasEntry(LogLevel.Warning, "Voice preview synthesis failed"));
        }

        var silentTts = new FakeTextToSpeech { Result = new SpeechPcm([], 24000) };
        using (var service = new AudioTestService(
                   devices: new FakeAudioDeviceEnumerator(),
                   outputSinks: failingFactory,
                   textToSpeech: silentTts))
        {
            VoicePreviewResult result = await service.PlayPreviewAsync(
                new VoicePreviewRequest("Hello.", "af_heart", 1.0));

            Assert.False(result.Ok);
            Assert.Equal("Voice preview produced no audio.", result.Error);
            Assert.Equal(0, failingFactory.CreateCount);
        }

        var devices = new FakeAudioDeviceEnumerator();
        devices.Endpoints.Add(Endpoint("out-other", "Other Output", AudioEndpointFlow.Render));
        var playLogger = new TestListLogger();
        var playFactory = new FakeOutputSinkFactory();
        var playTts = new FakeTextToSpeech();
        using (var service = new AudioTestService(
                   playLogger,
                   devices,
                   outputSinks: playFactory,
                   textToSpeech: playTts))
        {
            VoicePreviewResult result = await service.PlayPreviewAsync(
                new VoicePreviewRequest("Hello.", "af_heart", 1.0, "Missing Output"));

            Assert.False(result.Ok);
            Assert.False(result.Cancelled);
            Assert.StartsWith("Could not play the voice preview:", result.Error, StringComparison.Ordinal);
            Assert.Equal(0, playFactory.CreateCount);
            Assert.True(playLogger.HasEntry(LogLevel.Warning, "Voice preview playback failed"));
        }
    }

    [Fact]
    public async Task PlayPreviewAsync_returns_failure_when_playback_times_out()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var sink = new FakeOutputSink(24000) { BlockFirstWrite = true };
        var factory = new FakeOutputSinkFactory(sink);
        var logger = new TestListLogger();
        var tts = new FakeTextToSpeech
        {
            Result = new SpeechPcm([0.25f], 24000),
            IsReady = true,
        };
        using var service = new AudioTestService(
            logger,
            devices,
            outputSinks: factory,
            textToSpeech: tts);
        try
        {
            VoicePreviewResult result = await service.PlayPreviewAsync(
                new VoicePreviewRequest("Hello.", "af_heart", 1.0))
                .WaitAsync(TimeSpan.FromSeconds(5));

            Assert.False(result.Ok);
            Assert.False(result.Cancelled);
            Assert.Equal("Voice preview timed out.", result.Error);
            Assert.True(logger.HasEntry(LogLevel.Warning, "Voice preview playback timed out"));
        }
        finally
        {
            sink.FirstWriteRelease.Set();
        }
    }

    [Fact]
    public async Task PlayPreviewAsync_propagates_pre_cancelled_token_without_synthesis()
    {
        var factory = new FakeOutputSinkFactory();
        var tts = new FakeTextToSpeech();
        using var service = new AudioTestService(
            devices: new FakeAudioDeviceEnumerator(),
            outputSinks: factory,
            textToSpeech: tts);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.PlayPreviewAsync(
                new VoicePreviewRequest("Hello.", "af_heart", 1.0),
                cts.Token));

        Assert.Empty(tts.Calls);
        Assert.Equal(0, factory.CreateCount);
    }

    [Fact]
    public async Task PlayPreviewAsync_propagates_cancellation_during_synthesis()
    {
        var entered = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var tts = new FakeTextToSpeech
        {
            SynthesizeHandler = _ =>
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(5));
                return new SpeechPcm([0.1f], 24000);
            },
        };
        var factory = new FakeOutputSinkFactory();
        using var service = new AudioTestService(
            devices: new FakeAudioDeviceEnumerator(),
            outputSinks: factory,
            textToSpeech: tts);
        using var cts = new CancellationTokenSource();
        Task<VoicePreviewResult> preview = service.PlayPreviewAsync(
            new VoicePreviewRequest("Hello.", "af_heart", 1.0),
            cts.Token);
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
            cts.Cancel();
        }
        finally
        {
            release.Set();
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => preview.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, factory.CreateCount);
    }

    [Fact]
    public async Task StopPreview_cancels_synthesis_without_playing_and_is_idempotent()
    {
        var entered = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var tts = new FakeTextToSpeech
        {
            SynthesizeHandler = _ =>
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(5));
                return new SpeechPcm([0.1f], 24000);
            },
        };
        var factory = new FakeOutputSinkFactory();
        using var service = new AudioTestService(
            devices: new FakeAudioDeviceEnumerator(),
            outputSinks: factory,
            textToSpeech: tts);
        Task<VoicePreviewResult> preview = service.PlayPreviewAsync(
            new VoicePreviewRequest("Hello.", "af_heart", 1.0));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
            service.StopPreview();
            service.StopPreview();
        }
        finally
        {
            release.Set();
        }

        VoicePreviewResult result = await preview.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(result.Ok);
        Assert.True(result.Cancelled);
        Assert.Equal(0, factory.CreateCount);
        Assert.Single(tts.Calls);
    }

    [Fact]
    public async Task StopPreview_cancels_active_playback()
    {
        var sink = new FakeOutputSink(24000) { BlockFirstWrite = true };
        var factory = new FakeOutputSinkFactory(sink);
        var tts = new FakeTextToSpeech();
        using var service = new AudioTestService(
            devices: new FakeAudioDeviceEnumerator(),
            outputSinks: factory,
            textToSpeech: tts);
        Task<VoicePreviewResult> preview = service.PlayPreviewAsync(
            new VoicePreviewRequest("Hello.", "af_heart", 1.0));
        try
        {
            Assert.True(sink.FirstWriteEntered.Wait(TimeSpan.FromSeconds(2)));
            service.StopPreview();
        }
        finally
        {
            sink.FirstWriteRelease.Set();
        }

        VoicePreviewResult result = await preview.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(result.Ok);
        Assert.True(result.Cancelled);
        Assert.True(sink.DisposeCount >= 1);
    }

    [Fact]
    public async Task PlayPreviewAsync_serializes_and_supersedes_prior_preview()
    {
        var firstEntered = new ManualResetEventSlim(false);
        var firstRelease = new ManualResetEventSlim(false);
        var secondEntered = new ManualResetEventSlim(false);
        var tts = new FakeTextToSpeech
        {
            SynthesizeHandler = call =>
            {
                if (call == 1)
                {
                    firstEntered.Set();
                    firstRelease.Wait(TimeSpan.FromSeconds(5));
                }
                else
                {
                    secondEntered.Set();
                }

                return new SpeechPcm([0.2f], 24000);
            },
        };
        var factory = new FakeOutputSinkFactory();
        using var service = new AudioTestService(
            devices: new FakeAudioDeviceEnumerator(),
            outputSinks: factory,
            textToSpeech: tts);
        Task<VoicePreviewResult> first = service.PlayPreviewAsync(
            new VoicePreviewRequest("First.", "af_heart", 1.0));
        Task<VoicePreviewResult> second;
        try
        {
            Assert.True(firstEntered.Wait(TimeSpan.FromSeconds(2)));
            second = service.PlayPreviewAsync(
                new VoicePreviewRequest("Second.", "af_bella", 1.0));

            Assert.False(secondEntered.Wait(TimeSpan.FromMilliseconds(100)));
            Assert.False(second.IsCompleted);
        }
        finally
        {
            firstRelease.Set();
        }

        VoicePreviewResult firstResult = await first.WaitAsync(TimeSpan.FromSeconds(5));
        VoicePreviewResult secondResult = await second.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(firstResult.Ok);
        Assert.True(firstResult.Cancelled);
        Assert.True(secondResult.Ok);
        Assert.False(secondResult.Cancelled);
        Assert.Equal(2, tts.SynthesizeCalls);
        Assert.Equal(["First.", "Second."], tts.Calls.Select(call => call.Text).ToArray());
        Assert.Equal(["af_heart", "af_bella"], tts.Calls.Select(call => call.Voice).ToArray());
        Assert.Equal(1, factory.CreateCount);
    }

    [Fact]
    public async Task Dispose_cancels_active_preview_and_is_idempotent()
    {
        var entered = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var tts = new FakeTextToSpeech
        {
            SynthesizeHandler = _ =>
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(5));
                return new SpeechPcm([0.1f], 24000);
            },
        };
        var factory = new FakeOutputSinkFactory();
        var service = new AudioTestService(
            devices: new FakeAudioDeviceEnumerator(),
            outputSinks: factory,
            textToSpeech: tts);
        Task<VoicePreviewResult> preview = service.PlayPreviewAsync(
            new VoicePreviewRequest("Hello.", "af_heart", 1.0));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
            service.Dispose();
            service.Dispose();
        }
        finally
        {
            release.Set();
        }

        VoicePreviewResult result = await preview.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(result.Ok);
        Assert.True(result.Cancelled);
        Assert.False(service.CanPreview);
        Assert.Equal(0, factory.CreateCount);
    }

    [Fact]
    public void StartMicTest_overload_reports_speech_probability_per_block_and_clamps()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var stream = new FakeCaptureStream(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(stream);
        var vad = new FakeVoiceActivityDetector();
        vad.Results.Enqueue(null);
        vad.Results.Enqueue(1.5f);
        vad.Results.Enqueue(-0.2f);
        using var service = new AudioTestService(devices: devices, captureStreams: factory, vad: vad);
        var levels = new List<float>();
        var probabilities = new List<float?>();
        var errors = new List<string>();

        service.StartMicTest(null, levels.Add, errors.Add, probabilities.Add);

        stream.Emit(AudioTestSignal.MonoFloatBlock(0.25f));
        Assert.Single(levels);
        Assert.Single(probabilities);
        Assert.Null(probabilities[0]);

        stream.Emit(AudioTestSignal.MonoFloatBlock(0.25f));
        Assert.Equal(2, levels.Count);
        Assert.Equal(2, probabilities.Count);
        Assert.Equal(1f, probabilities[1]);

        stream.Emit(AudioTestSignal.MonoFloatBlock(0.25f));
        Assert.Equal(3, levels.Count);
        Assert.Equal(3, probabilities.Count);
        Assert.Equal(0f, probabilities[2]);
        Assert.Empty(errors);
        Assert.Equal(3, vad.EvaluateCalls);
        Assert.All(vad.Inputs, input => Assert.Equal(480, input.Length));
        short expected = (short)Math.Clamp((int)MathF.Round(0.25f * 32767f), -32768, 32767);
        Assert.All(vad.Inputs, input => Assert.All(input, sample => Assert.Equal(expected, sample)));
    }

    [Fact]
    public void StartMicTest_skips_probability_until_vad_becomes_ready()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var stream = new FakeCaptureStream(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(stream);
        var vad = new FakeVoiceActivityDetector { IsReady = false, EvaluateResult = 0.4f };
        using var service = new AudioTestService(devices: devices, captureStreams: factory, vad: vad);
        var levels = new List<float>();
        var probabilities = new List<float?>();

        service.StartMicTest(null, levels.Add, _ => { }, probabilities.Add);
        Assert.Equal(0, vad.ResetCalls);

        stream.Emit(AudioTestSignal.MonoFloatBlock(0.25f));
        Assert.Single(levels);
        Assert.Empty(probabilities);
        Assert.Equal(0, vad.EvaluateCalls);

        vad.IsReady = true;
        stream.Emit(AudioTestSignal.MonoFloatBlock(0.25f));
        Assert.Equal(2, levels.Count);
        Assert.Single(probabilities);
        Assert.Equal(0.4f, probabilities[0]);
        Assert.Equal(1, vad.EvaluateCalls);
        Assert.Equal(0, vad.ResetCalls);
    }

    [Fact]
    public void StartMicTest_resets_vad_once_per_start_and_not_on_stop()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var first = new FakeCaptureStream(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var second = new FakeCaptureStream(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(first, second);
        var vad = new FakeVoiceActivityDetector();
        using var service = new AudioTestService(devices: devices, captureStreams: factory, vad: vad);

        service.StartMicTest(null, _ => { }, _ => { }, _ => { });
        Assert.Equal(1, vad.ResetCalls);

        service.StopMicTest();
        Assert.Equal(1, vad.ResetCalls);

        service.StartMicTest(null, _ => { }, _ => { }, _ => { });
        Assert.Equal(2, vad.ResetCalls);

        service.StopMicTest();
        service.StopMicTest();
        Assert.Equal(2, vad.ResetCalls);
        Assert.Equal(2, factory.CreateCount);
    }

    [Fact]
    public void StartMicTest_isolates_vad_reset_and_evaluate_failures()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var first = new FakeCaptureStream(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var second = new FakeCaptureStream(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(first, second);
        var logger = new TestListLogger();
        var vad = new FakeVoiceActivityDetector
        {
            ResetError = new InvalidOperationException("reset failed"),
            EvaluateResult = 0.7f,
        };
        using var service = new AudioTestService(logger, devices, factory, vad: vad);
        var levels = new List<float>();
        var probabilities = new List<float?>();

        service.StartMicTest(null, levels.Add, _ => { }, probabilities.Add);
        Assert.True(service.IsMicTestRunning);
        Assert.Equal(1, vad.ResetCalls);

        first.Emit(AudioTestSignal.MonoFloatBlock(0.25f));
        Assert.Single(levels);
        Assert.Empty(probabilities);
        Assert.True(service.IsMicTestRunning);
        Assert.True(logger.HasEntry(LogLevel.Warning, "Resetting voice activity detector for mic test failed"));
        service.StopMicTest();

        vad.ResetError = null;
        vad.EvaluateError = new InvalidOperationException("evaluate failed");
        service.StartMicTest(null, levels.Add, _ => { }, probabilities.Add);
        second.Emit(AudioTestSignal.MonoFloatBlock(0.25f));

        Assert.Equal(2, levels.Count);
        Assert.Single(probabilities);
        Assert.Null(probabilities[0]);
        Assert.True(service.IsMicTestRunning);
        Assert.True(logger.HasEntry(LogLevel.Warning, "Mic test voice activity evaluation failed"));
    }

    [Fact]
    public void Speech_probability_callback_exception_is_logged_and_later_blocks_continue()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var stream = new FakeCaptureStream(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(stream);
        var logger = new TestListLogger();
        var vad = new FakeVoiceActivityDetector { EvaluateResult = 0.5f };
        using var service = new AudioTestService(logger, devices, factory, vad: vad);
        var levels = new List<float>();
        int probabilityCalls = 0;

        service.StartMicTest(
            null,
            levels.Add,
            _ => { },
            _ =>
            {
                probabilityCalls++;
                if (probabilityCalls == 1)
                {
                    throw new InvalidOperationException("probability handler failed");
                }
            });

        stream.Emit(AudioTestSignal.MonoFloatBlock(0.25f));
        Assert.Single(levels);
        Assert.Equal(1, probabilityCalls);
        Assert.True(service.IsMicTestRunning);
        Assert.True(logger.HasEntry(LogLevel.Warning, "Mic test speech probability callback failed"));

        stream.Emit(AudioTestSignal.MonoFloatBlock(0.25f));
        Assert.Equal(2, levels.Count);
        Assert.Equal(2, probabilityCalls);
        Assert.True(service.IsMicTestRunning);
    }

    [Fact]
    public void StartMicTest_null_speech_probability_callback_matches_three_argument_overload()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var first = new FakeCaptureStream(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var second = new FakeCaptureStream(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(first, second);
        var vad = new FakeVoiceActivityDetector();
        using var service = new AudioTestService(devices: devices, captureStreams: factory, vad: vad);
        var firstLevels = new List<float>();
        var secondLevels = new List<float>();

        service.StartMicTest(null, firstLevels.Add, _ => { });
        first.Emit(AudioTestSignal.MonoFloatBlock(0.25f));
        service.StopMicTest();

        service.StartMicTest(null, secondLevels.Add, _ => { }, onSpeechProbability: null);
        second.Emit(AudioTestSignal.MonoFloatBlock(0.25f));

        Assert.Single(firstLevels);
        Assert.Single(secondLevels);
        Assert.Equal(2, vad.ResetCalls);
        Assert.Equal(0, vad.EvaluateCalls);
    }

    [Fact]
    public void Speech_probability_callback_runs_outside_mic_lock_and_may_stop_test()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var stream = new FakeCaptureStream(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(stream);
        var vad = new FakeVoiceActivityDetector { EvaluateResult = 0.8f };
        using var service = new AudioTestService(devices: devices, captureStreams: factory, vad: vad);
        int probabilityCalls = 0;
        bool lockFree = false;

        service.StartMicTest(
            null,
            _ => { },
            _ => { },
            _ =>
            {
                probabilityCalls++;
                service.StopMicTest();
                lockFree = Task.Run(() => service.IsMicTestRunning).Wait(TimeSpan.FromSeconds(2));
            });

        stream.Emit(AudioTestSignal.MonoFloatBlock(0.25f));

        Assert.Equal(1, probabilityCalls);
        Assert.True(lockFree);
        Assert.False(service.IsMicTestRunning);
        Assert.True(stream.Disposed);
    }

    [Fact]
    public void Level_callback_stopping_test_suppresses_speech_probability_callback()
    {
        var devices = new FakeAudioDeviceEnumerator();
        var stream = new FakeCaptureStream(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        var factory = new FakeCaptureStreamFactory(stream);
        var vad = new FakeVoiceActivityDetector { EvaluateResult = 0.8f };
        using var service = new AudioTestService(devices: devices, captureStreams: factory, vad: vad);
        var probabilities = new List<float?>();

        service.StartMicTest(
            null,
            _ => service.StopMicTest(),
            _ => { },
            probabilities.Add);

        stream.Emit(AudioTestSignal.MonoFloatBlock(0.25f));

        Assert.Empty(probabilities);
        Assert.False(service.IsMicTestRunning);
    }
}
