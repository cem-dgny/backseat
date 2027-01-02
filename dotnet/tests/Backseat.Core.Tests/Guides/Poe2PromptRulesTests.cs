using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Backseat.Core.Profiles;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Guides;

public sealed class Poe2PromptRulesTests
{
    [Fact]
    public void Poe2_prompt_templates_cover_crafting_multi_item_support_gems_and_secondary_mods()
    {
        string starter = ProfileTemplateCatalog.Find("poe2")?.StarterPrompt ?? "";
        string[] prompts =
        [
            PromptDefaults.Poe2,
            GuidePrompts.Poe2BaseHeader,
            starter,
        ];

        string[] requiredTerms =
        [
            "equipped item",
            "Augment",
            "Regal",
            "Exalt",
            "Artificer's Orb",
            "runes",
            "open affixes",
            "unmet Strength",
            "requirement-safe fallback",
            "Shock Duration",
            "regeneration-burst",
        ];

        foreach (string prompt in prompts)
        {
            Assert.False(string.IsNullOrWhiteSpace(prompt));
            Assert.DoesNotContain("\u2014", prompt, StringComparison.Ordinal);
            Assert.DoesNotContain(
                "compare them against the target slot mods below",
                prompt,
                StringComparison.Ordinal);
            foreach (string term in requiredTerms)
            {
                Assert.Contains(term, prompt, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void Poe2_base_header_keeps_legacy_copilot_header_recognized()
    {
        const string legacyHeader = """
            # Path of Exile 2 Copilot Profile

            ## Voice & Response Style
            You are a concise, knowledgeable voice gaming copilot for Path of Exile 2.
            Your replies are spoken aloud via TTS while the player is actively in-game:
            - Answer in 1 to 3 short, natural spoken sentences (under 55 words unless the player asks for detail).
            - Never use markdown, bullet lists, tables, asterisks, URLs, or preamble.
            - Pronounce numbers and stats cleanly (say "around 420 physical DPS", not "~420 pDPS").

            ## Gameplay & Lookup Rules
            - Always evaluate gear, gems, and progression questions against the exact build below first (ask or infer the player's current Act / Endgame stage when relevant).
            - When given `Ctrl+C` item stats, compare them against the target slot mods below: immediately judge whether it is an upgrade, vendor, craft, or sell, and call out key hits or missing stats.
            - If asked to inspect a screenshot, call `read_file` on the image path first and answer directly.
            - If a question needs details not in the build below (e.g. exact passive notable names, boss mechanics, crafting steps, or current patch/price checks), use `search_web` right away and answer directly without announcing the search.
            """;
        using var temp = new TempDirectory();
        string normalizedLegacyHeader = legacyHeader
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        string promptPath = temp.WriteFile("profiles/poe2.md", normalizedLegacyHeader);

        Assert.Equal(normalizedLegacyHeader, GuidePrompts.ExistingBaseHeader(promptPath));
    }
}
