using System.Buffers.Binary;
using System.Text.RegularExpressions;
using Backseat.Core.Contracts;
using Backseat.Speech.Kokoro;
using Backseat.Speech.Whisper;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Microsoft.Extensions.Logging;
using Xunit;
using Xunit.Abstractions;

namespace Backseat.Windows.Tests.Speech.Integration;

public sealed class CudaSpeechRoundTripTests
{
    private readonly ITestOutputHelper _output;

    public CudaSpeechRoundTripTests(ITestOutputHelper output) => _output = output;

    [Fact]
    [Trait("Category", "Cuda")]
    public void Kokoro_cuda_to_naudio_resample_to_whisper_cuda_round_trips_phrase()
    {
        var config = new AppConfig();
        config.Tts.Device = "cuda";
        config.Tts.Voice = "af_heart";
        config.Stt.Device = "cuda";
        config.Stt.Model = "large-v3-turbo";
        config.Stt.Language = "en";
        config.Stt.BeamSize = 1;

        using var tts = new KokoroTextToSpeech(config, new OutputLogger(_output));
        tts.Warmup();
        Assert.Equal("cuda", tts.ActiveDevice);

        SpeechPcm speech = tts.Synthesize("Backseat speech check.");
        Assert.Equal(24000, speech.SampleRate);
        Assert.NotEmpty(speech.Samples);

        float[] audio16k = Resample24kTo16k(speech.Samples);
        Assert.True(audio16k.Length > WhisperSpeechToText.MinAudioSamples);

        using var stt = new WhisperSpeechToText(config, new OutputLogger(_output));
        stt.Warmup();
        Assert.Equal("cuda", stt.ActiveDevice);

        string transcript = stt.Transcribe(audio16k, "");
        string normalized = Regex.Replace(transcript.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();

        Assert.Equal("backseat speech check", normalized);
    }

    private static float[] Resample24kTo16k(float[] samples)
    {
        byte[] pcm16 = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            short value = (short)Math.Clamp((int)MathF.Round(samples[i] * 32767f), short.MinValue, short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(pcm16.AsSpan(i * 2, 2), value);
        }

        using var stream = new MemoryStream(pcm16);
        using var raw = new RawSourceWaveStream(stream, new WaveFormat(24000, 16, 1));
        ISampleProvider resampler = new WdlResamplingSampleProvider(raw.ToSampleProvider(), 16000);
        var output = new List<float>(samples.Length * 2 / 3 + 64);
        float[] buffer = new float[4096];
        int read;
        while ((read = resampler.Read(buffer.AsSpan())) > 0)
        {
            for (int i = 0; i < read; i++)
            {
                output.Add(buffer[i]);
            }
        }

        return output.ToArray();
    }
}

internal sealed class OutputLogger : ILogger
{
    private readonly ITestOutputHelper _output;
    public OutputLogger(ITestOutputHelper output) => _output = output;
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        _output.WriteLine($"[{logLevel}] {formatter(state, exception)}");
        if (exception is not null) _output.WriteLine(exception.ToString());
    }
}
