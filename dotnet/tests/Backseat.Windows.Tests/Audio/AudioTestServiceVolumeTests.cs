using Backseat.Core.Contracts;
using Backseat.Windows.Audio;
using Xunit;

namespace Backseat.Windows.Tests.Audio;

public sealed class AudioTestServiceVolumeTests
{
    private static AudioEndpoint Render(string id, string name) => new()
    {
        Id = id,
        Name = name,
        HostApiName = WasapiDevices.DefaultHostApiName,
        Flow = AudioEndpointFlow.Render,
    };

    [Fact]
    public async Task PlayPreviewAsync_applies_requested_volume()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Endpoints.Add(Render("out-1", "Desk Speakers"));
        var sink = new FakeOutputSink(24000);
        var factory = new FakeOutputSinkFactory(sink);
        var tts = new FakeTextToSpeech
        {
            Result = new SpeechPcm([0.5f, -0.5f], 24000),
            IsReady = true,
        };
        using var service = new AudioTestService(
            devices: devices,
            outputSinks: factory,
            textToSpeech: tts);

        VoicePreviewResult result = await service.PlayPreviewAsync(
            new VoicePreviewRequest("Hello.", "af_heart", 1.0, "desk speakers", null, 0.5));

        Assert.True(result.Ok);
        float[] written = sink.SnapshotWritten();
        Assert.Equal(2, written.Length);
        Assert.Equal(0.25f, written[0], 6);
        Assert.Equal(-0.25f, written[1], 6);
    }

    [Fact]
    public async Task PlayPreviewAsync_boost_lifts_quiet_preview_with_soft_limit()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Endpoints.Add(Render("out-1", "Desk Speakers"));
        var sink = new FakeOutputSink(24000);
        var factory = new FakeOutputSinkFactory(sink);
        var tts = new FakeTextToSpeech
        {
            Result = new SpeechPcm([0.1f, 0.75f], 24000),
            IsReady = true,
        };
        using var service = new AudioTestService(
            devices: devices,
            outputSinks: factory,
            textToSpeech: tts);

        VoicePreviewResult result = await service.PlayPreviewAsync(
            new VoicePreviewRequest("Hello.", "af_heart", 1.0, "desk speakers", null, 2.0));

        Assert.True(result.Ok);
        float[] written = sink.SnapshotWritten();
        Assert.Equal(2, written.Length);
        Assert.Equal(0.2f, written[0], 5);
        Assert.InRange(written[1], 0.9f, 0.99f);
        Assert.All(written, sample =>
        {
            Assert.True(float.IsFinite(sample));
            Assert.InRange(sample, -1f, 1f);
        });
    }

    [Fact]
    public async Task PlayPreviewAsync_defaults_to_unity_volume_for_existing_callers()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Endpoints.Add(Render("out-1", "Desk Speakers"));
        var sink = new FakeOutputSink(24000);
        var factory = new FakeOutputSinkFactory(sink);
        var tts = new FakeTextToSpeech
        {
            Result = new SpeechPcm([0.5f, -0.5f], 24000),
            IsReady = true,
        };
        using var service = new AudioTestService(
            devices: devices,
            outputSinks: factory,
            textToSpeech: tts);

        VoicePreviewResult result = await service.PlayPreviewAsync(
            new VoicePreviewRequest("Hello.", "af_heart", 1.0, "desk speakers"));

        Assert.True(result.Ok);
        Assert.Equal([0.5f, -0.5f], sink.SnapshotWritten());
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(2.1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public async Task PlayPreviewAsync_rejects_invalid_volume_without_synthesizing(double volume)
    {
        var factory = new FakeOutputSinkFactory();
        var tts = new FakeTextToSpeech();
        using var service = new AudioTestService(
            devices: new FakeAudioDeviceEnumerator(),
            outputSinks: factory,
            textToSpeech: tts);

        VoicePreviewResult result = await service.PlayPreviewAsync(
            new VoicePreviewRequest("Hello.", "af_heart", 1.0, null, null, volume));

        Assert.False(result.Ok);
        Assert.False(result.Cancelled);
        Assert.Equal("TTS volume must be between 0.0 and 2.0.", result.Error);
        Assert.Empty(tts.Calls);
        Assert.Equal(0, factory.CreateCount);
    }
}
