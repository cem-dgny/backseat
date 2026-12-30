using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Backseat.Core.Poe2.Trade;

/// <summary>
/// Conservative, offline, ReDoS-safe natural-language parser for PoE2 trade2
/// search requests. Intent detection fails closed on regex timeout and overlong
/// input; parsing strips hidden/control runes, resolves leagues and filters,
/// and returns clean plain-English summary pills.
/// </summary>
public sealed class Poe2TradeQueryParser : IPoe2TradeQueryParser
{
    public const int MaxQueryChars = 500;

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(1000);

    private static readonly TimeSpan ParseRegexTimeout = TimeSpan.FromMilliseconds(1000);

    private static readonly HashSet<int> AdditionalHiddenCodePoints =
    [
        0x034F,
        0x180E,
        0x00AD,
        0x061C,
    ];

    private static readonly (string Phrase, string Canonical)[] KnownLeagues = BuildKnownLeagues();

    private static readonly string CurrencyWord = BuildCurrencyWord();

    private static readonly Regex SearchVerbRegex = new(
        @"(?<![A-Za-z0-9])(?:find|search(?:ing)?|buy(?:ing)?|purchase|shop(?:ping)?|look(?:ing)?\s+for|look(?:ing)?\s+up|show\s+me|check\s+(?:the\s+)?price)(?![A-Za-z0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex TradeKeywordRegex = new(
        @"(?<![A-Za-z0-9])(?:trade2|trade\s+site|trade\s+market|poe\s*trade|path\s+of\s+exile\s+trade|marketplace|listings|for\s+sale|on\s+trade|in\s+trade|trade\s+search|trade)(?![A-Za-z0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex PriceCheckRegex = new(
        @"(?<![A-Za-z0-9])(?:price\s*check|price-check|pricecheck|check\s+(?:the\s+)?price|what(?:'s|\s+is)\s+(?:this|it|that)\s+worth|how\s+much\s+is\s+(?:this|it|that)\s+worth)(?![A-Za-z0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex ExcludedIntentRegex = new(
        @"(?<![A-Za-z0-9])(?:guides?|walkthroughs?|passive\s+nodes?|passive\s+points?|passive\s+tree|skill\s+tree|act\s+(?:[1-4]|one|two|three|four)|act\s+progression|leveling\s+guide|build\s+guide)(?![A-Za-z0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex GearNounRegex = new(
        @"(?<![A-Za-z0-9])(?:items?|gear|equipment|unique|corrupted|uncorrupted|ilvl|item\s+level|itemlevel|quality|sockets?)(?![A-Za-z0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex NumberCurrencyRegex = new(
        @"(?<![A-Za-z0-9])\d+(?:\.\d+)?\s*" + CurrencyWord,
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex PriceRegex = new(
        @"(?:" +
        @"(?<![A-Za-z0-9])(?:no\s+more\s+than|less\s+than|at\s+most|up\s+to|budget(?:\s+of|\s+is)?|maximum|max|under|below|<=|<)\s*(?<amt1>\d+(?:\.\d+)?)\s*(?<cur1>" + CurrencyWord + @")" +
        @"|(?<amt2>\d+(?:\.\d+)?)\s*(?<cur2>" + CurrencyWord + @")\s*(?:maximum|max|budget|or\s+less|or\s+below|top)(?![A-Za-z0-9])" +
        @")",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ParseRegexTimeout);

    private static readonly Regex CategoryAliasIntentRegex =
        CreateAliasRegex(Poe2TradeStatCatalog.AllCategoryAliases, RegexTimeout);

    private static readonly Regex StatAliasIntentRegex =
        CreateAliasRegex(Poe2TradeStatCatalog.AllStatAliases, RegexTimeout);

    private static readonly Regex CategoryAliasRegex =
        CreateAliasRegex(Poe2TradeStatCatalog.AllCategoryAliases, ParseRegexTimeout);

    private static readonly Regex StatAliasRegex =
        CreateAliasRegex(Poe2TradeStatCatalog.AllStatAliases, ParseRegexTimeout);

    private static readonly Regex RarityAliasRegex =
        CreateAliasRegex(Poe2TradeStatCatalog.AllRarityAliases, ParseRegexTimeout);

    private static readonly Regex CorruptionRegex = new(
        @"(?<![A-Za-z0-9])(?:(?<neg>uncorrupted|not\s+corrupted|non[-\s]?corrupted)|(?<pos>corrupted))(?![A-Za-z0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ParseRegexTimeout);

    private static readonly Regex ItemLevelRegex = new(
        @"(?<![A-Za-z0-9])(?:ilvl|ilv|item\s+level|itemlevel)\s*(?:of\s+|at\s+least\s+)?(?<min>\d{1,3})(?:\s*(?:-|to)\s*(?<max>\d{1,3}))?\s*\+?(?![0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ParseRegexTimeout);

    private static readonly Regex SocketsRegex = new(
        @"(?<![A-Za-z0-9])(?<min>\d{1,2})\s*\+?\s*(?:sockets?|socketed)(?![A-Za-z0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ParseRegexTimeout);

    private static readonly Regex QualityRegex = new(
        @"(?<![A-Za-z0-9])(?:(?<q1>\d{1,3})\s*%?\s*\+?\s*quality|quality\s*(?<q2>\d{1,3})\s*%?\+?)(?![A-Za-z0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ParseRegexTimeout);

    private static readonly Regex QuotedItemNameRegex = new(
        "\x22(?<name>[^\x22]{1,64})\x22",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        ParseRegexTimeout);

    private static readonly Regex NamedItemRegex = new(
        @"(?<![A-Za-z0-9])(?:named|called)\s+(?<name>[A-Za-z][A-Za-z0-9'\-]*(?:\s+[A-Za-z][A-Za-z0-9'\-]*){0,4})",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ParseRegexTimeout);

    private static readonly Regex TokenRegex = new(
        @"[A-Za-z][A-Za-z0-9'\-]*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        ParseRegexTimeout);

    private static readonly Regex InLeagueRegex = new(
        @"(?<![A-Za-z0-9])in\s+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ParseRegexTimeout);

    private static readonly Regex ActProgressRegex = new(
        @"(?<![A-Za-z0-9])act\s*(?:[1-4]|one|two|three|four)(?![A-Za-z0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ParseRegexTimeout);

    private static readonly Regex PrefixSeparatorRegex = new(
        @"[,;]|\.\s+|\b(?:and|with|having|that|for)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ParseRegexTimeout);

    private static readonly Regex SuffixSeparatorRegex = new(
        @"[,;]|\.\s+|\b(?:and|with|or|having|that)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ParseRegexTimeout);

    private static readonly Regex PrefixRangeRegex = new(
        @"(?<![\d.\-A-Za-z])(?<min>\d+(?:\.\d+)?)\s*(?:-|to)\s*(?<max>\d+(?:\.\d+)?)\s*(?:%|\+|\bplus\b)?\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ParseRegexTimeout);

    private static readonly Regex PrefixMaxRegex = new(
        @"(?<![\d.\-A-Za-z])(?:no\s+more\s+than|less\s+than|at\s+most|up\s+to|maximum(?:\s+of)?|max(?:\s+of)?|<=|under|below)\s*(?<max>\d+(?:\.\d+)?)\s*(?:%|\+|\bplus\b)?\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ParseRegexTimeout);

    private static readonly Regex PrefixMinRegex = new(
        @"(?<![\d.\-A-Za-z])(?:(?:at\s+least|minimum(?:\s+of)?|min(?:\s+of)?|>=|over|above|more\s+than|plus)\s*|\+)?(?<min>\d+(?:\.\d+)?)\s*(?<pct>%)?\s*(?<plus>\+|\bplus\b)?\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ParseRegexTimeout);

    private static readonly Regex SuffixRangeRegex = new(
        @"^\s*(?<![\d.\-A-Za-z])(?<min>\d+(?:\.\d+)?)\s*(?:-|to)\s*(?<max>\d+(?:\.\d+)?)\s*(?<pct>%)?\s*(?<plus>\+|\bplus\b)?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ParseRegexTimeout);

    private static readonly Regex SuffixMaxRegex = new(
        @"^\s*(?<![\d.\-A-Za-z])(?:no\s+more\s+than|less\s+than|at\s+most|up\s+to|maximum(?:\s+of)?|max(?:\s+of)?|<=|under|below)\s*(?<max>\d+(?:\.\d+)?)\s*(?<pct>%)?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ParseRegexTimeout);

    private static readonly Regex SuffixMinRegex = new(
        @"^\s*(?<![\d.\-A-Za-z])(?:(?:at\s+least|minimum(?:\s+of)?|min(?:\s+of)?|>=|over|above|more\s+than|plus)\s*|\+)?(?<min>\d+(?:\.\d+)?)\s*(?<pct>%)?\s*(?<plus>\+|\bplus\b)?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ParseRegexTimeout);

    private static readonly Regex NegativeThresholdPrefixRegex = new(
        @"(?<![\dA-Za-z.])-\s*\d+(?:\.\d+)?\s*%?\s*\+?\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        ParseRegexTimeout);

    private static readonly Regex ScientificThresholdPrefixRegex = new(
        @"(?<![\dA-Za-z.])\d+(?:\.\d+)?[eE][+-]?\d+\s*%?\s*\+?\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        ParseRegexTimeout);

    private static readonly Regex NegativeThresholdSuffixRegex = new(
        @"^\s*-\s*\d",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        ParseRegexTimeout);

    private static readonly Regex ScientificThresholdSuffixRegex = new(
        @"^\s*\d+(?:\.\d+)?[eE][+-]?\d+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ParseRegexTimeout);

    private static readonly string[] ConnectorWords =
    [
        "increased",
        "inc",
        "to",
        "of",
        "all",
        "flat",
        "local",
        "added",
        "more",
        "maximum",
        "max",
        "total",
        "base",
        "explicit",
        "implicit",
    ];

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "find", "finds", "finding", "me", "my", "i", "im", "a", "an", "the", "search", "searching",
        "trade", "trade2", "poe", "poe2", "path", "of", "exile", "for", "show", "look", "looking",
        "need", "want", "wants", "wanna", "buy", "buying", "get", "getting", "help", "please",
        "with", "has", "have", "having", "and", "or", "plus", "under", "below", "over",
        "above", "max", "maximum", "min", "minimum", "at", "least", "most", "about", "around",
        "up", "to", "in", "on", "from", "budget", "price", "cost", "costs", "worth", "item",
        "items", "gear", "piece", "something", "some", "any", "good", "cheap", "affordable",
        "best", "option", "options", "listing", "listings", "corrupted", "uncorrupted", "clean",
        "rare", "unique", "magic", "normal", "nonunique", "non", "one", "two", "handed", "hand",
        "1h", "2h", "stash", "there", "here", "can", "you", "what", "whats", "which", "should",
        "do", "does", "is", "are", "it", "this", "that", "those", "these", "roughly", "maybe",
        "just", "only", "also", "then", "than", "more", "less", "very", "really", "like", "sort",
        "kind", "site", "market", "league", "standard", "hardcore", "ssf", "hc", "conquerors",
        "wraeclast", "thanks", "thank", "hey", "ok", "okay", "yeah", "yep", "give", "purchase",
        "check", "checking", "priced", "level", "itemlevel", "ilv", "ilvl", "roll", "rolls",
        "ex", "exalt", "exalts", "exalted", "div", "divs", "divine", "chaos", "c", "alch",
        "regal", "vaal", "aug", "orb", "orbs", "rough", "quick", "fast",
        "increased", "inc", "flat", "local", "added", "total", "base", "explicit", "implicit",
        "now", "today", "whatever", "anything",
        "act", "acts", "guide", "guides", "passive", "passives", "node", "nodes", "build",
        "builds", "tree", "leveling", "progression", "walkthrough",
    };

    private static readonly HashSet<string> NameCutWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "with", "under", "below", "max", "maximum", "min", "minimum", "at", "least", "most",
        "for", "and", "or", "that", "which", "please", "budget", "price", "ilvl", "ilv",
        "quality", "sockets", "socket", "corrupted", "uncorrupted", "buy", "find", "search",
        "show", "looking", "need", "want",
    };

    private static readonly HashSet<string> LeagueStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "my", "the", "a", "an", "this", "that", "your", "his", "her", "their", "our", "stash",
        "inventory", "bank", "game", "trade", "trade2", "poe", "poe2", "path", "exile", "search",
        "find", "buy", "for", "with", "under", "over", "below", "max", "min", "minimum",
        "maximum", "and", "or", "having", "which", "where", "at", "least", "most", "about",
        "around", "budget", "ilvl", "ilv", "quality", "sockets", "socket", "corrupted",
        "uncorrupted", "rare", "unique", "magic", "normal", "ring", "rings", "helmet", "helm",
        "gloves", "boots", "belt", "amulet", "shield", "focus", "quiver", "bow", "crossbow",
        "staff", "wand", "quarterstaff", "sceptre", "scepter", "mace", "spear", "jewel",
        "jewels", "flask", "flasks", "gear", "item", "items", "weapon", "armour", "armor",
        "body", "chest", "league", "act", "level", "levels", "skill", "skills", "damage",
        "res", "resistance", "orb", "orbs", "price", "site", "market", "listing",
        "listings", "please", "show", "me", "need", "want", "looking", "look",
        "guide", "guides", "walkthrough", "passive", "passives", "node", "nodes", "tree",
        "build", "builds", "leveling", "progression", "some", "any", "random", "place",
        "area", "zone", "map", "maps", "waystone", "waystones", "fight", "battle", "combat",
        "boss", "bosses",
    };

    public bool LooksLikeTradeSearchRequest(string? userText)
    {
        if (string.IsNullOrWhiteSpace(userText))
        {
            return false;
        }

        if (ExceedsRuneLimit(userText, MaxQueryChars))
        {
            return false;
        }

        string text = SanitizeQueryText(userText);
        if (text.Length == 0)
        {
            return false;
        }

        try
        {
            if (ExcludedIntentRegex.IsMatch(text))
            {
                return false;
            }

            if (PriceCheckRegex.IsMatch(text))
            {
                return true;
            }

            bool hasTradeKeyword = TradeKeywordRegex.IsMatch(text);
            bool hasSearchVerb = SearchVerbRegex.IsMatch(text);
            bool hasGearContext = CategoryAliasIntentRegex.IsMatch(text)
                || StatAliasIntentRegex.IsMatch(text)
                || NumberCurrencyRegex.IsMatch(text)
                || GearNounRegex.IsMatch(text);

            if (hasTradeKeyword)
            {
                return hasSearchVerb || hasGearContext;
            }

            return hasSearchVerb && hasGearContext;
        }
        catch (RegexMatchTimeoutException)
        {
            // Fail closed: complex or hostile input is never treated as a trade request.
            return false;
        }
    }

    public Poe2TradeQuerySpec? TryParse(
        string? userText,
        string? defaultLeague,
        out IReadOnlyList<string> warnings,
        out string? error)
    {
        var warningList = new List<string>();
        warnings = warningList;
        error = null;

        if (string.IsNullOrWhiteSpace(userText))
        {
            error = "Trade search query is empty.";
            return null;
        }

        if (ExceedsRuneLimit(userText, MaxQueryChars))
        {
            error = $"Trade search query is too long (max {MaxQueryChars} characters).";
            return null;
        }

        string text = SanitizeQueryText(userText);
        if (text.Length == 0)
        {
            error = "Trade search query is empty.";
            return null;
        }

        try
        {
            return ParseCore(text, defaultLeague, warningList, out error);
        }
        catch (RegexMatchTimeoutException)
        {
            error = "Trade search query was too complex to parse safely.";
            warnings = warningList;
            return null;
        }
    }

    internal static string SanitizeQueryText(string text)
    {
        var builder = new StringBuilder(text.Length);
        bool pendingSpace = false;

        foreach (Rune rune in text.EnumerateRunes())
        {
            int value = rune.Value;
            if (value == 0xFFFD)
            {
                continue;
            }

            if (Rune.IsWhiteSpace(rune) || value is '\r' or '\n' or '\t' or 0x2028 or 0x2029)
            {
                if (builder.Length > 0)
                {
                    pendingSpace = true;
                }

                continue;
            }

            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (AdditionalHiddenCodePoints.Contains(value)
                || category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate)
            {
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(rune.ToString());
        }

        return builder.ToString();
    }

    private static Poe2TradeQuerySpec? ParseCore(
        string text,
        string? defaultLeague,
        List<string> warnings,
        out string? error)
    {
        error = null;

        text = MaskMatches(text, ActProgressRegex.Matches(text));
        string league = ResolveLeague(ref text, defaultLeague, warnings);
        string? itemName = ExtractQuotedItemName(ref text, null, warnings);
        double? maxPrice = null;
        string? priceCurrency = null;
        ExtractPrice(ref text, warnings, ref maxPrice, ref priceCurrency);
        bool? corrupted = ExtractCorrupted(ref text, warnings);
        int? minItemLevel = null;
        int? maxItemLevel = null;
        ExtractItemLevel(ref text, warnings, ref minItemLevel, ref maxItemLevel);
        int? minSockets = ExtractMinSockets(ref text, warnings);
        int? minQuality = ExtractMinQuality(ref text, warnings);
        string? rarity = ExtractRarity(ref text, warnings);
        string? category = null;
        string? categoryLabel = null;
        ExtractCategory(ref text, warnings, ref category, ref categoryLabel);
        IReadOnlyList<Poe2TradeStatFilter> statFilters = ExtractStats(ref text, warnings);
        itemName = ExtractNamedItem(ref text, itemName, warnings);
        itemName = ClassifyLeftovers(text, itemName, rarity, warnings, out IReadOnlyList<string> unrecognized);

        bool actionable = category is not null
            || itemName is not null
            || statFilters.Count > 0
            || maxPrice.HasValue;
        if (!actionable)
        {
            error = "No actionable trade search criteria were recognized.";
            return null;
        }

        var spec = new Poe2TradeQuerySpec(
            League: league,
            ItemName: itemName,
            ItemType: null,
            Category: category,
            CategoryLabel: categoryLabel,
            Rarity: rarity,
            MinItemLevel: minItemLevel,
            MaxItemLevel: maxItemLevel,
            MinQuality: minQuality,
            MinSockets: minSockets,
            Corrupted: corrupted,
            MaxPrice: maxPrice,
            PriceCurrency: priceCurrency,
            StatusOption: "online",
            StatFilters: statFilters,
            SummaryPills: Array.Empty<string>(),
            UnrecognizedTerms: unrecognized);

        IReadOnlyList<string> pills = Poe2TradeFormatting.BuildPills(spec);
        return spec with { SummaryPills = pills };
    }

    private static string ResolveLeague(ref string text, string? defaultLeague, List<string> warnings)
    {
        try
        {
            MatchCollection matches = InLeagueRegex.Matches(text);
            foreach (Match match in matches)
            {
                int contentStart = match.Index + match.Length;
                bool hadThe = false;
                if (StartsWithWord(text, contentStart, "the"))
                {
                    contentStart += 3;
                    while (contentStart < text.Length && text[contentStart] == ' ')
                    {
                        contentStart++;
                    }

                    hadThe = true;
                }

                while (contentStart < text.Length && text[contentStart] == ' ')
                {
                    contentStart++;
                }

                if (contentStart >= text.Length)
                {
                    continue;
                }

                foreach ((string phrase, string canonical) in KnownLeagues)
                {
                    if (!MatchesPhraseAt(text, contentStart, phrase))
                    {
                        continue;
                    }

                    int end = contentStart + phrase.Length;
                    int maskEnd = ConsumeOptionalLeagueWord(text, end);
                    text = MaskRange(text, match.Index, maskEnd - match.Index);
                    return canonical;
                }

                if (TryFindUnknownLeagueCandidate(text, contentStart, hadThe, out string ignoredLeague, out int ignoredEnd))
                {
                    int maskEnd = ConsumeOptionalLeagueWord(text, ignoredEnd);
                    text = MaskRange(text, match.Index, maskEnd - match.Index);
                    warnings.Add($"Ignoring unrecognized league '{ignoredLeague}'.");
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            throw;
        }

        if (string.IsNullOrWhiteSpace(defaultLeague))
        {
            return Poe2TradeLeagues.DefaultSeasonalLeague;
        }

        if (Poe2TradeLeagues.TryNormalizeLeague(defaultLeague, out string normalizedDefault))
        {
            return normalizedDefault;
        }

        warnings.Add("Ignoring invalid default league; using Conquerors of Wraeclast.");
        return Poe2TradeLeagues.DefaultSeasonalLeague;
    }

    private static bool TryFindUnknownLeagueCandidate(
        string text,
        int contentStart,
        bool hadThe,
        out string league,
        out int end)
    {
        league = string.Empty;
        end = contentStart;

        var tokens = new List<(string Value, int Start, int End)>();
        int pos = contentStart;
        while (tokens.Count < 4)
        {
            while (pos < text.Length && text[pos] == ' ')
            {
                pos++;
            }

            if (pos >= text.Length)
            {
                break;
            }

            int tokenStart = pos;
            while (pos < text.Length && text[pos] != ' ')
            {
                pos++;
            }

            int tokenEnd = pos;
            string token = text[tokenStart..tokenEnd].TrimEnd('.', ',', ';', ':', '!', '?');
            if (token.Length == 0 || !IsLeagueToken(token))
            {
                break;
            }

            if (LeagueStopWords.Contains(token))
            {
                break;
            }

            tokens.Add((token, tokenStart, tokenStart + token.Length));
        }

        if (tokens.Count == 0)
        {
            return false;
        }

        for (int count = tokens.Count; count >= 1; count--)
        {
            string candidate = string.Join(" ", tokens.Take(count).Select(token => token.Value));
            if (!Poe2TradeLeagues.TryNormalizeLeague(candidate, out _))
            {
                continue;
            }

            int candidateEnd = tokens[count - 1].End;
            bool followedByLeagueWord = ConsumeOptionalLeagueWord(text, candidateEnd) > candidateEnd;
            bool capitalized = tokens[0].Value.Length > 0 && char.IsUpper(tokens[0].Value[0]);
            if (!capitalized && !hadThe && !followedByLeagueWord)
            {
                continue;
            }

            league = candidate;
            end = candidateEnd;
            return true;
        }

        return false;
    }

    private static bool IsLeagueToken(string token)
    {
        foreach (char c in token)
        {
            bool allowed = c is >= 'A' and <= 'Z'
                or >= 'a' and <= 'z'
                or >= '0' and <= '9'
                or '\''
                or '-';
            if (!allowed)
            {
                return false;
            }
        }

        return token.Length > 0;
    }

    private static int ConsumeOptionalLeagueWord(string text, int end)
    {
        int position = end;
        while (position < text.Length && text[position] == ' ')
        {
            position++;
        }

        if (StartsWithWord(text, position, "league"))
        {
            return position + 6;
        }

        return end;
    }

    private static bool StartsWithWord(string text, int start, string word)
    {
        if (start < 0 || start + word.Length > text.Length)
        {
            return false;
        }

        if (string.Compare(text, start, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) != 0)
        {
            return false;
        }

        int after = start + word.Length;
        return after >= text.Length || !IsAsciiAlnum(text[after]);
    }

    private static bool MatchesPhraseAt(string text, int start, string phrase)
    {
        if (start < 0 || start + phrase.Length > text.Length)
        {
            return false;
        }

        if (string.Compare(text, start, phrase, 0, phrase.Length, StringComparison.OrdinalIgnoreCase) != 0)
        {
            return false;
        }

        int after = start + phrase.Length;
        return after >= text.Length || !IsAsciiAlnum(text[after]);
    }

    private static (string Phrase, string Canonical)[] BuildKnownLeagues()
    {
        (string Phrase, string Canonical)[] entries =
        [
            ("hc ssf conquerors of wraeclast", "HC SSF Conquerors of Wraeclast"),
            ("hardcore ssf conquerors of wraeclast", "HC SSF Conquerors of Wraeclast"),
            ("ssf hardcore conquerors of wraeclast", "HC SSF Conquerors of Wraeclast"),
            ("ssf conquerors of wraeclast", "SSF Conquerors of Wraeclast"),
            ("hc conquerors of wraeclast", "HC Conquerors of Wraeclast"),
            ("hardcore conquerors of wraeclast", "HC Conquerors of Wraeclast"),
            ("conquerors of wraeclast", Poe2TradeLeagues.DefaultSeasonalLeague),
            ("hc ssf standard", "HC SSF Standard"),
            ("hardcore ssf standard", "HC SSF Standard"),
            ("ssf standard", "SSF Standard"),
            ("standard", Poe2TradeLeagues.Standard),
            ("hardcore", Poe2TradeLeagues.Hardcore),
            ("ssf", "SSF Conquerors of Wraeclast"),
            ("hc", Poe2TradeLeagues.Hardcore),
        ];

        return entries
            .OrderByDescending(entry => entry.Phrase.Length)
            .ThenBy(entry => entry.Phrase, StringComparer.Ordinal)
            .ToArray();
    }

    private static string BuildCurrencyWord()
    {
        string alternation = BuildAliasAlternation(Poe2TradeStatCatalog.AllCurrencyAliases);
        return @"(?:" + alternation + @")(?![A-Za-z0-9])(?!\s*(?:res|resistance|resist|resists|skills?|damage|dmg|attributes?|chance|bonus|regen|regeneration|rating|speed|levels?|pool)\b)";
    }

    private static Regex CreateAliasRegex(IReadOnlyList<string> aliases, TimeSpan timeout)
    {
        string pattern = @"(?<![A-Za-z0-9])(?:" + BuildAliasAlternation(aliases) + @")(?![A-Za-z0-9])";
        return new Regex(
            pattern,
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
            timeout);
    }

    private static string BuildAliasAlternation(IReadOnlyList<string> aliases)
    {
        string[] ordered = aliases
            .Where(alias => !string.IsNullOrWhiteSpace(alias))
            .OrderByDescending(alias => alias.Length)
            .ThenBy(alias => alias, StringComparer.Ordinal)
            .Select(ToAliasPattern)
            .ToArray();
        return string.Join("|", ordered);
    }

    private static string ToAliasPattern(string alias)
    {
        string[] parts = alias.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(@"\s+", parts.Select(Regex.Escape));
    }

    private static string? ExtractQuotedItemName(ref string text, string? existing, List<string> warnings)
    {
        MatchCollection matches = QuotedItemNameRegex.Matches(text);
        if (matches.Count == 0)
        {
            return existing;
        }

        string? chosen = existing;
        foreach (Match match in matches)
        {
            string candidate = match.Groups["name"].Value.Trim();
            if (Poe2TradeFormatting.TryNormalizeItemLabel(candidate, out string normalized))
            {
                if (chosen is null)
                {
                    chosen = normalized;
                }
                else if (!string.Equals(chosen, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    warnings.Add("Multiple quoted item names found; using the first one.");
                }
            }
            else if (candidate.Length > 0)
            {
                warnings.Add("Ignoring an invalid quoted item name.");
            }
        }

        text = MaskMatches(text, matches);
        return chosen;
    }

    private static void ExtractPrice(
        ref string text,
        List<string> warnings,
        ref double? maxPrice,
        ref string? priceCurrency)
    {
        MatchCollection matches = PriceRegex.Matches(text);
        if (matches.Count == 0)
        {
            return;
        }

        double? chosenPrice = null;
        string? chosenCurrency = null;
        foreach (Match match in matches)
        {
            bool first = match.Groups["amt1"].Success;
            string amountText = first ? match.Groups["amt1"].Value : match.Groups["amt2"].Value;
            string currencyText = first ? match.Groups["cur1"].Value : match.Groups["cur2"].Value;
            if (!double.TryParse(amountText, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double amount)
                || !double.IsFinite(amount)
                || amount <= 0)
            {
                warnings.Add("Ignoring a price cap that is not a positive number.");
                continue;
            }

            if (!Poe2TradeStatCatalog.TryResolveCurrency(currencyText, out string currency))
            {
                warnings.Add($"Ignoring an unrecognized price currency '{currencyText}'.");
                continue;
            }

            if (chosenPrice is null)
            {
                chosenPrice = amount;
                chosenCurrency = currency;
            }
            else if (Math.Abs(chosenPrice.Value - amount) > double.Epsilon
                || !string.Equals(chosenCurrency, currency, StringComparison.Ordinal))
            {
                warnings.Add("Multiple price caps found; using the first one.");
            }
        }

        text = MaskMatches(text, matches);
        if (chosenPrice.HasValue)
        {
            maxPrice = chosenPrice;
            priceCurrency = chosenCurrency;
        }
    }

    private static bool? ExtractCorrupted(ref string text, List<string> warnings)
    {
        MatchCollection matches = CorruptionRegex.Matches(text);
        if (matches.Count == 0)
        {
            return null;
        }

        bool sawPos = false;
        bool sawNeg = false;
        foreach (Match match in matches)
        {
            if (match.Groups["neg"].Success)
            {
                sawNeg = true;
            }
            else
            {
                sawPos = true;
            }
        }

        bool? result;
        if (sawPos && sawNeg)
        {
            result = matches[0].Groups["pos"].Success;
            warnings.Add("Conflicting corruption filters found; using the first one.");
        }
        else
        {
            result = sawPos;
        }

        text = MaskMatches(text, matches);
        return result;
    }

    private static void ExtractItemLevel(
        ref string text,
        List<string> warnings,
        ref int? minItemLevel,
        ref int? maxItemLevel)
    {
        MatchCollection matches = ItemLevelRegex.Matches(text);
        if (matches.Count == 0)
        {
            return;
        }

        bool applied = false;
        foreach (Match match in matches)
        {
            if (!int.TryParse(match.Groups["min"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int min))
            {
                continue;
            }

            int? max = null;
            if (match.Groups["max"].Success)
            {
                if (int.TryParse(match.Groups["max"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedMax))
                {
                    max = parsedMax;
                }
            }

            if (min is < 1 or > 100 || (max.HasValue && (max.Value is < 1 or > 100 || max.Value < min)))
            {
                warnings.Add("Ignoring an out-of-range item level filter.");
                continue;
            }

            if (applied)
            {
                warnings.Add("Multiple item level filters found; using the first one.");
                continue;
            }

            minItemLevel = min;
            maxItemLevel = max;
            applied = true;
        }

        text = MaskMatches(text, matches);
    }

    private static int? ExtractMinSockets(ref string text, List<string> warnings)
    {
        MatchCollection matches = SocketsRegex.Matches(text);
        if (matches.Count == 0)
        {
            return null;
        }

        int? result = null;
        foreach (Match match in matches)
        {
            if (!int.TryParse(match.Groups["min"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int sockets))
            {
                continue;
            }

            if (sockets is < 1 or > 6)
            {
                warnings.Add("Ignoring an out-of-range socket filter.");
                continue;
            }

            if (result.HasValue)
            {
                warnings.Add("Multiple socket filters found; using the first one.");
                continue;
            }

            result = sockets;
        }

        text = MaskMatches(text, matches);
        return result;
    }

    private static int? ExtractMinQuality(ref string text, List<string> warnings)
    {
        MatchCollection matches = QualityRegex.Matches(text);
        if (matches.Count == 0)
        {
            return null;
        }

        int? result = null;
        foreach (Match match in matches)
        {
            string valueText = match.Groups["q1"].Success ? match.Groups["q1"].Value : match.Groups["q2"].Value;
            if (!int.TryParse(valueText, NumberStyles.None, CultureInfo.InvariantCulture, out int quality))
            {
                continue;
            }

            if (quality is < 1 or > 100)
            {
                warnings.Add("Ignoring an out-of-range quality filter.");
                continue;
            }

            if (result.HasValue)
            {
                warnings.Add("Multiple quality filters found; using the first one.");
                continue;
            }

            result = quality;
        }

        text = MaskMatches(text, matches);
        return result;
    }

    private static string? ExtractRarity(ref string text, List<string> warnings)
    {
        MatchCollection matches = RarityAliasRegex.Matches(text);
        if (matches.Count == 0)
        {
            return null;
        }

        string? chosen = null;
        foreach (Match match in matches)
        {
            if (!Poe2TradeStatCatalog.TryResolveRarity(match.Value, out string rarity))
            {
                continue;
            }

            if (chosen is null)
            {
                chosen = rarity;
            }
            else if (!string.Equals(chosen, rarity, StringComparison.Ordinal))
            {
                warnings.Add("Multiple rarities found; using the first one.");
            }
        }

        text = MaskMatches(text, matches);
        return chosen;
    }

    private static void ExtractCategory(
        ref string text,
        List<string> warnings,
        ref string? category,
        ref string? categoryLabel)
    {
        MatchCollection matches = CategoryAliasRegex.Matches(text);
        if (matches.Count == 0)
        {
            return;
        }

        Poe2TradeCategoryDefinition? chosen = null;
        var acceptedMatches = new List<Match>();
        foreach (Match match in matches)
        {
            if (!Poe2TradeStatCatalog.TryResolveCategory(match.Value, out Poe2TradeCategoryDefinition? definition))
            {
                continue;
            }

            if (IsEnergyShieldShieldAlias(text, match, definition))
            {
                // Leave "energy" + "shield" intact so the Energy Shield stat parser can bind it.
                continue;
            }

            acceptedMatches.Add(match);
            if (chosen is null)
            {
                chosen = definition;
            }
            else if (!string.Equals(chosen.Option, definition.Option, StringComparison.Ordinal))
            {
                warnings.Add($"Multiple item categories found; using {chosen.Label}.");
            }
        }

        text = MaskAcceptedMatches(text, acceptedMatches);
        if (chosen is not null)
        {
            category = chosen.Option;
            categoryLabel = chosen.Label;
        }
    }

    private static bool IsEnergyShieldShieldAlias(
        string text,
        Match match,
        Poe2TradeCategoryDefinition definition)
    {
        if (!string.Equals(definition.Option, "armour.shield", StringComparison.Ordinal))
        {
            return false;
        }

        string normalized = Poe2TradeStatCatalog.NormalizeLookupKey(match.Value);
        if (normalized is not ("shield" or "shields"))
        {
            return false;
        }

        int index = match.Index - 1;
        while (index >= 0 && char.IsWhiteSpace(text[index]))
        {
            index--;
        }

        int end = index + 1;
        while (index >= 0 && char.IsLetter(text[index]))
        {
            index--;
        }

        int start = index + 1;
        if (start >= end)
        {
            return false;
        }

        string previousWord = text[start..end];
        return string.Equals(previousWord, "energy", StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<Poe2TradeStatFilter> ExtractStats(ref string text, List<string> warnings)
    {
        MatchCollection matches = StatAliasRegex.Matches(text);
        if (matches.Count == 0)
        {
            return Array.Empty<Poe2TradeStatFilter>();
        }

        var filters = new List<Poe2TradeStatFilter>();
        var indexById = new Dictionary<string, int>(StringComparer.Ordinal);
        int previousEnd = 0;

        foreach (Match match in matches)
        {
            int matchStart = match.Index;
            int matchEnd = match.Index + match.Length;
            if (!Poe2TradeStatCatalog.TryResolveStat(match.Value, out Poe2TradeStatDefinition? definition))
            {
                previousEnd = matchEnd;
                continue;
            }

            int windowStart = Math.Max(Math.Max(0, matchStart - 40), previousEnd);
            string prefix = text[windowStart..matchStart];
            prefix = TrimPrefixClause(prefix);
            prefix = StripTrailingConnectors(prefix);

            StatBounds? bounds = null;
            bool invalidThreshold = false;
            if (NegativeThresholdPrefixRegex.IsMatch(prefix))
            {
                warnings.Add($"Ignoring negative stat threshold for {definition.PillLabel}.");
                invalidThreshold = true;
            }
            else if (ScientificThresholdPrefixRegex.IsMatch(prefix))
            {
                warnings.Add($"Ignoring scientific notation stat threshold for {definition.PillLabel}.");
                invalidThreshold = true;
            }
            else
            {
                bounds = ExtractPrefixBounds(prefix);
            }

            if (!invalidThreshold && bounds is null)
            {
                int suffixLimit = Math.Min(text.Length, matchEnd + 32);
                string suffix = text[matchEnd..suffixLimit];
                suffix = TrimSuffixClause(suffix);
                if (NegativeThresholdSuffixRegex.IsMatch(suffix))
                {
                    warnings.Add($"Ignoring negative stat threshold for {definition.PillLabel}.");
                    invalidThreshold = true;
                }
                else if (ScientificThresholdSuffixRegex.IsMatch(suffix))
                {
                    warnings.Add($"Ignoring scientific notation stat threshold for {definition.PillLabel}.");
                    invalidThreshold = true;
                }
                else
                {
                    bounds = ExtractSuffixBounds(suffix);
                }
            }

            if (invalidThreshold)
            {
                previousEnd = matchEnd;
                continue;
            }

            double? min = bounds?.Min;
            double? max = bounds?.Max;
            if (min.HasValue && max.HasValue && min.Value > max.Value)
            {
                (min, max) = (max, min);
                warnings.Add($"Reversed range for {definition.PillLabel}; swapped the bounds.");
            }

            if (indexById.TryGetValue(definition.StatId, out int existingIndex))
            {
                Poe2TradeStatFilter existing = filters[existingIndex];
                double? mergedMin = CombineMin(existing.Min, min);
                double? mergedMax = CombineMax(existing.Max, max);
                if (mergedMin.HasValue && mergedMax.HasValue && mergedMin.Value > mergedMax.Value)
                {
                    warnings.Add($"Conflicting bounds for {definition.PillLabel}; kept the tighter minimum.");
                    mergedMax = null;
                }

                filters[existingIndex] = existing with { Min = mergedMin, Max = mergedMax };
            }
            else
            {
                indexById[definition.StatId] = filters.Count;
                filters.Add(new Poe2TradeStatFilter(definition.StatId, definition.DisplayLabel, min, max));
            }

            previousEnd = matchEnd;
        }

        text = MaskMatches(text, matches);
        return filters;
    }

    private static double? CombineMin(double? existing, double? candidate)
    {
        if (!existing.HasValue)
        {
            return candidate;
        }

        if (!candidate.HasValue)
        {
            return existing;
        }

        return Math.Max(existing.Value, candidate.Value);
    }

    private static double? CombineMax(double? existing, double? candidate)
    {
        if (!existing.HasValue)
        {
            return candidate;
        }

        if (!candidate.HasValue)
        {
            return existing;
        }

        return Math.Min(existing.Value, candidate.Value);
    }

    private static StatBounds? ExtractPrefixBounds(string prefix)
    {
        if (prefix.Length == 0)
        {
            return null;
        }

        Match rangeMatch = PrefixRangeRegex.Match(prefix);
        if (rangeMatch.Success)
        {
            double? min = ParseNumber(rangeMatch.Groups["min"]);
            double? max = ParseNumber(rangeMatch.Groups["max"]);
            if (min.HasValue && max.HasValue)
            {
                return new StatBounds(min, max);
            }
        }

        Match maxMatch = PrefixMaxRegex.Match(prefix);
        if (maxMatch.Success)
        {
            double? max = ParseNumber(maxMatch.Groups["max"]);
            if (max.HasValue)
            {
                return new StatBounds(null, max);
            }
        }

        Match minMatch = PrefixMinRegex.Match(prefix);
        if (minMatch.Success)
        {
            double? min = ParseNumber(minMatch.Groups["min"]);
            if (min.HasValue)
            {
                return new StatBounds(min, null);
            }
        }

        return null;
    }

    private static StatBounds? ExtractSuffixBounds(string suffix)
    {
        if (string.IsNullOrWhiteSpace(suffix))
        {
            return null;
        }

        Match rangeMatch = SuffixRangeRegex.Match(suffix);
        if (rangeMatch.Success)
        {
            double? min = ParseNumber(rangeMatch.Groups["min"]);
            double? max = ParseNumber(rangeMatch.Groups["max"]);
            if (min.HasValue && max.HasValue)
            {
                return new StatBounds(min, max);
            }
        }

        Match maxMatch = SuffixMaxRegex.Match(suffix);
        if (maxMatch.Success)
        {
            double? max = ParseNumber(maxMatch.Groups["max"]);
            if (max.HasValue)
            {
                return new StatBounds(null, max);
            }
        }

        Match minMatch = SuffixMinRegex.Match(suffix);
        if (minMatch.Success)
        {
            double? min = ParseNumber(minMatch.Groups["min"]);
            if (min.HasValue)
            {
                return new StatBounds(min, null);
            }
        }

        return null;
    }

    private static double? ParseNumber(Group group)
    {
        if (!group.Success)
        {
            return null;
        }

        if (double.TryParse(group.Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double value)
            && double.IsFinite(value))
        {
            return value;
        }

        return null;
    }

    private static string TrimPrefixClause(string prefix)
    {
        MatchCollection matches = PrefixSeparatorRegex.Matches(prefix);
        if (matches.Count == 0)
        {
            return prefix;
        }

        Match last = matches[^1];
        return prefix[(last.Index + last.Length)..];
    }

    private static string TrimSuffixClause(string suffix)
    {
        Match separator = SuffixSeparatorRegex.Match(suffix);
        return separator.Success ? suffix[..separator.Index] : suffix;
    }

    private static string StripTrailingConnectors(string text)
    {
        string current = text.TrimEnd();
        while (current.Length > 0)
        {
            int cut = -1;
            foreach (string connector in ConnectorWords)
            {
                if (!current.EndsWith(connector, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                int index = current.Length - connector.Length;
                if (index == 0 || !IsAsciiAlnum(current[index - 1]))
                {
                    cut = index;
                    break;
                }
            }

            if (cut < 0)
            {
                break;
            }

            current = current[..cut].TrimEnd();
        }

        return current;
    }

    private static string? ExtractNamedItem(ref string text, string? existing, List<string> warnings)
    {
        Match match = NamedItemRegex.Match(text);
        if (!match.Success)
        {
            return existing;
        }

        string rawName = match.Groups["name"].Value;
        string[] parts = rawName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var kept = new List<string>();
        foreach (string part in parts)
        {
            if (kept.Count >= 4)
            {
                break;
            }

            if (NameCutWords.Contains(part))
            {
                break;
            }

            kept.Add(part);
        }

        string candidate = string.Join(" ", kept);
        string? result = existing;
        if (kept.Count > 0 && Poe2TradeFormatting.TryNormalizeItemLabel(candidate, out string normalized))
        {
            if (result is null)
            {
                result = normalized;
            }
            else if (!string.Equals(result, normalized, StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add("Multiple item names found; using the first one.");
            }
        }
        else if (candidate.Length > 0)
        {
            warnings.Add("Ignoring an invalid item name.");
        }

        text = MaskRange(text, match.Index, match.Length);
        return result;
    }

    private static string? ClassifyLeftovers(
        string text,
        string? existingItemName,
        string? rarity,
        List<string> warnings,
        out IReadOnlyList<string> unrecognized)
    {
        var tokens = new List<(string Value, bool Capitalized)>();
        MatchCollection matches = TokenRegex.Matches(text);
        foreach (Match match in matches)
        {
            string token = match.Value;
            if (StopWords.Contains(token) || IsScientificFragment(token))
            {
                continue;
            }

            tokens.Add((token, char.IsUpper(token[0])));
        }

        string? itemName = existingItemName;
        bool usedTokensAsName = false;
        if (itemName is null && tokens.Count > 0 && tokens.Count <= 4)
        {
            bool allCapitalized = tokens.All(token => token.Capitalized);
            bool uniqueNameSearch = string.Equals(rarity, "unique", StringComparison.Ordinal);
            if (allCapitalized || uniqueNameSearch)
            {
                string candidate = string.Join(" ", tokens.Select(token => token.Value));
                if (Poe2TradeFormatting.TryNormalizeItemLabel(candidate, out string normalized))
                {
                    itemName = normalized;
                    usedTokensAsName = true;
                }
            }
        }

        var terms = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!usedTokensAsName)
        {
            foreach ((string value, _) in tokens)
            {
                string lowered = value.ToLowerInvariant();
                if (seen.Add(lowered))
                {
                    terms.Add(lowered);
                }
            }
        }

        unrecognized = Array.AsReadOnly(terms.ToArray());
        if (terms.Count > 0)
        {
            warnings.Add($"Ignored unrecognized terms: {string.Join(", ", terms)}.");
        }

        return itemName;
    }

    private static bool IsScientificFragment(string token)
    {
        if (token.Length < 2 || token[0] is not ('e' or 'E'))
        {
            return false;
        }

        for (int i = 1; i < token.Length; i++)
        {
            if (!char.IsDigit(token[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static string MaskAcceptedMatches(string text, List<Match> matches)
    {
        if (matches.Count == 0)
        {
            return text;
        }

        char[] chars = text.ToCharArray();
        foreach (Match match in matches)
        {
            int end = Math.Min(chars.Length, match.Index + match.Length);
            for (int i = match.Index; i < end; i++)
            {
                chars[i] = ' ';
            }
        }

        return new string(chars);
    }

    private static string MaskMatches(string text, MatchCollection matches)
    {
        if (matches.Count == 0)
        {
            return text;
        }

        char[] chars = text.ToCharArray();
        foreach (Match match in matches)
        {
            int end = Math.Min(chars.Length, match.Index + match.Length);
            for (int i = match.Index; i < end; i++)
            {
                chars[i] = ' ';
            }
        }

        return new string(chars);
    }

    private static string MaskRange(string text, int index, int length)
    {
        if (length <= 0 || index < 0 || index >= text.Length)
        {
            return text;
        }

        int end = Math.Min(text.Length, index + length);
        char[] chars = text.ToCharArray();
        for (int i = index; i < end; i++)
        {
            chars[i] = ' ';
        }

        return new string(chars);
    }

    private static bool ExceedsRuneLimit(string text, int maxChars)
    {
        if (text.Length > maxChars * 2)
        {
            return true;
        }

        int count = 0;
        foreach (Rune _ in text.EnumerateRunes())
        {
            count++;
            if (count > maxChars)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAsciiAlnum(char c)
    {
        return c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9';
    }

    private sealed record StatBounds(double? Min, double? Max);
}
