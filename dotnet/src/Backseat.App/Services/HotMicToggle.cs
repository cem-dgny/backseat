using Backseat.Core.Contracts;
using Backseat.Core.State;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.App.Services;

public readonly record struct HotMicToggleResult(bool IsOn, string RecordingMode);

/// <summary>
/// Toggles <c>audio.recording_mode</c> between Hot Mic (open mic) and the
/// player's previous Push-to-Talk or Tap-to-Talk mode. Remembers the fallback
/// mode in the UI state file so it survives restarts and failed patches.
/// </summary>
public sealed class HotMicToggle
{
    public const string OpenMicMode = "open_mic";
    public const string DefaultFallbackMode = "hold";

    private readonly IConfigService _config;
    private readonly UiWindowStateStore? _stateStore;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string _fallbackMode = DefaultFallbackMode;
    private bool _fallbackLoaded;

    public HotMicToggle(
        IConfigService config,
        UiWindowStateStore? stateStore = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
        _stateStore = stateStore;
        _logger = logger ?? NullLogger.Instance;
    }

    public bool IsOn => NormalizeRecordingMode(_config.Config.Audio.RecordingMode) == OpenMicMode;

    public async Task<HotMicToggleResult> ToggleAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string current = NormalizeRecordingMode(_config.Config.Audio.RecordingMode);
            string target;
            string? remembered = null;
            if (current == OpenMicMode)
            {
                target = ResolveFallbackMode();
            }
            else
            {
                target = OpenMicMode;
                remembered = current;
            }

            ConfigPatchResult result = await _config.PatchAsync(new ConfigPatch
            {
                Audio = new AudioConfigPatch { RecordingMode = target },
            }).ConfigureAwait(false);
            string applied = NormalizeRecordingMode(result.Config.Audio.RecordingMode);
            if (applied == OpenMicMode && remembered is not null)
            {
                RememberFallback(remembered);
            }
            else if (applied != OpenMicMode)
            {
                _fallbackMode = applied;
                _fallbackLoaded = true;
            }

            return new HotMicToggleResult(applied == OpenMicMode, applied);
        }
        finally
        {
            _gate.Release();
        }
    }

    private string ResolveFallbackMode()
    {
        if (!_fallbackLoaded)
        {
            _fallbackLoaded = true;
            _fallbackMode = _stateStore is null
                ? DefaultFallbackMode
                : NormalizeFallback(_stateStore.Load().State.PreviousRecordingMode);
        }

        return _fallbackMode;
    }

    private void RememberFallback(string mode)
    {
        _fallbackMode = NormalizeFallback(mode);
        _fallbackLoaded = true;
        if (_stateStore is null)
        {
            return;
        }

        UiWindowState state = _stateStore.Load().State;
        if (string.Equals(state.PreviousRecordingMode, _fallbackMode, StringComparison.Ordinal))
        {
            return;
        }

        if (!_stateStore.Save(state with { PreviousRecordingMode = _fallbackMode }))
        {
            _logger.LogWarning("Could not persist previous recording mode {Mode}", _fallbackMode);
        }
    }

    private static string NormalizeRecordingMode(string? mode)
    {
        string normalized = (mode ?? string.Empty).Trim().ToLowerInvariant();
        return normalized is OpenMicMode or "tap_silence" ? normalized : DefaultFallbackMode;
    }

    private static string NormalizeFallback(string? mode) =>
        string.Equals((mode ?? string.Empty).Trim(), "tap_silence", StringComparison.OrdinalIgnoreCase)
            ? "tap_silence"
            : DefaultFallbackMode;
}
