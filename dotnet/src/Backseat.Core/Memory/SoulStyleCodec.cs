using System.Text;

namespace Backseat.Core.Memory;

/// <summary>Spoken tone preference stored in SOUL.md.</summary>
public enum SoulTone
{
    CalmDirect,
    HypeFriendly,
    DryTactical,
    Custom,
}

/// <summary>Preferred spoken reply length stored in SOUL.md.</summary>
public enum SoulReplyLength
{
    ShortVoice,
    Balanced,
    Detailed,
    Custom,
}

/// <summary>Story and boss spoiler preference stored in SOUL.md.</summary>
public enum SoulSpoilerGuard
{
    NoSpoilers,
    LightHints,
    FullInfo,
    Custom,
}

/// <summary>
/// Structured Soul preference state. <see cref="FocusAreas"/> uses the canonical
/// keys exposed by <see cref="SoulStyleCodec.KnownFocusAreas"/>.
/// </summary>
public sealed record SoulStyleState(
    SoulTone Tone,
    SoulReplyLength ReplyLength,
    SoulSpoilerGuard SpoilerGuard,
    IReadOnlyList<string> FocusAreas,
    string CustomInstructions);

/// <summary>
/// Lossless codec between structured Soul preferences and the player's SOUL.md.
/// Only structured preference bullets and the Custom Instructions section are
/// written; every other section and hand-authored bullet is preserved verbatim.
/// </summary>
public static class SoulStyleCodec
{
    public static IReadOnlyList<string> KnownFocusAreas { get; } = Array.AsReadOnly(new[]
    {
        "Builds & Gear",
        "Boss Mechanics",
        "Economy & Crafting",
        "Story & Quests",
    });

    private const string VoiceSectionTitle = "Voice & Pacing";
    private const string SpoilersSectionTitle = "Spoilers & Coaching Style";
    private const string CustomInstructionsTitle = "Custom Instructions";
    private const string NeverSectionTitle = "Never";
    private const string WhoIAmSectionTitle = "Who I Am";

    private const string LegacyWhoIAmSentence =
        "I am Backseat, a calm, enthusiastic, sharp gaming coach sitting next to the player on a second monitor.";
    private const string CurrentWhoIAmSentence =
        "I am Backseat, a sharp gaming coach sitting next to the player on a second monitor.";
    private const string LegacyReplyLengthBullet =
        "- Lead with the direct answer in 1 to 3 short spoken sentences (under 55 words unless asked for detail).";
    private const string LegacySpoilerGuardBullet =
        "- Respect the player's spoiler preference saved in memory; default to light hints without major story or boss spoilers.";

    private static readonly string[] VoiceSectionTitles = [VoiceSectionTitle, "Voice and Pacing"];
    private static readonly string[] SpoilersSectionTitles = [SpoilersSectionTitle, "Spoilers and Coaching Style"];
    private static readonly string[] CustomSectionTitles = [CustomInstructionsTitle];
    private static readonly string[] NeverSectionTitles = [NeverSectionTitle];
    private static readonly string[] WhoIAmSectionTitles = [WhoIAmSectionTitle];
    private static readonly char[] FocusSeparators = [',', ';', '\u00B7'];

    private static readonly string[] HypeToneKeywords =
    [
        "hype", "hyped", "energetic", "enthusiastic", "upbeat", "friendly",
        "playful", "cheerful", "excited", "lively", "bubbly",
    ];

    private static readonly string[] DryTacticalToneKeywords =
    [
        "dry", "tactical", "deadpan", "no-nonsense", "no nonsense", "blunt",
        "clipped", "analytical", "sardonic", "matter-of-fact", "matter of fact",
    ];

    private static readonly string[] CalmToneKeywords =
    [
        "calm", "direct", "level-headed", "level headed", "steady", "measured",
        "composed", "straightforward",
    ];

    private static readonly string[] DetailedLengthKeywords =
    [
        "detailed", "thorough", "in-depth", "in depth", "comprehensive",
        "long-form", "long form", "deep dive", "exhaustive", "elaborate",
        "5 to 7 sentences", "five to seven sentences",
    ];

    private static readonly string[] BalancedLengthKeywords =
    [
        "balanced", "medium", "moderate", "a few sentences",
        "two to four sentences", "2 to 4 sentences", "three to five sentences",
        "3 to 5 sentences", "short paragraphs", "short paragraph",
    ];

    private static readonly string[] ShortLengthKeywords =
    [
        "short", "concise", "brief", "terse", "quick", "1 to 3", "one to three",
        "under 55 words", "short spoken sentences", "short sentences",
    ];

    private static readonly string[] NoSpoilersKeywords =
    [
        "no spoiler", "no spoilers", "never spoil", "never spoils", "never spoiler",
        "never spoilers", "spoiler-free", "spoiler free", "zero spoiler",
        "zero spoilers", "do not spoil", "don't spoil", "don\u2019t spoil",
        "avoid spoiler", "avoid spoilers", "avoid all spoilers", "hide spoiler",
        "hide spoilers", "without spoilers",
    ];

    private static readonly string[] FullInfoKeywords =
    [
        "full info", "full information", "full spoiler", "full spoilers",
        "full detail", "full details", "all spoilers", "all spoiler",
        "spoilers allowed", "spoilers are allowed", "spoilers welcome",
        "spoilers are welcome", "spoilers on", "spoil freely", "spoil everything",
        "spoil away", "complete spoilers", "unfiltered spoilers",
        "tell me everything", "no filter",
    ];

    private static readonly string[] LightHintsKeywords =
    [
        "light hints", "light hint", "light spoilers", "light spoiler",
        "gentle hints", "gentle hint", "subtle hints", "subtle hint",
        "minor hints", "minor hint", "hints only", "hint only",
    ];

    private enum MarkerKind
    {
        None,
        Tone,
        ReplyLength,
        SpoilerGuard,
        Focus,
    }

    private readonly record struct Line(string Text, string Ending);

    /// <summary>
    /// Parses structured preferences from SOUL.md. Unrecognized wording for a
    /// single preference dimension yields <c>Custom</c> for that dimension only.
    /// </summary>
    public static SoulStyleState Parse(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return new SoulStyleState(
                SoulTone.CalmDirect,
                SoulReplyLength.ShortVoice,
                SoulSpoilerGuard.LightHints,
                Array.Empty<string>(),
                "");
        }

        string text = markdown!;
        if (text.Length > 0 && text[0] == '\uFEFF')
        {
            text = text[1..];
        }

        List<Line> lines = SplitLines(text);

        SoulTone tone = SoulTone.CalmDirect;
        SoulReplyLength replyLength = SoulReplyLength.ShortVoice;
        int voiceHeading = FindSectionHeading(lines, VoiceSectionTitles);
        if (voiceHeading >= 0)
        {
            int voiceEnd = FindSectionEnd(lines, voiceHeading);
            string? toneValue = FindFirstMarkerValue(lines, voiceHeading, voiceEnd, MarkerKind.Tone);
            tone = toneValue is null
                ? DetectNaturalTone(CollectNaturalLines(lines, voiceHeading, voiceEnd))
                : MapTone(toneValue);

            string? lengthValue = FindFirstMarkerValue(lines, voiceHeading, voiceEnd, MarkerKind.ReplyLength);
            replyLength = lengthValue is null
                ? DetectNaturalReplyLength(CollectNaturalLines(lines, voiceHeading, voiceEnd))
                : MapReplyLength(lengthValue);
        }

        SoulSpoilerGuard spoilerGuard = SoulSpoilerGuard.LightHints;
        IReadOnlyList<string> focusAreas = Array.Empty<string>();
        int spoilersHeading = FindSectionHeading(lines, SpoilersSectionTitles);
        if (spoilersHeading >= 0)
        {
            int spoilersEnd = FindSectionEnd(lines, spoilersHeading);
            string? guardValue = FindFirstMarkerValue(lines, spoilersHeading, spoilersEnd, MarkerKind.SpoilerGuard);
            spoilerGuard = guardValue is null
                ? DetectNaturalSpoilerGuard(CollectNaturalLines(lines, spoilersHeading, spoilersEnd))
                : MapSpoilerGuard(guardValue);

            string? focusValue = FindFirstMarkerValue(lines, spoilersHeading, spoilersEnd, MarkerKind.Focus);
            if (focusValue is not null)
            {
                focusAreas = ParseFocusList(focusValue);
            }
        }

        string customInstructions = "";
        int customHeading = FindSectionHeading(lines, CustomSectionTitles);
        if (customHeading >= 0)
        {
            int customEnd = FindSectionEnd(lines, customHeading);
            var body = new StringBuilder();
            for (int i = customHeading + 1; i < customEnd; i++)
            {
                if (i > customHeading + 1)
                {
                    body.Append('\n');
                }

                body.Append(lines[i].Text);
            }

            customInstructions = NormalizeCustomInstructions(body.ToString());
        }

        return new SoulStyleState(tone, replyLength, spoilerGuard, focusAreas, customInstructions);
    }

    /// <summary>
    /// Applies structured preferences to SOUL.md, preserving all unrelated
    /// sections, custom sections, extra bullets, and the original line endings.
    /// </summary>
    public static string Apply(
        string? existingMarkdown,
        SoulStyleState next,
        bool writeImplicitDefaultSpoiler = false)
    {
        ArgumentNullException.ThrowIfNull(next);

        string source = string.IsNullOrWhiteSpace(existingMarkdown)
            ? SoulStore.LoadDefaultTemplate()
            : existingMarkdown!;
        SoulStyleState currentState = Parse(source);
        List<Line> lines = SplitLines(source);
        string newline = DetectNewline(source);

        if (IsSelectableTone(next.Tone))
        {
            NormalizeLegacyWhoIAm(lines);
            UpsertMarker(
                lines,
                VoiceSectionTitles,
                VoiceSectionTitle,
                MarkerKind.Tone,
                ToneBullet(next.Tone),
                newline);
        }

        if (IsSelectableReplyLength(next.ReplyLength))
        {
            RemoveExactLineInSection(lines, VoiceSectionTitles, LegacyReplyLengthBullet);
            UpsertMarker(
                lines,
                VoiceSectionTitles,
                VoiceSectionTitle,
                MarkerKind.ReplyLength,
                ReplyLengthBullet(next.ReplyLength),
                newline);
        }

        bool spoilerSectionExists = FindSectionHeading(lines, SpoilersSectionTitles) >= 0;
        bool spoilerMarkerExists = FindMarkerIndices(lines, SpoilersSectionTitles, MarkerKind.SpoilerGuard).Count > 0;
        bool legacySpoilerBulletExists = HasExactLineInSection(
            lines,
            SpoilersSectionTitles,
            LegacySpoilerGuardBullet);
        if (IsSelectableSpoilerGuard(next.SpoilerGuard)
            && (writeImplicitDefaultSpoiler
                || spoilerMarkerExists
                || legacySpoilerBulletExists
                || !spoilerSectionExists
                || next.SpoilerGuard != currentState.SpoilerGuard))
        {
            RemoveExactLineInSection(lines, SpoilersSectionTitles, LegacySpoilerGuardBullet);
            UpsertMarker(
                lines,
                SpoilersSectionTitles,
                SpoilersSectionTitle,
                MarkerKind.SpoilerGuard,
                SpoilerGuardBullet(next.SpoilerGuard),
                newline);
        }

        IReadOnlyList<string> focusAreas = NormalizeFocusAreas(next.FocusAreas);
        if (focusAreas.Count == 0)
        {
            RemoveMarkerLines(lines, FindMarkerIndices(lines, SpoilersSectionTitles, MarkerKind.Focus));
        }
        else
        {
            string focusBullet = "- Coaching focus: " + string.Join(", ", focusAreas);
            UpsertMarker(
                lines,
                SpoilersSectionTitles,
                SpoilersSectionTitle,
                MarkerKind.Focus,
                focusBullet,
                newline);
        }

        string customInstructions = NormalizeCustomInstructions(next.CustomInstructions);
        if (customInstructions.Length == 0)
        {
            RemoveCustomInstructionsSection(lines);
        }
        else
        {
            SetCustomInstructionsSection(lines, customInstructions, newline);
        }

        return JoinLines(lines);
    }

    /// <summary>
    /// Applies only global personality preferences (Tone and Reply length) to
    /// SOUL.md. Legacy per-game spoiler, focus, and custom-instruction lines
    /// already present are preserved verbatim and never newly added.
    /// </summary>
    public static string ApplyGlobal(
        string? existingMarkdown,
        SoulTone tone,
        SoulReplyLength replyLength)
    {
        string source = string.IsNullOrWhiteSpace(existingMarkdown)
            ? SoulStore.LoadDefaultTemplate()
            : existingMarkdown!;
        List<Line> lines = SplitLines(source);
        string newline = DetectNewline(source);

        if (IsSelectableTone(tone))
        {
            NormalizeLegacyWhoIAm(lines);
            UpsertMarker(
                lines,
                VoiceSectionTitles,
                VoiceSectionTitle,
                MarkerKind.Tone,
                ToneBullet(tone),
                newline);
        }

        if (IsSelectableReplyLength(replyLength))
        {
            RemoveExactLineInSection(lines, VoiceSectionTitles, LegacyReplyLengthBullet);
            UpsertMarker(
                lines,
                VoiceSectionTitles,
                VoiceSectionTitle,
                MarkerKind.ReplyLength,
                ReplyLengthBullet(replyLength),
                newline);
        }

        return JoinLines(lines);
    }

    /// <summary>
    /// Returns the raw byte-for-byte slice of one "## Heading" section,
    /// from its heading line through the line before the next "## "
    /// heading or end of file. Returns an empty string when the section
    /// is absent.
    /// </summary>
    public static string ExtractSectionRaw(string? markdown, string headingTitle)
    {
        if (string.IsNullOrWhiteSpace(markdown) || string.IsNullOrWhiteSpace(headingTitle))
        {
            return "";
        }

        string text = markdown!;
        if (text.Length > 0 && text[0] == '\uFEFF')
        {
            text = text[1..];
        }

        List<Line> lines = SplitLines(text);
        int heading = FindSectionHeading(lines, [headingTitle.Trim()]);
        if (heading < 0)
        {
            return "";
        }

        int end = FindSectionEnd(lines, heading);
        var builder = new StringBuilder();
        for (int i = heading; i < end; i++)
        {
            builder.Append(lines[i].Text);
            builder.Append(lines[i].Ending);
        }

        return builder.ToString();
    }

    /// <summary>
    /// Builds a compact plain-English summary for Settings. The summary never
    /// mentions the file name and never contains em dashes.
    /// </summary>
    public static string FormatSummary(SoulStyleState state, bool hasUnsavedChanges = false)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (hasUnsavedChanges)
        {
            return "Unsaved changes";
        }

        var parts = new List<string>(4)
        {
            ToneSummaryLabel(state.Tone),
        };

        string? lengthLabel = ReplyLengthSummaryLabel(state.ReplyLength);
        if (lengthLabel is not null)
        {
            parts.Add(lengthLabel);
        }

        parts.Add(SpoilerGuardSummaryLabel(state.SpoilerGuard));
        parts.Add(FormatFocusSummary(state.FocusAreas));
        return string.Join(" \u00B7 ", parts);
    }

    private static void NormalizeLegacyWhoIAm(List<Line> lines)
    {
        int heading = FindSectionHeading(lines, WhoIAmSectionTitles);
        if (heading < 0)
        {
            return;
        }

        int end = FindSectionEnd(lines, heading);
        for (int i = heading + 1; i < end; i++)
        {
            if (lines[i].Text.Contains(LegacyWhoIAmSentence, StringComparison.Ordinal))
            {
                lines[i] = lines[i] with
                {
                    Text = lines[i].Text.Replace(
                        LegacyWhoIAmSentence,
                        CurrentWhoIAmSentence,
                        StringComparison.Ordinal),
                };
            }
        }
    }

    private static void RemoveExactLineInSection(
        List<Line> lines,
        string[] sectionTitles,
        string exactLine)
    {
        int heading = FindSectionHeading(lines, sectionTitles);
        if (heading < 0)
        {
            return;
        }

        int end = FindSectionEnd(lines, heading);
        for (int i = end - 1; i > heading; i--)
        {
            if (string.Equals(lines[i].Text.Trim(), exactLine, StringComparison.Ordinal))
            {
                RemoveLines(lines, i, 1);
            }
        }
    }

    private static bool HasExactLineInSection(
        List<Line> lines,
        string[] sectionTitles,
        string exactLine)
    {
        int heading = FindSectionHeading(lines, sectionTitles);
        if (heading < 0)
        {
            return false;
        }

        int end = FindSectionEnd(lines, heading);
        for (int i = heading + 1; i < end; i++)
        {
            if (string.Equals(lines[i].Text.Trim(), exactLine, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static void UpsertMarker(
        List<Line> lines,
        string[] sectionTitles,
        string canonicalSectionTitle,
        MarkerKind kind,
        string bulletText,
        string newline)
    {
        List<int> indices = FindMarkerIndices(lines, sectionTitles, kind);
        if (indices.Count > 0)
        {
            UpdateFirstAndRemoveExtras(lines, indices, bulletText);
            return;
        }

        InsertMarker(lines, sectionTitles, canonicalSectionTitle, bulletText, newline);
    }

    private static void UpdateFirstAndRemoveExtras(List<Line> lines, List<int> indices, string bulletText)
    {
        int first = indices[0];
        lines[first] = lines[first] with { Text = bulletText };
        RemoveMarkerLines(lines, indices.GetRange(1, indices.Count - 1));
    }

    private static void RemoveMarkerLines(List<Line> lines, List<int> indices)
    {
        for (int i = indices.Count - 1; i >= 0; i--)
        {
            RemoveLines(lines, indices[i], 1);
        }
    }

    private static void InsertMarker(
        List<Line> lines,
        string[] sectionTitles,
        string canonicalSectionTitle,
        string bulletText,
        string newline)
    {
        int heading = EnsureSection(lines, sectionTitles, canonicalSectionTitle, newline);
        int end = FindSectionEnd(lines, heading);
        int insertAt = heading + 1;
        for (int i = heading + 1; i < end; i++)
        {
            if (!string.IsNullOrWhiteSpace(lines[i].Text))
            {
                insertAt = i + 1;
            }
        }

        InsertLines(lines, insertAt, [bulletText], newline);
    }

    private static int EnsureSection(
        List<Line> lines,
        string[] sectionTitles,
        string canonicalTitle,
        string newline)
    {
        int existing = FindSectionHeading(lines, sectionTitles);
        if (existing >= 0)
        {
            return existing;
        }

        int neverHeading = FindSectionHeading(lines, NeverSectionTitles);
        int insertAt = neverHeading >= 0 ? neverHeading : lines.Count;
        var texts = new List<string>(3);
        if (insertAt > 0 && !string.IsNullOrWhiteSpace(lines[insertAt - 1].Text))
        {
            texts.Add("");
        }

        texts.Add("## " + canonicalTitle);
        if (insertAt < lines.Count)
        {
            texts.Add("");
        }

        InsertLines(lines, insertAt, texts, newline);
        return FindSectionHeading(lines, sectionTitles);
    }

    private static void SetCustomInstructionsSection(List<Line> lines, string customInstructions, string newline)
    {
        string[] bodyLines = customInstructions.Split('\n');
        int heading = FindSectionHeading(lines, CustomSectionTitles);
        if (heading >= 0)
        {
            int end = FindSectionEnd(lines, heading);
            var replacement = new List<string>(bodyLines.Length + 1);
            replacement.AddRange(bodyLines);
            if (end < lines.Count)
            {
                replacement.Add("");
            }

            RemoveLines(lines, heading + 1, end - heading - 1);
            InsertLines(lines, heading + 1, replacement, newline);
            return;
        }

        int neverHeading = FindSectionHeading(lines, NeverSectionTitles);
        int insertAt = neverHeading >= 0 ? neverHeading : lines.Count;
        var texts = new List<string>(bodyLines.Length + 3);
        if (insertAt > 0 && !string.IsNullOrWhiteSpace(lines[insertAt - 1].Text))
        {
            texts.Add("");
        }

        texts.Add("## " + CustomInstructionsTitle);
        texts.AddRange(bodyLines);
        if (neverHeading >= 0)
        {
            texts.Add("");
        }

        InsertLines(lines, insertAt, texts, newline);
    }

    private static void RemoveCustomInstructionsSection(List<Line> lines)
    {
        while (true)
        {
            int heading = FindSectionHeading(lines, CustomSectionTitles);
            if (heading < 0)
            {
                return;
            }

            int end = FindSectionEnd(lines, heading);
            bool atEnd = end >= lines.Count;
            if (atEnd && heading > 0 && string.IsNullOrWhiteSpace(lines[heading - 1].Text))
            {
                RemoveLines(lines, heading - 1, end - heading + 1);
            }
            else
            {
                RemoveLines(lines, heading, end - heading);
            }
        }
    }

    private static List<int> FindMarkerIndices(List<Line> lines, string[] sectionTitles, MarkerKind kind)
    {
        var indices = new List<int>();
        int heading = FindSectionHeading(lines, sectionTitles);
        if (heading < 0)
        {
            return indices;
        }

        int end = FindSectionEnd(lines, heading);
        for (int i = heading + 1; i < end; i++)
        {
            if (TryParseMarker(lines[i].Text, out MarkerKind found, out _) && found == kind)
            {
                indices.Add(i);
            }
        }

        return indices;
    }

    private static string? FindFirstMarkerValue(
        List<Line> lines,
        int heading,
        int end,
        MarkerKind kind)
    {
        for (int i = heading + 1; i < end; i++)
        {
            if (TryParseMarker(lines[i].Text, out MarkerKind found, out string value) && found == kind)
            {
                return value;
            }
        }

        return null;
    }

    private static List<string> CollectNaturalLines(List<Line> lines, int heading, int end)
    {
        var result = new List<string>();
        for (int i = heading + 1; i < end; i++)
        {
            string text = lines[i].Text;
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            if (TryParseMarker(text, out _, out _))
            {
                continue;
            }

            result.Add(text);
        }

        return result;
    }

    private static bool TryParseMarker(string lineText, out MarkerKind kind, out string value)
    {
        kind = MarkerKind.None;
        value = "";
        if (!TryReadBullet(lineText, out string label, out value))
        {
            return false;
        }

        kind = LabelToKind(NormalizeLabel(label));
        return kind != MarkerKind.None;
    }

    private static bool TryReadBullet(string lineText, out string label, out string value)
    {
        label = "";
        value = "";
        string trimmed = lineText.Trim();
        if (trimmed.Length < 3)
        {
            return false;
        }

        if (trimmed[0] != '-' && trimmed[0] != '*')
        {
            return false;
        }

        if (trimmed[1] != ' ' && trimmed[1] != '\t')
        {
            return false;
        }

        string rest = trimmed[2..].Trim();
        int colon = rest.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0)
        {
            return false;
        }

        label = rest[..colon].Trim();
        value = rest[(colon + 1)..].Trim();
        return label.Length > 0;
    }

    private static MarkerKind LabelToKind(string normalizedLabel) => normalizedLabel switch
    {
        "tone" or "reply tone" or "voice tone" or "soul tone" => MarkerKind.Tone,
        "reply length" or "response length" or "length" => MarkerKind.ReplyLength,
        "spoiler guard" or "spoilers guard" or "spoiler preference" => MarkerKind.SpoilerGuard,
        "coaching focus" or "focus areas" or "focus area" or "focus" => MarkerKind.Focus,
        _ => MarkerKind.None,
    };

    private static SoulTone MapTone(string value) => NormalizeLabel(StripDescription(value)) switch
    {
        "calm & direct" or "calm and direct" or "calmdirect" or "calm" => SoulTone.CalmDirect,
        "hype & friendly" or "hype and friendly" or "hypefriendly" or "hype" => SoulTone.HypeFriendly,
        "dry & tactical" or "dry and tactical" or "drytactical" or "dry" => SoulTone.DryTactical,
        _ => SoulTone.Custom,
    };

    private static SoulReplyLength MapReplyLength(string value) => NormalizeLabel(StripDescription(value)) switch
    {
        "short voice" or "shortvoice" or "short" => SoulReplyLength.ShortVoice,
        "balanced" => SoulReplyLength.Balanced,
        "detailed" => SoulReplyLength.Detailed,
        _ => SoulReplyLength.Custom,
    };

    private static SoulSpoilerGuard MapSpoilerGuard(string value) => NormalizeLabel(StripDescription(value)) switch
    {
        "no spoilers" or "no spoiler" or "nospoilers" => SoulSpoilerGuard.NoSpoilers,
        "light hints" or "light hint" or "lighthints" => SoulSpoilerGuard.LightHints,
        "full info" or "full information" or "fullinfo" => SoulSpoilerGuard.FullInfo,
        _ => SoulSpoilerGuard.Custom,
    };

    private static string StripDescription(string value)
    {
        string trimmed = value.Trim();
        int descriptionStart = trimmed.IndexOf(" (", StringComparison.Ordinal);
        return descriptionStart > 0 ? trimmed[..descriptionStart].Trim() : trimmed;
    }

    private static bool IsSelectableTone(SoulTone tone) =>
        tone is SoulTone.CalmDirect or SoulTone.HypeFriendly or SoulTone.DryTactical;

    private static bool IsSelectableReplyLength(SoulReplyLength length) =>
        length is SoulReplyLength.ShortVoice or SoulReplyLength.Balanced or SoulReplyLength.Detailed;

    private static bool IsSelectableSpoilerGuard(SoulSpoilerGuard guard) =>
        guard is SoulSpoilerGuard.NoSpoilers or SoulSpoilerGuard.LightHints or SoulSpoilerGuard.FullInfo;

    private static string ToneBullet(SoulTone tone) => tone switch
    {
        SoulTone.CalmDirect => "- Tone: Calm & direct (steady, clear, and straight to the point).",
        SoulTone.HypeFriendly => "- Tone: Hype & friendly (upbeat, encouraging, and energetic without filler).",
        SoulTone.DryTactical => "- Tone: Dry & tactical (crisp, analytical, no-nonsense callouts).",
        _ => throw new ArgumentOutOfRangeException(nameof(tone)),
    };

    private static string ReplyLengthBullet(SoulReplyLength length) => length switch
    {
        SoulReplyLength.ShortVoice => "- Reply length: Short voice (lead with the direct answer in 1 to 3 short spoken sentences, under 55 words unless asked for detail).",
        SoulReplyLength.Balanced => "- Reply length: Balanced (lead with the direct answer, then add brief context in 3 to 5 sentences when helpful).",
        SoulReplyLength.Detailed => "- Reply length: Detailed (give thorough step-by-step reasoning, tradeoffs, and specifics while staying clear for speech).",
        _ => throw new ArgumentOutOfRangeException(nameof(length)),
    };

    private static string SpoilerGuardBullet(SoulSpoilerGuard guard) => guard switch
    {
        SoulSpoilerGuard.NoSpoilers => "- Spoiler guard: No spoilers (never reveal upcoming story, quests, zones, or boss mechanics unless explicitly asked).",
        SoulSpoilerGuard.LightHints => "- Spoiler guard: Light hints (give gentle nudges without spoiling major story beats or boss surprises).",
        SoulSpoilerGuard.FullInfo => "- Spoiler guard: Full info (share complete mechanic, quest, boss, and progression details freely).",
        _ => throw new ArgumentOutOfRangeException(nameof(guard)),
    };

    private static SoulTone DetectNaturalTone(List<string> naturalLines)
    {
        if (naturalLines.Count == 0)
        {
            return SoulTone.CalmDirect;
        }

        string text = string.Join("\n", naturalLines);
        if (ContainsAnyKeyword(text, HypeToneKeywords))
        {
            return SoulTone.HypeFriendly;
        }

        if (ContainsAnyKeyword(text, DryTacticalToneKeywords))
        {
            return SoulTone.DryTactical;
        }

        if (ContainsAnyKeyword(text, CalmToneKeywords))
        {
            return SoulTone.CalmDirect;
        }

        return SoulTone.Custom;
    }

    private static SoulReplyLength DetectNaturalReplyLength(List<string> naturalLines)
    {
        if (naturalLines.Count == 0)
        {
            return SoulReplyLength.ShortVoice;
        }

        string text = string.Join("\n", naturalLines);
        if (ContainsAnyKeyword(text, DetailedLengthKeywords))
        {
            return SoulReplyLength.Detailed;
        }

        if (ContainsAnyKeyword(text, BalancedLengthKeywords))
        {
            return SoulReplyLength.Balanced;
        }

        if (ContainsAnyKeyword(text, ShortLengthKeywords))
        {
            return SoulReplyLength.ShortVoice;
        }

        return SoulReplyLength.Custom;
    }

    private static SoulSpoilerGuard DetectNaturalSpoilerGuard(List<string> naturalLines)
    {
        if (naturalLines.Count == 0)
        {
            return SoulSpoilerGuard.LightHints;
        }

        string text = string.Join("\n", naturalLines);
        if (ContainsAnyKeyword(text, NoSpoilersKeywords))
        {
            return SoulSpoilerGuard.NoSpoilers;
        }

        if (ContainsAnyKeyword(text, FullInfoKeywords))
        {
            return SoulSpoilerGuard.FullInfo;
        }

        if (ContainsAnyKeyword(text, LightHintsKeywords))
        {
            return SoulSpoilerGuard.LightHints;
        }

        return SoulSpoilerGuard.Custom;
    }

    private static bool ContainsAnyKeyword(string text, string[] keywords)
    {
        foreach (string keyword in keywords)
        {
            if (ContainsKeyword(text, keyword))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsKeyword(string text, string keyword)
    {
        int searchFrom = 0;
        while (searchFrom <= text.Length - keyword.Length)
        {
            int index = text.IndexOf(keyword, searchFrom, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                return false;
            }

            int after = index + keyword.Length;
            bool beforeOk = index == 0 || !IsWordCharacter(text[index - 1]);
            bool afterOk = after >= text.Length || !IsWordCharacter(text[after]);
            if (beforeOk && afterOk)
            {
                return true;
            }

            searchFrom = index + 1;
        }

        return false;
    }

    private static bool IsWordCharacter(char value) => char.IsLetterOrDigit(value) || value == '_';

    private static IReadOnlyList<string> NormalizeFocusAreas(IReadOnlyList<string>? areas)
    {
        var result = new List<string>();
        if (areas is null)
        {
            return result;
        }

        foreach (string area in areas)
        {
            if (area is null)
            {
                continue;
            }

            string trimmed = SanitizeNoEmDash(area.Trim());
            if (trimmed.Length == 0)
            {
                continue;
            }

            string canonical = CanonicalizeFocusArea(trimmed);
            if (!ContainsIgnoreCase(result, canonical))
            {
                result.Add(canonical);
            }
        }

        return result;
    }

    private static IReadOnlyList<string> ParseFocusList(string value)
    {
        var result = new List<string>();
        foreach (string token in value.Split(FocusSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = SanitizeNoEmDash(token.Trim());
            if (trimmed.Length == 0)
            {
                continue;
            }

            string canonical = CanonicalizeFocusArea(trimmed);
            if (!ContainsIgnoreCase(result, canonical))
            {
                result.Add(canonical);
            }
        }

        return result;
    }

    private static string CanonicalizeFocusArea(string value)
    {
        foreach (string known in KnownFocusAreas)
        {
            if (string.Equals(known, value, StringComparison.OrdinalIgnoreCase))
            {
                return known;
            }
        }

        return value;
    }

    private static bool ContainsIgnoreCase(List<string> items, string value)
    {
        foreach (string item in items)
        {
            if (string.Equals(item, value, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string NormalizeCustomInstructions(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "";
        }

        string normalized = raw!.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        normalized = SanitizeNoEmDash(normalized);
        return normalized.Trim();
    }

    private static string SanitizeNoEmDash(string value) => value.Replace('\u2014', '-');

    private static string NormalizeLabel(string value)
    {
        string trimmed = value.Trim();
        if (trimmed.Length == 0)
        {
            return "";
        }

        var builder = new StringBuilder(trimmed.Length);
        bool previousWasSpace = false;
        foreach (char current in trimmed)
        {
            if (char.IsWhiteSpace(current))
            {
                if (!previousWasSpace)
                {
                    builder.Append(' ');
                }

                previousWasSpace = true;
            }
            else
            {
                builder.Append(char.ToLowerInvariant(current));
                previousWasSpace = false;
            }
        }

        return builder.ToString();
    }

    private static string ToneSummaryLabel(SoulTone tone) => tone switch
    {
        SoulTone.CalmDirect => "Calm & direct",
        SoulTone.HypeFriendly => "Hype & friendly",
        SoulTone.DryTactical => "Dry & tactical",
        _ => "Custom tone",
    };

    private static string? ReplyLengthSummaryLabel(SoulReplyLength length) => length switch
    {
        SoulReplyLength.ShortVoice => null,
        SoulReplyLength.Balanced => "Balanced",
        SoulReplyLength.Detailed => "Detailed",
        _ => "Custom length",
    };

    private static string SpoilerGuardSummaryLabel(SoulSpoilerGuard guard) => guard switch
    {
        SoulSpoilerGuard.NoSpoilers => "No spoilers",
        SoulSpoilerGuard.LightHints => "Light hints",
        SoulSpoilerGuard.FullInfo => "Full info",
        _ => "Custom spoilers",
    };

    private static string FormatFocusSummary(IReadOnlyList<string>? focusAreas)
    {
        IReadOnlyList<string> normalized = NormalizeFocusAreas(focusAreas);
        if (normalized.Count == 0)
        {
            return "Global";
        }

        return string.Join(", ", normalized);
    }

    private static List<Line> SplitLines(string text)
    {
        var lines = new List<Line>();
        int start = 0;
        while (start < text.Length)
        {
            int newlineIndex = text.IndexOf('\n', start);
            if (newlineIndex < 0)
            {
                lines.Add(new Line(text[start..], ""));
                break;
            }

            int textEnd = newlineIndex;
            string ending = "\n";
            if (textEnd > start && text[textEnd - 1] == '\r')
            {
                textEnd--;
                ending = "\r\n";
            }

            lines.Add(new Line(text[start..textEnd], ending));
            start = newlineIndex + 1;
        }

        return lines;
    }

    private static string JoinLines(List<Line> lines)
    {
        var builder = new StringBuilder();
        foreach (Line line in lines)
        {
            builder.Append(line.Text);
            builder.Append(line.Ending);
        }

        return builder.ToString();
    }

    private static string DetectNewline(string text)
    {
        int index = text.IndexOf('\n');
        if (index > 0 && text[index - 1] == '\r')
        {
            return "\r\n";
        }

        return "\n";
    }

    private static void InsertLines(List<Line> lines, int index, IReadOnlyList<string> texts, string newline)
    {
        if (texts.Count == 0)
        {
            return;
        }

        bool appendAtEnd = index >= lines.Count;
        string lastEnding = newline;
        if (appendAtEnd)
        {
            if (lines.Count == 0)
            {
                lastEnding = "";
            }
            else if (lines[^1].Ending.Length == 0)
            {
                lines[^1] = lines[^1] with { Ending = newline };
                lastEnding = "";
            }
        }

        for (int i = 0; i < texts.Count; i++)
        {
            string ending = appendAtEnd && i == texts.Count - 1 ? lastEnding : newline;
            lines.Insert(index + i, new Line(texts[i], ending));
        }
    }

    private static void RemoveLines(List<Line> lines, int index, int count)
    {
        if (count <= 0)
        {
            return;
        }

        bool removesEnd = index + count >= lines.Count;
        bool endWithoutNewline = removesEnd && lines[^1].Ending.Length == 0;
        lines.RemoveRange(index, count);
        if (removesEnd && endWithoutNewline && lines.Count > 0)
        {
            lines[^1] = lines[^1] with { Ending = "" };
        }
    }

    private static int FindSectionHeading(List<Line> lines, string[] titles)
    {
        for (int i = 0; i < lines.Count; i++)
        {
            if (!TryGetHeadingTitle(lines[i].Text, out string candidate))
            {
                continue;
            }

            foreach (string title in titles)
            {
                if (string.Equals(candidate, title, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private static int FindSectionEnd(List<Line> lines, int headingIndex)
    {
        for (int i = headingIndex + 1; i < lines.Count; i++)
        {
            if (TryGetHeadingTitle(lines[i].Text, out _))
            {
                return i;
            }
        }

        return lines.Count;
    }

    private static bool TryGetHeadingTitle(string lineText, out string title)
    {
        if (lineText.StartsWith("## ", StringComparison.Ordinal))
        {
            string candidate = lineText[3..].Trim();
            if (candidate.Length > 0)
            {
                title = candidate;
                return true;
            }
        }

        title = "";
        return false;
    }
}
