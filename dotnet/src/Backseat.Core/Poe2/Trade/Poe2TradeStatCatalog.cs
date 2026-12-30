// Verified official Path of Exile 2 Trade2 API snapshot source and date:
// GGG Trade2 data endpoints api/trade2/data/stats, api/trade2/data/filters,
// and api/trade2/data/leagues, captured 2026-12-28 for Patch 1.0.0 league
// "Conquerors of Wraeclast". Every stat ID, category option, filter group,
// stat label, and unit in this catalog comes from that verified snapshot.
// Do not add guessed or unverified IDs.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace Backseat.Core.Poe2.Trade;

/// <summary>
/// How a normalized stat threshold is phrased in trade query values and UI pills.
/// </summary>
public enum Poe2TradeStatUnit
{
    Flat = 0,

    Percent = 1,

    SkillLevel = 2,
}

/// <summary>
/// Offline item category definition with its trade option and voice aliases.
/// </summary>
public sealed record Poe2TradeCategoryDefinition(
    string Option,
    string Label,
    IReadOnlyList<string> Aliases);

/// <summary>
/// Offline stat filter definition with its trade stat id, labels, unit, and voice aliases.
/// </summary>
public sealed record Poe2TradeStatDefinition(
    string StatId,
    string DisplayLabel,
    string PillLabel,
    Poe2TradeStatUnit Unit,
    IReadOnlyList<string> Aliases);

/// <summary>
/// Offline, deterministic, zero-network catalog of verified PoE2 Trade2 stat
/// filter ids, item categories, rarities, and currencies with natural voice
/// synonyms. Used by the parser and link builder without any HTTP access.
/// </summary>
public static class Poe2TradeStatCatalog
{
    private static readonly Poe2TradeCategoryDefinition[] CategoryDefinitions =
    [
        CreateCategory("armour.helmet", "Helmet", "helmet", "helmets", "helm", "helms", "headgear"),
        CreateCategory(
            "armour.chest",
            "Body Armour",
            "body armour",
            "body armor",
            "body armours",
            "body armors",
            "chest",
            "chests",
            "chest armour",
            "chest armor",
            "chestpiece",
            "chest piece",
            "torso"),
        CreateCategory("armour.gloves", "Gloves", "gloves", "glove", "gauntlets", "gauntlet"),
        CreateCategory("armour.boots", "Boots", "boots", "boot", "shoes", "shoe", "footwear"),
        CreateCategory("armour.shield", "Shield", "shield", "shields"),
        CreateCategory("armour.focus", "Focus", "focus", "foci", "spirit shield", "spirit shields"),
        CreateCategory("armour.quiver", "Quiver", "quiver", "quivers"),
        CreateCategory("armour.buckler", "Buckler", "buckler", "bucklers"),
        CreateCategory("accessory.ring", "Ring", "ring", "rings", "band", "bands"),
        CreateCategory(
            "accessory.amulet",
            "Amulet",
            "amulet",
            "amulets",
            "necklace",
            "necklaces",
            "pendant",
            "pendants",
            "neck"),
        CreateCategory("accessory.belt", "Belt", "belt", "belts", "sash", "sashes", "waist"),
        CreateCategory("weapon.bow", "Bow", "bow", "bows", "longbow", "longbows", "shortbow", "shortbows"),
        CreateCategory("weapon.crossbow", "Crossbow", "crossbow", "crossbows", "xbow", "xbows"),
        CreateCategory("weapon.staff", "Staff", "staff", "staves"),
        CreateCategory("weapon.wand", "Wand", "wand", "wands"),
        CreateCategory(
            "weapon.warstaff",
            "Quarterstaff",
            "quarterstaff",
            "quarterstaffs",
            "quarterstaves",
            "quarter staff",
            "quarter staves",
            "warstaff",
            "warstaves",
            "monk staff",
            "monk staves"),
        CreateCategory("weapon.sceptre", "Sceptre", "sceptre", "sceptres", "scepter", "scepters"),
        CreateCategory(
            "weapon.onemace",
            "One Handed Mace",
            "one handed mace",
            "one handed maces",
            "one hand mace",
            "one-handed mace",
            "1h mace",
            "one mace",
            "mace",
            "maces"),
        CreateCategory(
            "weapon.twomace",
            "Two Handed Mace",
            "two handed mace",
            "two handed maces",
            "two hand mace",
            "two-handed mace",
            "2h mace",
            "maul",
            "mauls"),
        CreateCategory("weapon.spear", "Spear", "spear", "spears", "javelin", "javelins"),
        CreateCategory(
            "weapon.onemelee",
            "One Handed Melee",
            "one handed melee",
            "one hand melee",
            "one-handed melee",
            "one handed melee weapon",
            "one handed melee weapons",
            "1h melee",
            "one handed weapon",
            "one handed weapons",
            "one hand weapon",
            "one-hand weapon",
            "1h weapon",
            "one handed",
            "one-hand"),
        CreateCategory(
            "weapon.twomelee",
            "Two Handed Melee",
            "two handed melee",
            "two hand melee",
            "two-handed melee",
            "two handed melee weapon",
            "two handed melee weapons",
            "2h melee",
            "two handed weapon",
            "two handed weapons",
            "two hand weapon",
            "two-hand weapon",
            "2h weapon",
            "two handed",
            "two-hand"),
        CreateCategory(
            "weapon.onesword",
            "One Handed Sword",
            "one handed sword",
            "one hand sword",
            "one-handed sword",
            "1h sword",
            "sword",
            "swords"),
        CreateCategory(
            "weapon.twosword",
            "Two Handed Sword",
            "two handed sword",
            "two hand sword",
            "two-handed sword",
            "2h sword",
            "longsword",
            "longswords"),
        CreateCategory(
            "weapon.oneaxe",
            "One Handed Axe",
            "one handed axe",
            "one hand axe",
            "one-handed axe",
            "1h axe",
            "axe",
            "axes"),
        CreateCategory(
            "weapon.twoaxe",
            "Two Handed Axe",
            "two handed axe",
            "two hand axe",
            "two-handed axe",
            "2h axe",
            "waraxe",
            "waraxes"),
        CreateCategory("weapon.flail", "Flail", "flail", "flails"),
        CreateCategory("weapon.claw", "Claw", "claw", "claws"),
        CreateCategory("weapon.dagger", "Dagger", "dagger", "daggers"),
        CreateCategory("jewel", "Jewel", "jewel", "jewels"),
        CreateCategory("flask", "Flask", "flask", "flasks", "potion", "potions"),
        CreateCategory("flask.charm", "Charm", "charm", "charms"),
        CreateCategory("map.waystone", "Waystone", "waystone", "waystones", "map waystone", "map waystones"),
    ];

    private static readonly Poe2TradeStatDefinition[] StatDefinitions =
    [
        CreateStat(
            "explicit.stat_3299347043",
            "# to maximum Life",
            "Life",
            Poe2TradeStatUnit.Flat,
            "life",
            "max life",
            "maximum life",
            "hp",
            "max hp",
            "maximum hp",
            "life roll",
            "flat life",
            "to maximum life"),
        CreateStat(
            "explicit.stat_1050105434",
            "# to maximum Mana",
            "Mana",
            Poe2TradeStatUnit.Flat,
            "mana",
            "max mana",
            "maximum mana",
            "mp",
            "max mp",
            "mana pool",
            "to maximum mana"),
        CreateStat(
            "explicit.stat_3981240776",
            "# to Spirit",
            "Spirit",
            Poe2TradeStatUnit.Flat,
            "spirit",
            "max spirit",
            "maximum spirit",
            "to spirit"),
        CreateStat(
            "explicit.stat_3489782002",
            "# to maximum Energy Shield",
            "Energy Shield",
            Poe2TradeStatUnit.Flat,
            "energy shield",
            "maximum energy shield",
            "max energy shield",
            "es",
            "max es",
            "flat es",
            "to maximum energy shield"),
        CreateStat(
            "explicit.stat_4052037485",
            "# to maximum Energy Shield (Local)",
            "Energy Shield (Local)",
            Poe2TradeStatUnit.Flat,
            "local energy shield",
            "local es",
            "local maximum energy shield"),
        CreateStat(
            "explicit.stat_4015621042",
            "#% increased Energy Shield",
            "Energy Shield %",
            Poe2TradeStatUnit.Percent,
            "increased energy shield",
            "increased es",
            "energy shield %",
            "es %"),
        CreateStat(
            "explicit.stat_809229260",
            "# to Armour",
            "Armour",
            Poe2TradeStatUnit.Flat,
            "armour",
            "armor",
            "armour rating",
            "armor rating",
            "flat armour",
            "flat armor",
            "to armour"),
        CreateStat(
            "explicit.stat_3484657501",
            "# to Armour (Local)",
            "Armour (Local)",
            Poe2TradeStatUnit.Flat,
            "local armour",
            "local armor",
            "local armour rating",
            "local armor rating"),
        CreateStat(
            "explicit.stat_2866361420",
            "#% increased Armour",
            "Armour %",
            Poe2TradeStatUnit.Percent,
            "increased armour",
            "increased armor",
            "inc armour",
            "inc armor",
            "armour %",
            "armor %"),
        CreateStat(
            "explicit.stat_1062208444",
            "#% increased Armour (Local)",
            "Armour % (Local)",
            Poe2TradeStatUnit.Percent,
            "local increased armour",
            "increased local armour",
            "local increased armor",
            "increased local armor",
            "local armour %",
            "local armor %"),
        CreateStat(
            "explicit.stat_2144192055",
            "# to Evasion Rating",
            "Evasion",
            Poe2TradeStatUnit.Flat,
            "evasion",
            "evasion rating",
            "eva",
            "flat evasion",
            "to evasion rating"),
        CreateStat(
            "explicit.stat_53045048",
            "# to Evasion Rating (Local)",
            "Evasion (Local)",
            Poe2TradeStatUnit.Flat,
            "local evasion",
            "local evasion rating",
            "local flat evasion"),
        CreateStat(
            "explicit.stat_2106365538",
            "#% increased Evasion Rating",
            "Evasion %",
            Poe2TradeStatUnit.Percent,
            "increased evasion",
            "increased evasion rating",
            "inc evasion",
            "evasion %",
            "evasion rating %"),
        CreateStat(
            "explicit.stat_124859000",
            "#% increased Evasion Rating (Local)",
            "Evasion % (Local)",
            Poe2TradeStatUnit.Percent,
            "local increased evasion",
            "increased local evasion",
            "local evasion %",
            "local increased evasion rating"),
        CreateStat(
            "explicit.stat_3372524247",
            "#% to Fire Resistance",
            "Fire Resistance",
            Poe2TradeStatUnit.Percent,
            "fire res",
            "fire resistance",
            "fire resist",
            "fire resists",
            "fireres",
            "fire resistance %"),
        CreateStat(
            "explicit.stat_4220027924",
            "#% to Cold Resistance",
            "Cold Resistance",
            Poe2TradeStatUnit.Percent,
            "cold res",
            "cold resistance",
            "cold resist",
            "cold resists",
            "coldres"),
        CreateStat(
            "explicit.stat_1671376347",
            "#% to Lightning Resistance",
            "Lightning Resistance",
            Poe2TradeStatUnit.Percent,
            "lightning res",
            "lightning resistance",
            "lightning resist",
            "lightning resists",
            "light res",
            "lightres"),
        CreateStat(
            "explicit.stat_2923486259",
            "#% to Chaos Resistance",
            "Chaos Resistance",
            Poe2TradeStatUnit.Percent,
            "chaos res",
            "chaos resistance",
            "chaos resist",
            "chaos resists",
            "chaosres"),
        CreateStat(
            "explicit.stat_2901986750",
            "#% to all Elemental Resistances",
            "All Elemental Res",
            Poe2TradeStatUnit.Percent,
            "all elemental res",
            "all elemental resistance",
            "all elemental resistances",
            "all elemental resists",
            "all res",
            "all resistance",
            "all resistances",
            "all resists",
            "all ele res",
            "all ele resistance",
            "all element res"),
        CreateStat(
            "explicit.stat_4080418644",
            "# to Strength",
            "Strength",
            Poe2TradeStatUnit.Flat,
            "strength",
            "str",
            "strength attribute",
            "str attribute"),
        CreateStat(
            "explicit.stat_3261801346",
            "# to Dexterity",
            "Dexterity",
            Poe2TradeStatUnit.Flat,
            "dexterity",
            "dex",
            "dexterity attribute",
            "dex attribute"),
        CreateStat(
            "explicit.stat_328541901",
            "# to Intelligence",
            "Intelligence",
            Poe2TradeStatUnit.Flat,
            "intelligence",
            "int",
            "intel",
            "intelligence attribute",
            "int attribute"),
        CreateStat(
            "explicit.stat_1379411836",
            "# to all Attributes",
            "All Attributes",
            Poe2TradeStatUnit.Flat,
            "all attributes",
            "all attribute",
            "all stats",
            "all stat",
            "all attrs",
            "all attr"),
        CreateStat(
            "explicit.stat_2250533757",
            "#% increased Movement Speed",
            "Movement Speed",
            Poe2TradeStatUnit.Percent,
            "movement speed",
            "move speed",
            "movespeed",
            "mov speed",
            "ms",
            "run speed",
            "increased movement speed",
            "movement speed %"),
        CreateStat(
            "explicit.stat_681332047",
            "#% increased Attack Speed",
            "Attack Speed",
            Poe2TradeStatUnit.Percent,
            "attack speed",
            "attack spd",
            "attack rate",
            "atk speed",
            "ias",
            "increased attack speed"),
        CreateStat(
            "explicit.stat_210067635",
            "#% increased Attack Speed (Local)",
            "Attack Speed (Local)",
            Poe2TradeStatUnit.Percent,
            "local attack speed",
            "weapon attack speed",
            "local increased attack speed",
            "local ias"),
        CreateStat(
            "explicit.stat_2891184298",
            "#% increased Cast Speed",
            "Cast Speed",
            Poe2TradeStatUnit.Percent,
            "cast speed",
            "cast spd",
            "cast rate",
            "increased cast speed"),
        CreateStat(
            "explicit.stat_587431675",
            "#% increased Critical Hit Chance",
            "Critical Hit Chance",
            Poe2TradeStatUnit.Percent,
            "crit chance",
            "critical hit chance",
            "crit hit chance",
            "critical strike chance",
            "crit strike chance",
            "critical chance",
            "increased crit chance",
            "crit"),
        CreateStat(
            "explicit.stat_737908626",
            "#% increased Critical Hit Chance for Spells",
            "Spell Crit Chance",
            Poe2TradeStatUnit.Percent,
            "spell crit chance",
            "spell crit",
            "spell critical hit chance",
            "critical hit chance for spells",
            "crit chance for spells",
            "increased spell crit chance"),
        CreateStat(
            "explicit.stat_2694482655",
            "#% to Critical Damage Bonus",
            "Crit Bonus",
            Poe2TradeStatUnit.Percent,
            "crit bonus",
            "critical bonus",
            "crit damage",
            "critical damage",
            "crit multi",
            "critical strike multiplier",
            "critical damage bonus",
            "critical hit damage bonus",
            "crit hit damage bonus",
            "crit dmg",
            "critical dmg",
            "increased critical damage"),
        CreateStat(
            "explicit.stat_2974417149",
            "#% increased Spell Damage",
            "Spell Damage",
            Poe2TradeStatUnit.Percent,
            "spell damage",
            "spell dmg",
            "spell power",
            "increased spell damage",
            "spell damage %"),
        CreateStat(
            "explicit.stat_1509134228",
            "#% increased Physical Damage",
            "Physical Damage",
            Poe2TradeStatUnit.Percent,
            "physical damage",
            "phys damage",
            "phys dmg",
            "physical dmg",
            "phys",
            "physical",
            "increased physical damage"),
        CreateStat(
            "explicit.stat_387439868",
            "#% increased Elemental Damage with Attacks",
            "Elemental Damage",
            Poe2TradeStatUnit.Percent,
            "elemental damage",
            "elemental dmg",
            "ele damage",
            "ele dmg",
            "increased elemental damage",
            "elemental damage with attacks",
            "elemental attack damage",
            "ele attack damage"),
        CreateStat(
            "explicit.stat_3917489142",
            "#% increased Rarity of Items found",
            "Item Rarity",
            Poe2TradeStatUnit.Percent,
            "item rarity",
            "iir",
            "increased rarity",
            "rarity of items",
            "item rarity %",
            "rarity"),
        CreateStat(
            "explicit.stat_3325883026",
            "# Life Regeneration per second",
            "Life Regen per Second",
            Poe2TradeStatUnit.Flat,
            "life regeneration per second",
            "life regen per second",
            "life regen per sec",
            "life per second",
            "flat life regen",
            "health regen per second"),
        CreateStat(
            "explicit.stat_44972811",
            "#% increased Life Regeneration rate",
            "Life Regen",
            Poe2TradeStatUnit.Percent,
            "life regen",
            "life regeneration",
            "life regeneration rate",
            "life regen rate",
            "health regen",
            "health regeneration",
            "regen life",
            "increased life regen"),
        CreateStat(
            "explicit.stat_789117908",
            "#% increased Mana Regeneration Rate",
            "Mana Regen",
            Poe2TradeStatUnit.Percent,
            "mana regen",
            "mana regeneration",
            "mana regeneration rate",
            "mana regen rate",
            "regen mana",
            "increased mana regen"),
        CreateStat(
            "explicit.stat_803737631",
            "# to Accuracy Rating",
            "Accuracy",
            Poe2TradeStatUnit.Flat,
            "accuracy",
            "accuracy rating",
            "acc",
            "flat accuracy"),
        CreateStat(
            "explicit.stat_2557965901",
            "Leech #% of Physical Attack Damage as Life",
            "Life Leech",
            Poe2TradeStatUnit.Percent,
            "life leech",
            "physical attack damage leeched as life",
            "physical attack damage leech life",
            "physical life leech",
            "phys life leech",
            "leech life"),
        CreateStat(
            "explicit.stat_707457662",
            "Leech #% of Physical Attack Damage as Mana",
            "Mana Leech",
            Poe2TradeStatUnit.Percent,
            "mana leech",
            "physical attack damage leeched as mana",
            "physical attack damage leech mana",
            "physical mana leech",
            "phys mana leech",
            "leech mana"),
        CreateSkillStat(
            "explicit.stat_9187492",
            "# to Level of all Melee Skills",
            "Melee Skills",
            "melee"),
        CreateSkillStat(
            "explicit.stat_124131830",
            "# to Level of all Spell Skills",
            "Spell Skills",
            "spell"),
        CreateSkillStat(
            "explicit.stat_1202301673",
            "# to Level of all Projectile Skills",
            "Projectile Skills",
            "projectile"),
        CreateSkillStat(
            "explicit.stat_2162097452",
            "# to Level of all Minion Skills",
            "Minion Skills",
            "minion"),
        CreateSkillStat(
            "explicit.stat_599749213",
            "# to Level of all Fire Skills",
            "Fire Skills",
            "fire"),
        CreateSkillStat(
            "explicit.stat_1078455967",
            "# to Level of all Cold Skills",
            "Cold Skills",
            "cold"),
        CreateSkillStat(
            "explicit.stat_1147690586",
            "# to Level of all Lightning Skills",
            "Lightning Skills",
            "lightning"),
        CreateSkillStat(
            "explicit.stat_67169579",
            "# to Level of all Chaos Skills",
            "Chaos Skills",
            "chaos"),
        CreateSkillStat(
            "explicit.stat_591105508",
            "# to Level of all Fire Spell Skills",
            "Fire Spell Skills",
            "fire spell"),
        CreateSkillStat(
            "explicit.stat_2254480358",
            "# to Level of all Cold Spell Skills",
            "Cold Spell Skills",
            "cold spell"),
        CreateSkillStat(
            "explicit.stat_1545858329",
            "# to Level of all Lightning Spell Skills",
            "Lightning Spell Skills",
            "lightning spell"),
        CreateSkillStat(
            "explicit.stat_4226189338",
            "# to Level of all Chaos Spell Skills",
            "Chaos Spell Skills",
            "chaos spell"),
    ];

    private static readonly IReadOnlyList<string> CurrencyAliasValues =
    [
        "exalted",
        "exalts",
        "exalt",
        "ex",
        "exalted orb",
        "exalted orbs",
        "exalt orb",
        "exalt orbs",
        "ex orb",
        "ex orbs",
        "divine",
        "divines",
        "div",
        "divs",
        "divine orb",
        "divine orbs",
        "div orb",
        "div orbs",
        "chaos",
        "c",
        "chaos orb",
        "chaos orbs",
        "alch",
        "alchs",
        "alchemy",
        "alchemy orb",
        "alchemy orbs",
        "alch orb",
        "alch orbs",
        "regal",
        "regals",
        "regal orb",
        "regal orbs",
        "vaal",
        "vaals",
        "vaal orb",
        "vaal orbs",
        "aug",
        "augs",
        "augment",
        "augments",
        "augmentation",
        "augmentations",
        "augmentation orb",
        "augmentation orbs",
        "aug orb",
        "aug orbs",
        "transmute",
        "transmutes",
        "transmutation",
        "transmutation orb",
        "transmutation orbs",
        "transmute orb",
        "transmute orbs",
        "annul",
        "annuls",
        "annulment",
        "annulment orb",
        "annulment orbs",
        "annul orb",
        "annul orbs",
        "mirror",
        "mirrors",
        "mirror of kalandra",
        "mirror orb",
        "mirror orbs",
    ];

    private static readonly IReadOnlyList<string> CurrencyOptions =
    [
        "exalted",
        "divine",
        "chaos",
        "alch",
        "regal",
        "vaal",
        "aug",
        "transmute",
        "annul",
        "mirror",
    ];

    private static readonly IReadOnlyList<string> RarityOptions =
    [
        "unique",
        "rare",
        "magic",
        "normal",
        "nonunique",
    ];

    private static readonly Dictionary<string, string> RarityAliasMap = BuildRarityAliasMap();

    private static readonly Dictionary<string, string> CurrencyAliasMap = BuildCurrencyAliasMap();

    private static readonly Dictionary<string, string> CurrencyOptionMap = BuildCurrencyOptionMap();

    private static readonly Dictionary<string, Poe2TradeCategoryDefinition> CategoryMap = BuildCategoryMap();

    private static readonly Dictionary<string, Poe2TradeStatDefinition> StatAliasMap = BuildStatAliasMap();

    private static readonly Dictionary<string, Poe2TradeStatDefinition> StatIdMap = BuildStatIdMap();

    private static readonly IReadOnlyList<Poe2TradeCategoryDefinition> CategoryList =
        Array.AsReadOnly(CategoryDefinitions);

    private static readonly IReadOnlyList<Poe2TradeStatDefinition> StatList =
        Array.AsReadOnly(StatDefinitions);

    private static readonly IReadOnlyList<string> CategoryAliasList = BuildAliasList(
        CategoryDefinitions.Select(definition => definition.Aliases));

    private static readonly IReadOnlyList<string> StatAliasList = BuildAliasList(
        StatDefinitions.Select(definition => definition.Aliases));

    private static readonly IReadOnlyList<string> RarityAliasList =
        Array.AsReadOnly(RarityAliasMap.Keys.ToArray());

    private static readonly IReadOnlyList<string> CurrencyAliasList =
        Array.AsReadOnly(CurrencyAliasValues.ToArray());

    /// <summary>
    /// All curated PoE2 item categories in deterministic order.
    /// </summary>
    public static IReadOnlyList<Poe2TradeCategoryDefinition> AllCategories => CategoryList;

    /// <summary>
    /// All curated PoE2 stat filter definitions in deterministic order.
    /// </summary>
    public static IReadOnlyList<Poe2TradeStatDefinition> AllStats => StatList;

    /// <summary>
    /// All currency option values accepted in trade price filters.
    /// </summary>
    public static IReadOnlyList<string> AllCurrencies { get; } = Array.AsReadOnly(CurrencyOptions.ToArray());

    /// <summary>
    /// All rarity option values accepted in trade type filters.
    /// </summary>
    public static IReadOnlyList<string> AllRarities { get; } = Array.AsReadOnly(RarityOptions.ToArray());

    internal static IReadOnlyList<string> AllCategoryAliases => CategoryAliasList;

    internal static IReadOnlyList<string> AllStatAliases => StatAliasList;

    internal static IReadOnlyList<string> AllRarityAliases => RarityAliasList;

    internal static IReadOnlyList<string> AllCurrencyAliases => CurrencyAliasList;

    public static bool TryResolveCategory(
        string? input,
        [NotNullWhen(true)] out Poe2TradeCategoryDefinition? category)
    {
        string key = NormalizeLookupKey(input);
        if (key.Length == 0)
        {
            category = null;
            return false;
        }

        return CategoryMap.TryGetValue(key, out category);
    }

    public static bool TryResolveCurrency(string? input, out string currency)
    {
        string key = NormalizeLookupKey(input);
        if (key.Length == 0)
        {
            currency = string.Empty;
            return false;
        }

        if (CurrencyAliasMap.TryGetValue(key, out string? mapped))
        {
            currency = mapped;
            return true;
        }

        if (CurrencyOptionMap.TryGetValue(key, out string? option))
        {
            currency = option;
            return true;
        }

        currency = string.Empty;
        return false;
    }

    public static bool TryResolveRarity(string? input, out string rarity)
    {
        string key = NormalizeLookupKey(input);
        if (key.Length == 0)
        {
            rarity = string.Empty;
            return false;
        }

        if (RarityAliasMap.TryGetValue(key, out string? mapped))
        {
            rarity = mapped;
            return true;
        }

        rarity = string.Empty;
        return false;
    }

    public static bool TryResolveStat(
        string? input,
        [NotNullWhen(true)] out Poe2TradeStatDefinition? stat)
    {
        string key = NormalizeLookupKey(input);
        if (key.Length == 0)
        {
            stat = null;
            return false;
        }

        if (StatIdMap.TryGetValue(key, out stat))
        {
            return true;
        }

        return StatAliasMap.TryGetValue(key, out stat);
    }

    internal static string GetCurrencyLabel(string? currency)
    {
        if (string.IsNullOrWhiteSpace(currency))
        {
            return string.Empty;
        }

        string key = currency.Trim().ToLowerInvariant();
        return key switch
        {
            "exalted" => "Exalted",
            "divine" => "Divine",
            "chaos" => "Chaos",
            "alch" => "Alchemy",
            "regal" => "Regal",
            "vaal" => "Vaal",
            "aug" => "Augment",
            "transmute" => "Transmutation",
            "annul" => "Annulment",
            "mirror" => "Mirror",
            _ => currency.Trim(),
        };
    }

    internal static string GetRarityLabel(string? rarity)
    {
        if (string.IsNullOrWhiteSpace(rarity))
        {
            return string.Empty;
        }

        return rarity.Trim().ToLowerInvariant() switch
        {
            "unique" => "Unique",
            "rare" => "Rare",
            "magic" => "Magic",
            "normal" => "Normal",
            "nonunique" => "Non-unique",
            _ => rarity.Trim(),
        };
    }

    internal static string NormalizeLookupKey(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(input.Length);
        bool pendingSpace = false;
        foreach (char c in input)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                if (builder.Length > 0)
                {
                    pendingSpace = true;
                }

                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(c == '\u2019' ? '\'' : char.ToLowerInvariant(c));
        }

        return builder.ToString();
    }

    private static Poe2TradeCategoryDefinition CreateCategory(string option, string label, params string[] aliases)
    {
        return new Poe2TradeCategoryDefinition(option, label, Array.AsReadOnly(aliases));
    }

    private static Poe2TradeStatDefinition CreateStat(
        string statId,
        string displayLabel,
        string pillLabel,
        Poe2TradeStatUnit unit,
        params string[] aliases)
    {
        return new Poe2TradeStatDefinition(statId, displayLabel, pillLabel, unit, Array.AsReadOnly(aliases));
    }

    private static Poe2TradeStatDefinition CreateSkillStat(
        string statId,
        string displayLabel,
        string pillLabel,
        string kind)
    {
        string[] aliases =
        [
            $"{kind} skills",
            $"{kind} skill",
            $"{kind} skill levels",
            $"{kind} skill level",
            $"{kind} levels",
            $"all {kind} skills",
            $"all {kind} skill levels",
            $"to {kind} skills",
            $"to {kind} skill",
            $"to {kind} skill gems",
            $"to all {kind} skills",
            $"level of {kind} skills",
            $"level of all {kind} skills",
            $"to level of {kind} skills",
            $"to level of all {kind} skills",
            $"all {kind} skill gems",
        ];
        return CreateStat(statId, displayLabel, pillLabel, Poe2TradeStatUnit.SkillLevel, aliases);
    }

    private static Dictionary<string, Poe2TradeCategoryDefinition> BuildCategoryMap()
    {
        var map = new Dictionary<string, Poe2TradeCategoryDefinition>(StringComparer.Ordinal);
        foreach (Poe2TradeCategoryDefinition definition in CategoryDefinitions)
        {
            AddUnique(map, NormalizeLookupKey(definition.Option), definition, definition.Option);
            foreach (string alias in definition.Aliases)
            {
                string key = NormalizeLookupKey(alias);
                if (key.Length == 0)
                {
                    continue;
                }

                if (map.TryGetValue(key, out Poe2TradeCategoryDefinition? existing))
                {
                    if (ReferenceEquals(existing, definition))
                    {
                        continue;
                    }

                    throw new InvalidOperationException(
                        $"Duplicate trade catalog lookup key '{key}' for '{definition.Option}'.");
                }

                map.Add(key, definition);
            }
        }

        return map;
    }

    private static Dictionary<string, Poe2TradeStatDefinition> BuildStatAliasMap()
    {
        var map = new Dictionary<string, Poe2TradeStatDefinition>(StringComparer.Ordinal);
        foreach (Poe2TradeStatDefinition definition in StatDefinitions)
        {
            foreach (string alias in definition.Aliases)
            {
                AddUnique(map, NormalizeLookupKey(alias), definition, definition.StatId);
            }
        }

        return map;
    }

    private static Dictionary<string, Poe2TradeStatDefinition> BuildStatIdMap()
    {
        var map = new Dictionary<string, Poe2TradeStatDefinition>(StringComparer.Ordinal);
        foreach (Poe2TradeStatDefinition definition in StatDefinitions)
        {
            AddUnique(map, NormalizeLookupKey(definition.StatId), definition, definition.StatId);
        }

        return map;
    }

    private static Dictionary<string, string> BuildRarityAliasMap()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        AddRarityAliases(map, "unique", "unique", "uniques", "unique item", "unique items");
        AddRarityAliases(map, "rare", "rare", "rares", "rare item", "rare items");
        AddRarityAliases(map, "magic", "magic", "magics", "magic item", "magic items");
        AddRarityAliases(map, "normal", "normal", "normals", "normal item", "normal items", "white");
        AddRarityAliases(
            map,
            "nonunique",
            "nonunique",
            "non-unique",
            "non unique",
            "not unique",
            "nonunique item",
            "non unique item");
        return map;
    }

    private static void AddRarityAliases(Dictionary<string, string> map, string option, params string[] aliases)
    {
        foreach (string alias in aliases)
        {
            string key = NormalizeLookupKey(alias);
            if (!map.TryAdd(key, option))
            {
                throw new InvalidOperationException($"Duplicate rarity alias '{alias}' in trade catalog.");
            }
        }
    }

    private static Dictionary<string, string> BuildCurrencyAliasMap()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string alias in CurrencyAliasValues)
        {
            string key = NormalizeLookupKey(alias);
            if (!map.ContainsKey(key))
            {
                map.Add(key, ResolveCurrencyOptionForKey(key));
            }
        }

        return map;
    }

    private static Dictionary<string, string> BuildCurrencyOptionMap()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string option in CurrencyOptions)
        {
            map[NormalizeLookupKey(option)] = option;
        }

        return map;
    }

    private static string ResolveCurrencyOptionForKey(string key)
    {
        return key switch
        {
            "exalted" or "exalts" or "exalt" or "ex" or "exalted orb" or "exalted orbs"
                or "exalt orb" or "exalt orbs" or "ex orb" or "ex orbs" => "exalted",
            "divine" or "divines" or "div" or "divs" or "divine orb" or "divine orbs"
                or "div orb" or "div orbs" => "divine",
            "chaos" or "c" or "chaos orb" or "chaos orbs" => "chaos",
            "alch" or "alchs" or "alchemy" or "alchemy orb" or "alchemy orbs"
                or "alch orb" or "alch orbs" => "alch",
            "regal" or "regals" or "regal orb" or "regal orbs" => "regal",
            "vaal" or "vaals" or "vaal orb" or "vaal orbs" => "vaal",
            "aug" or "augs" or "augment" or "augments" or "augmentation" or "augmentations"
                or "augmentation orb" or "augmentation orbs" or "aug orb" or "aug orbs" => "aug",
            "transmute" or "transmutes" or "transmutation" or "transmutation orb"
                or "transmutation orbs" or "transmute orb" or "transmute orbs" => "transmute",
            "annul" or "annuls" or "annulment" or "annulment orb" or "annulment orbs"
                or "annul orb" or "annul orbs" => "annul",
            "mirror" or "mirrors" or "mirror of kalandra" or "mirror orb" or "mirror orbs" => "mirror",
            _ => throw new InvalidOperationException($"Unmapped currency alias '{key}' in trade catalog."),
        };
    }

    private static IReadOnlyList<string> BuildAliasList(IEnumerable<IReadOnlyList<string>> groups)
    {
        var result = new List<string>();
        foreach (IReadOnlyList<string> group in groups)
        {
            result.AddRange(group);
        }

        return Array.AsReadOnly(result.ToArray());
    }

    private static void AddUnique<TValue>(
        Dictionary<string, TValue> map,
        string key,
        TValue value,
        string owner)
    {
        if (key.Length == 0)
        {
            return;
        }

        if (!map.TryAdd(key, value))
        {
            throw new InvalidOperationException($"Duplicate trade catalog lookup key '{key}' for '{owner}'.");
        }
    }
}

/// <summary>
/// Shared plain-English pill and summary formatting for parsed trade queries.
/// </summary>
internal static class Poe2TradeFormatting
{
    public const int MaxItemLabelLength = 64;

    public static string FormatNumber(double value)
    {
        return value.ToString("0.##", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Validates and normalizes an item name or base type label to a bounded,
    /// plain ASCII token sequence safe for the canonical trade query JSON.
    /// </summary>
    public static bool TryNormalizeItemLabel(string? input, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var builder = new StringBuilder(input.Length);
        bool pendingSpace = false;
        foreach (Rune rune in input.EnumerateRunes())
        {
            int value = rune.Value;
            if (value == 0xFFFD)
            {
                return false;
            }

            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate)
            {
                return false;
            }

            if (value == ' ')
            {
                if (builder.Length > 0)
                {
                    pendingSpace = true;
                }

                continue;
            }

            bool allowed = value is >= 'A' and <= 'Z'
                or >= 'a' and <= 'z'
                or >= '0' and <= '9'
                or '\''
                or '-';
            if (!allowed)
            {
                return false;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(rune.ToString());
        }

        if (builder.Length == 0 || builder.Length > MaxItemLabelLength)
        {
            return false;
        }

        normalized = builder.ToString();
        return true;
    }

    public static string FormatStatPill(Poe2TradeStatFilter filter)
    {
        string pillLabel = filter.DisplayLabel;
        Poe2TradeStatUnit unit = Poe2TradeStatUnit.Flat;
        if (Poe2TradeStatCatalog.TryResolveStat(filter.StatId, out Poe2TradeStatDefinition? definition))
        {
            pillLabel = string.IsNullOrWhiteSpace(definition.PillLabel)
                ? definition.DisplayLabel
                : definition.PillLabel;
            unit = definition.Unit;
        }
        else if (string.IsNullOrWhiteSpace(pillLabel))
        {
            pillLabel = "Stat";
        }

        bool hasMin = filter.Min.HasValue;
        bool hasMax = filter.Max.HasValue;
        string min = hasMin ? FormatNumber(filter.Min!.Value) : string.Empty;
        string max = hasMax ? FormatNumber(filter.Max!.Value) : string.Empty;

        return unit switch
        {
            Poe2TradeStatUnit.Percent => (hasMin, hasMax) switch
            {
                (true, true) => $"{min}-{max}% {pillLabel}",
                (true, false) => $"{min}%+ {pillLabel}",
                (false, true) => $"{pillLabel} up to {max}%",
                _ => pillLabel,
            },
            Poe2TradeStatUnit.SkillLevel => (hasMin, hasMax) switch
            {
                (true, true) => $"+{min}-{max} {pillLabel}",
                (true, false) => $"+{min} {pillLabel}",
                (false, true) => $"{pillLabel} up to +{max}",
                _ => pillLabel,
            },
            _ => (hasMin, hasMax) switch
            {
                (true, true) => $"{min}-{max} {pillLabel}",
                (true, false) => $"{min}+ {pillLabel}",
                (false, true) => $"{pillLabel} up to {max}",
                _ => pillLabel,
            },
        };
    }

    public static IReadOnlyList<string> BuildPills(Poe2TradeQuerySpec spec)
    {
        var pills = new List<string>();
        if (!string.IsNullOrWhiteSpace(spec.ItemName))
        {
            pills.Add(spec.ItemName);
        }

        if (!string.IsNullOrWhiteSpace(spec.Rarity))
        {
            pills.Add(Poe2TradeStatCatalog.GetRarityLabel(spec.Rarity));
        }

        if (!string.IsNullOrWhiteSpace(spec.CategoryLabel))
        {
            pills.Add(spec.CategoryLabel);
        }

        foreach (Poe2TradeStatFilter filter in spec.StatFilters)
        {
            if (!filter.Disabled)
            {
                pills.Add(FormatStatPill(filter));
            }
        }

        if (spec.MinItemLevel.HasValue || spec.MaxItemLevel.HasValue)
        {
            if (spec.MinItemLevel.HasValue && spec.MaxItemLevel.HasValue)
            {
                pills.Add($"ilvl {spec.MinItemLevel.Value}-{spec.MaxItemLevel.Value}");
            }
            else if (spec.MinItemLevel.HasValue)
            {
                pills.Add($"ilvl {spec.MinItemLevel.Value}+");
            }
            else if (spec.MaxItemLevel.HasValue)
            {
                pills.Add($"ilvl up to {spec.MaxItemLevel.Value}");
            }
        }

        if (spec.MinSockets.HasValue)
        {
            pills.Add($"{spec.MinSockets.Value}+ Sockets");
        }

        if (spec.MinQuality.HasValue)
        {
            pills.Add($"{spec.MinQuality.Value}%+ Quality");
        }

        if (spec.Corrupted.HasValue)
        {
            pills.Add(spec.Corrupted.Value ? "Corrupted" : "Uncorrupted");
        }

        if (spec.MaxPrice.HasValue)
        {
            string currencyLabel = Poe2TradeStatCatalog.GetCurrencyLabel(spec.PriceCurrency);
            string priceText = FormatNumber(spec.MaxPrice.Value);
            pills.Add(string.IsNullOrEmpty(currencyLabel)
                ? $"Under {priceText}"
                : $"Under {priceText} {currencyLabel}");
        }

        return pills;
    }

    public static string BuildSummary(string league, IReadOnlyList<string> pills)
    {
        return pills.Count == 0
            ? $"Search {league} trade."
            : $"Search {league} trade for {string.Join(", ", pills)}.";
    }
}
