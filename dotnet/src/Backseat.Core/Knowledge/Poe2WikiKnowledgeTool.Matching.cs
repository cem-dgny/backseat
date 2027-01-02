namespace Backseat.Core.Knowledge;

public sealed partial class Poe2WikiKnowledgeTool
{
    private static readonly HashSet<string> UnusableQueries = new(StringComparer.OrdinalIgnoreCase)
    {
        "it",
        "this",
        "that",
        "them",
        "something",
        "anything",
        "stuff",
        "things",
        "work",
        "do",
        "does",
        "gem",
        "item",
        "boss",
        "skill",
        "wiki",
        "poe2",
        "path of exile 2",
        "the",
        "a",
        "an",
        "ring",
        "belt",
        "amulet",
        "helmet",
        "helm",
        "boots",
        "gloves",
        "chest",
        "shield",
        "focus",
        "quiver",
        "wand",
        "bow",
        "staff",
        "mace",
        "sword",
        "axe",
        "dagger",
        "claw",
        "sceptre",
        "scepter",
        "spear",
        "flask",
        "charm",
        "jewel",
        "unique",
        "unique item",
        "base",
        "weapon",
        "armour",
        "armor",
        "body armour",
        "body armor",
        "quarterstaff",
        "crossbow",
        "gear",
    };

    private static readonly HashSet<string> DeicticQueryTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "this",
        "that",
        "these",
        "those",
        "my",
        "your",
        "our",
        "their",
        "its",
        "clipboard",
        "equipped",
    };

    private static readonly HashSet<string> StackableCurrencyQueries = new(StringComparer.OrdinalIgnoreCase)
    {
        "scroll of wisdom",
        "scroll of unravelling",
        "orb of transmutation",
        "orb of augmentation",
        "orb of alchemy",
        "orb of chance",
        "orb of annulment",
        "orb of unmaking",
        "exalted orb",
        "regal orb",
        "chaos orb",
        "divine orb",
        "vaal orb",
        "artificer's orb",
        "mirror of kalandra",
        "gemcutter's prism",
        "glassblower's bauble",
        "blacksmith's whetstone",
        "armourer's scrap",
        "fracturing orb",
    };

    private static bool IsUsableQuery(string query)
    {
        if (query.Length < 2 || query.Length > 80)
        {
            return false;
        }

        if (UnusableQueries.Contains(query)
            || StackableCurrencyQueries.Contains(NormalizeQueryForMatch(query)))
        {
            return false;
        }

        foreach (string token in query.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            string cleaned = token.Trim('\'', '"', '’', ',', '.', '?', '!', ':', ';', '(', ')', '[', ']');
            if (DeicticQueryTokens.Contains(cleaned))
            {
                return false;
            }
        }

        return true;
    }

    private static string NormalizeQueryForMatch(string value)
        => value.Trim().ToLowerInvariant().Replace('\u2019', '\'');
}
