using Backseat.Core.Audio;
using Backseat.Core.Contracts;
using Backseat.Core.Hotkeys;
using Xunit;

namespace Backseat.Core.Tests.Hotkeys;

public sealed class ControllerChordParserTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Parse_empty_or_whitespace_is_none(string? raw)
    {
        Assert.True(ControllerChordParser.TryParse(raw, out ControllerButtons buttons, out string? error));
        Assert.Equal(ControllerButtons.None, buttons);
        Assert.Null(error);
    }

    [Fact]
    public void Parse_is_case_insensitive_trims_and_accepts_documented_aliases()
    {
        Assert.Equal(ControllerButtons.View | ControllerButtons.DpadUp, Parse(" view + dpad_up "));
        Assert.Equal(ControllerButtons.View | ControllerButtons.Menu, Parse("BACK+START"));
        Assert.Equal(ControllerButtons.Lb | ControllerButtons.Rb, Parse("L1+R1"));
        Assert.Equal(ControllerButtons.Lt | ControllerButtons.Rt, Parse("l2+r2"));
        Assert.Equal(ControllerButtons.Touchpad | ControllerButtons.MicMute, Parse("TOUCHPAD+MIC_MUTE"));
    }

    [Fact]
    public void Parse_rejects_unknown_tokens_duplicates_and_over_two_buttons()
    {
        Assert.False(ControllerChordParser.TryParse("VIEW+NOT_A_BUTTON", out ControllerButtons unknown, out string? unknownError));
        Assert.Equal(ControllerButtons.None, unknown);
        Assert.Contains("NOT_A_BUTTON", unknownError, StringComparison.Ordinal);

        Assert.False(ControllerChordParser.TryParse("VIEW+VIEW", out _, out string? duplicateError));
        Assert.Contains("Duplicate", duplicateError, StringComparison.Ordinal);

        Assert.False(ControllerChordParser.TryParse("VIEW+BACK", out _, out string? aliasDuplicateError));
        Assert.Contains("Duplicate", aliasDuplicateError, StringComparison.Ordinal);

        Assert.False(ControllerChordParser.TryParse("VIEW+DPAD_UP+A", out ControllerButtons tooMany, out string? maxError));
        Assert.Equal(ControllerButtons.None, tooMany);
        Assert.Equal("Controller chords support at most 2 buttons.", maxError);
    }

    [Fact]
    public void Canonical_format_is_anchor_first_and_round_trips_every_button()
    {
        var canonicalTokens = new[]
        {
            "VIEW", "MENU", "TOUCHPAD", "MIC_MUTE", "LB", "RB", "LT", "RT",
            "L3", "R3", "DPAD_UP", "DPAD_DOWN", "DPAD_LEFT", "DPAD_RIGHT",
            "A", "B", "X", "Y",
        };

        ControllerButtons all = ControllerButtons.None;
        foreach (string token in canonicalTokens)
        {
            ControllerButtons parsed = Parse(token);
            Assert.Equal(1, ControllerChordParser.CountButtons(parsed));
            Assert.Equal(token, ControllerChordParser.FormatCanonical(parsed));
            all |= parsed;
        }

        Assert.Equal(2, ControllerChordParser.CountButtons(ControllerButtons.View | ControllerButtons.DpadUp));
        Assert.Equal(0, ControllerChordParser.CountButtons(ControllerButtons.None));
        Assert.Equal(string.Empty, ControllerChordParser.FormatCanonical(ControllerButtons.None));
        Assert.Equal(string.Join("+", canonicalTokens), ControllerChordParser.FormatCanonical(all));
        Assert.Equal("VIEW+DPAD_UP", ControllerChordParser.FormatCanonical(Parse("DPAD_UP+VIEW")));
    }

    [Fact]
    public void Display_formatting_matches_xbox_playstation_and_nintendo_labels()
    {
        Assert.Equal("View + D-Pad Up", ControllerChordParser.FormatDisplay(
            ControllerButtons.View | ControllerButtons.DpadUp, "xbox"));
        Assert.Equal("A", ControllerChordParser.FormatDisplay(ControllerButtons.A, "xbox"));
        Assert.Equal("LB + RT", ControllerChordParser.FormatDisplay(ControllerButtons.Lb | ControllerButtons.Rt, "xbox"));

        Assert.Equal("Create + D-Pad Up", ControllerChordParser.FormatDisplay(
            ControllerButtons.View | ControllerButtons.DpadUp, "playstation"));
        Assert.Equal("Options", ControllerChordParser.FormatDisplay(ControllerButtons.Menu, "playstation"));
        Assert.Equal("L1 + R2", ControllerChordParser.FormatDisplay(ControllerButtons.Lb | ControllerButtons.Rt, "playstation"));
        Assert.Equal("Cross + Circle", ControllerChordParser.FormatDisplay(ControllerButtons.A | ControllerButtons.B, "playstation"));
        Assert.Equal("Square + Triangle", ControllerChordParser.FormatDisplay(ControllerButtons.X | ControllerButtons.Y, "playstation"));

        Assert.Equal("Minus + D-Pad Up", ControllerChordParser.FormatDisplay(
            ControllerButtons.View | ControllerButtons.DpadUp, "nintendo"));
        Assert.Equal("Plus", ControllerChordParser.FormatDisplay(ControllerButtons.Menu, "nintendo"));
        Assert.Equal("L + ZR", ControllerChordParser.FormatDisplay(ControllerButtons.Lb | ControllerButtons.Rt, "nintendo"));
        Assert.Equal("B + A", ControllerChordParser.FormatDisplay(ControllerButtons.A | ControllerButtons.B, "nintendo"));
        Assert.Equal("Y + X", ControllerChordParser.FormatDisplay(ControllerButtons.X | ControllerButtons.Y, "nintendo"));
        Assert.Equal("ZL + ZR", ControllerChordParser.FormatDisplay(ControllerButtons.Lt | ControllerButtons.Rt, "nintendo"));
        Assert.Equal(string.Empty, ControllerChordParser.FormatDisplay(ControllerButtons.None, "xbox"));
    }

    [Fact]
    public void Display_auto_resolves_from_detected_family_and_explicit_style_wins()
    {
        ControllerButtons chord = ControllerButtons.View | ControllerButtons.DpadUp;
        Assert.Equal("View + D-Pad Up", ControllerChordParser.FormatDisplay(chord, "auto", "xbox"));
        Assert.Equal("View + D-Pad Up", ControllerChordParser.FormatDisplay(chord, "auto", "generic"));
        Assert.Equal("View + D-Pad Up", ControllerChordParser.FormatDisplay(chord, "auto", null));
        Assert.Equal("Create + D-Pad Up", ControllerChordParser.FormatDisplay(chord, "auto", "playstation"));
        Assert.Equal("Minus + D-Pad Up", ControllerChordParser.FormatDisplay(chord, "auto", "nintendo"));
        Assert.Equal("View + D-Pad Up", ControllerChordParser.FormatDisplay(chord, "xbox", "playstation"));
        Assert.Equal("Create + D-Pad Up", ControllerChordParser.FormatDisplay(chord, "playstation", "xbox"));
    }

    private static ControllerButtons Parse(string? raw)
    {
        Assert.True(ControllerChordParser.TryParse(raw, out ControllerButtons buttons, out string? error), error);
        Assert.Null(error);
        return buttons;
    }
}

public sealed class ControllerHotkeyValidationTests
{
    [Fact]
    public void Default_config_is_valid_and_safe_preset_sets_four_primary_bindings()
    {
        var defaults = new ControllerHotkeysConfig();
        Assert.False(defaults.Enabled);
        Assert.Equal("auto", defaults.DeviceMode);
        Assert.Equal(0, defaults.DeviceSlot);
        Assert.Equal("auto", defaults.GlyphStyle);
        Assert.Equal("chord", defaults.ActivationMode);
        Assert.Equal(400, defaults.HoldThresholdMs);
        Assert.Equal("tap", defaults.VoiceTriggerMode);
        Assert.Equal(60, defaults.PollHz);
        Assert.Equal("", defaults.Conversation);
        Assert.Equal("", defaults.PttVision);
        Assert.Equal("", defaults.PttClipboard);
        Assert.Equal("", defaults.PttVoiceOnly);
        Assert.Equal("", defaults.StopSpeaking);
        Assert.Equal("", defaults.ToggleMute);
        Assert.Equal("", defaults.SnapVision);
        Assert.Empty(ControllerHotkeyValidation.Validate(defaults));
        ControllerHotkeyValidation.ThrowIfInvalid(defaults);

        ControllerHotkeysConfig preset = ControllerHotkeysConfig.CreateSafePreset();
        Assert.Equal("VIEW+DPAD_UP", preset.Conversation);
        Assert.Equal("VIEW+DPAD_RIGHT", preset.PttVision);
        Assert.Equal("VIEW+DPAD_DOWN", preset.StopSpeaking);
        Assert.Equal("VIEW+DPAD_LEFT", preset.ToggleMute);
        Assert.Equal("", preset.PttClipboard);
        Assert.Equal("", preset.PttVoiceOnly);
        Assert.Equal("", preset.SnapVision);
        Assert.Empty(ControllerHotkeyValidation.Validate(preset));
    }

    [Fact]
    public void Clone_copies_every_field_independently()
    {
        var original = new ControllerHotkeysConfig
        {
            Enabled = true,
            DeviceMode = "slot",
            DeviceSlot = 2,
            GlyphStyle = "playstation",
            ActivationMode = "long_press",
            HoldThresholdMs = 650,
            VoiceTriggerMode = "hold",
            PollHz = 45,
            Conversation = "VIEW+DPAD_UP",
            PttVision = "VIEW+DPAD_RIGHT",
            PttClipboard = "VIEW+DPAD_DOWN",
            PttVoiceOnly = "VIEW+DPAD_LEFT",
            StopSpeaking = "LB+RB",
            ToggleMute = "L3+R3",
            SnapVision = "TOUCHPAD+MIC_MUTE",
        };

        ControllerHotkeysConfig clone = original.Clone();
        Assert.Equal(original.Enabled, clone.Enabled);
        Assert.Equal(original.DeviceMode, clone.DeviceMode);
        Assert.Equal(original.DeviceSlot, clone.DeviceSlot);
        Assert.Equal(original.GlyphStyle, clone.GlyphStyle);
        Assert.Equal(original.ActivationMode, clone.ActivationMode);
        Assert.Equal(original.HoldThresholdMs, clone.HoldThresholdMs);
        Assert.Equal(original.VoiceTriggerMode, clone.VoiceTriggerMode);
        Assert.Equal(original.PollHz, clone.PollHz);
        Assert.Equal(original.Conversation, clone.Conversation);
        Assert.Equal(original.PttVision, clone.PttVision);
        Assert.Equal(original.PttClipboard, clone.PttClipboard);
        Assert.Equal(original.PttVoiceOnly, clone.PttVoiceOnly);
        Assert.Equal(original.StopSpeaking, clone.StopSpeaking);
        Assert.Equal(original.ToggleMute, clone.ToggleMute);
        Assert.Equal(original.SnapVision, clone.SnapVision);

        clone.Conversation = "";
        clone.DeviceSlot = 0;
        Assert.Equal("VIEW+DPAD_UP", original.Conversation);
        Assert.Equal(2, original.DeviceSlot);
    }

    [Fact]
    public void Validate_reports_every_out_of_range_scalar_field()
    {
        var cfg = new ControllerHotkeysConfig
        {
            DeviceMode = "bogus",
            DeviceSlot = 4,
            GlyphStyle = "sega",
            ActivationMode = "double_tap",
            HoldThresholdMs = 100,
            VoiceTriggerMode = "shout",
            PollHz = 5,
        };

        IReadOnlyList<string> errors = ControllerHotkeyValidation.Validate(cfg);
        string joined = string.Join("\n", errors);
        Assert.Contains("controller_hotkeys.device_mode", joined, StringComparison.Ordinal);
        Assert.Contains("controller_hotkeys.device_slot", joined, StringComparison.Ordinal);
        Assert.Contains("controller_hotkeys.glyph_style", joined, StringComparison.Ordinal);
        Assert.Contains("controller_hotkeys.activation_mode", joined, StringComparison.Ordinal);
        Assert.Contains("controller_hotkeys.hold_threshold_ms", joined, StringComparison.Ordinal);
        Assert.Contains("controller_hotkeys.voice_trigger_mode", joined, StringComparison.Ordinal);
        Assert.Contains("controller_hotkeys.poll_hz", joined, StringComparison.Ordinal);

        ArgumentException ex = Assert.Throws<ArgumentException>(() => ControllerHotkeyValidation.ThrowIfInvalid(cfg));
        Assert.Contains("controller_hotkeys.device_mode", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(249)]
    [InlineData(801)]
    public void Validate_rejects_hold_threshold_outside_250_to_800(int threshold)
    {
        var cfg = new ControllerHotkeysConfig { HoldThresholdMs = threshold };
        Assert.Single(ControllerHotkeyValidation.Validate(cfg), error => error.Contains("hold_threshold_ms", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_rejects_bad_bindings_and_duplicates_using_canonical_chords()
    {
        var invalid = new ControllerHotkeysConfig { PttVision = "VIEW+NOT_A_BUTTON" };
        IReadOnlyList<string> parseErrors = ControllerHotkeyValidation.Validate(invalid);
        string parseMessage = Assert.Single(parseErrors);
        Assert.Contains("controller_hotkeys.ptt_vision", parseMessage, StringComparison.Ordinal);
        Assert.Contains("NOT_A_BUTTON", parseMessage, StringComparison.Ordinal);

        var tooMany = new ControllerHotkeysConfig { SnapVision = "VIEW+DPAD_UP+A" };
        string maxMessage = Assert.Single(ControllerHotkeyValidation.Validate(tooMany));
        Assert.Contains("at most 2 buttons", maxMessage, StringComparison.Ordinal);

        var duplicates = new ControllerHotkeysConfig
        {
            Conversation = "VIEW+DPAD_UP",
            PttVision = "DPAD_UP+VIEW",
            StopSpeaking = "BACK",
            SnapVision = "VIEW",
        };
        IReadOnlyList<string> duplicateErrors = ControllerHotkeyValidation.Validate(duplicates);
        Assert.Contains(duplicateErrors, error =>
            error.Contains("controller_hotkeys.ptt_vision", StringComparison.Ordinal)
            && error.Contains("duplicates", StringComparison.Ordinal)
            && error.Contains("controller_hotkeys.conversation", StringComparison.Ordinal));
        Assert.Contains(duplicateErrors, error =>
            error.Contains("controller_hotkeys.snap_vision", StringComparison.Ordinal)
            && error.Contains("duplicates", StringComparison.Ordinal)
            && error.Contains("controller_hotkeys.stop_speaking", StringComparison.Ordinal));

        var whitespace = new ControllerHotkeysConfig
        {
            Conversation = "   ",
            PttVision = "",
            PttClipboard = "VIEW+DPAD_UP",
        };
        Assert.Empty(ControllerHotkeyValidation.Validate(whitespace));
    }

    [Theory]
    [InlineData(ControllerButtons.A)]
    [InlineData(ControllerButtons.B)]
    [InlineData(ControllerButtons.X)]
    [InlineData(ControllerButtons.Y)]
    [InlineData(ControllerButtons.Lb)]
    [InlineData(ControllerButtons.Rb)]
    [InlineData(ControllerButtons.Lt)]
    [InlineData(ControllerButtons.Rt)]
    [InlineData(ControllerButtons.DpadUp)]
    [InlineData(ControllerButtons.DpadDown)]
    [InlineData(ControllerButtons.DpadLeft)]
    [InlineData(ControllerButtons.DpadRight)]
    public void Single_combat_button_warning_classifies_high_traffic_buttons(ControllerButtons button)
    {
        Assert.True(ControllerHotkeyValidation.IsSingleCombatButtonWarning(button, "chord"));
        Assert.False(ControllerHotkeyValidation.IsSingleCombatButtonWarning(button, "long_press"));
    }

    [Theory]
    [InlineData(ControllerButtons.View)]
    [InlineData(ControllerButtons.Menu)]
    [InlineData(ControllerButtons.Touchpad)]
    [InlineData(ControllerButtons.MicMute)]
    [InlineData(ControllerButtons.L3)]
    [InlineData(ControllerButtons.R3)]
    public void Single_non_combat_button_is_not_warned(ControllerButtons button)
    {
        Assert.False(ControllerHotkeyValidation.IsSingleCombatButtonWarning(button, "chord"));
    }

    [Fact]
    public void Single_combat_button_warning_requires_exactly_one_button()
    {
        Assert.False(ControllerHotkeyValidation.IsSingleCombatButtonWarning(
            ControllerButtons.View | ControllerButtons.DpadUp, "chord"));
        Assert.False(ControllerHotkeyValidation.IsSingleCombatButtonWarning(ControllerButtons.None, "chord"));
    }

    [Fact]
    public void Binding_warning_renders_glyph_aware_single_button_advice()
    {
        string? xbox = ControllerHotkeyValidation.GetBindingWarning("A", "chord", "tap", false, "xbox");
        Assert.NotNull(xbox);
        Assert.Contains("Single button (A)", xbox, StringComparison.Ordinal);
        Assert.Contains("(like View + D-Pad Up)", xbox, StringComparison.Ordinal);
        Assert.Contains("Long-press", xbox, StringComparison.Ordinal);

        string? playstation = ControllerHotkeyValidation.GetBindingWarning("A", "chord", "tap", false, "auto", "playstation");
        Assert.NotNull(playstation);
        Assert.Contains("Single button (Cross)", playstation, StringComparison.Ordinal);
        Assert.Contains("(like Create + D-Pad Up)", playstation, StringComparison.Ordinal);

        Assert.Null(ControllerHotkeyValidation.GetBindingWarning("VIEW", "chord", "tap", false, "xbox"));
        Assert.Null(ControllerHotkeyValidation.GetBindingWarning("A", "long_press", "tap", false, "xbox"));
        Assert.Null(ControllerHotkeyValidation.GetBindingWarning("", "chord", "tap", false, "xbox"));
        Assert.Null(ControllerHotkeyValidation.GetBindingWarning("BOGUS+VIEW", "chord", "tap", false, "xbox"));
    }

    [Fact]
    public void Binding_warning_reports_hold_mode_chord_cramp_only_for_voice_actions()
    {
        string? warning = ControllerHotkeyValidation.GetBindingWarning(
            "VIEW+DPAD_RIGHT", "chord", "hold", isVoiceAction: true, "xbox");
        Assert.NotNull(warning);
        Assert.Contains("Holding two buttons while speaking", warning, StringComparison.Ordinal);
        Assert.Contains("Tap to talk or Conversation mode", warning, StringComparison.Ordinal);

        Assert.Null(ControllerHotkeyValidation.GetBindingWarning("VIEW+DPAD_RIGHT", "chord", "hold", false, "xbox"));
        Assert.Null(ControllerHotkeyValidation.GetBindingWarning("VIEW+DPAD_RIGHT", "chord", "tap", true, "xbox"));
        Assert.Null(ControllerHotkeyValidation.GetBindingWarning("VIEW+DPAD_RIGHT", "long_press", "hold", true, "xbox"));
        Assert.Null(ControllerHotkeyValidation.GetBindingWarning("VIEW", "chord", "hold", true, "xbox"));
    }
}

public sealed class ControllerHotkeyEngineTests
{
    private const string DeviceA = "xinput:0";
    private const string DeviceB = "xinput:1";

    [Fact]
    public void Chord_is_order_independent_and_fires_once_after_40ms_debounce()
    {
        var cfg = new ControllerHotkeysConfig { Conversation = "VIEW+DPAD_UP" };
        var engine = new ControllerHotkeyEngine(cfg);
        Connect(engine);

        ControllerButtons chord = ControllerButtons.View | ControllerButtons.DpadUp;

        // VIEW then DPAD_UP.
        Assert.Empty(Step(engine, 1.000, ControllerButtons.View));
        Assert.Empty(Step(engine, 1.010, chord));
        Assert.Empty(Step(engine, 1.049, chord));
        ControllerEngineOutput fired = Assert.Single(Step(engine, 1.050, chord));
        Assert.Null(fired.Ptt);
        Assert.Equal(new ActionEvent(HotkeyActionKind.ToggleConversation, 1.050), fired.Action);
        Assert.Empty(Step(engine, 1.100, chord));

        // DPAD_UP then VIEW: same canonical chord, same debounce behavior.
        Assert.Empty(Step(engine, 1.200, ControllerButtons.None));
        Assert.Empty(Step(engine, 2.000, ControllerButtons.DpadUp));
        Assert.Empty(Step(engine, 2.020, chord));
        Assert.Empty(Step(engine, 2.059, chord));
        ControllerEngineOutput second = Assert.Single(Step(engine, 2.060, chord));
        Assert.Equal(new ActionEvent(HotkeyActionKind.ToggleConversation, 2.060), second.Action);
    }

    [Theory]
    [InlineData("ptt_vision", "VIEW+DPAD_RIGHT", PttMode.Vision)]
    [InlineData("ptt_clipboard", "VIEW+DPAD_DOWN", PttMode.Clipboard)]
    [InlineData("ptt_voice_only", "VIEW+DPAD_LEFT", PttMode.Voice)]
    public void Tap_voice_mode_emits_force_tap_press_and_never_release(
        string field,
        string chordText,
        PttMode expectedMode)
    {
        var cfg = new ControllerHotkeysConfig();
        switch (field)
        {
            case "ptt_vision":
                cfg.PttVision = chordText;
                break;
            case "ptt_clipboard":
                cfg.PttClipboard = chordText;
                break;
            case "ptt_voice_only":
                cfg.PttVoiceOnly = chordText;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(field));
        }

        Assert.True(ControllerChordParser.TryParse(chordText, out ControllerButtons chord, out _));
        var engine = new ControllerHotkeyEngine(cfg);
        Connect(engine);

        Assert.Empty(Step(engine, 1.000, chord));
        Assert.Empty(Step(engine, 1.039, chord));
        ControllerEngineOutput press = Assert.Single(Step(engine, 1.040, chord));
        Assert.Equal(new PttEvent(expectedMode, PttAction.Press, 1.040, ForceTapMode: true), press.Ptt);
        Assert.Empty(Step(engine, 1.200, ControllerButtons.None));

        // Tap voice triggers never latch a hold, so disconnect emits no release.
        Assert.Empty(Step(engine, 2.000, chord));
        Assert.Single(Step(engine, 2.040, chord));
        Assert.Empty(Step(engine, 2.050, ControllerButtons.None, connected: false));
    }

    [Fact]
    public void Hold_voice_mode_emits_press_release_and_disconnect_release()
    {
        var cfg = new ControllerHotkeysConfig
        {
            VoiceTriggerMode = "hold",
            PttVision = "VIEW+DPAD_RIGHT",
        };
        var engine = new ControllerHotkeyEngine(cfg);
        Connect(engine);
        ControllerButtons chord = ControllerButtons.View | ControllerButtons.DpadRight;

        Assert.Empty(Step(engine, 1.000, chord));
        Assert.Empty(Step(engine, 1.039, chord));
        ControllerEngineOutput press = Assert.Single(Step(engine, 1.040, chord));
        Assert.Equal(new PttEvent(PttMode.Vision, PttAction.Press, 1.040, ForceTapMode: false), press.Ptt);
        Assert.Empty(Step(engine, 1.100, chord));

        ControllerEngineOutput release = Assert.Single(Step(engine, 1.200, ControllerButtons.None));
        Assert.Equal(new PttEvent(PttMode.Vision, PttAction.Release, 1.200, ForceTapMode: false), release.Ptt);
        Assert.Empty(Step(engine, 1.300, ControllerButtons.None));

        // Mid-hold disconnect emits a synthetic release immediately and clears state.
        Assert.Empty(Step(engine, 2.000, chord));
        Assert.Single(Step(engine, 2.040, chord));
        ControllerEngineOutput disconnect = Assert.Single(Step(engine, 2.100, ControllerButtons.None, connected: false));
        Assert.Equal(new PttEvent(PttMode.Vision, PttAction.Release, 2.100, ForceTapMode: false), disconnect.Ptt);
        Assert.Empty(Step(engine, 2.150, ControllerButtons.None, connected: false));
    }

    [Fact]
    public void Missing_device_from_frame_is_treated_as_disconnect()
    {
        var cfg = new ControllerHotkeysConfig
        {
            VoiceTriggerMode = "hold",
            PttVision = "VIEW+DPAD_RIGHT",
        };
        var engine = new ControllerHotkeyEngine(cfg);
        Connect(engine);
        ControllerButtons chord = ControllerButtons.View | ControllerButtons.DpadRight;

        Assert.Empty(Step(engine, 1.000, chord));
        Assert.Single(Step(engine, 1.040, chord));
        ControllerEngineOutput release = Assert.Single(engine.Step([], 1.100));
        Assert.Equal(new PttEvent(PttMode.Vision, PttAction.Release, 1.100, ForceTapMode: false), release.Ptt);
        Assert.False(engine.CurrentStatus.HasConnectedController);
        Assert.Null(engine.CurrentStatus.ActiveDeviceId);
        Assert.Equal("No controller detected", engine.CurrentStatus.ActiveDeviceLabel);
    }

    [Fact]
    public void Long_press_cancels_before_threshold_fires_once_and_disarms_until_release()
    {
        var cfg = new ControllerHotkeysConfig
        {
            ActivationMode = "long_press",
            HoldThresholdMs = 400,
            Conversation = "VIEW",
        };
        var engine = new ControllerHotkeyEngine(cfg);
        Connect(engine);

        // Releasing before the threshold cancels silently.
        Assert.Empty(Step(engine, 1.000, ControllerButtons.View));
        Assert.Empty(Step(engine, 1.399, ControllerButtons.View));
        Assert.Empty(Step(engine, 1.400, ControllerButtons.None));

        // Holding through the threshold fires exactly once.
        Assert.Empty(Step(engine, 2.000, ControllerButtons.View));
        Assert.Empty(Step(engine, 2.399, ControllerButtons.View));
        ControllerEngineOutput fired = Assert.Single(Step(engine, 2.400, ControllerButtons.View));
        Assert.Equal(new ActionEvent(HotkeyActionKind.ToggleConversation, 2.400), fired.Action);
        Assert.Empty(Step(engine, 2.600, ControllerButtons.View));
        Assert.Empty(Step(engine, 2.800, ControllerButtons.View));

        // Releasing re-arms the long-press timer.
        Assert.Empty(Step(engine, 2.900, ControllerButtons.None));
        Assert.Empty(Step(engine, 3.000, ControllerButtons.View));
        Assert.Single(Step(engine, 3.400, ControllerButtons.View));
    }

    [Fact]
    public void Long_press_voice_uses_force_tap_even_when_voice_trigger_is_hold()
    {
        var cfg = new ControllerHotkeysConfig
        {
            ActivationMode = "long_press",
            HoldThresholdMs = 250,
            VoiceTriggerMode = "hold",
            PttVision = "VIEW+DPAD_RIGHT",
        };
        var engine = new ControllerHotkeyEngine(cfg);
        Connect(engine);
        ControllerButtons chord = ControllerButtons.View | ControllerButtons.DpadRight;

        Assert.Empty(Step(engine, 1.000, chord));
        Assert.Empty(Step(engine, 1.249, chord));
        ControllerEngineOutput press = Assert.Single(Step(engine, 1.250, chord));
        Assert.Equal(new PttEvent(PttMode.Vision, PttAction.Press, 1.250, ForceTapMode: true), press.Ptt);
        Assert.Empty(Step(engine, 1.500, ControllerButtons.None));

        // Tap semantics never latch a hold, so disconnect stays silent.
        Assert.Empty(Step(engine, 1.600, chord));
        Assert.Single(Step(engine, 1.850, chord));
        Assert.Empty(Step(engine, 1.900, ControllerButtons.None, connected: false));
    }

    [Fact]
    public void Chord_yield_prevents_single_button_from_firing_after_chord_release()
    {
        var cfg = new ControllerHotkeysConfig
        {
            Conversation = "VIEW",
            StopSpeaking = "VIEW+DPAD_UP",
        };
        var engine = new ControllerHotkeyEngine(cfg);
        Connect(engine);
        ControllerButtons chord = ControllerButtons.View | ControllerButtons.DpadUp;

        Assert.Empty(Step(engine, 1.000, chord));
        Assert.Empty(Step(engine, 1.020, chord));
        ControllerEngineOutput fired = Assert.Single(Step(engine, 1.040, chord));
        Assert.Equal(new ActionEvent(HotkeyActionKind.StopSpeaking, 1.040), fired.Action);

        // Releasing DPAD_UP leaves VIEW held: the single binding stays yielded.
        Assert.Empty(Step(engine, 1.100, ControllerButtons.View));
        Assert.Empty(Step(engine, 1.200, ControllerButtons.View));
        Assert.Empty(Step(engine, 1.300, ControllerButtons.View));

        // Full release re-arms the single binding.
        Assert.Empty(Step(engine, 1.400, ControllerButtons.None));
        Assert.Empty(Step(engine, 2.000, ControllerButtons.View));
        ControllerEngineOutput single = Assert.Single(Step(engine, 2.040, ControllerButtons.View));
        Assert.Equal(new ActionEvent(HotkeyActionKind.ToggleConversation, 2.040), single.Action);
    }

    [Fact]
    public void Reconnect_with_button_already_held_does_not_misfire()
    {
        var cfg = new ControllerHotkeysConfig
        {
            Conversation = "VIEW",
            StopSpeaking = "VIEW+DPAD_UP",
        };
        var engine = new ControllerHotkeyEngine(cfg);
        Connect(engine, 0.0);
        Assert.Empty(Step(engine, 0.100, ControllerButtons.None, connected: false));

        ControllerButtons held = ControllerButtons.View | ControllerButtons.DpadUp;
        Assert.Empty(Step(engine, 0.200, held));
        Assert.Empty(Step(engine, 0.500, held));
        Assert.Empty(Step(engine, 1.000, held));

        Assert.Empty(Step(engine, 1.100, ControllerButtons.None));
        Assert.Empty(Step(engine, 2.000, held));
        ControllerEngineOutput fired = Assert.Single(Step(engine, 2.040, held));
        Assert.Equal(new ActionEvent(HotkeyActionKind.StopSpeaking, 2.040), fired.Action);
    }

    [Fact]
    public void First_connected_frame_with_buttons_held_does_not_misfire()
    {
        var cfg = new ControllerHotkeysConfig { Conversation = "VIEW" };
        var engine = new ControllerHotkeyEngine(cfg);

        Assert.Empty(Step(engine, 0.000, ControllerButtons.View));
        Assert.Empty(Step(engine, 0.500, ControllerButtons.View));
        Assert.True(engine.CurrentStatus.HasConnectedController);

        Assert.Empty(Step(engine, 0.600, ControllerButtons.None));
        Assert.Empty(Step(engine, 1.000, ControllerButtons.View));
        ControllerEngineOutput fired = Assert.Single(Step(engine, 1.040, ControllerButtons.View));
        Assert.Equal(new ActionEvent(HotkeyActionKind.ToggleConversation, 1.040), fired.Action);
    }

    [Fact]
    public void Cross_device_buttons_do_not_combine_into_a_chord()
    {
        var cfg = new ControllerHotkeysConfig { Conversation = "VIEW+DPAD_UP" };
        var engine = new ControllerHotkeyEngine(cfg);

        GamepadSlotSnapshot aNone = Snap(ControllerButtons.None, true, DeviceA, 0, "Xbox Controller (Slot 1)");
        GamepadSlotSnapshot bNone = Snap(ControllerButtons.None, true, DeviceB, 1, "Xbox Controller (Slot 2)");
        Assert.Empty(engine.Step([aNone, bNone], 0.0));

        GamepadSlotSnapshot aView = Snap(ControllerButtons.View, true, DeviceA, 0, "Xbox Controller (Slot 1)");
        GamepadSlotSnapshot bUp = Snap(ControllerButtons.DpadUp, true, DeviceB, 1, "Xbox Controller (Slot 2)");
        Assert.Empty(engine.Step([aView, bUp], 1.000));
        Assert.Empty(engine.Step([aView, bUp], 1.100));
        Assert.Empty(engine.Step([aView, bUp], 2.000));

        GamepadSlotSnapshot aChord = Snap(
            ControllerButtons.View | ControllerButtons.DpadUp, true, DeviceA, 0, "Xbox Controller (Slot 1)");
        Assert.Empty(engine.Step([aChord, bUp], 2.100));
        ControllerEngineOutput fired = Assert.Single(engine.Step([aChord, bUp], 2.140));
        Assert.Equal(new ActionEvent(HotkeyActionKind.ToggleConversation, 2.140), fired.Action);
    }

    [Fact]
    public void Slot_mode_ignores_snapshots_from_other_slots()
    {
        var cfg = new ControllerHotkeysConfig
        {
            DeviceMode = "slot",
            DeviceSlot = 1,
            Conversation = "VIEW",
        };
        var engine = new ControllerHotkeyEngine(cfg);

        GamepadSlotSnapshot slot0 = Snap(ControllerButtons.View, true, DeviceA, 0, "Xbox Controller (Slot 1)");
        Assert.Empty(engine.Step([slot0], 0.0));
        Assert.Empty(engine.Step([slot0], 0.5));
        Assert.Empty(engine.Step([slot0], 1.0));
        Assert.False(engine.CurrentStatus.HasConnectedController);
        Assert.Null(engine.CurrentStatus.ActiveDeviceId);
        Assert.Equal("No controller detected", engine.CurrentStatus.ActiveDeviceLabel);
        Assert.Empty(engine.CurrentStatus.Devices);

        GamepadSlotSnapshot slot1None = Snap(ControllerButtons.None, true, DeviceB, 1, "Xbox Controller (Slot 2)");
        Assert.Empty(engine.Step([slot0, slot1None], 2.0));
        Assert.True(engine.CurrentStatus.HasConnectedController);
        Assert.Equal(DeviceB, engine.CurrentStatus.ActiveDeviceId);
        Assert.Equal("Xbox Controller (Slot 2)", engine.CurrentStatus.ActiveDeviceLabel);
        Assert.Single(engine.CurrentStatus.Devices);

        GamepadSlotSnapshot slot1View = Snap(ControllerButtons.View, true, DeviceB, 1, "Xbox Controller (Slot 2)");
        Assert.Empty(engine.Step([slot0, slot1View], 2.100));
        ControllerEngineOutput fired = Assert.Single(engine.Step([slot0, slot1View], 2.140));
        Assert.Equal(new ActionEvent(HotkeyActionKind.ToggleConversation, 2.140), fired.Action);
        Assert.Equal(DeviceB, engine.CurrentStatus.ActiveDeviceId);
    }

    [Fact]
    public void Suppress_dispatch_drops_events_but_still_updates_status()
    {
        var cfg = new ControllerHotkeysConfig { Conversation = "VIEW" };
        var engine = new ControllerHotkeyEngine(cfg);

        Assert.Empty(engine.Step([Snap(ControllerButtons.None)], 0.0, suppressDispatch: true));
        Assert.True(engine.CurrentStatus.HasConnectedController);
        Assert.Equal(DeviceA, engine.CurrentStatus.ActiveDeviceId);
        Assert.Equal("Xbox Controller (Slot 1)", engine.CurrentStatus.ActiveDeviceLabel);

        Assert.Empty(engine.Step([Snap(ControllerButtons.View)], 1.0, suppressDispatch: true));
        Assert.Empty(engine.Step([Snap(ControllerButtons.View)], 1.1, suppressDispatch: true));
        Assert.Equal(DeviceA, engine.CurrentStatus.ActiveDeviceId);

        // Releasing while suppressed leaves nothing armed.
        Assert.Empty(engine.Step([Snap(ControllerButtons.None)], 1.2, suppressDispatch: true));

        // Lifting suppression mid-hold does not emit a surprise trigger either.
        Assert.Empty(engine.Step([Snap(ControllerButtons.View)], 2.0, suppressDispatch: true));
        Assert.Empty(engine.Step([Snap(ControllerButtons.View)], 2.1));
        Assert.Empty(engine.Step([Snap(ControllerButtons.View)], 2.2));
        Assert.Empty(engine.Step([Snap(ControllerButtons.None)], 2.3));

        Assert.Empty(engine.Step([Snap(ControllerButtons.View)], 3.0));
        ControllerEngineOutput fired = Assert.Single(engine.Step([Snap(ControllerButtons.View)], 3.04));
        Assert.Equal(new ActionEvent(HotkeyActionKind.ToggleConversation, 3.04), fired.Action);
    }

    [Fact]
    public void Reload_validates_releases_active_hold_and_seeds_held_buttons()
    {
        var cfg = new ControllerHotkeysConfig
        {
            VoiceTriggerMode = "hold",
            PttVision = "VIEW+DPAD_RIGHT",
        };
        var engine = new ControllerHotkeyEngine(cfg);
        Connect(engine);
        ControllerButtons chord = ControllerButtons.View | ControllerButtons.DpadRight;

        Assert.Empty(Step(engine, 1.000, chord));
        ControllerEngineOutput press = Assert.Single(Step(engine, 1.040, chord));
        Assert.Equal(new PttEvent(PttMode.Vision, PttAction.Press, 1.040, ForceTapMode: false), press.Ptt);

        var invalid = cfg.Clone();
        invalid.DeviceMode = "bogus";
        invalid.PttClipboard = "VIEW+NOT_A_BUTTON";
        ArgumentException ex = Assert.Throws<ArgumentException>(() => engine.Reload(invalid));
        Assert.Contains("device_mode", ex.Message, StringComparison.Ordinal);
        Assert.Contains("ptt_clipboard", ex.Message, StringComparison.Ordinal);
        Assert.Equal("VIEW+DPAD_RIGHT", engine.Config.PttVision);

        var reloaded = new ControllerHotkeysConfig
        {
            Enabled = true,
            VoiceTriggerMode = "hold",
            PttVision = "VIEW+DPAD_RIGHT",
            ToggleMute = "VIEW+DPAD_LEFT",
        };
        IReadOnlyList<ControllerEngineOutput> releases = engine.Reload(reloaded);
        ControllerEngineOutput release = Assert.Single(releases);
        Assert.Equal(new PttEvent(PttMode.Vision, PttAction.Release, 1.040, ForceTapMode: false), release.Ptt);
        Assert.True(engine.CurrentStatus.Enabled);
        Assert.False(engine.CurrentStatus.HasConnectedController);

        // Buttons held across the reload are seeded and do not misfire.
        Assert.Empty(Step(engine, 1.100, chord));
        Assert.Empty(Step(engine, 1.200, chord));
        Assert.Empty(Step(engine, 1.300, chord));
        Assert.Empty(Step(engine, 1.400, ControllerButtons.None));

        Assert.Empty(Step(engine, 2.000, chord));
        ControllerEngineOutput second = Assert.Single(Step(engine, 2.040, chord));
        Assert.Equal(new PttEvent(PttMode.Vision, PttAction.Press, 2.040, ForceTapMode: false), second.Ptt);
    }

    [Fact]
    public void Status_tracks_most_recently_active_device_and_falls_back_cleanly()
    {
        var cfg = new ControllerHotkeysConfig { Enabled = true, Conversation = "B" };
        var engine = new ControllerHotkeyEngine(cfg);
        GamepadSlotSnapshot aNone = Snap(ControllerButtons.None, true, DeviceA, 0, "Xbox Controller (Slot 1)", "xbox");
        GamepadSlotSnapshot bNone = Snap(ControllerButtons.None, true, DeviceB, 1, "DualSense (Slot 2)", "playstation");
        Assert.Empty(engine.Step([aNone, bNone], 0.0));

        ControllerStatusSnapshot initial = engine.CurrentStatus;
        Assert.True(initial.Enabled);
        Assert.True(initial.HasConnectedController);
        Assert.Equal(DeviceA, initial.ActiveDeviceId);
        Assert.Equal("Xbox Controller (Slot 1)", initial.ActiveDeviceLabel);
        Assert.Equal("xbox", initial.ActiveFamily);
        Assert.Equal(2, initial.Devices.Count);

        GamepadSlotSnapshot aView = Snap(ControllerButtons.View, true, DeviceA, 0, "Xbox Controller (Slot 1)", "xbox");
        GamepadSlotSnapshot bA = Snap(ControllerButtons.A, true, DeviceB, 1, "DualSense (Slot 2)", "playstation");
        Assert.Empty(engine.Step([aView, bA], 0.5));
        ControllerStatusSnapshot afterPress = engine.CurrentStatus;
        Assert.Equal(DeviceB, afterPress.ActiveDeviceId);
        Assert.Equal("DualSense (Slot 2)", afterPress.ActiveDeviceLabel);
        Assert.Equal("playstation", afterPress.ActiveFamily);

        Assert.Empty(engine.Step([aView, bNone], 0.6));
        Assert.Equal(DeviceB, engine.CurrentStatus.ActiveDeviceId);

        Assert.Empty(engine.Step([aView, Snap(ControllerButtons.None, false, DeviceB, 1, "DualSense (Slot 2)", "playstation")], 0.7));
        Assert.Equal(DeviceA, engine.CurrentStatus.ActiveDeviceId);
        Assert.Equal("Xbox Controller (Slot 1)", engine.CurrentStatus.ActiveDeviceLabel);

        Assert.Empty(engine.Step(
            [
                Snap(ControllerButtons.None, false, DeviceA, 0, "Xbox Controller (Slot 1)", "xbox"),
                Snap(ControllerButtons.None, false, DeviceB, 1, "DualSense (Slot 2)", "playstation"),
            ],
            0.8));
        ControllerStatusSnapshot final = engine.CurrentStatus;
        Assert.False(final.HasConnectedController);
        Assert.Null(final.ActiveDeviceId);
        Assert.Equal("No controller detected", final.ActiveDeviceLabel);
        Assert.Equal(string.Empty, final.ActiveFamily);
    }

    [Fact]
    public void Invalid_config_throws_before_the_engine_starts()
    {
        var cfg = new ControllerHotkeysConfig { PttVision = "VIEW+BOGUS" };
        ArgumentException ex = Assert.Throws<ArgumentException>(() => new ControllerHotkeyEngine(cfg));
        Assert.Contains("ptt_vision", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Action_bindings_map_to_expected_hotkey_action_kinds()
    {
        var cfg = new ControllerHotkeysConfig
        {
            Conversation = "VIEW+DPAD_UP",
            StopSpeaking = "VIEW+DPAD_DOWN",
            ToggleMute = "VIEW+DPAD_LEFT",
            SnapVision = "TOUCHPAD",
        };

        var cases = new (string Chord, HotkeyActionKind Expected)[]
        {
            ("VIEW+DPAD_UP", HotkeyActionKind.ToggleConversation),
            ("VIEW+DPAD_DOWN", HotkeyActionKind.StopSpeaking),
            ("VIEW+DPAD_LEFT", HotkeyActionKind.ToggleMute),
            ("TOUCHPAD", HotkeyActionKind.SnapVision),
        };

        foreach ((string chordText, HotkeyActionKind expected) in cases)
        {
            Assert.True(ControllerChordParser.TryParse(chordText, out ControllerButtons chord, out _));
            var engine = new ControllerHotkeyEngine(cfg);
            Connect(engine);
            Assert.Empty(Step(engine, 1.0, chord));
            ControllerEngineOutput fired = Assert.Single(Step(engine, 1.04, chord));
            Assert.Equal(new ActionEvent(expected, 1.04), fired.Action);
        }
    }

    private static GamepadSlotSnapshot Snap(
        ControllerButtons buttons,
        bool connected = true,
        string deviceId = DeviceA,
        int slotIndex = 0,
        string displayName = "Xbox Controller (Slot 1)",
        string family = "xbox",
        uint packetNumber = 1) =>
        new(deviceId, slotIndex, displayName, family, connected, packetNumber, buttons);

    private static IReadOnlyList<ControllerEngineOutput> Step(
        ControllerHotkeyEngine engine,
        double monotonicSeconds,
        ControllerButtons buttons,
        bool connected = true,
        bool suppressDispatch = false,
        string deviceId = DeviceA,
        int slotIndex = 0) =>
        engine.Step([Snap(buttons, connected, deviceId, slotIndex)], monotonicSeconds, suppressDispatch);

    private static void Connect(ControllerHotkeyEngine engine, double monotonicSeconds = 0.0)
    {
        Assert.Empty(engine.Step([Snap(ControllerButtons.None)], monotonicSeconds));
    }
}

public sealed class ControllerChimeSynthTests
{
    [Fact]
    public void Controller_chime_kinds_map_to_distinct_cue_names()
    {
        Assert.Equal("controller_ack", ChimeKind.ControllerAck.ToCueName());
        Assert.Equal("mute_on", ChimeKind.MuteOn.ToCueName());
        Assert.Equal("mute_off", ChimeKind.MuteOff.ToCueName());
        Assert.True(ChimeSynth.HasCue("controller_ack"));
        Assert.True(ChimeSynth.HasCue("mute_on"));
        Assert.True(ChimeSynth.HasCue("mute_off"));
    }

    [Fact]
    public void Controller_chimes_generate_non_empty_bounded_pcm()
    {
        var expectedLengths = new Dictionary<ChimeKind, int>
        {
            [ChimeKind.ControllerAck] = 600,
            [ChimeKind.MuteOn] = 1320,
            [ChimeKind.MuteOff] = 1320,
        };

        foreach ((ChimeKind kind, int length) in expectedLengths)
        {
            float[] pcm = ChimeSynth.Synthesize(kind, 0.3);
            Assert.Equal(length, pcm.Length);
            Assert.True(pcm.Max(Math.Abs) > 0.01f, kind.ToString());
            Assert.True(pcm.Max(Math.Abs) <= 0.3f + 1e-6f, kind.ToString());
            Assert.All(pcm, sample => Assert.True(float.IsFinite(sample), kind.ToString()));
            Assert.Equal(0.0f, pcm[0]);
            Assert.Equal(0.0f, pcm[^1]);

            float[] byCue = ChimeSynth.SynthesizeCue(kind.ToCueName(), 0.3);
            Assert.Equal(pcm, byCue);
        }
    }

    [Fact]
    public void Controller_chime_waveforms_match_specified_frequencies_and_durations()
    {
        float[] ack = ChimeSynth.TonePcm(580.0f, 25.0f, ChimeSynth.SampleRate, 0.25);
        Assert.Equal(ack, ChimeSynth.Synthesize(ChimeKind.ControllerAck, 0.25));

        float[] muteOnExpected = [.. ChimeSynth.TonePcm(520.0f, 25.0f, ChimeSynth.SampleRate, 0.25),
            .. ChimeSynth.TonePcm(360.0f, 30.0f, ChimeSynth.SampleRate, 0.25)];
        Assert.Equal(muteOnExpected, ChimeSynth.Synthesize(ChimeKind.MuteOn, 0.25));

        float[] muteOffExpected = [.. ChimeSynth.TonePcm(360.0f, 25.0f, ChimeSynth.SampleRate, 0.25),
            .. ChimeSynth.TonePcm(520.0f, 30.0f, ChimeSynth.SampleRate, 0.25)];
        Assert.Equal(muteOffExpected, ChimeSynth.Synthesize(ChimeKind.MuteOff, 0.25));
    }
}
