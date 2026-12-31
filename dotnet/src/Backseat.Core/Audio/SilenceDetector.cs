using System.Buffers;
using Backseat.Core.Contracts;

namespace Backseat.Core.Audio;

public enum SilenceDetectorState
{
    WaitingForSpeech,
    SpeechActive,
    SilenceTrailing,
    Stopped,
}

public enum SilenceStopReason
{
    None,
    AutoStop,
    NoSpeechTimeout,
    MaxDuration,
}

public enum SilenceDetectorMode
{
    Rms,
    Vad,
}

public sealed record SilenceDetectorOptions
{
    public double SilenceThresholdRms { get; init; } = 0.015;

    public int SilenceStopMs { get; init; } = 900;

    public int MinSpeechMs { get; init; } = 250;

    public int NoSpeechTimeoutMs { get; init; } = 4000;

    public int MaxRecordMs { get; init; } = 30000;

    public SilenceDetectorMode Mode { get; init; } = SilenceDetectorMode.Rms;

    public double VadThreshold { get; init; } = 0.5;

    public static SilenceDetectorOptions FromConfig(AudioConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        string rawDetector = (config.SilenceDetector ?? string.Empty).Trim().ToLowerInvariant();
        return new SilenceDetectorOptions
        {
            SilenceThresholdRms = config.SilenceThresholdRms,
            SilenceStopMs = config.SilenceStopMs,
            MinSpeechMs = config.MinSpeechMs,
            NoSpeechTimeoutMs = config.NoSpeechTimeoutMs,
            MaxRecordMs = (int)Math.Min((long)config.MaxRecordS * 1000L, int.MaxValue),
            Mode = rawDetector == "vad" ? SilenceDetectorMode.Vad : SilenceDetectorMode.Rms,
            VadThreshold = config.VadThreshold,
        };
    }
}

/// <summary>
/// Deterministic tap-to-talk silence state machine driven by raw RMS samples,
/// or by voice activity probabilities with seamless RMS fallback.
/// No clock, platform calls, or per-frame allocations.
/// </summary>
public sealed class SilenceDetector
{
    public const int SampleRate = 16000;
    public const int FrameSamples = 480;
    public const double FrameMs = 30.0;

    private readonly SilenceDetectorOptions _options;
    private readonly IVoiceActivityDetector? _vad;
    private double _speechMs;
    private double _trailingMs;

    public SilenceDetector(SilenceDetectorOptions options, IVoiceActivityDetector? vad = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!double.IsFinite(options.SilenceThresholdRms) || options.SilenceThresholdRms <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.SilenceThresholdRms,
                "SilenceThresholdRms must be finite and greater than zero.");
        }

        if (options.SilenceStopMs < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.SilenceStopMs,
                "SilenceStopMs must be at least 1.");
        }

        if (options.MinSpeechMs < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.MinSpeechMs,
                "MinSpeechMs must be at least 1.");
        }

        if (options.NoSpeechTimeoutMs < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.NoSpeechTimeoutMs,
                "NoSpeechTimeoutMs must be at least 1.");
        }

        if (options.MaxRecordMs < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.MaxRecordMs,
                "MaxRecordMs must be at least 1.");
        }

        if (!Enum.IsDefined(options.Mode))
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.Mode,
                "Mode must be a valid SilenceDetectorMode value.");
        }

        if (!double.IsFinite(options.VadThreshold)
            || options.VadThreshold < 0.1
            || options.VadThreshold > 0.95)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.VadThreshold,
                "VadThreshold must be finite and between 0.1 and 0.95.");
        }

        _options = options;
        _vad = vad;
    }

    public SilenceDetectorState State { get; private set; } = SilenceDetectorState.WaitingForSpeech;

    public SilenceStopReason StopReason { get; private set; } = SilenceStopReason.None;

    public double ElapsedMs { get; private set; }

    public bool HasSpeech { get; private set; }

    public SilenceStopReason ProcessRms(double rms, double frameMs = FrameMs)
    {
        if (State == SilenceDetectorState.Stopped)
        {
            return StopReason;
        }

        if (!double.IsFinite(rms))
        {
            rms = 0.0;
        }

        if (!double.IsFinite(frameMs) || frameMs <= 0.0)
        {
            return StopReason;
        }

        return Advance(rms >= _options.SilenceThresholdRms, frameMs);
    }

    public SilenceStopReason ProcessFrame(ReadOnlySpan<float> frame16kMono)
    {
        if (frame16kMono.IsEmpty)
        {
            return StopReason;
        }

        if (State == SilenceDetectorState.Stopped)
        {
            return StopReason;
        }

        double rms = AudioLevelMeter.ComputeRms(frame16kMono);
        double frameMs = frame16kMono.Length * 1000.0 / SampleRate;
        if (_options.Mode == SilenceDetectorMode.Rms)
        {
            return ProcessRms(rms, frameMs);
        }

        bool? vadSpeech = null;
        if (_vad is not null)
        {
            int length = frame16kMono.Length;
            if (length <= 1024)
            {
                vadSpeech = EvaluateVad(_vad, frame16kMono, stackalloc short[length]);
            }
            else
            {
                short[] rented = ArrayPool<short>.Shared.Rent(length);
                try
                {
                    vadSpeech = EvaluateVad(
                        _vad,
                        frame16kMono,
                        rented.AsSpan(0, length));
                }
                finally
                {
                    ArrayPool<short>.Shared.Return(rented);
                }
            }
        }

        bool isSpeech = vadSpeech ?? (rms >= _options.SilenceThresholdRms);
        return Advance(isSpeech, frameMs);
    }

    public void Reset()
    {
        State = SilenceDetectorState.WaitingForSpeech;
        StopReason = SilenceStopReason.None;
        ElapsedMs = 0.0;
        _speechMs = 0.0;
        _trailingMs = 0.0;
        HasSpeech = false;
    }

    /// <summary>
    /// Marks speech as already active. Open Mic uses this after its onset
    /// detector accepts sustained speech so the following frames only need to
    /// measure trailing silence or the maximum utterance cap.
    /// </summary>
    public void PrimeSpeech(double speechMs = 0.0)
    {
        double primed = double.IsFinite(speechMs) && speechMs > 0.0 ? speechMs : 0.0;
        if (primed < _options.MinSpeechMs)
        {
            primed = _options.MinSpeechMs;
        }

        ElapsedMs = Math.Max(ElapsedMs, primed);
        _speechMs = primed;
        _trailingMs = 0.0;
        State = SilenceDetectorState.SpeechActive;
        StopReason = SilenceStopReason.None;
        HasSpeech = true;
    }

    private SilenceStopReason Advance(bool isSpeech, double frameMs)
    {
        ElapsedMs += frameMs;

        if (ElapsedMs >= _options.MaxRecordMs)
        {
            Stop(SilenceStopReason.MaxDuration);
            return StopReason;
        }

        switch (State)
        {
            case SilenceDetectorState.WaitingForSpeech:
                if (isSpeech)
                {
                    _speechMs += frameMs;
                    if (_speechMs >= _options.MinSpeechMs)
                    {
                        State = SilenceDetectorState.SpeechActive;
                        HasSpeech = true;
                        _trailingMs = 0.0;
                    }
                }
                else
                {
                    _speechMs = 0.0;
                }

                if (State == SilenceDetectorState.WaitingForSpeech
                    && ElapsedMs >= _options.NoSpeechTimeoutMs)
                {
                    Stop(SilenceStopReason.NoSpeechTimeout);
                }

                break;

            case SilenceDetectorState.SpeechActive:
                if (!isSpeech)
                {
                    State = SilenceDetectorState.SilenceTrailing;
                    _trailingMs = frameMs;
                    if (_trailingMs >= _options.SilenceStopMs)
                    {
                        Stop(SilenceStopReason.AutoStop);
                    }
                }
                else
                {
                    _trailingMs = 0.0;
                }

                break;

            case SilenceDetectorState.SilenceTrailing:
                if (isSpeech)
                {
                    State = SilenceDetectorState.SpeechActive;
                    _trailingMs = 0.0;
                }
                else
                {
                    _trailingMs += frameMs;
                    if (_trailingMs >= _options.SilenceStopMs)
                    {
                        Stop(SilenceStopReason.AutoStop);
                    }
                }

                break;
        }

        return StopReason;
    }

    private bool? EvaluateVad(
        IVoiceActivityDetector vad,
        ReadOnlySpan<float> frame16kMono,
        Span<short> pcm)
    {
        ConvertToPcm16(frame16kMono, pcm);
        float? probability = vad.EvaluateFrame(pcm);
        if (probability is float p && float.IsFinite(p))
        {
            return p >= _options.VadThreshold;
        }

        return null;
    }

    private static void ConvertToPcm16(ReadOnlySpan<float> source, Span<short> destination)
    {
        for (int i = 0; i < source.Length; i++)
        {
            float sample = source[i];
            destination[i] = float.IsFinite(sample)
                ? (short)Math.Clamp((int)MathF.Round(sample * 32767f), -32768, 32767)
                : (short)0;
        }
    }

    private void Stop(SilenceStopReason reason)
    {
        State = SilenceDetectorState.Stopped;
        StopReason = reason;
    }
}
