using System.Globalization;
using System.Text;

namespace Backseat.Core.Poe2.Trade;

/// <summary>
/// Curated Path of Exile 2 trade league names plus strict normalization for
/// league segments that are embedded into generated trade URLs.
/// </summary>
public static class Poe2TradeLeagues
{
    public const string DefaultSeasonalLeague = "Conquerors of Wraeclast";

    public const string Standard = "Standard";

    public const string Hardcore = "Hardcore";

    public const int MaxLeagueLength = 64;

    private static readonly IReadOnlyList<string> PresetValues =
    [
        DefaultSeasonalLeague,
        "HC Conquerors of Wraeclast",
        "SSF Conquerors of Wraeclast",
        Standard,
        Hardcore,
        "SSF Standard",
    ];

    /// <summary>
    /// Standard league choices offered by the PoE2 trade site for the current season.
    /// </summary>
    public static IReadOnlyList<string> Presets => PresetValues;

    /// <summary>
    /// Trims, collapses internal ASCII spaces, and validates a league name.
    /// Rejects empty values, overlong names, hidden/control/surrogate runes,
    /// path or query metacharacters, dot traversal, and anything outside
    /// ASCII letters, digits, space, apostrophe, and hyphen.
    /// </summary>
    public static bool TryNormalizeLeague(string? input, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var builder = new StringBuilder(input.Length);
        bool pendingSpace = false;
        bool hasAlnum = false;

        foreach (Rune rune in input.EnumerateRunes())
        {
            int value = rune.Value;
            if (value == 0xFFFD)
            {
                // Unpaired UTF-16 surrogates enumerate as replacement runes.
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

            if (value is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                hasAlnum = true;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(rune.ToString());
        }

        if (builder.Length == 0 || builder.Length > MaxLeagueLength || !hasAlnum)
        {
            return false;
        }

        char first = builder[0];
        char last = builder[^1];
        if (first is '\'' or '-' || last is '\'' or '-')
        {
            return false;
        }

        normalized = builder.ToString();
        return true;
    }
}

/// <summary>
/// One normalized stat filter entry ready for the PoE2 trade query JSON.
/// </summary>
public sealed record Poe2TradeStatFilter(
    string StatId,
    string DisplayLabel,
    double? Min,
    double? Max,
    bool Disabled = false);

/// <summary>
/// Parsed, offline representation of a single voice-to-trade2 search request.
/// </summary>
public sealed record Poe2TradeQuerySpec
{
    public Poe2TradeQuerySpec(
        string League,
        string? ItemName = null,
        string? ItemType = null,
        string? Category = null,
        string? CategoryLabel = null,
        string? Rarity = null,
        int? MinItemLevel = null,
        int? MaxItemLevel = null,
        int? MinQuality = null,
        int? MinSockets = null,
        bool? Corrupted = null,
        double? MaxPrice = null,
        string? PriceCurrency = null,
        string StatusOption = "online",
        IReadOnlyList<Poe2TradeStatFilter>? StatFilters = null,
        IReadOnlyList<string>? SummaryPills = null,
        IReadOnlyList<string>? UnrecognizedTerms = null)
    {
        this.League = League;
        this.ItemName = ItemName;
        this.ItemType = ItemType;
        this.Category = Category;
        this.CategoryLabel = CategoryLabel;
        this.Rarity = Rarity;
        this.MinItemLevel = MinItemLevel;
        this.MaxItemLevel = MaxItemLevel;
        this.MinQuality = MinQuality;
        this.MinSockets = MinSockets;
        this.Corrupted = Corrupted;
        this.MaxPrice = MaxPrice;
        this.PriceCurrency = PriceCurrency;
        this.StatusOption = string.IsNullOrWhiteSpace(StatusOption) ? "online" : StatusOption;
        this.StatFilters = StatFilters ?? [];
        this.SummaryPills = SummaryPills ?? [];
        this.UnrecognizedTerms = UnrecognizedTerms ?? [];
    }

    public string League { get; init; }

    public string? ItemName { get; init; }

    public string? ItemType { get; init; }

    public string? Category { get; init; }

    public string? CategoryLabel { get; init; }

    public string? Rarity { get; init; }

    public int? MinItemLevel { get; init; }

    public int? MaxItemLevel { get; init; }

    public int? MinQuality { get; init; }

    public int? MinSockets { get; init; }

    public bool? Corrupted { get; init; }

    public double? MaxPrice { get; init; }

    public string? PriceCurrency { get; init; }

    public string StatusOption { get; init; }

    public IReadOnlyList<Poe2TradeStatFilter> StatFilters { get; init; }

    public IReadOnlyList<string> SummaryPills { get; init; }

    public IReadOnlyList<string> UnrecognizedTerms { get; init; }
}

/// <summary>
/// Outcome of building a validated PoE2 trade2 search link. Success is true
/// only when <see cref="SearchUri"/> passed the strict allowlist check.
/// </summary>
public sealed record Poe2TradeLinkResult(
    bool Success,
    Uri? SearchUri,
    string? RawQueryJson,
    Poe2TradeQuerySpec? Spec,
    string? Summary,
    IReadOnlyList<string> Warnings,
    string? Error);

/// <summary>
/// Offline natural-language parser that detects and converts voice requests
/// into a <see cref="Poe2TradeQuerySpec"/> without any network access.
/// </summary>
public interface IPoe2TradeQueryParser
{
    bool LooksLikeTradeSearchRequest(string? userText);

    Poe2TradeQuerySpec? TryParse(
        string? userText,
        string? defaultLeague,
        out IReadOnlyList<string> warnings,
        out string? error);
}

/// <summary>
/// Builds validated, allowlisted PoE2 trade2 search links and never performs
/// HTTP requests or opens a browser.
/// </summary>
public interface IPoe2TradeLinkBuilder
{
    Poe2TradeLinkResult BuildLink(Poe2TradeQuerySpec spec);

    Poe2TradeLinkResult BuildFromNaturalLanguage(string? userText, string? defaultLeague = null);
}
