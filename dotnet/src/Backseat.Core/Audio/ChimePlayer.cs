using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Audio;

/// <summary>
/// Enqueues synthesized chime cues onto an <see cref="IAudioPlayer"/> at the
/// live <see cref="AudioConfig.ChimesVolume"/>. Volume and enabled flags are
/// read from the shared config on every play so hot-reload applies without
/// restart.
/// </summary>
public sealed class ChimePlayer
{
    // Controller cues resolve through ChimeSynth.SynthesizeCue but stay out of
    // ChimeSynth.CueNames so the Python-parity cue catalog remains unchanged.
    private static readonly string[] ControllerCueNames =
    [
        "controller_ack",
        "mute_on",
        "mute_off",
    ];

    private readonly AudioConfig _config;
    private readonly IAudioPlayer _player;
    private readonly ILogger _logger;
    private readonly int _sampleRate;
    private readonly Dictionary<string, float[]> _unitCues;
    private readonly Dictionary<string, float[]> _controllerCues;
    private readonly float[][] _unitSnapCues;

    public ChimePlayer(
        AudioConfig config,
        IAudioPlayer player,
        ILogger? logger = null,
        int sampleRate = ChimeSynth.SampleRate)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(player);
        if (sampleRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleRate));
        }

        _config = config;
        _player = player;
        _logger = logger ?? NullLogger.Instance;
        _sampleRate = sampleRate;
        _unitCues = new Dictionary<string, float[]>(StringComparer.Ordinal);
        foreach (string cue in ChimeSynth.CueNames)
        {
            _unitCues[cue] = ChimeSynth.SynthesizeCue(cue, volume: 1.0);
        }

        _controllerCues = new Dictionary<string, float[]>(StringComparer.Ordinal);
        foreach (string cue in ControllerCueNames)
        {
            _controllerCues[cue] = ChimeSynth.SynthesizeCue(cue, volume: 1.0);
        }

        _unitSnapCues = new float[4][];
        for (int i = 0; i < _unitSnapCues.Length; i++)
        {
            _unitSnapCues[i] = ChimeSynth.SynthesizeSnap(i + 1, volume: 1.0);
        }
    }

    public IReadOnlyCollection<string> CueNames => _unitCues.Keys;

    public void Play(ChimeKind kind) => Play(kind.ToCueName());

    /// <summary>Returns the synthesized playback duration of a chime cue.</summary>
    public TimeSpan DurationOf(ChimeKind kind)
    {
        string cue = kind.ToCueName();
        if (_unitCues.TryGetValue(cue, out float[]? unit) && _sampleRate > 0)
        {
            return TimeSpan.FromSeconds((double)unit.Length / _sampleRate);
        }

        if (_controllerCues.TryGetValue(cue, out float[]? controller) && _sampleRate > 0)
        {
            return TimeSpan.FromSeconds((double)controller.Length / _sampleRate);
        }

        return TimeSpan.Zero;
    }

    public TimeSpan SnapDuration => _sampleRate > 0
        ? TimeSpan.FromSeconds((double)_unitSnapCues[0].Length / _sampleRate)
        : TimeSpan.Zero;

    public void Play(string cue)
    {
        double volume = LiveVolume();
        if (!IsActive(volume))
        {
            return;
        }

        if (string.IsNullOrEmpty(cue)
            || !TryGetUnitCue(cue, out float[]? unit)
            || unit is null)
        {
            _logger.LogWarning("Unknown chime cue: {Cue}", cue);
            return;
        }

        try
        {
            _player.Enqueue(new SpeechPcm(Scale(unit, volume), _sampleRate, ApplyTtsVolume: false));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to play chime cue '{Cue}'", cue);
        }
    }

    public void PlaySnap(int count)
    {
        double volume = LiveVolume();
        if (!IsActive(volume))
        {
            return;
        }

        int clamped = Math.Clamp(count, 1, _unitSnapCues.Length);
        try
        {
            _player.Enqueue(new SpeechPcm(Scale(_unitSnapCues[clamped - 1], volume), _sampleRate, ApplyTtsVolume: false));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to play snap chime {Count}", count);
        }
    }

    private bool IsActive(double volume) => _config.ChimesEnabled && volume > 0.0;

    private double LiveVolume() => ChimeSynth.ClampVolume(_config.ChimesVolume);

    private bool TryGetUnitCue(string cue, out float[]? unit)
    {
        if (_unitCues.TryGetValue(cue, out unit))
        {
            return true;
        }

        return _controllerCues.TryGetValue(cue, out unit);
    }

    private static float[] Scale(float[] unit, double volume)
    {
        var scaled = new float[unit.Length];
        if (volume == 1.0)
        {
            Array.Copy(unit, scaled, unit.Length);
            return scaled;
        }

        float gain = (float)volume;
        for (int i = 0; i < unit.Length; i++)
        {
            scaled[i] = unit[i] * gain;
        }

        return scaled;
    }
}
