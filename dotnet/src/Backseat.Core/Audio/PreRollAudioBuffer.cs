using Backseat.Core.Contracts;

namespace Backseat.Core.Audio;

/// <summary>
/// 16 kHz mono float32 pre-roll ring buffer plus active recording buffer.
/// Total samples returned by <see cref="EndRecording"/> never exceed
/// <c>max_record_s * sampleRate</c>, including pre-roll carried into a take.
/// </summary>
public sealed class PreRollAudioBuffer
{
    public const int SampleRate = 16000;
    public const int BlockSize = 480;
    public const double BlockMs = 30.0;

    private readonly object _lock = new();
    private readonly Queue<float[]> _preroll = new();
    private readonly int _prerollCapacity;
    private readonly int _sampleRate;
    private readonly int _maxSamples;
    private List<float[]> _recordedChunks = new();
    private int _recordedSamples;
    private bool _recording;

    public PreRollAudioBuffer(AudioConfig config)
        : this(config, SampleRate)
    {
    }

    public PreRollAudioBuffer(AudioConfig config, int sampleRate)
        : this(config.PrerollMs, config.MaxRecordS, sampleRate)
    {
    }

    public PreRollAudioBuffer(int prerollMs, int maxRecordS, int sampleRate = SampleRate)
    {
        if (sampleRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleRate));
        }

        _sampleRate = sampleRate;
        _prerollCapacity = Math.Max(0, (int)Math.Round(prerollMs / BlockMs));
        long rawMaxSamples = (long)Math.Round((double)maxRecordS * sampleRate);
        _maxSamples = (int)Math.Clamp(rawMaxSamples, 0L, int.MaxValue);
    }

    public int SampleRateHz => _sampleRate;

    public int MaxSamples => _maxSamples;

    public int PrerollCapacity => _prerollCapacity;

    public int PrerollBlockCount
    {
        get
        {
            lock (_lock)
            {
                return _preroll.Count;
            }
        }
    }

    public bool IsRecording
    {
        get
        {
            lock (_lock)
            {
                return _recording;
            }
        }
    }

    public int RecordedSamples
    {
        get
        {
            lock (_lock)
            {
                return _recordedSamples;
            }
        }
    }

    /// <summary>
    /// Captures one captured input block. While idle the block enters the
    /// pre-roll ring; while recording it is appended up to the hard cap.
    /// </summary>
    public void PushBlock(ReadOnlySpan<float> frame)
    {
        if (frame.IsEmpty)
        {
            return;
        }

        lock (_lock)
        {
            if (!_recording)
            {
                if (_prerollCapacity <= 0)
                {
                    return;
                }

                while (_preroll.Count >= _prerollCapacity)
                {
                    _preroll.Dequeue();
                }

                _preroll.Enqueue(frame.ToArray());
                return;
            }

            int remaining = _maxSamples - _recordedSamples;
            if (remaining <= 0)
            {
                return;
            }

            int take = Math.Min(frame.Length, remaining);
            _recordedChunks.Add(frame[..take].ToArray());
            _recordedSamples += take;
        }
    }

    /// <summary>
    /// Starts a take: moves the pre-roll ahead of the recording, trimming the
    /// oldest samples so the combined buffer still fits within max_record_s.
    /// The pre-roll ring is cleared so a quick re-press cannot replay it.
    /// </summary>
    public void BeginRecording(bool includePreroll = true)
    {
        lock (_lock)
        {
            if (!includePreroll)
            {
                _preroll.Clear();
            }

            var chunks = new List<float[]>(_preroll.Count);
            int total = 0;
            foreach (float[] chunk in _preroll)
            {
                if (chunk.Length > 0)
                {
                    chunks.Add(chunk);
                    total += chunk.Length;
                }
            }

            if (total > _maxSamples)
            {
                int excess = total - _maxSamples;
                var trimmed = new List<float[]>(chunks.Count);
                foreach (float[] chunk in chunks)
                {
                    if (excess <= 0)
                    {
                        trimmed.Add(chunk);
                    }
                    else if (chunk.Length <= excess)
                    {
                        excess -= chunk.Length;
                    }
                    else
                    {
                        trimmed.Add(chunk[excess..]);
                        excess = 0;
                    }
                }

                chunks = trimmed;
                total = _maxSamples;
            }

            _recordedChunks = chunks;
            _preroll.Clear();
            _recording = true;
            _recordedSamples = total;
        }
    }

    /// <summary>
    /// Ends the take and returns the contiguous pre-roll + recorded PCM. The
    /// result is empty when no samples were captured and never exceeds
    /// <see cref="MaxSamples"/>.
    /// </summary>
    public float[] EndRecording()
    {
        List<float[]> chunks;
        lock (_lock)
        {
            _recording = false;
            chunks = _recordedChunks;
            _recordedChunks = new List<float[]>();
            _recordedSamples = 0;
        }

        int total = 0;
        foreach (float[] chunk in chunks)
        {
            total += chunk.Length;
        }

        if (total == 0)
        {
            return [];
        }

        if (total > _maxSamples)
        {
            total = _maxSamples;
        }

        var audio = new float[total];
        int offset = 0;
        foreach (float[] chunk in chunks)
        {
            if (offset >= total)
            {
                break;
            }

            int take = Math.Min(chunk.Length, total - offset);
            Array.Copy(chunk, 0, audio, offset, take);
            offset += take;
        }

        return audio;
    }

    /// <summary>Clears pre-roll and any in-progress recording.</summary>
    public void Reset()
    {
        lock (_lock)
        {
            _recording = false;
            _preroll.Clear();
            _recordedChunks = new List<float[]>();
            _recordedSamples = 0;
        }
    }
}
