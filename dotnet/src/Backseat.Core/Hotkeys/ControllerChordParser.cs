using System.Collections.Generic;
using System.Numerics;
using Backseat.Core.Contracts;

namespace Backseat.Core.Hotkeys;

/// <summary>
/// Parses, normalizes, and renders controller button chords. Canonical tokens are
/// anchor-first so two orderings of the same chord collapse to one signature.
/// </summary>
public static class ControllerChordParser
{
    public const string MaxButtonsMessage = "Controller chords support at most 2 buttons.";

    private const int MaxButtons = 2;

    private static readonly (ControllerButtons Button, string Token, string Xbox, string PlayStation, string Nintendo)[] Entries =
    [
        (ControllerButtons.View, "VIEW", "View", "Create", "Minus"),
        (ControllerButtons.Menu, "MENU", "Menu", "Options", "Plus"),
        (ControllerButtons.Touchpad, "TOUCHPAD", "Touchpad", "Touchpad", "Touchpad"),
        (ControllerButtons.MicMute, "MIC_MUTE", "Mic Mute", "Mic Mute", "Mic Mute"),
        (ControllerButtons.Lb, "LB", "LB", "L1", "L"),
        (ControllerButtons.Rb, "RB", "RB", "R1", "R"),
        (ControllerButtons.Lt, "LT", "LT", "L2", "ZL"),
        (ControllerButtons.Rt, "RT", "RT", "R2", "ZR"),
        (ControllerButtons.L3, "L3", "L3", "L3", "L3"),
        (ControllerButtons.R3, "R3", "R3", "R3", "R3"),
        (ControllerButtons.DpadUp, "DPAD_UP", "D-Pad Up", "D-Pad Up", "D-Pad Up"),
        (ControllerButtons.DpadDown, "DPAD_DOWN", "D-Pad Down", "D-Pad Down", "D-Pad Down"),
        (ControllerButtons.DpadLeft, "DPAD_LEFT", "D-Pad Left", "D-Pad Left", "D-Pad Left"),
        (ControllerButtons.DpadRight, "DPAD_RIGHT", "D-Pad Right", "D-Pad Right", "D-Pad Right"),
        (ControllerButtons.A, "A", "A", "Cross", "B"),
        (ControllerButtons.B, "B", "B", "Circle", "A"),
        (ControllerButtons.X, "X", "X", "Square", "Y"),
        (ControllerButtons.Y, "Y", "Y", "Triangle", "X"),
    ];

    private static readonly Dictionary<string, ControllerButtons> TokenMap = BuildTokenMap();

    public static bool TryParse(string? raw, out ControllerButtons buttons, out string? error)
    {
        buttons = ControllerButtons.None;
        error = null;

        string text = (raw ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return true;
        }

        string[] parts = text.Split('+');
        if (parts.Length > MaxButtons)
        {
            error = MaxButtonsMessage;
            return false;
        }

        ControllerButtons result = ControllerButtons.None;
        foreach (string part in parts)
        {
            string token = part.Trim();
            if (token.Length == 0 || !TokenMap.TryGetValue(token, out ControllerButtons button))
            {
                error = $"Unknown controller button name in chord: '{token}'";
                return false;
            }

            if ((result & button) != 0)
            {
                error = $"Duplicate button '{token}' in controller chord: '{text}'";
                return false;
            }

            result |= button;
        }

        buttons = result;
        return true;
    }

    public static string FormatCanonical(ControllerButtons buttons)
    {
        if (buttons == ControllerButtons.None)
        {
            return string.Empty;
        }

        var tokens = new List<string>(MaxButtons);
        foreach (var entry in Entries)
        {
            if ((buttons & entry.Button) == entry.Button)
            {
                tokens.Add(entry.Token);
            }
        }

        return string.Join("+", tokens);
    }

    public static string FormatDisplay(ControllerButtons buttons, string glyphStyle, string? detectedFamily = null)
    {
        if (buttons == ControllerButtons.None)
        {
            return string.Empty;
        }

        string style = ResolveGlyphStyle(glyphStyle, detectedFamily);
        var labels = new List<string>(MaxButtons);
        foreach (var entry in Entries)
        {
            if ((buttons & entry.Button) != entry.Button)
            {
                continue;
            }

            labels.Add(style switch
            {
                "playstation" => entry.PlayStation,
                "nintendo" => entry.Nintendo,
                _ => entry.Xbox,
            });
        }

        return string.Join(" + ", labels);
    }

    public static int CountButtons(ControllerButtons buttons) => BitOperations.PopCount((uint)buttons);

    private static string ResolveGlyphStyle(string? glyphStyle, string? detectedFamily)
    {
        string requested = (glyphStyle ?? string.Empty).Trim().ToLowerInvariant();
        if (requested is "xbox" or "playstation" or "nintendo")
        {
            return requested;
        }

        string family = (detectedFamily ?? string.Empty).Trim().ToLowerInvariant();
        return family switch
        {
            "playstation" or "ps" => "playstation",
            "nintendo" or "switch" => "nintendo",
            _ => "xbox",
        };
    }

    private static Dictionary<string, ControllerButtons> BuildTokenMap()
    {
        var map = new Dictionary<string, ControllerButtons>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Entries)
        {
            map[entry.Token] = entry.Button;
        }

        // Helpful aliases for tokens users may type by hand.
        map["BACK"] = ControllerButtons.View;
        map["START"] = ControllerButtons.Menu;
        map["L1"] = ControllerButtons.Lb;
        map["R1"] = ControllerButtons.Rb;
        map["L2"] = ControllerButtons.Lt;
        map["R2"] = ControllerButtons.Rt;
        map["MICMUTE"] = ControllerButtons.MicMute;
        map["UP"] = ControllerButtons.DpadUp;
        map["DOWN"] = ControllerButtons.DpadDown;
        map["LEFT"] = ControllerButtons.DpadLeft;
        map["RIGHT"] = ControllerButtons.DpadRight;
        return map;
    }
}
