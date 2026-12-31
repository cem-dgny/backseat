using Backseat.Core.Contracts;

namespace Backseat.Core.Audio;

/// <summary>
/// Speech onset payload returned by <see cref="OpenMicOnsetDetector"/>. Audio
/// contains the detector's bounded pre-roll followed by the onset frames.
/// </summary>
public sealed record OpenMicOnsetResult
{
    public float[] Audio { get; init; } = [];

    public short[] Pcm16 { get; init; } = [];

    public int FrameCount { get; init; }

    public double SpeechMs { get; init; }
}

/// <summary>
/// Watches idle 30 ms 16 kHz PCM16 blocks and reports sustained speech onset
/// while preserving enough pre-roll to avoid clipping the first syllable.
/// Isolated keyboard clacks and mouse clicks are rejected because onset
/// requires consecutive voiced speech.
/// </summary>
public sealed class OpenMicOnsetDetector
{
    public const int SampleRate = 16000;
    public const int FrameSamples = 480;
    public const int FrameMs = 30;
    public const int MinPrerollMs = 300;
    public const int MinOnsetSpeechMs = 150;

    private readonly IVoiceActivityDetector? _vad;
    private readonly Queue<short[]> _preroll = new();
    private readonly List<short[]> _onsetFrames = [];
    private readonly int _capacityFrames;
    private readonly double _requiredSpeechMs;
    private readonly double _thresholdRms;
    private readonly double _vadThreshold;
    private readonly bool _useVad;
    private short[][]? _candidatePreroll;
    private double _speechMs;

    public OpenMicOnsetDetector(AudioConfig config, IVoiceActivityDetector? vad = null)
        : this(
            RequireConfig(config).PrerollMs,
            RequireConfig(config).MinSpeechMs,
            RequireConfig(config).SilenceThresholdRms,
            RequireConfig(config).VadThreshold,
            string.Equals(
                (RequireConfig(config).SilenceDetector ?? string.Empty).Trim(),
                "vad",
                StringComparison.OrdinalIgnoreCase),
            vad)
    {
    }

    public OpenMicOnsetDetector(
        int prerollMs,
        int minSpeechMs,
        double thresholdRms = 0.015,
        double vadThreshold = 0.5,
        bool useVad = true,
        IVoiceActivityDetector? vad = null)
    {
        if (!double.IsFinite(thresholdRms) || thresholdRms <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(thresholdRms));
        }

        if (!double.IsFinite(vadThreshold) || vadThreshold < 0.1 || vadThreshold > 0.95)
        {
            throw new ArgumentOutOfRangeException(nameof(vadThreshold));
        }

        PrerollMs = Math.Max(prerollMs, MinPrerollMs);
        RequiredSpeechMs = Math.Max(minSpeechMs, MinOnsetSpeechMs);
        _capacityFrames = Math.Max(1, (int)Math.Ceiling(PrerollMs / (double)FrameMs));
        _requiredSpeechMs = RequiredSpeechMs;
        _thresholdRms = thresholdRms;
        _vadThreshold = vadThreshold;
        _useVad = useVad;
        _vad = vad;
    }

    public int PrerollMs { get; }

    public double RequiredSpeechMs { get; }

    public int PrerollCapacityFrames => _capacityFrames;

    public int BufferedFrames => _preroll.Count;

    public double SpeechElapsedMs => _speechMs;

    /// <summary>
    /// Processes one idle PCM16 block. Returns the pre-roll plus onset audio
    /// when sustained speech begins, otherwise null. The detector resets
    /// itself before returning an onset so the next utterance starts cleanly.
    /// </summary>
    public OpenMicOnsetResult? Process(ReadOnlyMemory<short> pcm16k)
    {
        if (pcm16k.IsEmpty)
        {
            return null;
        }

        short[] frame = pcm16k.ToArray();
        bool isSpeech = EvaluateSpeech(frame);
        double frameMs = frame.Length * 1000.0 / SampleRate;
        if (isSpeech)
        {
            if (_onsetFrames.Count == 0)
            {
                _candidatePreroll = _preroll.ToArray();
            }

            _onsetFrames.Add(frame);
            _speechMs += frameMs;
            if (_speechMs < _requiredSpeechMs)
            {
                return null;
            }

            short[][] prerollFrames = _candidatePreroll ?? [];
            return BuildOnset(prerollFrames, _onsetFrames);
        }

        foreach (short[] candidateFrame in _onsetFrames)
        {
            PushPreRollFrame(candidateFrame);
        }

        PushPreRollFrame(frame);
        _onsetFrames.Clear();
        _candidatePreroll = null;
        _speechMs = 0.0;
        return null;
    }

    private OpenMicOnsetResult BuildOnset(short[][] prerollFrames, List<short[]> onsetFrames)
    {
        int frameCount = prerollFrames.Length + onsetFrames.Count;
        int totalSamples = 0;
        foreach (short[] buffered in prerollFrames)
        {
            totalSamples += buffered.Length;
        }

        foreach (short[] buffered in onsetFrames)
        {
            totalSamples += buffered.Length;
        }

        var pcm = new short[totalSamples];
        int offset = 0;
        foreach (short[] buffered in prerollFrames)
        {
            Array.Copy(buffered, 0, pcm, offset, buffered.Length);
            offset += buffered.Length;
        }

        foreach (short[] buffered in onsetFrames)
        {
            Array.Copy(buffered, 0, pcm, offset, buffered.Length);
            offset += buffered.Length;
        }

        var result = new OpenMicOnsetResult
        {
            Pcm16 = pcm,
            Audio = ToFloatAudio(pcm),
            FrameCount = frameCount,
            SpeechMs = _speechMs,
        };
        ResetCore();
        return result;
    }

    public OpenMicOnsetResult? ProcessFrame(ReadOnlyMemory<short> pcm16k) => Process(pcm16k);

    public float[]? ProcessToAudio(ReadOnlyMemory<short> pcm16k) => Process(pcm16k)?.Audio;

    public void Reset()
    {
        ResetCore();
    }

    private void ResetCore()
    {
        _preroll.Clear();
        _onsetFrames.Clear();
        _candidatePreroll = null;
        _speechMs = 0.0;
    }

    private void PushPreRollFrame(short[] frame)
    {
        while (_preroll.Count >= _capacityFrames)
        {
            _preroll.Dequeue();
        }

        _preroll.Enqueue(frame);
    }

    private bool EvaluateSpeech(short[] frame)
    {
        if (_useVad && _vad is not null)
        {
            float? probability = null;
            try
            {
                if (_vad.IsReady)
                {
                    probability = _vad.EvaluateFrame(frame);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                probability = null;
            }

            if (probability is float value && float.IsFinite(value))
            {
                return value >= _vadThreshold;
            }
        }

        return ComputeRms(frame) >= _thresholdRms;
    }

    private static double ComputeRms(short[] frame)
    {
        if (frame.Length == 0)
        {
            return 0.0;
        }

        double sum = 0.0;
        for (int i = 0; i < frame.Length; i++)
        {
            double sample = frame[i] / 32768.0;
            sum += sample * sample;
        }

        return Math.Sqrt(sum / frame.Length);
    }

    private static float[] ToFloatAudio(short[] pcm)
    {
        var audio = new float[pcm.Length];
        for (int i = 0; i < pcm.Length; i++)
        {
            audio[i] = pcm[i] / 32768f;
        }

        return audio;
    }

    private static AudioConfig RequireConfig(AudioConfig config)
    {
        return config ?? throw new ArgumentNullException(nameof(config));
    }
}
