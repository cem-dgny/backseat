using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Backseat.Core.Poe2.Trade;

/// <summary>
/// Builds canonical, URL-encoded, allowlisted PoE2 trade2 search links from
/// parsed query specs or natural-language voice requests. Strictly offline:
/// never opens a browser and never performs HTTP requests.
/// </summary>
public sealed class Poe2TradeLinkBuilder : IPoe2TradeLinkBuilder
{
    public const int MaxUrlLength = 4096;

    private const string AllowedHost = "www.pathofexile.com";

    private const string AllowedPathPrefix = "/trade2/search/poe2/";

    private const double MaxPriceLimit = 1_000_000_000d;

    private const double MaxStatValue = 1_000_000_000d;

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = false,
    };

    private static readonly string[] AllowedStatusOptions = ["online", "any", "securable"];

    private readonly IPoe2TradeQueryParser _parser;

    public Poe2TradeLinkBuilder(IPoe2TradeQueryParser? parser = null)
    {
        _parser = parser ?? new Poe2TradeQueryParser();
    }

    public Poe2TradeLinkResult BuildLink(Poe2TradeQuerySpec spec)
    {
        if (spec is null)
        {
            return Failure("A trade query specification is required.", null);
        }

        if (!Poe2TradeLeagues.TryNormalizeLeague(spec.League, out string league))
        {
            return Failure("The league name is not valid for a trade search.", spec);
        }

        string status = NormalizeStatus(spec.StatusOption);
        if (!AllowedStatusOptions.Contains(status, StringComparer.Ordinal))
        {
            return Failure($"Unsupported trade listing status '{TruncateForMessage(spec.StatusOption)}'.", spec);
        }

        string? itemName = null;
        if (!string.IsNullOrWhiteSpace(spec.ItemName))
        {
            if (!Poe2TradeFormatting.TryNormalizeItemLabel(spec.ItemName, out string normalizedName))
            {
                return Failure("The item name contains unsupported characters.", spec);
            }

            itemName = normalizedName;
        }

        string? itemType = null;
        if (!string.IsNullOrWhiteSpace(spec.ItemType))
        {
            if (!Poe2TradeFormatting.TryNormalizeItemLabel(spec.ItemType, out string normalizedType))
            {
                return Failure("The item type contains unsupported characters.", spec);
            }

            itemType = normalizedType;
        }

        string? category = null;
        string? categoryLabel = null;
        if (!string.IsNullOrWhiteSpace(spec.Category))
        {
            if (!Poe2TradeStatCatalog.TryResolveCategory(spec.Category, out Poe2TradeCategoryDefinition? categoryDefinition))
            {
                return Failure($"Unsupported item category '{TruncateForMessage(spec.Category)}'.", spec);
            }

            category = categoryDefinition.Option;
            categoryLabel = categoryDefinition.Label;
        }

        string? rarity = null;
        if (!string.IsNullOrWhiteSpace(spec.Rarity))
        {
            if (!Poe2TradeStatCatalog.TryResolveRarity(spec.Rarity, out string resolvedRarity))
            {
                return Failure($"Unsupported item rarity '{TruncateForMessage(spec.Rarity)}'.", spec);
            }

            rarity = resolvedRarity;
        }

        string? currency = null;
        if (!string.IsNullOrWhiteSpace(spec.PriceCurrency))
        {
            if (!Poe2TradeStatCatalog.TryResolveCurrency(spec.PriceCurrency, out string resolvedCurrency))
            {
                return Failure($"Unsupported price currency '{TruncateForMessage(spec.PriceCurrency)}'.", spec);
            }

            currency = resolvedCurrency;
        }

        if (spec.MaxPrice.HasValue)
        {
            double maxPrice = spec.MaxPrice.Value;
            if (!double.IsFinite(maxPrice) || maxPrice <= 0 || maxPrice > MaxPriceLimit)
            {
                return Failure("The maximum price must be a positive, finite number.", spec);
            }

            if (currency is null)
            {
                return Failure("A price currency is required when a maximum price is set.", spec);
            }
        }

        if (spec.MinItemLevel.HasValue && spec.MinItemLevel.Value is < 1 or > 100)
        {
            return Failure("Item level filters must be between 1 and 100.", spec);
        }

        if (spec.MaxItemLevel.HasValue && spec.MaxItemLevel.Value is < 1 or > 100)
        {
            return Failure("Item level filters must be between 1 and 100.", spec);
        }

        if (spec.MinItemLevel.HasValue
            && spec.MaxItemLevel.HasValue
            && spec.MinItemLevel.Value > spec.MaxItemLevel.Value)
        {
            return Failure("The minimum item level cannot exceed the maximum item level.", spec);
        }

        if (spec.MinQuality.HasValue && spec.MinQuality.Value is <= 0 or > 100)
        {
            return Failure("Quality filters must be between 1 and 100.", spec);
        }

        if (spec.MinSockets.HasValue && spec.MinSockets.Value is < 1 or > 6)
        {
            return Failure("Socket filters must be between 1 and 6.", spec);
        }

        var statFilters = new List<Poe2TradeStatFilter>();
        var seenStatIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Poe2TradeStatFilter? filter in spec.StatFilters ?? [])
        {
            if (filter is null)
            {
                return Failure("Stat filters cannot contain null entries.", spec);
            }

            if (!IsSafeStatId(filter.StatId))
            {
                return Failure($"Unsupported stat filter id '{TruncateForMessage(filter.StatId)}'.", spec);
            }

            if (!seenStatIds.Add(filter.StatId))
            {
                return Failure($"Duplicate stat filter id '{TruncateForMessage(filter.StatId)}'.", spec);
            }

            if (filter.Min.HasValue
                && (!double.IsFinite(filter.Min.Value)
                    || filter.Min.Value < 0
                    || filter.Min.Value > MaxStatValue))
            {
                return Failure("Stat filter minimums must be finite numbers between 0 and 1000000000.", spec);
            }

            if (filter.Max.HasValue
                && (!double.IsFinite(filter.Max.Value)
                    || filter.Max.Value < 0
                    || filter.Max.Value > MaxStatValue))
            {
                return Failure("Stat filter maximums must be finite numbers between 0 and 1000000000.", spec);
            }

            if (filter.Min.HasValue
                && filter.Max.HasValue
                && filter.Min.Value > filter.Max.Value)
            {
                return Failure("A stat filter minimum cannot exceed its maximum.", spec);
            }

            string label = filter.DisplayLabel;
            if (string.IsNullOrWhiteSpace(label))
            {
                label = Poe2TradeStatCatalog.TryResolveStat(filter.StatId, out Poe2TradeStatDefinition? definition)
                    ? definition.DisplayLabel
                    : "Stat";
            }

            if (!IsSafeDisplayLabel(label))
            {
                return Failure("The stat filter display label contains unsupported characters.", spec);
            }

            statFilters.Add(filter with { DisplayLabel = label });
        }

        Poe2TradeQuerySpec normalizedSpec = spec with
        {
            League = league,
            ItemName = itemName,
            ItemType = itemType,
            Category = category,
            CategoryLabel = categoryLabel,
            Rarity = rarity,
            PriceCurrency = currency,
            StatusOption = status,
            StatFilters = statFilters,
            SummaryPills = Array.Empty<string>(),
        };

        IReadOnlyList<string> pills = Poe2TradeFormatting.BuildPills(normalizedSpec);
        normalizedSpec = normalizedSpec with { SummaryPills = pills };
        string summary = Poe2TradeFormatting.BuildSummary(league, pills);
        string json = BuildCanonicalJson(normalizedSpec);

        string encodedLeague = EncodeLeagueSegment(league);
        string encodedQuery = Uri.EscapeDataString(json);
        string url = $"https://{AllowedHost}{AllowedPathPrefix}{encodedLeague}?q={encodedQuery}";
        if (url.Length > MaxUrlLength)
        {
            return Failure($"The generated trade link exceeds the {MaxUrlLength} character limit.", spec);
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || !IsAllowedTrade2Uri(uri))
        {
            return Failure("The generated trade link failed safety validation.", spec);
        }

        return new Poe2TradeLinkResult(
            Success: true,
            SearchUri: uri,
            RawQueryJson: json,
            Spec: normalizedSpec,
            Summary: summary,
            Warnings: Array.Empty<string>(),
            Error: null);
    }

    public Poe2TradeLinkResult BuildFromNaturalLanguage(string? userText, string? defaultLeague = null)
    {
        if (!_parser.LooksLikeTradeSearchRequest(userText))
        {
            return Failure("That does not look like a trade search request.", null);
        }

        Poe2TradeQuerySpec? spec = _parser.TryParse(
            userText,
            defaultLeague,
            out IReadOnlyList<string> warnings,
            out string? error);
        if (spec is null)
        {
            return new Poe2TradeLinkResult(
                Success: false,
                SearchUri: null,
                RawQueryJson: null,
                Spec: null,
                Summary: null,
                Warnings: warnings,
                Error: error ?? "Could not understand the trade search request.");
        }

        Poe2TradeLinkResult result = BuildLink(spec);
        if (warnings.Count > 0)
        {
            IReadOnlyList<string> combined = result.Warnings.Count == 0
                ? warnings
                : Array.AsReadOnly(warnings.Concat(result.Warnings).ToArray());
            result = result with { Warnings = combined };
        }

        return result;
    }

    /// <summary>
    /// Strict allowlist guard for generated and externally supplied PoE2 trade2
    /// search URIs. Enforces HTTPS, exact host/authority, default port, no
    /// userinfo or fragment, a single raw-safe league segment, a leading
    /// <c>?q=</c> query, total length at most 4096 characters, and a decoded
    /// <c>q</c> payload that is a valid JSON object containing a <c>query</c> object.
    /// </summary>
    public static bool IsAllowedTrade2Uri(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri)
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.Equals(uri.Host, AllowedHost, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
        {
            return false;
        }

        string original = uri.OriginalString;
        if (original.Length == 0 || original.Length > MaxUrlLength)
        {
            return false;
        }

        if (uri.AbsoluteUri.Length > MaxUrlLength)
        {
            return false;
        }

        foreach (char c in original)
        {
            if (c is < (char)0x21 or > (char)0x7E || c == '\\')
            {
                return false;
            }
        }

        int schemeSeparator = original.IndexOf("://", StringComparison.Ordinal);
        if (schemeSeparator < 0)
        {
            return false;
        }

        int authorityStart = schemeSeparator + 3;
        int pathStart = original.IndexOf('/', authorityStart);
        if (pathStart < 0)
        {
            return false;
        }

        string authority = original[authorityStart..pathStart];
        if (!string.Equals(authority, AllowedHost, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int pathEnd = original.IndexOfAny(['?', '#'], pathStart);
        if (pathEnd < 0)
        {
            pathEnd = original.Length;
        }

        string rawPath = original[pathStart..pathEnd];
        if (!rawPath.StartsWith(AllowedPathPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        string leagueSegment = rawPath[AllowedPathPrefix.Length..];
        if (!IsSafeRawLeagueSegment(leagueSegment))
        {
            return false;
        }

        string decodedLeague;
        try
        {
            decodedLeague = Uri.UnescapeDataString(leagueSegment);
        }
        catch (UriFormatException)
        {
            return false;
        }

        if (!Poe2TradeLeagues.TryNormalizeLeague(decodedLeague, out string normalizedLeague))
        {
            return false;
        }

        if (!string.Equals(decodedLeague, normalizedLeague, StringComparison.Ordinal))
        {
            return false;
        }

        string canonicalLeagueSegment = EncodeLeagueSegment(normalizedLeague);
        if (!string.Equals(leagueSegment, canonicalLeagueSegment, StringComparison.Ordinal))
        {
            return false;
        }

        int queryStart = original.IndexOf('?', pathEnd);
        if (queryStart < 0)
        {
            return false;
        }

        if (original.IndexOf('#', queryStart) >= 0)
        {
            return false;
        }

        string rawQuery = original[queryStart..];
        if (!rawQuery.StartsWith("?q=", StringComparison.Ordinal))
        {
            return false;
        }

        string encodedQuery = rawQuery[3..];
        if (encodedQuery.Length == 0 || encodedQuery.IndexOf('&') >= 0)
        {
            return false;
        }

        if (ContainsUnencodedQueryChar(encodedQuery))
        {
            return false;
        }

        string decodedQuery;
        try
        {
            decodedQuery = Uri.UnescapeDataString(encodedQuery);
        }
        catch (UriFormatException)
        {
            return false;
        }

        if (decodedQuery.Length == 0)
        {
            return false;
        }

        foreach (char c in decodedQuery)
        {
            if (c is < (char)0x20 or > (char)0x7E)
            {
                return false;
            }
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(decodedQuery, new JsonDocumentOptions { MaxDepth = 32 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (!document.RootElement.TryGetProperty("query", out JsonElement queryElement))
            {
                return false;
            }

            return queryElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static string BuildCanonicalJson(Poe2TradeQuerySpec spec)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();

            writer.WritePropertyName("query");
            writer.WriteStartObject();

            writer.WritePropertyName("status");
            writer.WriteStartObject();
            writer.WriteString("option", spec.StatusOption);
            writer.WriteEndObject();

            if (!string.IsNullOrEmpty(spec.ItemName))
            {
                writer.WriteString("name", spec.ItemName);
            }

            if (!string.IsNullOrEmpty(spec.ItemType))
            {
                writer.WriteString("type", spec.ItemType);
            }

            if (spec.StatFilters.Count > 0)
            {
                writer.WritePropertyName("stats");
                writer.WriteStartArray();
                writer.WriteStartObject();
                writer.WriteString("type", "and");
                writer.WritePropertyName("filters");
                writer.WriteStartArray();
                foreach (Poe2TradeStatFilter filter in spec.StatFilters)
                {
                    writer.WriteStartObject();
                    writer.WriteString("id", filter.StatId);
                    if (filter.Min.HasValue || filter.Max.HasValue)
                    {
                        writer.WritePropertyName("value");
                        writer.WriteStartObject();
                        if (filter.Min.HasValue)
                        {
                            writer.WriteNumber("min", filter.Min.Value);
                        }

                        if (filter.Max.HasValue)
                        {
                            writer.WriteNumber("max", filter.Max.Value);
                        }

                        writer.WriteEndObject();
                    }

                    if (filter.Disabled)
                    {
                        writer.WriteBoolean("disabled", true);
                    }

                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
                writer.WriteEndArray();
            }

            bool hasTypeFilters = !string.IsNullOrEmpty(spec.Category)
                || !string.IsNullOrEmpty(spec.Rarity)
                || spec.MinItemLevel.HasValue
                || spec.MaxItemLevel.HasValue
                || spec.MinQuality.HasValue;
            bool hasEquipmentFilters = spec.MinSockets.HasValue;
            bool hasMiscFilters = spec.Corrupted.HasValue;
            bool hasTradeFilters = spec.MaxPrice.HasValue;

            if (hasTypeFilters || hasEquipmentFilters || hasMiscFilters || hasTradeFilters)
            {
                writer.WritePropertyName("filters");
                writer.WriteStartObject();

                if (hasTypeFilters)
                {
                    writer.WritePropertyName("type_filters");
                    writer.WriteStartObject();
                    writer.WritePropertyName("filters");
                    writer.WriteStartObject();
                    if (!string.IsNullOrEmpty(spec.Category))
                    {
                        writer.WritePropertyName("category");
                        writer.WriteStartObject();
                        writer.WriteString("option", spec.Category);
                        writer.WriteEndObject();
                    }

                    if (!string.IsNullOrEmpty(spec.Rarity))
                    {
                        writer.WritePropertyName("rarity");
                        writer.WriteStartObject();
                        writer.WriteString("option", spec.Rarity);
                        writer.WriteEndObject();
                    }

                    if (spec.MinItemLevel.HasValue || spec.MaxItemLevel.HasValue)
                    {
                        writer.WritePropertyName("ilvl");
                        writer.WriteStartObject();
                        if (spec.MinItemLevel.HasValue)
                        {
                            writer.WriteNumber("min", spec.MinItemLevel.Value);
                        }

                        if (spec.MaxItemLevel.HasValue)
                        {
                            writer.WriteNumber("max", spec.MaxItemLevel.Value);
                        }

                        writer.WriteEndObject();
                    }

                    if (spec.MinQuality.HasValue)
                    {
                        writer.WritePropertyName("quality");
                        writer.WriteStartObject();
                        writer.WriteNumber("min", spec.MinQuality.Value);
                        writer.WriteEndObject();
                    }

                    writer.WriteEndObject();
                    writer.WriteEndObject();
                }

                if (hasEquipmentFilters)
                {
                    writer.WritePropertyName("equipment_filters");
                    writer.WriteStartObject();
                    writer.WritePropertyName("filters");
                    writer.WriteStartObject();
                    writer.WritePropertyName("rune_sockets");
                    writer.WriteStartObject();
                    writer.WriteNumber("min", spec.MinSockets!.Value);
                    writer.WriteEndObject();
                    writer.WriteEndObject();
                    writer.WriteEndObject();
                }

                if (hasMiscFilters)
                {
                    writer.WritePropertyName("misc_filters");
                    writer.WriteStartObject();
                    writer.WritePropertyName("filters");
                    writer.WriteStartObject();

                    if (spec.Corrupted.HasValue)
                    {
                        writer.WritePropertyName("corrupted");
                        writer.WriteStartObject();
                        writer.WriteString("option", spec.Corrupted.Value ? "true" : "false");
                        writer.WriteEndObject();
                    }

                    writer.WriteEndObject();
                    writer.WriteEndObject();
                }

                if (hasTradeFilters)
                {
                    writer.WritePropertyName("trade_filters");
                    writer.WriteStartObject();
                    writer.WritePropertyName("filters");
                    writer.WriteStartObject();
                    writer.WritePropertyName("price");
                    writer.WriteStartObject();
                    writer.WriteNumber("max", spec.MaxPrice!.Value);
                    writer.WriteString("option", spec.PriceCurrency);
                    writer.WriteEndObject();
                    writer.WriteEndObject();
                    writer.WriteEndObject();
                }

                writer.WriteEndObject();
            }

            writer.WriteEndObject();

            writer.WritePropertyName("sort");
            writer.WriteStartObject();
            writer.WriteString("price", "asc");
            writer.WriteEndObject();

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string NormalizeStatus(string? statusOption)
    {
        return string.IsNullOrWhiteSpace(statusOption)
            ? "online"
            : statusOption.Trim().ToLowerInvariant();
    }

    private static bool ContainsUnencodedQueryChar(string query)
    {
        foreach (char c in query)
        {
            if (c is '{' or '}' or '"' or '<' or '>' || char.IsWhiteSpace(c) || char.IsControl(c))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Canonical league path encoding. Modern .NET percent-encodes apostrophes
    /// as %27, but the canonical trade URL form keeps allowed apostrophes
    /// literal and only percent-encodes spaces, so raw %27 is rejected as
    /// non-canonical by <see cref="IsAllowedTrade2Uri"/>.
    /// </summary>
    private static string EncodeLeagueSegment(string league)
    {
        return Uri.EscapeDataString(league).Replace("%27", "'", StringComparison.Ordinal);
    }

    private static bool IsSafeDisplayLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label) || label.Length > 120)
        {
            return false;
        }

        foreach (Rune rune in label.EnumerateRunes())
        {
            int value = rune.Value;
            if (value == 0xFFFD || value == 0x2014)
            {
                return false;
            }

            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Control
                or UnicodeCategory.Format
                or UnicodeCategory.Surrogate
                or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsSafeStatId(string? statId)
    {
        if (string.IsNullOrWhiteSpace(statId) || statId.Length > 100)
        {
            return false;
        }

        bool sawDot = false;
        int segmentLength = 0;
        foreach (char c in statId)
        {
            if (c == '.')
            {
                if (segmentLength == 0)
                {
                    return false;
                }

                sawDot = true;
                segmentLength = 0;
                continue;
            }

            bool allowed = c is >= 'A' and <= 'Z'
                or >= 'a' and <= 'z'
                or >= '0' and <= '9'
                or '_';
            if (!allowed)
            {
                return false;
            }

            segmentLength++;
        }

        return sawDot && segmentLength > 0;
    }

    private static bool IsSafeRawLeagueSegment(string segment)
    {
        if (segment.Length == 0 || segment.Length > 256)
        {
            return false;
        }

        for (int i = 0; i < segment.Length; i++)
        {
            char c = segment[i];
            bool literal = c is >= 'A' and <= 'Z'
                or >= 'a' and <= 'z'
                or >= '0' and <= '9'
                or '\''
                or '-';
            if (literal)
            {
                continue;
            }

            if (c == '%')
            {
                if (i + 2 >= segment.Length)
                {
                    return false;
                }

                bool escaped = segment[i + 1] == '2' && segment[i + 2] == '0';
                if (!escaped)
                {
                    return false;
                }

                i += 2;
                continue;
            }

            return false;
        }

        return true;
    }

    private static string TruncateForMessage(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        string trimmed = value.Trim();
        return trimmed.Length <= 40 ? trimmed : trimmed[..40] + "...";
    }

    private static Poe2TradeLinkResult Failure(string error, Poe2TradeQuerySpec? spec)
    {
        return new Poe2TradeLinkResult(
            Success: false,
            SearchUri: null,
            RawQueryJson: null,
            Spec: spec,
            Summary: null,
            Warnings: Array.Empty<string>(),
            Error: error);
    }
}
