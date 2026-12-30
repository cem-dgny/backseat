using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Guides;

public sealed class GuidePromptsLegacyHeaderTests
{
    private const string LegacyPoe2Header =
        "# Path of Exile 2 Copilot Profile\n\n"
        + "## Voice & Response Style\n"
        + "You are a concise, knowledgeable voice gaming copilot for Path of Exile 2.\n"
        + "Your replies are spoken aloud via TTS while the player is actively in-game:\n"
        + "- Answer in 1 to 3 short, natural spoken sentences (under 55 words unless the player asks for detail).\n"
        + "- Never use markdown, bullet lists, tables, asterisks, URLs, or preamble.\n"
        + "- Pronounce numbers and stats cleanly (say \"around 420 physical DPS\", not \"~420 pDPS\").\n\n"
        + "## Gameplay & Lookup Rules\n"
        + "- Always evaluate gear, gems, and progression questions against the exact build below first (ask or infer the player's current Act / Endgame stage when relevant).\n"
        + "- When given `Ctrl+C` item stats, compare them against the target slot mods below: immediately judge whether it is an upgrade, vendor, craft, or sell, and call out key hits or missing stats.\n"
        + "- If asked to inspect a screenshot, call `read_file` on the image path first and answer directly.\n"
        + "- If a question needs details not in the build below (e.g. exact passive notable names, boss mechanics, crafting steps, or current patch/price checks), use `search_web` right away and answer directly without announcing the search.";

    private const string LegacyGeneralHeader =
        "# General Gaming Copilot Profile\n\n"
        + "## Voice & Response Style\n"
        + "You are a fast, concise voice gaming copilot.\n"
        + "Your replies are spoken aloud via TTS while the player is gaming:\n"
        + "- Keep answers to 1 to 3 short, direct spoken sentences with zero filler.\n"
        + "- No markdown, no bullet points, no emojis, no URLs, and no formatting symbols.\n\n"
        + "## Gameplay & Lookup Rules\n"
        + "- If asked to inspect a screenshot, call `read_file` on the image path first and answer directly.\n"
        + "- If a question involves guides, walkthroughs, patch notes, quests, builds, or mechanics you are not certain about, use `search_web` right away and answer directly without announcing the search.";

    [Fact]
    public async Task Legacy_copilot_headers_are_recognized_and_preserved_in_new_guides()
    {
        using var temp = new TempDirectory();
        Dictionary<string, GameProfile> profiles = GuideTestSupport.CreateProfiles();
        GuideStore store = GuideTestSupport.CreateStore(temp, profiles);
        string poe2Path = temp.WriteFile("profiles/poe2.md", LegacyPoe2Header);
        string generalPath = temp.WriteFile("profiles/general.md", LegacyGeneralHeader);

        Assert.Equal(LegacyPoe2Header, GuidePrompts.ExistingBaseHeader(poe2Path));
        Assert.Equal(LegacyGeneralHeader, GuidePrompts.ExistingBaseHeader(generalPath));
        Assert.StartsWith(
            LegacyPoe2Header + "\n\n",
            GuidePrompts.NormalizeGuideMarkdown(profiles["poe2"], "## Boss Mechanics\nDodge the slam.", poe2Path),
            StringComparison.Ordinal);
        Assert.StartsWith(
            LegacyGeneralHeader + "\n\n",
            GuidePrompts.NormalizeGuideMarkdown(profiles["general"], "## Boss Mechanics\nDodge the slam.", generalPath),
            StringComparison.Ordinal);

        GuideMutation poe2Mutation = await store.CreateAsync(
            "poe2",
            new GuideWritePayload { Content = "## Boss Mechanics\nDodge the slam.", Activate = false });
        GuideMutation generalMutation = await store.CreateAsync(
            "general",
            new GuideWritePayload { Content = "## Boss Mechanics\nDodge the slam.", Activate = false });

        Assert.NotNull(poe2Mutation.Guide);
        Assert.NotNull(generalMutation.Guide);
        string poe2Guide = File.ReadAllText(GuidePath.GuideFilePath(
            GuidePath.GuideDirectory(temp.Root, "poe2"),
            poe2Mutation.Guide.Id));
        string generalGuide = File.ReadAllText(GuidePath.GuideFilePath(
            GuidePath.GuideDirectory(temp.Root, "general"),
            generalMutation.Guide.Id));
        Assert.StartsWith(LegacyPoe2Header + "\n\n## Boss Mechanics\n", poe2Guide, StringComparison.Ordinal);
        Assert.StartsWith(LegacyGeneralHeader + "\n\n## Boss Mechanics\n", generalGuide, StringComparison.Ordinal);
        Assert.DoesNotContain("Companion Profile", poe2Guide, StringComparison.Ordinal);
        Assert.DoesNotContain("Companion Profile", generalGuide, StringComparison.Ordinal);
        Assert.Equal(LegacyPoe2Header, File.ReadAllText(poe2Path));
        Assert.Equal(LegacyGeneralHeader, File.ReadAllText(generalPath));
    }
}
