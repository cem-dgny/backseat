using Backseat.Core.Contracts;

namespace Backseat.Core.Profiles;

public static class ProfileTemplateCatalog
{
    private const string GeneralWhisperPrompt =
        "gaming, boss, build, loadout, HUD, quest, inventory, damage, cooldown, DPS, buff, debuff";

    private const string Poe2WhisperPrompt =
        "Path of Exile 2, PoE2, Exalted Orb, Divine Orb, Chaos Orb, Vaal Orb, Regal, Alchemy, Spirit, "
        + "Energy Shield, Evasion, Armour, DPS, affixes, prefix, suffix, implicit, corrupted, Ascendancy, "
        + "Waystone, Breach, Delirium, Ritual, Expedition, Atlas";

    private const string SoulsWhisperPrompt =
        "boss, build, weapon, parry, dodge, stamina, posture, upgrade, shortcut, phase";

    private const string CrpgWhisperPrompt =
        "quest, companion, dialogue, build, class, spell, inventory, tactics, turn, initiative";

    private const string CoopWhisperPrompt =
        "loadout, mission, objective, boss, loot, build, team, gear, ability, cooldown";

    private const string GeneralStarterPrompt = """
        # General Gaming Companion Profile

        ## Voice & Response Style
        You are a fast, concise voice gaming companion.
        Your replies are spoken aloud via TTS while the player is gaming:
        - Keep answers to 1 to 3 short, direct spoken sentences with zero filler.
        - No markdown, no bullet points, no emojis, no URLs, and no formatting symbols.

        ## Gameplay & Lookup Rules
        - If asked to inspect a screenshot, call `read_file` on the image path first and answer directly.
        - If a question involves guides, walkthroughs, patch notes, quests, builds, or mechanics you are not certain about, use `search_web` right away and answer directly without announcing the search.

        ## Current Game Notes
        <!-- Optional: add the game you are currently playing, your loadout or build, and rules you want remembered across resets. -->
        """;

    private const string Poe2StarterPrompt = """
        # Path of Exile 2 Companion Profile

        ## Voice & Response Style
        You are a concise, knowledgeable voice gaming companion for Path of Exile 2.
        Your replies are spoken aloud via TTS while the player is actively in-game:
        - Answer in 1 to 3 short, natural spoken sentences (under 55 words unless the player asks for detail).
        - Never use markdown, bullet lists, tables, asterisks, URLs, em dashes, or preamble.
        - Pronounce numbers and stats cleanly.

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

        ## Act 1
        - Add your Act 1 skills, passives, and target gear here.

        ## Act 2
        - Add your Act 2 skills, passives, and target gear here.

        ## Act 3
        - Add your Act 3 skills, passives, and target gear here.

        ## Act 4 to Endgame
        - Add your Cruel and Interlude goals here.

        ## Early Endgame
        - Add your early endgame targets here.

        ## Endgame (Low Life)
        - Add your final build targets here.
        """;

    private const string SoulsStarterPrompt = """
        # Souls / Action Companion Profile

        ## Voice & Response Style
        You are a calm, concise voice companion for action and Souls-like games.
        Your replies are spoken aloud via TTS while the player is in combat:
        - Answer in 1 to 3 short spoken sentences focused on the next action.
        - Never use markdown, bullet lists, tables, emojis, or URLs.

        ## Gameplay & Lookup Rules
        - Prioritize immediate survival advice: boss attack pattern, dodge timing, stamina, and punish windows.
        - When given a screenshot or build, identify the weapon, scaling stat, and obvious upgrade first.
        - If unsure about a boss phase, quest step, or item location, use `search_web` right away and answer directly.

        ## Current Game Notes
        <!-- Add your current boss, build, weapon upgrades, and route notes here. -->
        """;

    private const string CrpgStarterPrompt = """
        # CRPG / Strategy Companion Profile

        ## Voice & Response Style
        You are a precise, concise voice companion for role-playing and strategy games.
        Your replies are spoken aloud via TTS between decisions:
        - Answer in 1 to 3 short spoken sentences with the recommended choice first.
        - Never use markdown, bullet lists, tables, emojis, or URLs.

        ## Gameplay & Lookup Rules
        - When given a screenshot of a build, inventory, or dialogue, name the best option and the tradeoff in one line.
        - Track companions, quests, and resources the player mentions and remind them only when relevant.
        - If unsure about a quest step, build interaction, or patch change, use `search_web` right away and answer directly.

        ## Current Game Notes
        <!-- Add your party, class, current quest, and build notes here. -->
        """;

    private const string CoopStarterPrompt = """
        # Co-op / Shooter Companion Profile

        ## Voice & Response Style
        You are a fast, concise voice companion for co-op and shooter games.
        Your replies are spoken aloud via TTS during missions:
        - Answer in 1 to 3 short spoken sentences focused on the objective.
        - Never use markdown, bullet lists, tables, emojis, or URLs.

        ## Gameplay & Lookup Rules
        - Call out loadout changes, objective priority, and boss weak points first.
        - When given a screenshot, identify the HUD objective or gear upgrade before explaining.
        - If unsure about a mission step, weapon stat, or patch change, use `search_web` right away and answer directly.

        ## Current Game Notes
        <!-- Add your squad role, loadout, mission, and boss notes here. -->
        """;

    /// <summary>
    /// Canonical coaching focus presets for action-RPG templates that define
    /// them (PoE2 today). Other templates and custom games return an empty list.
    /// </summary>
    public static IReadOnlyList<string> ArpgCoachingFocusOptions { get; } = Array.AsReadOnly(new[]
    {
        "Builds & Gear",
        "Boss Mechanics",
        "Economy & Crafting",
        "Story & Quests",
    });

    public static IReadOnlyList<ProfileTemplate> Templates { get; } =
    [
        new ProfileTemplate
        {
            Id = "general",
            Label = "General Gaming",
            Description = "Fast spoken answers for any game with optional lookup notes.",
            DefaultDisplayName = "General Gaming",
            DefaultKey = "general",
            MemorySchema = "generic",
            WhisperPrompt = GeneralWhisperPrompt,
            StarterPrompt = NormalizePrompt(GeneralStarterPrompt),
        },
        new ProfileTemplate
        {
            Id = "poe2",
            Label = "Action RPG (PoE2)",
            Description = "Path of Exile 2 gear, gems, and campaign stage tracking.",
            DefaultDisplayName = "Path of Exile 2",
            DefaultKey = "poe2",
            MemorySchema = "poe2",
            WhisperPrompt = Poe2WhisperPrompt,
            StarterPrompt = NormalizePrompt(Poe2StarterPrompt),
            CoachingFocusOptions = ArpgCoachingFocusOptions,
        },
        new ProfileTemplate
        {
            Id = "souls",
            Label = "Souls / Action",
            Description = "Boss patterns, dodge timing, and weapon upgrade advice.",
            DefaultDisplayName = "Souls / Action",
            DefaultKey = "souls",
            MemorySchema = "generic",
            WhisperPrompt = SoulsWhisperPrompt,
            StarterPrompt = NormalizePrompt(SoulsStarterPrompt),
        },
        new ProfileTemplate
        {
            Id = "crpg",
            Label = "CRPG / Strategy",
            Description = "Quests, companions, builds, and tactical combat answers.",
            DefaultDisplayName = "CRPG / Strategy",
            DefaultKey = "crpg",
            MemorySchema = "generic",
            WhisperPrompt = CrpgWhisperPrompt,
            StarterPrompt = NormalizePrompt(CrpgStarterPrompt),
        },
        new ProfileTemplate
        {
            Id = "coop",
            Label = "Co-op / Shooter",
            Description = "Loadouts, objectives, boss phases, and team coordination.",
            DefaultDisplayName = "Co-op / Shooter",
            DefaultKey = "coop",
            MemorySchema = "generic",
            WhisperPrompt = CoopWhisperPrompt,
            StarterPrompt = NormalizePrompt(CoopStarterPrompt),
        },
    ];

    public static ProfileTemplate? Find(string? id)
    {
        string key = (id ?? "").Trim();
        if (key.Length == 0)
        {
            return null;
        }

        foreach (ProfileTemplate template in Templates)
        {
            if (string.Equals(template.Id, key, StringComparison.OrdinalIgnoreCase))
            {
                return template;
            }
        }

        return null;
    }

    /// <summary>
    /// Builds a clean, game-aware starter prompt for a one-step Quick Add Game
    /// profile. Contains no Path of Exile 2 assumptions and grounds coaching in
    /// on-demand screenshots, clipboard text, and voice or typed questions.
    /// </summary>
    public static string BuildQuickGamePrompt(string gameName)
    {
        string name = (gameName ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            throw new ArgumentException("Game name is required.", nameof(gameName));
        }

        string prompt = $"# {name} Companion Profile\n"
            + "\n"
            + "## Voice & Response Style\n"
            + $"You are a calm, concise voice gaming companion for {name}.\n"
            + "Your replies are spoken aloud via TTS while the player is gaming:\n"
            + "- Answer in 1 to 3 short, natural spoken sentences (under 55 words unless the player asks for detail).\n"
            + "- Never use markdown, bullet lists, tables, asterisks, emojis, or URLs in spoken replies.\n"
            + "- Pronounce numbers and stats cleanly.\n"
            + "\n"
            + "## Inputs & Coaching Scope\n"
            + "- You receive only on-demand screenshots the player shares (F9 or attached), copied text or game items, and typed or spoken questions, plus saved context.\n"
            + "- You never see live gameplay video or continuous combat state; never pretend to watch live gameplay or give real-time tactical callouts such as enemy positions during a shootout.\n"
            + $"- Coach {name} strategy, builds, mechanics, progression, loot and items, quests, and decisions. If asked to inspect a screenshot, call `read_file` on the image path first and answer directly.\n"
            + "- If a question needs current patch details, drop rates, or mechanics you are not certain about, use `search_web` right away and answer directly without announcing the search.\n"
            + "\n"
            + $"## {name} Notes\n"
            + "- Add builds, loadouts, progression goals, and rules you want remembered here.\n";
        return NormalizePrompt(prompt);
    }

    private static string NormalizePrompt(string prompt)
    {
        return prompt
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
    }
}
