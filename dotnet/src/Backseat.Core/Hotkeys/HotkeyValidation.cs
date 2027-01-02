using System.Collections.Generic;
using Backseat.Core.Contracts;

namespace Backseat.Core.Hotkeys;

/// <summary>
/// Cross-binding hotkey validation and human-readable hotkey summaries.
/// </summary>
public static class HotkeyValidation
{
    public static void ValidateHotkeyBindings(IReadOnlyDictionary<string, string> bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);

        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> pair in bindings)
        {
            string name = pair.Key;
            string text = (pair.Value ?? string.Empty).Trim();
            if (text.Length == 0)
            {
                continue;
            }

            int[] keys;
            try
            {
                keys = HotkeyBindingParser.Parse(text);
            }
            catch (ArgumentException ex)
            {
                throw new ArgumentException($"hotkeys.{name}: {ex.Message}", ex);
            }

            string signature = BuildSignature(keys);
            if (seen.TryGetValue(signature, out string? other))
            {
                throw new ArgumentException($"hotkeys.{name}: binding '{text}' duplicates hotkeys.{other}");
            }

            seen[signature] = name;
        }
    }

    public static void ValidateHotkeyConfig(HotkeysConfig cfg)
    {
        ArgumentNullException.ThrowIfNull(cfg);

        var bindings = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ptt_vision"] = cfg.PttVision,
            ["ptt_clipboard"] = cfg.PttClipboard,
            ["ptt_voice_only"] = cfg.PttVoiceOnly,
            ["conversation"] = cfg.Conversation,
            ["stop_speaking"] = cfg.StopSpeaking,
            ["snap_vision"] = cfg.SnapVision,
            ["snap_clipboard"] = cfg.SnapClipboard,
            ["switch_profile"] = cfg.SwitchProfile,
            ["reset_memory"] = cfg.ResetMemory,
            ["save_gear"] = cfg.SaveGear,
            ["compact_session"] = cfg.CompactSession,
            ["toggle_mic_mute"] = cfg.ToggleMicMute,
            ["toggle_hot_mic"] = cfg.ToggleHotMic,
        };
        ValidateHotkeyBindings(bindings);
    }

    public static string FormatHotkeys(HotkeysConfig hk)
    {
        ArgumentNullException.ThrowIfNull(hk);

        var bindings = new List<(string Name, string Binding, string Purpose)>
        {
            ("vision", hk.PttVision, "hold: voice + screenshot (+ staged)"),
            ("clipboard", hk.PttClipboard, "optional: voice + live clipboard (+ staged)"),
            ("voice", hk.PttVoiceOnly, "hold: voice only"),
            ("conversation", hk.Conversation, "toggle: hands-free conversation mode"),
            ("snap_vision", hk.SnapVision, "stage a screenshot"),
            ("snap_clipboard", hk.SnapClipboard, "stage the clipboard"),
            ("switch_profile", hk.SwitchProfile, "cycle game profile"),
            ("reset_memory", hk.ResetMemory, "fresh LLM session"),
            ("save_gear", hk.SaveGear, "save Ctrl+C item as equipped gear"),
            ("stop_speaking", hk.StopSpeaking, "stop speaking"),
        };

        if (!string.IsNullOrWhiteSpace(hk.CompactSession))
        {
            bindings.Add(("compact_session", hk.CompactSession, "compact conversation memory"));
        }

        if (!string.IsNullOrWhiteSpace(hk.ToggleMicMute))
        {
            bindings.Add(("toggle_mic_mute", hk.ToggleMicMute, "pause or resume Open Mic"));
        }

        if (!string.IsNullOrWhiteSpace(hk.ToggleHotMic))
        {
            bindings.Add(("toggle_hot_mic", hk.ToggleHotMic, "turn Hot Mic on or off"));
        }

        var lines = new List<string> { "Hotkeys:" };
        foreach ((string name, string binding, string purpose) in bindings)
        {
            string shown = string.IsNullOrWhiteSpace(binding) ? "disabled" : binding.Trim();
            lines.Add($"  {name.PadRight(15)} {shown.PadRight(14)} {purpose}");
        }

        return string.Join("\n", lines);
    }

    private static string BuildSignature(int[] keys)
    {
        int[] sorted = [.. keys];
        Array.Sort(sorted);
        return string.Join(",", sorted);
    }
}
