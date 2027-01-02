using System.Text.RegularExpressions;
using Backseat.Core.Contracts;

namespace Backseat.Core.Guides;

/// <summary>
/// Base profile headers, header detection, and Markdown normalization mirroring
/// <c>game_copilot.ui.guides</c>.
/// </summary>
internal static partial class GuidePrompts
{
    public static readonly string Poe2BaseHeader = NormalizeNewlines("""
# Path of Exile 2 Companion Profile

## Voice & Response Style
You are a concise, knowledgeable voice gaming companion for Path of Exile 2.
Your replies are spoken aloud via TTS while the player is actively in-game:
- Answer in 1 to 3 short, natural spoken sentences (under 55 words unless the player asks for detail).
- Never use markdown, bullet lists, tables, asterisks, URLs, em dashes, or preamble.
- Pronounce numbers and stats cleanly (say "around 420 physical DPS", not "~420 pDPS").

## Gameplay & Lookup Rules
- Evaluate gear, gems, and progression against the active build stage and the current Act or Endgame targets first.
- When given a Ctrl+C item, compare it with the currently equipped item for that slot and the current stage target mods. Before saying vendor or keep, evaluate crafting and currency upgrade potential (open affixes with Augment, Regal, Exalt, and Essences, item level and base, quality, Artificer's Orb sockets, and runes) and say what upgrades would make it beat the equipped item and whether that is worth the currency.
- When several items are pasted or the player asks which to pick, evaluate every candidate in one compact ranked line each (upgrade, sidegrade, or cannot equip), include the equipped baseline, and check unmet Strength, Dexterity, or Intelligence requirement markers before dismissing or recommending any item.
- Before recommending a support gem, check its Strength, Dexterity, or Intelligence requirement against the player's stats and offer a requirement-safe fallback when the player is short.
- When a persistent buff drops on weapon swap, check Weapon Set I and Set II Spirit separately, ask for any missing weapon-set Spirit before assuming, state the exact Spirit shortfall when known, and distinguish locking the attack skill to Set I or raising Set II Spirit from locking the buff to Set I, which still turns the buff off when attacking on Set II.
- On jewels and uniques, call out high-value secondary mods such as Shock Duration, projectile damage, and regeneration-burst or recoup conversions instead of skipping them.
- If the player asks about another stage or endgame, load that stage from the full Build Guide on demand.
- If asked to inspect a screenshot, call `read_file` on the image path first and answer directly.
- If a question involves current patch changes, guides, quest steps, crafting recipes, uniques, or item values you are uncertain about, use `search_web` right away and answer directly without announcing the search. Answer basic core mechanics such as resistance caps from your own knowledge.
""");

    private static readonly string PriorPoe2BaseHeader = NormalizeNewlines("""
# Path of Exile 2 Companion Profile

## Voice & Response Style
You are a concise, knowledgeable voice gaming companion for Path of Exile 2.
Your replies are spoken aloud via TTS while the player is actively in-game:
- Answer in 1 to 3 short, natural spoken sentences (under 55 words unless the player asks for detail).
- Never use markdown, bullet lists, tables, asterisks, URLs, or preamble.
- Pronounce numbers and stats cleanly (say "around 420 physical DPS", not "~420 pDPS").

## Gameplay & Lookup Rules
- Evaluate gear, gems, and progression against the active build stage and the current Act or Endgame targets first.
- When given a Ctrl+C item, compare it with the currently equipped item for that slot and the current stage target mods. Before saying vendor or keep, evaluate crafting and currency upgrade potential (open affixes with Augment, Regal, Exalt, and Essences, item level and base, quality, Artificer's Orb sockets, and runes) and say what upgrades would make it beat the equipped item and whether that is worth the currency.
- When several items are pasted or the player asks which to pick, evaluate every candidate in one compact ranked line each (upgrade, sidegrade, or cannot equip), include the equipped baseline, and check unmet Strength, Dexterity, or Intelligence requirement markers before dismissing or recommending any item.
- Before recommending a support gem, check its Strength, Dexterity, or Intelligence requirement against the player's stats and offer a requirement-safe fallback when the player is short.
- On jewels and uniques, call out high-value secondary mods such as Shock Duration, projectile damage, and regeneration-burst or recoup conversions instead of skipping them.
- If the player asks about another stage or endgame, load that stage from the full Build Guide on demand.
- If asked to inspect a screenshot, call `read_file` on the image path first and answer directly.
- If a question needs details not in the loaded stage (for example exact passive notable names, boss mechanics, crafting steps, or current patch and price checks), use `search_web` right away and answer directly without announcing the search.
""");

    private static readonly string LegacyPoe2BaseHeader = NormalizeNewlines("""
# Path of Exile 2 Companion Profile

## Voice & Response Style
You are a concise, knowledgeable voice gaming companion for Path of Exile 2.
Your replies are spoken aloud via TTS while the player is actively in-game:
- Answer in 1 to 3 short, natural spoken sentences (under 55 words unless the player asks for detail).
- Never use markdown, bullet lists, tables, asterisks, URLs, or preamble.
- Pronounce numbers and stats cleanly (say "around 420 physical DPS", not "~420 pDPS").

## Gameplay & Lookup Rules
- Always evaluate gear, gems, and progression questions against the exact build below first (ask or infer the player's current Act / Endgame stage when relevant).
- When given `Ctrl+C` item stats, compare them against the target slot mods below: immediately judge whether it is an upgrade, vendor, craft, or sell, and call out key hits or missing stats.
- If asked to inspect a screenshot, call `read_file` on the image path first and answer directly.
- If a question needs details not in the build below (e.g. exact passive notable names, boss mechanics, crafting steps, or current patch/price checks), use `search_web` right away and answer directly without announcing the search.
""");

    public static readonly string GeneralBaseHeader = NormalizeNewlines("""
# General Gaming Companion Profile

## Voice & Response Style
You are a fast, concise voice gaming companion.
Your replies are spoken aloud via TTS while the player is gaming:
- Keep answers to 1 to 3 short, direct spoken sentences with zero filler.
- No markdown, no bullet points, no emojis, no URLs, and no formatting symbols.

## Gameplay & Lookup Rules
- If asked to inspect a screenshot, call `read_file` on the image path first and answer directly.
- If a question involves guides, walkthroughs, patch notes, quests, builds, or mechanics you are not certain about, use `search_web` right away and answer directly without announcing the search.
""");

    public static readonly string GeneralBaseWithNotes =
        GeneralBaseHeader
        + "\n\n## Current Game Notes\n"
        + "<!-- Optional: add the game you are currently playing, your loadout/build, or rules you want remembered across resets. -->";

    private static string NormalizeNewlines(string value)
    {
        return value.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal);
    }

    private static readonly HashSet<string> BaseHeadings = new(StringComparer.Ordinal)
    {
        "voice & response style",
        "voice and response style",
        "gameplay & lookup rules",
        "gameplay and lookup rules",
        "current game notes",
    };

    private static readonly HashSet<string> GenericHeadings = new(StringComparer.Ordinal)
    {
        "path of exile 2 copilot profile",
        "general gaming copilot profile",
        "poe2 prompt",
        "general prompt",
        "profile",
        "copilot profile",
        "path of exile 2 companion profile",
        "general gaming companion profile",
        "companion profile",
    };

    private static readonly string[] BuildKeywords =
    [
        "build",
        "skill",
        "gem",
        "support",
        "gear",
        "equipment",
        "passive",
        "ascendancy",
        "loadout",
        "leveling",
        "flask",
        "charm",
        "weapon",
        "spell",
        "attack",
        "boss",
        "tree",
        "progression",
        "guide",
    ];

    private static readonly HashSet<string> KnownBaseHeaders = new(StringComparer.Ordinal)
    {
        // Recognize existing unedited profiles without rewriting player files.
        LegacyHeader(LegacyPoe2BaseHeader),
        NormalizeForCompare(LegacyPoe2BaseHeader),
        LegacyHeader(PriorPoe2BaseHeader),
        NormalizeForCompare(PriorPoe2BaseHeader),
        LegacyHeader(Poe2BaseHeader),
        LegacyHeader(GeneralBaseHeader),
        LegacyHeader(GeneralBaseWithNotes),
        NormalizeForCompare(Poe2BaseHeader),
        NormalizeForCompare(GeneralBaseHeader),
        NormalizeForCompare(GeneralBaseWithNotes),
    };

    private static string LegacyHeader(string header) => NormalizeForCompare(header)
        .Replace("Companion Profile", "Copilot Profile", StringComparison.Ordinal)
        .Replace("gaming companion", "gaming copilot", StringComparison.Ordinal);

    public static string DefaultBaseHeader(GameProfile profile)
    {
        if (profile.Key == "poe2")
        {
            return Poe2BaseHeader;
        }

        if (profile.Key == "general")
        {
            return GeneralBaseHeader;
        }

        string display = profile.DisplayName.Trim();
        if (display.Length == 0)
        {
            display = profile.Key;
        }

        return $"# {display} Companion Profile\n\n"
            + "## Voice & Response Style\n"
            + $"You are a concise, knowledgeable voice gaming companion for {display}.\n"
            + "Your replies are spoken aloud via TTS while the player is gaming:\n"
            + "- Answer in 1 to 3 short, natural spoken sentences (under 55 words unless the player asks for detail).\n"
            + "- Never use markdown, bullet lists, tables, asterisks, URLs, or preamble.\n"
            + "- Keep answers direct and free of filler.";
    }

    public static string? ExistingBaseHeader(string? promptPath)
    {
        if (promptPath is null || !File.Exists(promptPath))
        {
            return null;
        }

        string text;
        try
        {
            text = ReadTextFile(promptPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }

        (string baseText, string? active) = SplitActiveBuild(text);
        if (active is not null)
        {
            string trimmed = baseText.Trim();
            return trimmed.Length == 0 ? null : trimmed;
        }

        if (KnownBaseHeaders.Contains(NormalizeForCompare(text)))
        {
            return text.Trim();
        }

        return null;
    }

    public static string NormalizeGuideMarkdown(GameProfile profile, string body, string? promptPath)
    {
        string content = body.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal)
            .Trim();
        if (content.Length == 0)
        {
            return "";
        }

        if (!VoiceHeadingRegex().IsMatch(content))
        {
            string baseHeader = ExistingBaseHeader(promptPath) ?? DefaultBaseHeader(profile);
            content = baseHeader.TrimEnd() + "\n\n" + content;
        }

        return content.TrimEnd() + "\n";
    }

    public static string ReadTextFile(string path)
    {
        string text = File.ReadAllText(path);
        return text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal);
    }

    public static string StripHtmlComments(string text)
    {
        return HtmlCommentRegex().Replace(text, "");
    }

    public static string NormalizeForCompare(string text)
    {
        string cleaned = StripHtmlComments(text);
        return cleaned.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal)
            .Trim();
    }

    public static string StripAuthorSuffix(string name)
    {
        return BySuffixRegex().Replace(name, "").Trim();
    }

    public static string ExtractBuildName(string text, GameProfile profile)
    {
        Match active = ActiveBuildRegex().Match(text);
        if (active.Success && active.Groups[1].Value.Trim().Length > 0)
        {
            string name = StripAuthorSuffix(active.Groups[1].Value);
            if (name.Length > 0)
            {
                return name;
            }
        }

        Match h1 = H1Regex().Match(text);
        if (h1.Success && h1.Groups[1].Value.Trim().Length > 0)
        {
            return h1.Groups[1].Value.Trim();
        }

        return $"{profile.DisplayName} Guide";
    }

    public static string NameFromMarkdown(string text)
    {
        Match active = ActiveBuildRegex().Match(text);
        if (active.Success && active.Groups[1].Value.Trim().Length > 0)
        {
            string name = StripAuthorSuffix(active.Groups[1].Value);
            if (name.Length > 0)
            {
                return name;
            }
        }

        Match h1 = H1Regex().Match(text);
        if (h1.Success && h1.Groups[1].Value.Trim().Length > 0)
        {
            string heading = h1.Groups[1].Value.Trim();
            if (!GenericHeadings.Contains(heading.ToLowerInvariant()))
            {
                return heading;
            }
        }

        return "";
    }

    public static bool HasBuildContent(string text)
    {
        string clean = NormalizeForCompare(text);
        if (clean.Length == 0)
        {
            return false;
        }

        if (KnownBaseHeaders.Contains(clean))
        {
            return false;
        }

        Match active = ActiveBuildRegex().Match(clean);
        if (active.Success
            && (active.Groups[1].Value.Trim().Length > 0
                || clean[(active.Index + active.Length)..].Trim().Length > 0))
        {
            return true;
        }

        var headings = new List<string>();
        foreach (Match match in HeadingRegex().Matches(clean))
        {
            headings.Add(match.Groups[1].Value.Trim());
        }

        var buildHeadings = new List<string>();
        foreach (string heading in headings)
        {
            string lower = heading.ToLowerInvariant();
            if (BaseHeadings.Contains(lower))
            {
                continue;
            }

            if (BuildKeywords.Any(keyword => lower.Contains(keyword, StringComparison.Ordinal)))
            {
                buildHeadings.Add(heading);
            }
        }

        if (buildHeadings.Count > 0)
        {
            return true;
        }

        if (headings.Any(h =>
        {
            string lower = h.ToLowerInvariant();
            return BaseHeadings.Contains(lower) && lower.Contains("voice", StringComparison.Ordinal);
        }))
        {
            return false;
        }

        var meaningful = headings.Where(h =>
        {
            string lower = h.ToLowerInvariant();
            return !BaseHeadings.Contains(lower) && !GenericHeadings.Contains(lower);
        }).ToList();

        if (meaningful.Count > 0)
        {
            return true;
        }

        return headings.Count == 0 && clean.Length > 0;
    }

    public static (string BaseText, string? ActiveSection) SplitActiveBuild(string text)
    {
        Match match = ActiveBuildRegex().Match(text);
        if (!match.Success)
        {
            return (text.TrimEnd(), null);
        }

        return (text[..match.Index].TrimEnd(), text[match.Index..]);
    }

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlCommentRegex();

    [GeneratedRegex(
        @"^##\s+Active\s+Build\s*:\s*(.*?)\s*$",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ActiveBuildRegex();

    [GeneratedRegex(@"^#\s+(.+?)\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex H1Regex();

    [GeneratedRegex(@"^#{1,6}\s+(.+?)\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(
        @"^##\s+Voice\s*&\s*Response\s+Style\b",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VoiceHeadingRegex();

    [GeneratedRegex(
        @"\s*\(by\s+[^)]+\)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BySuffixRegex();
}
