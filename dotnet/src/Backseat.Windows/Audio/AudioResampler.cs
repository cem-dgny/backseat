using System.Buffers.Binary;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Backseat.Windows.Audio;

/// <summary>
/// Converts raw captured PCM or IEEE float blocks of any channel count and
/// sample rate into 16 kHz mono float32 using NAudio's WDL resampling
/// provider. Resampler state is preserved across captured blocks.
/// </summary>
public sealed class AudioResampler
{
    public const int TargetSampleRate = 16000;

    private readonly int _sourceSampleRate;
    private readonly int _targetSampleRate;
    private readonly int _channels;
    private readonly int _bytesPerSample;
    private readonly bool _isFloat;
    private readonly int _bitsPerSample;
    private readonly int _inputLookaheadSamples;
    private readonly PushSampleProvider? _input;
    private readonly WdlResamplingSampleProvider? _resampler;
    private long _totalInputFrames;
    private int _totalOutputFrames;

    public AudioResampler(WaveFormat sourceFormat, int targetSampleRate = TargetSampleRate)
    {
        ArgumentNullException.ThrowIfNull(sourceFormat);
        if (sourceFormat.SampleRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceFormat), "Source sample rate must be positive.");
        }

        if (sourceFormat.Channels <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceFormat), "Source channel count must be positive.");
        }

        if (targetSampleRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(targetSampleRate));
        }

        WaveFormat standard = sourceFormat.Encoding == WaveFormatEncoding.Extensible
            ? sourceFormat.AsStandardWaveFormat()
            : sourceFormat;
        if (standard.BitsPerSample <= 0 || standard.BitsPerSample % 8 != 0)
        {
            throw new NotSupportedException(
                $"Unsupported audio sample width: {standard.BitsPerSample} bits.");
        }

        bool isFloat = standard.Encoding == WaveFormatEncoding.IeeeFloat;
        if (standard.Encoding is not (WaveFormatEncoding.Pcm or WaveFormatEncoding.IeeeFloat))
        {
            throw new NotSupportedException(
                $"Unsupported audio encoding: {standard.Encoding}.");
        }

        if (isFloat && standard.BitsPerSample is not (32 or 64))
        {
            throw new NotSupportedException(
                $"Unsupported float sample width: {standard.BitsPerSample} bits.");
        }

        if (!isFloat && standard.BitsPerSample is not (8 or 16 or 24 or 32))
        {
            throw new NotSupportedException(
                $"Unsupported PCM sample width: {standard.BitsPerSample} bits.");
        }

        _sourceSampleRate = standard.SampleRate;
        _targetSampleRate = targetSampleRate;
        _channels = standard.Channels;
        _bitsPerSample = standard.BitsPerSample;
        _bytesPerSample = standard.BitsPerSample / 8;
        _isFloat = isFloat;
        _inputLookaheadSamples = Math.Max(16, _sourceSampleRate / 3000);

        if (_sourceSampleRate != _targetSampleRate)
        {
            _input = new PushSampleProvider(_sourceSampleRate);
            _resampler = new WdlResamplingSampleProvider(_input, _targetSampleRate);
        }
    }

    public int SourceSampleRate => _sourceSampleRate;

    public int TargetSampleRateHz => _targetSampleRate;

    public int SourceChannels => _channels;

    /// <summary>
    /// Decodes and downmixes one captured raw block, then resamples it to the
    /// configured target rate. Returns mono float32 samples.
    /// </summary>
    public float[] Process(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return [];
        }

        int blockAlign = _channels * _bytesPerSample;
        int frames = data.Length / blockAlign;
        if (frames <= 0)
        {
            return [];
        }

        var mono = new float[frames];
        for (int frame = 0; frame < frames; frame++)
        {
            int frameOffset = frame * blockAlign;
            double sum = 0.0;
            for (int channel = 0; channel < _channels; channel++)
            {
                sum += ReadSample(data.Slice(frameOffset + (channel * _bytesPerSample), _bytesPerSample));
            }

            mono[frame] = (float)(sum / _channels);
        }

        if (_resampler is null || _input is null)
        {
            return mono;
        }

        _input.Push(mono);
        _totalInputFrames += frames;
        long safeInput = _totalInputFrames - _inputLookaheadSamples;
        if (safeInput <= 0)
        {
            return [];
        }

        int targetTotal = (int)Math.Min(
            int.MaxValue,
            safeInput * _targetSampleRate / _sourceSampleRate);
        int needed = targetTotal - _totalOutputFrames;
        if (needed <= 0)
        {
            return [];
        }

        var output = new float[needed];
        int total = 0;
        while (total < needed)
        {
            int read = _resampler.Read(output.AsSpan(total));
            if (read <= 0)
            {
                break;
            }

            total += read;
        }

        _totalOutputFrames += total;
        if (total != output.Length)
        {
            Array.Resize(ref output, total);
        }

        return output;
    }

    /// <summary>
    /// Resamples a mono float32 buffer from one sample rate to another using
    /// WDL. Used by the playback path to normalize arbitrary SpeechPcm rates.
    /// </summary>
    public static float[] ResampleMono(ReadOnlySpan<float> samples, int sourceSampleRate, int targetSampleRate)
    {
        if (samples.IsEmpty)
        {
            return [];
        }

        if (sourceSampleRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceSampleRate));
        }

        if (targetSampleRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(targetSampleRate));
        }

        if (sourceSampleRate == targetSampleRate)
        {
            return samples.ToArray();
        }

        var input = new PushSampleProvider(sourceSampleRate);
        input.Push(samples.ToArray());
        var resampler = new WdlResamplingSampleProvider(input, targetSampleRate);
        return ReadResampled(resampler, samples.Length, sourceSampleRate, targetSampleRate);
    }

    private static float[] ReadResampled(
        WdlResamplingSampleProvider resampler,
        int inputFrames,
        int sourceSampleRate,
        int targetSampleRate)
    {
        int expected = (int)Math.Ceiling(inputFrames * (double)targetSampleRate / sourceSampleRate) + 16;
        var output = new float[Math.Max(1, expected)];
        int total = 0;
        while (true)
        {
            if (total == output.Length)
            {
                Array.Resize(ref output, output.Length * 2);
            }

            int read = resampler.Read(output.AsSpan(total));
            if (read <= 0)
            {
                break;
            }

            total += read;
        }

        if (total != output.Length)
        {
            Array.Resize(ref output, total);
        }

        return output;
    }

    private float ReadSample(ReadOnlySpan<byte> sample)
    {
        if (_isFloat)
        {
            if (_bitsPerSample == 32)
            {
                return BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(sample));
            }

            return (float)BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(sample));
        }

        return _bitsPerSample switch
        {
            8 => (sample[0] - 128) / 128f,
            16 => BinaryPrimitives.ReadInt16LittleEndian(sample) / 32768f,
            24 => Read24BitPcm(sample),
            _ => BinaryPrimitives.ReadInt32LittleEndian(sample) / 2147483648f,
        };
    }

    private static float Read24BitPcm(ReadOnlySpan<byte> sample)
    {
        int value = sample[0] | (sample[1] << 8) | (sample[2] << 16);
        if ((value & 0x800000) != 0)
        {
            value |= unchecked((int)0xFF000000);
        }

        return value / 8388608f;
    }

    private sealed class PushSampleProvider : ISampleProvider
    {
        private readonly Queue<float[]> _chunks = new();
        private int _chunkOffset;

        public PushSampleProvider(int sampleRate)
        {
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 1);
        }

        public WaveFormat WaveFormat { get; }

        public void Push(float[] samples)
        {
            if (samples.Length > 0)
            {
                _chunks.Enqueue(samples);
            }
        }

        public int Read(Span<float> buffer)
        {
            int written = 0;
            while (written < buffer.Length && _chunks.Count > 0)
            {
                float[] chunk = _chunks.Peek();
                int available = chunk.Length - _chunkOffset;
                if (available <= 0)
                {
                    _chunks.Dequeue();
                    _chunkOffset = 0;
                    continue;
                }

                int take = Math.Min(available, buffer.Length - written);
                chunk.AsSpan(_chunkOffset, take).CopyTo(buffer[written..]);
                _chunkOffset += take;
                written += take;
                if (_chunkOffset >= chunk.Length)
                {
                    _chunks.Dequeue();
                    _chunkOffset = 0;
                }
            }

            return written;
        }
    }
}
