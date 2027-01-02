using Backseat.Core.Memory;
using Xunit;

namespace Backseat.Core.Tests.Memory;

public sealed class SoulStyleCodecTests
{
    private const char EmDash = '\u2014';
    private const string CurrentWhoIAmSentence =
        "I am Backseat, a sharp gaming coach sitting next to the player on a second monitor.";
    private const string LegacyWhoIAmSentence =
        "I am Backseat, a calm, enthusiastic, sharp gaming coach sitting next to the player on a second monitor.";
    private const string LegacyReplyLengthBullet =
        "- Lead with the direct answer in 1 to 3 short spoken sentences (under 55 words unless asked for detail).";
    private const string LegacySpoilerGuardBullet =
        "- Respect the player's spoiler preference saved in memory; default to light hints without major story or boss spoilers.";
    private const string ToneCalmBullet =
        "- Tone: Calm & direct (steady, clear, and straight to the point).";
    private const string ToneHypeBullet =
        "- Tone: Hype & friendly (upbeat, encouraging, and energetic without filler).";
    private const string ToneDryBullet =
        "- Tone: Dry & tactical (crisp, analytical, no-nonsense callouts).";
    private const string LengthShortBullet =
        "- Reply length: Short voice (lead with the direct answer in 1 to 3 short spoken sentences, under 55 words unless asked for detail).";
    private const string LengthBalancedBullet =
        "- Reply length: Balanced (lead with the direct answer, then add brief context in 3 to 5 sentences when helpful).";
    private const string LengthDetailedBullet =
        "- Reply length: Detailed (give thorough step-by-step reasoning, tradeoffs, and specifics while staying clear for speech).";
    private const string SpoilerNoBullet =
        "- Spoiler guard: No spoilers (never reveal upcoming story, quests, zones, or boss mechanics unless explicitly asked).";
    private const string SpoilerLightBullet =
        "- Spoiler guard: Light hints (give gentle nudges without spoiling major story beats or boss surprises).";
    private const string SpoilerFullBullet =
        "- Spoiler guard: Full info (share complete mechanic, quest, boss, and progression details freely).";

    private static SoulStyleState DefaultState() => new(
        SoulTone.CalmDirect,
        SoulReplyLength.ShortVoice,
        SoulSpoilerGuard.LightHints,
        Array.Empty<string>(),
        "");

    private static SoulStyleState State(
        SoulTone tone = SoulTone.CalmDirect,
        SoulReplyLength length = SoulReplyLength.ShortVoice,
        SoulSpoilerGuard guard = SoulSpoilerGuard.LightHints,
        IReadOnlyList<string>? focus = null,
        string custom = "") =>
        new(tone, length, guard, focus ?? Array.Empty<string>(), custom);

    private static string CombinedTemplate()
    {
        return SoulStyleCodec.Apply(
            SoulStore.LoadDefaultTemplate(),
            DefaultState(),
            writeImplicitDefaultSpoiler: true);
    }

    private static string BuildLegacyTemplate()
    {
        string template = CombinedTemplate();
        return template
            .Replace(CurrentWhoIAmSentence, LegacyWhoIAmSentence, StringComparison.Ordinal)
            .Replace(ToneCalmBullet + "\n", "", StringComparison.Ordinal)
            .Replace(LengthShortBullet + "\n", LegacyReplyLengthBullet + "\n", StringComparison.Ordinal)
            .Replace(SpoilerLightBullet + "\n", LegacySpoilerGuardBullet + "\n", StringComparison.Ordinal);
    }

    private static string BuildLegacyTemplateWithCustomProse()
    {
        string legacy = BuildLegacyTemplate();
        return legacy
            .Replace(
                "I adapt to each game profile and each player's real experience across games.",
                "I adapt to each game profile and each player's real experience across games.\nMy own note: keep this custom Who I Am line.",
                StringComparison.Ordinal)
            .Replace(
                "- Keep advice grounded in what the player shared; explain briefly when helpful.",
                "- Keep advice grounded in what the player shared; explain briefly when helpful.\n- Custom voice bullet: keep me verbatim.",
                StringComparison.Ordinal)
            .Replace(
                "- Follow the active build guide when present; suggest upgrades without rewriting the plan unless asked.",
                "- Follow the active build guide when present; suggest upgrades without rewriting the plan unless asked.\n- Custom spoiler bullet: keep me verbatim.",
                StringComparison.Ordinal);
    }

    private static string ExtractSection(string markdown, string title)
    {
        string[] lines = markdown.Split('\n');
        int start = Array.FindIndex(
            lines,
            line => string.Equals(line, "## " + title, StringComparison.Ordinal));
        Assert.True(start >= 0, $"Section '## {title}' was not found.");
        int end = lines.Length;
        for (int i = start + 1; i < lines.Length; i++)
        {
            if (lines[i].StartsWith("## ", StringComparison.Ordinal))
            {
                end = i;
                break;
            }
        }

        return string.Join("\n", lines[start..end]);
    }

    [Fact]
    public void Known_focus_areas_expose_canonical_labels()
    {
        Assert.Equal(
            new[] { "Builds & Gear", "Boss Mechanics", "Economy & Crafting", "Story & Quests" },
            SoulStyleCodec.KnownFocusAreas);
    }

    [Fact]
    public void Default_template_parses_to_sensible_defaults_without_custom_states()
    {
        string template = SoulStore.LoadDefaultTemplate();

        SoulStyleState state = SoulStyleCodec.Parse(template);

        Assert.Equal(SoulTone.CalmDirect, state.Tone);
        Assert.Equal(SoulReplyLength.ShortVoice, state.ReplyLength);
        Assert.Equal(SoulSpoilerGuard.LightHints, state.SpoilerGuard);
        Assert.Empty(state.FocusAreas);
        Assert.Equal("", state.CustomInstructions);
        Assert.NotEqual(SoulTone.Custom, state.Tone);
        Assert.NotEqual(SoulReplyLength.Custom, state.ReplyLength);
        Assert.NotEqual(SoulSpoilerGuard.Custom, state.SpoilerGuard);
    }

    [Fact]
    public void Default_template_has_canonical_bullets_and_zero_legacy_conflicting_boilerplate()
    {
        string template = SoulStore.LoadDefaultTemplate();
        string voice = ExtractSection(template, "Voice & Pacing");
        string spoilers = ExtractSection(template, "Spoilers & Coaching Style");

        Assert.DoesNotContain("calm, enthusiastic", template, StringComparison.Ordinal);
        Assert.DoesNotContain(LegacyWhoIAmSentence, template, StringComparison.Ordinal);
        Assert.DoesNotContain(LegacyReplyLengthBullet, template, StringComparison.Ordinal);
        Assert.DoesNotContain(LegacySpoilerGuardBullet, template, StringComparison.Ordinal);
        Assert.DoesNotContain("default to light hints", template, StringComparison.Ordinal);
        Assert.Contains(CurrentWhoIAmSentence, ExtractSection(template, "Who I Am"), StringComparison.Ordinal);
        Assert.Contains(ToneCalmBullet, voice, StringComparison.Ordinal);
        Assert.Contains(LengthShortBullet, voice, StringComparison.Ordinal);
        Assert.DoesNotContain(SpoilerLightBullet, template, StringComparison.Ordinal);
        Assert.DoesNotContain("- Spoiler guard:", template, StringComparison.Ordinal);
        Assert.DoesNotContain("- Coaching focus:", template, StringComparison.Ordinal);
        Assert.DoesNotContain("## Custom Instructions", template, StringComparison.Ordinal);
        Assert.Contains(
            "Spoiler guard, coaching focus, and custom instructions are configured per game",
            spoilers,
            StringComparison.Ordinal);
        Assert.Contains("- No markdown, bullet lists, tables, asterisks, URLs, em dashes, or filler preamble in spoken replies.", voice, StringComparison.Ordinal);
        Assert.Contains("- Pronounce stats cleanly for speech (say \"around 420 physical DPS\", not \"~420 pDPS\").", voice, StringComparison.Ordinal);
        Assert.Contains("- Never talk down to the player or assume rigid Beginner/Intermediate/Veteran labels.", spoilers, StringComparison.Ordinal);
        Assert.Contains("- Follow the active build guide when present; suggest upgrades without rewriting the plan unless asked.", spoilers, StringComparison.Ordinal);
        Assert.DoesNotContain(EmDash, template);
    }

    [Fact]
    public void Parse_reads_legacy_stock_template_as_defaults()
    {
        string legacy = BuildLegacyTemplate();

        SoulStyleState state = SoulStyleCodec.Parse(legacy);

        Assert.Equal(SoulTone.CalmDirect, state.Tone);
        Assert.Equal(SoulReplyLength.ShortVoice, state.ReplyLength);
        Assert.Equal(SoulSpoilerGuard.LightHints, state.SpoilerGuard);
        Assert.Empty(state.FocusAreas);
        Assert.Equal("", state.CustomInstructions);
    }

    [Fact]
    public void Apply_legacy_template_removes_conflicts_and_rewrites_who_i_am_without_touching_custom_prose()
    {
        string legacy = BuildLegacyTemplateWithCustomProse();
        Assert.Contains(LegacyWhoIAmSentence, legacy, StringComparison.Ordinal);
        Assert.Contains(LegacyReplyLengthBullet, legacy, StringComparison.Ordinal);
        Assert.Contains(LegacySpoilerGuardBullet, legacy, StringComparison.Ordinal);

        SoulStyleState state = State(
            tone: SoulTone.HypeFriendly,
            length: SoulReplyLength.Balanced,
            guard: SoulSpoilerGuard.NoSpoilers);
        string applied = SoulStyleCodec.Apply(legacy, state);

        Assert.DoesNotContain("calm, enthusiastic", applied, StringComparison.Ordinal);
        Assert.DoesNotContain(LegacyWhoIAmSentence, applied, StringComparison.Ordinal);
        Assert.DoesNotContain(LegacyReplyLengthBullet, applied, StringComparison.Ordinal);
        Assert.DoesNotContain(LegacySpoilerGuardBullet, applied, StringComparison.Ordinal);
        Assert.DoesNotContain("default to light hints", applied, StringComparison.Ordinal);
        Assert.Contains(CurrentWhoIAmSentence, ExtractSection(applied, "Who I Am"), StringComparison.Ordinal);
        Assert.Contains("My own note: keep this custom Who I Am line.", ExtractSection(applied, "Who I Am"), StringComparison.Ordinal);
        Assert.Contains(ToneHypeBullet, ExtractSection(applied, "Voice & Pacing"), StringComparison.Ordinal);
        Assert.Contains(LengthBalancedBullet, ExtractSection(applied, "Voice & Pacing"), StringComparison.Ordinal);
        Assert.Contains("- Custom voice bullet: keep me verbatim.", ExtractSection(applied, "Voice & Pacing"), StringComparison.Ordinal);
        Assert.Contains("- No markdown, bullet lists, tables, asterisks, URLs, em dashes, or filler preamble in spoken replies.", applied, StringComparison.Ordinal);
        Assert.Contains(SpoilerNoBullet, ExtractSection(applied, "Spoilers & Coaching Style"), StringComparison.Ordinal);
        Assert.Contains("- Custom spoiler bullet: keep me verbatim.", ExtractSection(applied, "Spoilers & Coaching Style"), StringComparison.Ordinal);
        Assert.Contains("- Follow the active build guide when present; suggest upgrades without rewriting the plan unless asked.", applied, StringComparison.Ordinal);
        Assert.DoesNotContain(EmDash, applied);

        SoulStyleState parsed = SoulStyleCodec.Parse(applied);
        Assert.Equal(SoulTone.HypeFriendly, parsed.Tone);
        Assert.Equal(SoulReplyLength.Balanced, parsed.ReplyLength);
        Assert.Equal(SoulSpoilerGuard.NoSpoilers, parsed.SpoilerGuard);
        Assert.Empty(parsed.FocusAreas);
        Assert.Equal("", parsed.CustomInstructions);
        Assert.Equal(applied, SoulStyleCodec.Apply(applied, state));
    }

    [Fact]
    public void Apply_dry_tactical_detailed_full_info_eliminates_all_legacy_phrases()
    {
        string applied = SoulStyleCodec.Apply(
            BuildLegacyTemplate(),
            State(
                tone: SoulTone.DryTactical,
                length: SoulReplyLength.Detailed,
                guard: SoulSpoilerGuard.FullInfo));

        Assert.DoesNotContain("calm, enthusiastic", applied, StringComparison.Ordinal);
        Assert.DoesNotContain("under 55 words", applied, StringComparison.Ordinal);
        Assert.DoesNotContain("default to light hints", applied, StringComparison.Ordinal);
        Assert.Contains(ToneDryBullet, applied, StringComparison.Ordinal);
        Assert.Contains(LengthDetailedBullet, applied, StringComparison.Ordinal);
        Assert.Contains(SpoilerFullBullet, applied, StringComparison.Ordinal);
        Assert.DoesNotContain(EmDash, applied);

        SoulStyleState parsed = SoulStyleCodec.Parse(applied);
        Assert.Equal(SoulTone.DryTactical, parsed.Tone);
        Assert.Equal(SoulReplyLength.Detailed, parsed.ReplyLength);
        Assert.Equal(SoulSpoilerGuard.FullInfo, parsed.SpoilerGuard);
    }

    [Fact]
    public void Apply_legacy_cleanup_leaves_custom_dimensions_untouched()
    {
        string legacy = BuildLegacyTemplate();
        string editedTone = legacy.Replace(
            "## Voice & Pacing\n",
            "## Voice & Pacing\n- Tone: Poetic bard\n",
            StringComparison.Ordinal);

        SoulStyleState parsed = SoulStyleCodec.Parse(editedTone);
        Assert.Equal(SoulTone.Custom, parsed.Tone);
        Assert.Equal(SoulReplyLength.ShortVoice, parsed.ReplyLength);
        Assert.Equal(SoulSpoilerGuard.LightHints, parsed.SpoilerGuard);

        string updated = SoulStyleCodec.Apply(editedTone, parsed);

        Assert.Contains("- Tone: Poetic bard", updated, StringComparison.Ordinal);
        Assert.Contains(LegacyWhoIAmSentence, updated, StringComparison.Ordinal);
        Assert.DoesNotContain(LegacyReplyLengthBullet, updated, StringComparison.Ordinal);
        Assert.Contains(LengthShortBullet, updated, StringComparison.Ordinal);
        Assert.DoesNotContain(LegacySpoilerGuardBullet, updated, StringComparison.Ordinal);
        Assert.Contains(SpoilerLightBullet, updated, StringComparison.Ordinal);

        SoulStyleState reparsed = SoulStyleCodec.Parse(updated);
        Assert.Equal(SoulTone.Custom, reparsed.Tone);
        Assert.Equal(SoulReplyLength.ShortVoice, reparsed.ReplyLength);
        Assert.Equal(SoulSpoilerGuard.LightHints, reparsed.SpoilerGuard);
    }

    [Fact]
    public void Parse_reads_legacy_short_markers_without_parenthetical_descriptions()
    {
        string markdown =
            "# Owner soul\n\n" +
            "## Voice & Pacing\n" +
            "- Tone: Hype & friendly\n" +
            "- Reply length: Balanced\n\n" +
            "## Spoilers & Coaching Style\n" +
            "- Spoiler guard: No spoilers\n";

        SoulStyleState parsed = SoulStyleCodec.Parse(markdown);

        Assert.Equal(SoulTone.HypeFriendly, parsed.Tone);
        Assert.Equal(SoulReplyLength.Balanced, parsed.ReplyLength);
        Assert.Equal(SoulSpoilerGuard.NoSpoilers, parsed.SpoilerGuard);
        Assert.Empty(parsed.FocusAreas);
        Assert.Equal("", parsed.CustomInstructions);
    }

    [Fact]
    public void Parse_reads_canonical_descriptive_markers()
    {
        string markdown =
            "# Owner soul\n\n" +
            "## Voice & Pacing\n" +
            ToneHypeBullet + "\n" +
            LengthBalancedBullet + "\n\n" +
            "## Spoilers & Coaching Style\n" +
            SpoilerNoBullet + "\n";

        SoulStyleState parsed = SoulStyleCodec.Parse(markdown);

        Assert.Equal(SoulTone.HypeFriendly, parsed.Tone);
        Assert.Equal(SoulReplyLength.Balanced, parsed.ReplyLength);
        Assert.Equal(SoulSpoilerGuard.NoSpoilers, parsed.SpoilerGuard);
    }

    [Fact]
    public void Format_summary_never_leaks_parenthetical_prompt_descriptions()
    {
        string summary = SoulStyleCodec.FormatSummary(State(
            tone: SoulTone.HypeFriendly,
            length: SoulReplyLength.Balanced,
            guard: SoulSpoilerGuard.NoSpoilers,
            focus: ["Boss Mechanics"]));

        Assert.Equal("Hype & friendly \u00B7 Balanced \u00B7 No spoilers \u00B7 Boss Mechanics", summary);
        Assert.DoesNotContain("(", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("upbeat", summary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("step-by-step", summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Default_template_is_returned_unchanged_when_applied_with_its_parsed_state()
    {
        string template = SoulStore.LoadDefaultTemplate();
        SoulStyleState parsed = SoulStyleCodec.Parse(template);

        string applied = SoulStyleCodec.Apply(template, parsed);

        Assert.Equal(template, applied);
        Assert.DoesNotContain(EmDash, applied);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\n\t\n")]
    public void Null_or_blank_markdown_parses_to_defaults(string? markdown)
    {
        SoulStyleState state = SoulStyleCodec.Parse(markdown);

        Assert.Equal(SoulTone.CalmDirect, state.Tone);
        Assert.Equal(SoulReplyLength.ShortVoice, state.ReplyLength);
        Assert.Equal(SoulSpoilerGuard.LightHints, state.SpoilerGuard);
        Assert.Empty(state.FocusAreas);
        Assert.Equal("", state.CustomInstructions);
    }

    [Fact]
    public void Apply_with_null_or_blank_markdown_starts_from_default_template()
    {
        string fromNull = SoulStyleCodec.Apply(null, State(tone: SoulTone.HypeFriendly));
        string fromBlank = SoulStyleCodec.Apply("   \n", State(tone: SoulTone.HypeFriendly));

        Assert.Contains("## Who I Am", fromNull, StringComparison.Ordinal);
        Assert.Equal(fromNull, fromBlank);
        Assert.Equal(SoulTone.HypeFriendly, SoulStyleCodec.Parse(fromNull).Tone);
        Assert.DoesNotContain(EmDash, fromNull);
    }

    [Theory]
    [InlineData(SoulTone.CalmDirect)]
    [InlineData(SoulTone.HypeFriendly)]
    [InlineData(SoulTone.DryTactical)]
    public void Tone_round_trips_through_apply_and_parse(SoulTone tone)
    {
        string template = SoulStore.LoadDefaultTemplate();
        string applied = SoulStyleCodec.Apply(template, State(tone: tone));

        SoulStyleState parsed = SoulStyleCodec.Parse(applied);

        Assert.Equal(tone, parsed.Tone);
        Assert.Equal(SoulReplyLength.ShortVoice, parsed.ReplyLength);
        Assert.Equal(SoulSpoilerGuard.LightHints, parsed.SpoilerGuard);
        Assert.DoesNotContain(EmDash, applied);
    }

    [Theory]
    [InlineData(SoulReplyLength.ShortVoice)]
    [InlineData(SoulReplyLength.Balanced)]
    [InlineData(SoulReplyLength.Detailed)]
    public void Reply_length_round_trips_through_apply_and_parse(SoulReplyLength length)
    {
        string template = SoulStore.LoadDefaultTemplate();
        string applied = SoulStyleCodec.Apply(template, State(length: length));

        SoulStyleState parsed = SoulStyleCodec.Parse(applied);

        Assert.Equal(length, parsed.ReplyLength);
        Assert.Equal(SoulTone.CalmDirect, parsed.Tone);
        Assert.Equal(SoulSpoilerGuard.LightHints, parsed.SpoilerGuard);
        Assert.DoesNotContain(EmDash, applied);
    }

    [Theory]
    [InlineData(SoulSpoilerGuard.NoSpoilers)]
    [InlineData(SoulSpoilerGuard.LightHints)]
    [InlineData(SoulSpoilerGuard.FullInfo)]
    public void Spoiler_guard_round_trips_through_apply_and_parse(SoulSpoilerGuard guard)
    {
        string template = SoulStore.LoadDefaultTemplate();
        string applied = SoulStyleCodec.Apply(template, State(guard: guard));

        SoulStyleState parsed = SoulStyleCodec.Parse(applied);

        Assert.Equal(guard, parsed.SpoilerGuard);
        Assert.Equal(SoulTone.CalmDirect, parsed.Tone);
        Assert.Equal(SoulReplyLength.ShortVoice, parsed.ReplyLength);
        Assert.DoesNotContain(EmDash, applied);
    }

    [Fact]
    public void Canonical_markers_are_written_inside_their_target_sections()
    {
        string template = SoulStore.LoadDefaultTemplate();
        string applied = SoulStyleCodec.Apply(
            template,
            State(
                tone: SoulTone.HypeFriendly,
                length: SoulReplyLength.Balanced,
                guard: SoulSpoilerGuard.NoSpoilers,
                focus: ["Builds & Gear", "Boss Mechanics"]));

        string voice = ExtractSection(applied, "Voice & Pacing");
        string spoilers = ExtractSection(applied, "Spoilers & Coaching Style");

        Assert.Contains(ToneHypeBullet, voice, StringComparison.Ordinal);
        Assert.Contains(LengthBalancedBullet, voice, StringComparison.Ordinal);
        Assert.Contains(SpoilerNoBullet, spoilers, StringComparison.Ordinal);
        Assert.Contains("- Coaching focus: Builds & Gear, Boss Mechanics", spoilers, StringComparison.Ordinal);
        Assert.DoesNotContain("- Tone:", ExtractSection(applied, "Who I Am"), StringComparison.Ordinal);
        Assert.DoesNotContain("- Spoiler guard:", ExtractSection(applied, "Honesty & Accuracy"), StringComparison.Ordinal);
    }

    [Fact]
    public void Focus_areas_round_trip_for_single_multi_and_ordered_selections()
    {
        string template = SoulStore.LoadDefaultTemplate();
        string[][] cases =
        [
            [],
            ["Builds & Gear"],
            ["Boss Mechanics", "Story & Quests"],
            ["Story & Quests", "Builds & Gear", "Economy & Crafting", "Boss Mechanics"],
        ];

        foreach (string[] focus in cases)
        {
            string applied = SoulStyleCodec.Apply(template, State(focus: focus));
            SoulStyleState parsed = SoulStyleCodec.Parse(applied);

            Assert.Equal(focus, parsed.FocusAreas.ToArray());
            Assert.DoesNotContain(EmDash, applied);
            Assert.Equal(applied, SoulStyleCodec.Apply(applied, State(focus: focus)));
        }
    }

    [Fact]
    public void Focus_areas_are_canonicalized_deduped_and_cleared_when_empty()
    {
        string template = SoulStore.LoadDefaultTemplate();

        string applied = SoulStyleCodec.Apply(
            template,
            State(focus: ["  boss mechanics  ", "Boss Mechanics", "builds & gear"]));
        SoulStyleState parsed = SoulStyleCodec.Parse(applied);

        Assert.Equal(new[] { "Boss Mechanics", "Builds & Gear" }, parsed.FocusAreas.ToArray());
        Assert.Contains("- Coaching focus: Boss Mechanics, Builds & Gear", applied, StringComparison.Ordinal);

        string cleared = SoulStyleCodec.Apply(applied, State());
        Assert.Equal(template, cleared);
        Assert.DoesNotContain("Coaching focus", cleared, StringComparison.Ordinal);
    }

    [Fact]
    public void Multiline_custom_instructions_round_trip_and_sit_before_never()
    {
        string template = SoulStore.LoadDefaultTemplate();
        string custom = "Keep advice short.\n\nNever mention the word build.\nAsk before giving story details.";

        string applied = SoulStyleCodec.Apply(template, State(custom: custom));

        Assert.Contains("## Custom Instructions", applied, StringComparison.Ordinal);
        int customIndex = applied.IndexOf("## Custom Instructions", StringComparison.Ordinal);
        int neverIndex = applied.IndexOf("## Never", StringComparison.Ordinal);
        Assert.True(customIndex > 0 && neverIndex > customIndex);
        Assert.Contains("Keep advice short.\n\nNever mention the word build.", applied, StringComparison.Ordinal);
        Assert.DoesNotContain(EmDash, applied);

        SoulStyleState parsed = SoulStyleCodec.Parse(applied);
        Assert.Equal(custom, parsed.CustomInstructions);
        Assert.Equal(applied, SoulStyleCodec.Apply(applied, State(custom: custom)));
    }

    [Fact]
    public void Clearing_custom_instructions_removes_empty_section_and_restores_template()
    {
        string template = SoulStore.LoadDefaultTemplate();
        string applied = SoulStyleCodec.Apply(template, State(custom: "Line one\nLine two"));
        Assert.Contains("## Custom Instructions", applied, StringComparison.Ordinal);

        string cleared = SoulStyleCodec.Apply(applied, State());

        Assert.DoesNotContain("## Custom Instructions", cleared, StringComparison.Ordinal);
        Assert.Equal(template, cleared);
    }

    [Fact]
    public void Clearing_custom_instructions_at_document_end_removes_section_cleanly()
    {
        string original = "# Owner soul";
        string applied = SoulStyleCodec.Apply(original, State(tone: SoulTone.HypeFriendly, custom: "Stay brief."));
        Assert.Contains("## Custom Instructions\nStay brief.", applied, StringComparison.Ordinal);

        string cleared = SoulStyleCodec.Apply(applied, State(tone: SoulTone.HypeFriendly));

        Assert.DoesNotContain("## Custom Instructions", cleared, StringComparison.Ordinal);
        Assert.StartsWith("# Owner soul", cleared, StringComparison.Ordinal);
        Assert.DoesNotContain(EmDash, cleared);
    }

    [Fact]
    public void Custom_instructions_are_created_at_document_end_when_never_section_is_absent()
    {
        string original = "# Owner soul\n";
        string applied = SoulStyleCodec.Apply(original, State(custom: "Stay brief."));

        Assert.Contains("## Custom Instructions\nStay brief.", applied, StringComparison.Ordinal);
        Assert.DoesNotContain("## Never", applied, StringComparison.Ordinal);
        Assert.True(applied.IndexOf("## Custom Instructions", StringComparison.Ordinal) > 0);

        SoulStyleState parsed = SoulStyleCodec.Parse(applied);
        Assert.Equal("Stay brief.", parsed.CustomInstructions);

        string cleared = SoulStyleCodec.Apply(applied, State());
        Assert.StartsWith(original, cleared, StringComparison.Ordinal);
        Assert.DoesNotContain("## Custom Instructions", cleared, StringComparison.Ordinal);
        Assert.DoesNotContain("## Never", cleared, StringComparison.Ordinal);
        Assert.Contains(ToneCalmBullet, cleared, StringComparison.Ordinal);
        Assert.Contains(LengthShortBullet, cleared, StringComparison.Ordinal);
        Assert.Contains(SpoilerLightBullet, cleared, StringComparison.Ordinal);
        Assert.Equal("", SoulStyleCodec.Parse(cleared).CustomInstructions);
    }

    [Fact]
    public void Em_dashes_in_custom_instructions_are_sanitized_on_emit()
    {
        string template = SoulStore.LoadDefaultTemplate();
        string custom = "Use short answers \u2014 always.";

        string applied = SoulStyleCodec.Apply(template, State(custom: custom));

        Assert.DoesNotContain(EmDash, applied);
        Assert.Equal("Use short answers - always.", SoulStyleCodec.Parse(applied).CustomInstructions);
    }

    [Fact]
    public void Untouched_sections_custom_sections_and_extra_bullets_survive_apply_verbatim()
    {
        string template = SoulStore.LoadDefaultTemplate();
        string extraSection =
            "## My Extra Section\n" +
            "- Keep this exact bullet: don't touch it.\n" +
            "- Second custom bullet with \"quotes\" and 100% symbols.\n\n";
        string extraVoiceBullet = "- Custom voice bullet: keep me verbatim.";
        string extraSpoilerBullet = "- Custom spoiler bullet: keep me verbatim.";

        string baseline = template.Replace(
            "## Never",
            extraSpoilerBullet + "\n\n## Never",
            StringComparison.Ordinal);
        baseline = baseline.Replace("## Never", extraSection + "## Never", StringComparison.Ordinal);
        baseline = baseline.Replace(
            "## Honesty & Accuracy",
            extraVoiceBullet + "\n\n## Honesty & Accuracy",
            StringComparison.Ordinal);

        string applied = SoulStyleCodec.Apply(
            baseline,
            State(
                tone: SoulTone.DryTactical,
                length: SoulReplyLength.Detailed,
                guard: SoulSpoilerGuard.FullInfo,
                focus: ["Boss Mechanics"],
                custom: "Custom line one.\nCustom line two."));

        string[] untouchedSections =
        [
            "Who I Am",
            "What I Receive",
            "What I Do Not Have",
            "Honesty & Accuracy",
            "Never",
            "My Extra Section",
        ];
        foreach (string title in untouchedSections)
        {
            Assert.Equal(ExtractSection(baseline, title), ExtractSection(applied, title));
        }

        Assert.Contains(extraVoiceBullet, ExtractSection(applied, "Voice & Pacing"), StringComparison.Ordinal);
        Assert.Contains(extraSpoilerBullet, ExtractSection(applied, "Spoilers & Coaching Style"), StringComparison.Ordinal);
        Assert.DoesNotContain(EmDash, applied);

        SoulStyleState parsed = SoulStyleCodec.Parse(applied);
        Assert.Equal(SoulTone.DryTactical, parsed.Tone);
        Assert.Equal(SoulReplyLength.Detailed, parsed.ReplyLength);
        Assert.Equal(SoulSpoilerGuard.FullInfo, parsed.SpoilerGuard);
        Assert.Equal(new[] { "Boss Mechanics" }, parsed.FocusAreas.ToArray());
        Assert.Equal("Custom line one.\nCustom line two.", parsed.CustomInstructions);
        Assert.Equal(applied, SoulStyleCodec.Apply(applied, parsed));
    }

    [Fact]
    public void Hand_edited_unrecognized_tone_line_parses_custom_and_is_preserved_when_apply_changes_spoiler()
    {
        string template = SoulStore.LoadDefaultTemplate();
        string seeded = SoulStyleCodec.Apply(template, State(tone: SoulTone.HypeFriendly));
        string editedLine = "- Tone: Like a dramatic movie trailer narrator";
        string edited = seeded.Replace("- Tone: Hype & friendly", editedLine, StringComparison.Ordinal);

        SoulStyleState parsed = SoulStyleCodec.Parse(edited);
        Assert.Equal(SoulTone.Custom, parsed.Tone);
        Assert.Equal(SoulReplyLength.ShortVoice, parsed.ReplyLength);
        Assert.Equal(SoulSpoilerGuard.LightHints, parsed.SpoilerGuard);

        string updated = SoulStyleCodec.Apply(
            edited,
            parsed with { SpoilerGuard = SoulSpoilerGuard.NoSpoilers });

        Assert.Contains(editedLine, updated, StringComparison.Ordinal);
        Assert.DoesNotContain("- Tone: Hype & friendly", updated, StringComparison.Ordinal);
        Assert.Contains("- Spoiler guard: No spoilers", updated, StringComparison.Ordinal);

        SoulStyleState reparsed = SoulStyleCodec.Parse(updated);
        Assert.Equal(SoulTone.Custom, reparsed.Tone);
        Assert.Equal(SoulReplyLength.ShortVoice, reparsed.ReplyLength);
        Assert.Equal(SoulSpoilerGuard.NoSpoilers, reparsed.SpoilerGuard);
    }

    [Fact]
    public void Hand_edited_length_and_spoiler_lines_parse_custom_and_stay_untouched_when_other_dimension_changes()
    {
        string template = SoulStore.LoadDefaultTemplate();
        string seeded = SoulStyleCodec.Apply(
            template,
            State(length: SoulReplyLength.Detailed, guard: SoulSpoilerGuard.FullInfo));
        string editedLength = "- Reply length: One long paragraph, please";
        string editedGuard = "- Spoiler guard: Be vague and mysterious";
        string edited = seeded
            .Replace("- Reply length: Detailed", editedLength, StringComparison.Ordinal)
            .Replace("- Spoiler guard: Full info", editedGuard, StringComparison.Ordinal);

        SoulStyleState parsed = SoulStyleCodec.Parse(edited);
        Assert.Equal(SoulTone.CalmDirect, parsed.Tone);
        Assert.Equal(SoulReplyLength.Custom, parsed.ReplyLength);
        Assert.Equal(SoulSpoilerGuard.Custom, parsed.SpoilerGuard);

        string updated = SoulStyleCodec.Apply(edited, parsed with { Tone = SoulTone.DryTactical });

        Assert.Contains(editedLength, updated, StringComparison.Ordinal);
        Assert.Contains(editedGuard, updated, StringComparison.Ordinal);
        Assert.Contains("- Tone: Dry & tactical", updated, StringComparison.Ordinal);

        SoulStyleState reparsed = SoulStyleCodec.Parse(updated);
        Assert.Equal(SoulTone.DryTactical, reparsed.Tone);
        Assert.Equal(SoulReplyLength.Custom, reparsed.ReplyLength);
        Assert.Equal(SoulSpoilerGuard.Custom, reparsed.SpoilerGuard);
    }

    [Fact]
    public void Hand_edited_natural_voice_wording_parses_custom_and_is_preserved()
    {
        string markdown =
            "# Owner soul\n\n" +
            "## Voice & Pacing\n" +
            "- Talk like a pirate captain, always.\n\n" +
            "## Spoilers & Coaching Style\n" +
            "- Give full info on every boss and story beat.\n";

        SoulStyleState parsed = SoulStyleCodec.Parse(markdown);
        Assert.Equal(SoulTone.Custom, parsed.Tone);
        Assert.Equal(SoulReplyLength.Custom, parsed.ReplyLength);
        Assert.Equal(SoulSpoilerGuard.FullInfo, parsed.SpoilerGuard);

        string updated = SoulStyleCodec.Apply(
            markdown,
            parsed with { SpoilerGuard = SoulSpoilerGuard.NoSpoilers });

        Assert.Contains("- Talk like a pirate captain, always.", updated, StringComparison.Ordinal);
        Assert.Contains("- Give full info on every boss and story beat.", updated, StringComparison.Ordinal);
        Assert.Contains("- Spoiler guard: No spoilers", updated, StringComparison.Ordinal);

        SoulStyleState reparsed = SoulStyleCodec.Parse(updated);
        Assert.Equal(SoulTone.Custom, reparsed.Tone);
        Assert.Equal(SoulReplyLength.Custom, reparsed.ReplyLength);
        Assert.Equal(SoulSpoilerGuard.NoSpoilers, reparsed.SpoilerGuard);
    }

    [Fact]
    public void Hand_edited_natural_spoiler_bullet_returns_custom_for_spoiler_only()
    {
        string template = CombinedTemplate().Replace(
            "- Spoiler guard, coaching focus, and custom instructions are configured per game in each game profile's coaching settings (default: light hints).\n",
            "",
            StringComparison.Ordinal);
        string edited = template.Replace(
            SpoilerLightBullet,
            "- Keep story details vague and never spell things out.",
            StringComparison.Ordinal);

        SoulStyleState parsed = SoulStyleCodec.Parse(edited);
        Assert.Equal(SoulTone.CalmDirect, parsed.Tone);
        Assert.Equal(SoulReplyLength.ShortVoice, parsed.ReplyLength);
        Assert.Equal(SoulSpoilerGuard.Custom, parsed.SpoilerGuard);

        string updated = SoulStyleCodec.Apply(edited, parsed with { Tone = SoulTone.DryTactical });

        Assert.Contains("Keep story details vague and never spell things out.", updated, StringComparison.Ordinal);
        Assert.DoesNotContain("- Spoiler guard:", updated, StringComparison.Ordinal);
        Assert.Contains("- Tone: Dry & tactical", updated, StringComparison.Ordinal);

        SoulStyleState reparsed = SoulStyleCodec.Parse(updated);
        Assert.Equal(SoulTone.DryTactical, reparsed.Tone);
        Assert.Equal(SoulSpoilerGuard.Custom, reparsed.SpoilerGuard);
    }

    [Fact]
    public void Whitespace_only_custom_instructions_do_not_create_a_section()
    {
        string template = SoulStore.LoadDefaultTemplate();

        string applied = SoulStyleCodec.Apply(template, State(custom: "  \n\t\n"));

        Assert.Equal(template, applied);
        Assert.DoesNotContain("## Custom Instructions", applied, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_creates_missing_sections_before_never_and_round_trips()
    {
        string document = "# Owner soul\n\n## Never\n- Keep this rule exact.\n";
        SoulStyleState state = State(
            tone: SoulTone.HypeFriendly,
            length: SoulReplyLength.Balanced,
            guard: SoulSpoilerGuard.NoSpoilers,
            focus: ["Boss Mechanics", "Story & Quests"],
            custom: "Line one\nLine two");

        string applied = SoulStyleCodec.Apply(document, state);

        Assert.StartsWith("# Owner soul\n\n", applied, StringComparison.Ordinal);
        Assert.EndsWith("## Never\n- Keep this rule exact.\n", applied, StringComparison.Ordinal);

        int neverIndex = applied.IndexOf("## Never", StringComparison.Ordinal);
        int voiceIndex = applied.IndexOf("## Voice & Pacing", StringComparison.Ordinal);
        int spoilersIndex = applied.IndexOf("## Spoilers & Coaching Style", StringComparison.Ordinal);
        int customIndex = applied.IndexOf("## Custom Instructions", StringComparison.Ordinal);
        Assert.True(voiceIndex > 0 && voiceIndex < neverIndex);
        Assert.True(spoilersIndex > voiceIndex && spoilersIndex < neverIndex);
        Assert.True(customIndex > spoilersIndex && customIndex < neverIndex);
        Assert.DoesNotContain(EmDash, applied);

        SoulStyleState parsed = SoulStyleCodec.Parse(applied);
        Assert.Equal(SoulTone.HypeFriendly, parsed.Tone);
        Assert.Equal(SoulReplyLength.Balanced, parsed.ReplyLength);
        Assert.Equal(SoulSpoilerGuard.NoSpoilers, parsed.SpoilerGuard);
        Assert.Equal(new[] { "Boss Mechanics", "Story & Quests" }, parsed.FocusAreas.ToArray());
        Assert.Equal("Line one\nLine two", parsed.CustomInstructions);
        Assert.Equal(applied, SoulStyleCodec.Apply(applied, state));
    }

    [Fact]
    public void Apply_is_idempotent_lossless_and_em_dash_free_for_every_combination()
    {
        string template = CombinedTemplate();
        SoulTone[] tones = [SoulTone.CalmDirect, SoulTone.HypeFriendly, SoulTone.DryTactical];
        SoulReplyLength[] lengths = [SoulReplyLength.ShortVoice, SoulReplyLength.Balanced, SoulReplyLength.Detailed];
        SoulSpoilerGuard[] guards = [SoulSpoilerGuard.NoSpoilers, SoulSpoilerGuard.LightHints, SoulSpoilerGuard.FullInfo];
        string[][] focusCases =
        [
            [],
            ["Boss Mechanics"],
            ["Builds & Gear", "Story & Quests"],
            ["Builds & Gear", "Boss Mechanics", "Economy & Crafting", "Story & Quests"],
        ];
        string[] customCases = ["", "Single line.", "Line A\nLine B"];

        foreach (SoulTone tone in tones)
        {
            foreach (SoulReplyLength length in lengths)
            {
                foreach (SoulSpoilerGuard guard in guards)
                {
                    foreach (string[] focus in focusCases)
                    {
                        foreach (string custom in customCases)
                        {
                            var state = new SoulStyleState(tone, length, guard, focus, custom);
                            string once = SoulStyleCodec.Apply(template, state);
                            string twice = SoulStyleCodec.Apply(once, state);

                            Assert.Equal(once, twice);
                            Assert.DoesNotContain(EmDash, once);

                            SoulStyleState parsed = SoulStyleCodec.Parse(once);
                            Assert.Equal(tone, parsed.Tone);
                            Assert.Equal(length, parsed.ReplyLength);
                            Assert.Equal(guard, parsed.SpoilerGuard);
                            Assert.Equal(focus, parsed.FocusAreas.ToArray());
                            Assert.Equal(custom, parsed.CustomInstructions);

                            string restored = SoulStyleCodec.Apply(once, DefaultState());
                            Assert.Equal(template, restored);
                        }
                    }
                }
            }
        }
    }

    [Fact]
    public void Apply_preserves_crlf_line_endings_and_round_trips()
    {
        string template = CombinedTemplate();
        string crlfTemplate = template.Replace("\n", "\r\n", StringComparison.Ordinal);
        SoulStyleState state = State(
            tone: SoulTone.DryTactical,
            length: SoulReplyLength.Detailed,
            guard: SoulSpoilerGuard.NoSpoilers,
            focus: ["Economy & Crafting"],
            custom: "First rule.\nSecond rule.");

        string applied = SoulStyleCodec.Apply(crlfTemplate, state);

        Assert.Contains("\r\n", applied, StringComparison.Ordinal);
        Assert.True(applied.Replace("\r\n", "", StringComparison.Ordinal).IndexOf('\n') < 0);
        Assert.DoesNotContain(EmDash, applied);
        Assert.Equal(applied, SoulStyleCodec.Apply(applied, state));

        SoulStyleState parsed = SoulStyleCodec.Parse(applied);
        Assert.Equal(SoulTone.DryTactical, parsed.Tone);
        Assert.Equal(SoulReplyLength.Detailed, parsed.ReplyLength);
        Assert.Equal(SoulSpoilerGuard.NoSpoilers, parsed.SpoilerGuard);
        Assert.Equal(new[] { "Economy & Crafting" }, parsed.FocusAreas.ToArray());
        Assert.Equal("First rule.\nSecond rule.", parsed.CustomInstructions);

        string cleared = SoulStyleCodec.Apply(applied, DefaultState());
        Assert.Equal(crlfTemplate, cleared);
    }

    [Fact]
    public void Apply_on_plain_lf_document_without_sections_appends_clean_sections()
    {
        string document = "# Owner soul\n";

        string applied = SoulStyleCodec.Apply(
            document,
            State(
                tone: SoulTone.HypeFriendly,
                length: SoulReplyLength.Balanced,
                guard: SoulSpoilerGuard.NoSpoilers,
                focus: ["Builds & Gear"],
                custom: "Line one\nLine two"));

        Assert.DoesNotContain("\r", applied, StringComparison.Ordinal);
        Assert.DoesNotContain(EmDash, applied);
        Assert.Equal(applied, SoulStyleCodec.Apply(applied, State(
            tone: SoulTone.HypeFriendly,
            length: SoulReplyLength.Balanced,
            guard: SoulSpoilerGuard.NoSpoilers,
            focus: ["Builds & Gear"],
            custom: "Line one\nLine two")));

        SoulStyleState parsed = SoulStyleCodec.Parse(applied);
        Assert.Equal(SoulTone.HypeFriendly, parsed.Tone);
        Assert.Equal(SoulReplyLength.Balanced, parsed.ReplyLength);
        Assert.Equal(SoulSpoilerGuard.NoSpoilers, parsed.SpoilerGuard);
        Assert.Equal(new[] { "Builds & Gear" }, parsed.FocusAreas.ToArray());
        Assert.Equal("Line one\nLine two", parsed.CustomInstructions);

        string cleared = SoulStyleCodec.Apply(applied, DefaultState());
        Assert.StartsWith(document, cleared, StringComparison.Ordinal);
        Assert.Contains(ToneCalmBullet, cleared, StringComparison.Ordinal);
        Assert.Contains(LengthShortBullet, cleared, StringComparison.Ordinal);
        Assert.Contains(SpoilerLightBullet, cleared, StringComparison.Ordinal);
        Assert.DoesNotContain("- Coaching focus:", cleared, StringComparison.Ordinal);
        Assert.DoesNotContain("## Custom Instructions", cleared, StringComparison.Ordinal);

        SoulStyleState restored = SoulStyleCodec.Parse(cleared);
        Assert.Equal(SoulTone.CalmDirect, restored.Tone);
        Assert.Equal(SoulReplyLength.ShortVoice, restored.ReplyLength);
        Assert.Equal(SoulSpoilerGuard.LightHints, restored.SpoilerGuard);
        Assert.Empty(restored.FocusAreas);
        Assert.Equal("", restored.CustomInstructions);
        Assert.Equal(cleared, SoulStyleCodec.Apply(cleared, DefaultState()));
    }

    [Fact]
    public void Format_summary_default_matches_compact_plain_english_form()
    {
        string summary = SoulStyleCodec.FormatSummary(DefaultState());

        Assert.Equal("Calm & direct \u00B7 Light hints \u00B7 Global", summary);
        Assert.DoesNotContain("SOUL.md", summary, StringComparison.Ordinal);
        Assert.DoesNotContain(EmDash, summary);
    }

    [Fact]
    public void Format_summary_reports_unsaved_changes()
    {
        string summary = SoulStyleCodec.FormatSummary(
            State(
                tone: SoulTone.HypeFriendly,
                length: SoulReplyLength.Detailed,
                guard: SoulSpoilerGuard.NoSpoilers,
                focus: ["Boss Mechanics"]),
            hasUnsavedChanges: true);

        Assert.Equal("Unsaved changes", summary);
        Assert.DoesNotContain("SOUL.md", summary, StringComparison.Ordinal);
        Assert.DoesNotContain(EmDash, summary);
    }

    [Fact]
    public void Format_summary_includes_selected_dimensions_and_focus()
    {
        SoulStyleState state = State(
            tone: SoulTone.HypeFriendly,
            length: SoulReplyLength.Detailed,
            guard: SoulSpoilerGuard.FullInfo,
            focus: ["Boss Mechanics", "Builds & Gear"]);

        string summary = SoulStyleCodec.FormatSummary(state);

        Assert.Equal("Hype & friendly \u00B7 Detailed \u00B7 Full info \u00B7 Boss Mechanics, Builds & Gear", summary);
        Assert.DoesNotContain("SOUL.md", summary, StringComparison.Ordinal);
        Assert.DoesNotContain(EmDash, summary);
    }

    [Fact]
    public void Format_summary_handles_balanced_length_custom_states_and_focus_canonicalization()
    {
        Assert.Equal(
            "Dry & tactical \u00B7 Balanced \u00B7 No spoilers \u00B7 Economy & Crafting",
            SoulStyleCodec.FormatSummary(State(
                tone: SoulTone.DryTactical,
                length: SoulReplyLength.Balanced,
                guard: SoulSpoilerGuard.NoSpoilers,
                focus: ["economy & crafting", "Economy & Crafting"])));

        Assert.Equal(
            "Custom tone \u00B7 Custom length \u00B7 Custom spoilers \u00B7 Global",
            SoulStyleCodec.FormatSummary(State(
                tone: SoulTone.Custom,
                length: SoulReplyLength.Custom,
                guard: SoulSpoilerGuard.Custom)));
    }

    [Fact]
    public void Format_summary_never_mentions_file_name_or_em_dash_for_any_enum_combination()
    {
        SoulTone[] tones = [SoulTone.CalmDirect, SoulTone.HypeFriendly, SoulTone.DryTactical, SoulTone.Custom];
        SoulReplyLength[] lengths = [SoulReplyLength.ShortVoice, SoulReplyLength.Balanced, SoulReplyLength.Detailed, SoulReplyLength.Custom];
        SoulSpoilerGuard[] guards = [SoulSpoilerGuard.NoSpoilers, SoulSpoilerGuard.LightHints, SoulSpoilerGuard.FullInfo, SoulSpoilerGuard.Custom];

        foreach (SoulTone tone in tones)
        {
            foreach (SoulReplyLength length in lengths)
            {
                foreach (SoulSpoilerGuard guard in guards)
                {
                    string summary = SoulStyleCodec.FormatSummary(new SoulStyleState(
                        tone,
                        length,
                        guard,
                        ["Builds & Gear"],
                        ""));

                    Assert.NotEqual("", summary);
                    Assert.DoesNotContain("SOUL.md", summary, StringComparison.Ordinal);
                    Assert.DoesNotContain(EmDash, summary);
                    Assert.DoesNotContain(" \u00B7  \u00B7 ", summary, StringComparison.Ordinal);
                }
            }
        }
    }

    [Fact]
    public void ExtractSectionRaw_returns_exact_section_slice_and_empty_when_missing()
    {
        string template = SoulStore.LoadDefaultTemplate();
        string never = SoulStyleCodec.ExtractSectionRaw(template, "Never");
        string honesty = SoulStyleCodec.ExtractSectionRaw(template, "Honesty & Accuracy");

        Assert.StartsWith("## Never\n", never, StringComparison.Ordinal);
        Assert.Contains("- Never edit SOUL.md, build guides, or profile rule files directly", never, StringComparison.Ordinal);
        Assert.DoesNotContain("## Honesty & Accuracy", never, StringComparison.Ordinal);
        Assert.StartsWith("## Honesty & Accuracy\n", honesty, StringComparison.Ordinal);
        Assert.EndsWith("\n\n", honesty, StringComparison.Ordinal);
        Assert.DoesNotContain("## Spoilers & Coaching Style", honesty, StringComparison.Ordinal);
        Assert.DoesNotContain(EmDash, never);
        Assert.DoesNotContain(EmDash, honesty);

        string crlf = template.Replace("\n", "\r\n", StringComparison.Ordinal);
        string crlfNever = SoulStyleCodec.ExtractSectionRaw(crlf, "Never");
        Assert.Contains("\r\n", crlfNever, StringComparison.Ordinal);
        Assert.Equal(
            never.Replace("\n", "\r\n", StringComparison.Ordinal),
            crlfNever);

        Assert.Equal("", SoulStyleCodec.ExtractSectionRaw(template, "Missing Section"));
        Assert.Equal("", SoulStyleCodec.ExtractSectionRaw(null, "Never"));
        Assert.Equal("", SoulStyleCodec.ExtractSectionRaw("   ", "Never"));
        Assert.Equal("", SoulStyleCodec.ExtractSectionRaw("# Owner soul\n", "Never"));
    }
}
