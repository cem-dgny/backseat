using System.Collections.Generic;
using Backseat.Core.Contracts;

namespace Backseat.Core.Hotkeys;

/// <summary>
/// Validates <see cref="ControllerHotkeysConfig"/> values and produces the
/// non-blocking ergonomics warnings shown next to controller bindings.
/// </summary>
public static class ControllerHotkeyValidation
{
    private const ControllerButtons CombatButtons =
        ControllerButtons.A
        | ControllerButtons.B
        | ControllerButtons.X
        | ControllerButtons.Y
        | ControllerButtons.Lb
        | ControllerButtons.Rb
        | ControllerButtons.Lt
        | ControllerButtons.Rt
        | ControllerButtons.DpadUp
        | ControllerButtons.DpadDown
        | ControllerButtons.DpadLeft
        | ControllerButtons.DpadRight;

    public static IReadOnlyList<string> Validate(ControllerHotkeysConfig cfg)
    {
        ArgumentNullException.ThrowIfNull(cfg);

        var errors = new List<string>();

        string deviceMode = Normalize(cfg.DeviceMode);
        if (deviceMode is not ("auto" or "slot"))
        {
            errors.Add($"controller_hotkeys.device_mode must be 'auto' or 'slot', got '{cfg.DeviceMode}'.");
        }

        if (cfg.DeviceSlot is < 0 or > 3)
        {
            errors.Add($"controller_hotkeys.device_slot must be between 0 and 3, got {cfg.DeviceSlot}.");
        }

        string glyphStyle = Normalize(cfg.GlyphStyle);
        if (glyphStyle is not ("auto" or "xbox" or "playstation" or "nintendo"))
        {
            errors.Add(
                $"controller_hotkeys.glyph_style must be 'auto', 'xbox', 'playstation', or 'nintendo', got '{cfg.GlyphStyle}'.");
        }

        string activationMode = Normalize(cfg.ActivationMode);
        if (activationMode is not ("chord" or "long_press"))
        {
            errors.Add($"controller_hotkeys.activation_mode must be 'chord' or 'long_press', got '{cfg.ActivationMode}'.");
        }

        if (cfg.HoldThresholdMs is < 250 or > 800)
        {
            errors.Add($"controller_hotkeys.hold_threshold_ms must be between 250 and 800, got {cfg.HoldThresholdMs}.");
        }

        string voiceTriggerMode = Normalize(cfg.VoiceTriggerMode);
        if (voiceTriggerMode is not ("tap" or "hold"))
        {
            errors.Add($"controller_hotkeys.voice_trigger_mode must be 'tap' or 'hold', got '{cfg.VoiceTriggerMode}'.");
        }

        if (cfg.PollHz is < 30 or > 60)
        {
            errors.Add($"controller_hotkeys.poll_hz must be between 30 and 60, got {cfg.PollHz}.");
        }

        var seen = new Dictionary<ControllerButtons, string>();
        foreach ((string field, string value) in EnumerateBindings(cfg))
        {
            string text = (value ?? string.Empty).Trim();
            if (text.Length == 0)
            {
                continue;
            }

            if (!ControllerChordParser.TryParse(text, out ControllerButtons buttons, out string? parseError))
            {
                errors.Add($"controller_hotkeys.{field}: {parseError}");
                continue;
            }

            if (seen.TryGetValue(buttons, out string? other))
            {
                errors.Add($"controller_hotkeys.{field}: binding '{text}' duplicates controller_hotkeys.{other}");
            }
            else
            {
                seen[buttons] = field;
            }
        }

        return errors;
    }

    public static void ThrowIfInvalid(ControllerHotkeysConfig cfg)
    {
        IReadOnlyList<string> errors = Validate(cfg);
        if (errors.Count == 0)
        {
            return;
        }

        throw new ArgumentException("controller_hotkeys: " + string.Join("; ", errors), nameof(cfg));
    }

    public static bool IsSingleCombatButtonWarning(ControllerButtons buttons, string activationMode)
    {
        if (!string.Equals(Normalize(activationMode), "chord", StringComparison.Ordinal))
        {
            return false;
        }

        if (ControllerChordParser.CountButtons(buttons) != 1)
        {
            return false;
        }

        return (buttons & CombatButtons) != ControllerButtons.None;
    }

    public static string? GetBindingWarning(
        string? rawChord,
        string activationMode,
        string voiceTriggerMode,
        bool isVoiceAction,
        string glyphStyle,
        string? detectedFamily = null)
    {
        if (string.IsNullOrWhiteSpace(rawChord))
        {
            return null;
        }

        if (!ControllerChordParser.TryParse(rawChord, out ControllerButtons buttons, out _)
            || buttons == ControllerButtons.None)
        {
            return null;
        }

        if (IsSingleCombatButtonWarning(buttons, activationMode))
        {
            string glyph = ControllerChordParser.FormatDisplay(buttons, glyphStyle, detectedFamily);
            string chordExample = ControllerChordParser.FormatDisplay(
                ControllerButtons.View | ControllerButtons.DpadUp,
                glyphStyle,
                detectedFamily);
            return $"Single button ({glyph}) also fires in-game. Use a 2-button chord (like {chordExample}) or Long-press to avoid misfires.";
        }

        if (isVoiceAction
            && string.Equals(Normalize(activationMode), "chord", StringComparison.Ordinal)
            && string.Equals(Normalize(voiceTriggerMode), "hold", StringComparison.Ordinal)
            && ControllerChordParser.CountButtons(buttons) == 2)
        {
            return "Holding two buttons while speaking can feel cramped. Tap to talk or Conversation mode is recommended for chords.";
        }

        return null;
    }

    internal static IEnumerable<(string Field, string Value)> EnumerateBindings(ControllerHotkeysConfig cfg)
    {
        yield return ("conversation", cfg.Conversation);
        yield return ("ptt_vision", cfg.PttVision);
        yield return ("ptt_clipboard", cfg.PttClipboard);
        yield return ("ptt_voice_only", cfg.PttVoiceOnly);
        yield return ("stop_speaking", cfg.StopSpeaking);
        yield return ("toggle_mute", cfg.ToggleMute);
        yield return ("snap_vision", cfg.SnapVision);
    }

    private static string Normalize(string? value) => (value ?? string.Empty).Trim().ToLowerInvariant();
}
