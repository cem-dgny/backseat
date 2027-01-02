using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;

namespace Backseat.Core.Knowledge;

/// <summary>
/// Exception raised for recoverable poe2wiki.net lookup failures. Messages are
/// safe to surface and never contain raw untrusted wiki payloads.
/// </summary>
public sealed class Poe2WikiClientException : Exception
{
    public Poe2WikiClientException(string message)
        : base(message)
    {
    }

    public Poe2WikiClientException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed record Poe2WikiQuery(
    string Query,
    GameKnowledgeKind KindHint = GameKnowledgeKind.Unknown);

public sealed record Poe2WikiLookupResult(
    bool Found,
    GameKnowledgeEntry? Entry,
    IReadOnlyList<GameKnowledgeEntry> RelatedEntries,
    string? Error);

/// <summary>
/// Deterministic HTML, wikitext, and prompt-defense sanitization shared by the
/// PoE2 wiki client, cache store, and knowledge tool.
/// </summary>
public static class Poe2WikiTextSanitizer
{
    public const int MaxQueryChars = 100;
    public const int MaxTitleChars = 160;
    public const int MaxSummaryChars = 800;
    public const int MaxFactChars = 240;
    public const int MaxFacts = 12;

    private const int MaxRawInputChars = 12000;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    private static readonly HashSet<int> AdditionalHiddenCodePoints =
    [
        0x034F,
        0x180E,
        0x00AD,
        0x061C,
    ];

    private static readonly Regex WikiLinkRegex = new(
        @"\[\[([^\[\]\|\r\n]{1,300})(?:\|([^\[\]\r\n]{1,300}))?\]\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex GameKnowledgeTagRegex = new(
        @"\[[ \t\r\n]*(?:/[ \t\r\n]*)?GAME[ \t\r\n]+KNOWLEDGE(?:[ \t]*:[^\]\r\n]{0,120})?[ \t\r\n]*\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex GameKnowledgeTagOpenRegex = new(
        @"\[[ \t\r\n]*(?:/[ \t\r\n]*)?GAME[ \t\r\n]+KNOWLEDGE",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    /// <summary>
    /// Strips hidden/format/control runes and null bytes, collapses whitespace,
    /// and caps the query to 100 characters. Intended for MediaWiki search text.
    /// </summary>
    public static string NormalizeQuery(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(Math.Min(raw.Length, MaxQueryChars + 16));
        bool pendingSpace = false;
        foreach (Rune rune in raw.EnumerateRunes())
        {
            int value = rune.Value;
            if (value is 0 or 0xFFFD)
            {
                continue;
            }

            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (AdditionalHiddenCodePoints.Contains(value)
                || category is UnicodeCategory.Format
                    or UnicodeCategory.Surrogate
                    or UnicodeCategory.OtherNotAssigned
                    or UnicodeCategory.PrivateUse)
            {
                continue;
            }

            if (category is UnicodeCategory.Control
                    or UnicodeCategory.SpaceSeparator
                    or UnicodeCategory.LineSeparator
                    or UnicodeCategory.ParagraphSeparator
                || value == ' ')
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(rune.ToString());
        }

        string normalized = builder.ToString().Trim();
        return normalized.Length <= MaxQueryChars
            ? normalized
            : TruncateRunes(normalized, MaxQueryChars).Trim();
    }

    /// <summary>
    /// Escapes a value for a Cargo SQL-like string literal, including LIKE
    /// wildcard escaping, and strips hidden/format/control runes. The escaped
    /// result is capped at 100 characters.
    /// </summary>
    public static string EscapeCargoStringLiteral(string raw) =>
        EscapeCargoLiteralCore(raw, escapeLikeWildcards: true);

    /// <summary>
    /// Escapes a value for a Cargo SQL-like exact match without LIKE wildcard
    /// escaping. The escaped result is capped at 100 characters.
    /// </summary>
    public static string EscapeCargoExactLiteral(string raw) =>
        EscapeCargoLiteralCore(raw, escapeLikeWildcards: false);

    public static string TruncateRunes(string? text, int maxChars)
    {
        if (maxChars < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxChars));
        }

        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        if (text.Length <= maxChars)
        {
            return text;
        }

        var builder = new StringBuilder(maxChars);
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (builder.Length + rune.Utf16SequenceLength > maxChars)
            {
                break;
            }

            builder.Append(rune.ToString());
        }

        return builder.ToString();
    }

    /// <summary>
    /// Converts wiki/HTML text to plain text: decodes entities, converts breaks
    /// to newlines, strips HTML tags to a fixed point, flattens wikilinks, and
    /// normalizes blank lines. Never runs unbounded regexes on untrusted input.
    /// </summary>
    public static string CleanWikiText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        string current = TruncateRunes(raw, MaxRawInputChars);
        for (int pass = 0; pass < 4; pass++)
        {
            string next = WebUtility.HtmlDecode(current);
            next = next
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n');
            next = ReplaceBreaks(next);
            next = StripHtmlTagsFixedPoint(next);
            if (string.Equals(next, current, StringComparison.Ordinal))
            {
                current = next;
                break;
            }

            current = next;
        }

        current = ReplaceBreaks(current);
        current = StripHtmlTagsFixedPoint(current);
        current = ReplaceWikiLinks(current);
        current = NormalizeLines(current);
        return current.Trim();
    }

    /// <summary>
    /// Cleans wiki text and runs it through <see cref="MemoryDefenseFilter"/>
    /// plus local GAME KNOWLEDGE envelope tag neutralization. Returns an empty
    /// string when the field is hostile or empty after sanitization.
    /// </summary>
    public static string SanitizeField(
        string? raw,
        int maxChars = MaxSummaryChars,
        bool cleanWiki = true)
    {
        if (maxChars < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxChars));
        }

        string text = cleanWiki ? CleanWikiText(raw) : (raw ?? string.Empty);
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        string scrubbed = ScrubGameKnowledgeTags(text);
        if (scrubbed.Length == 0 || ContainsForbiddenGameKnowledgeTag(scrubbed))
        {
            return string.Empty;
        }

        string sanitized = MemoryDefenseFilter.Shared.SanitizeForPromptBlock(scrubbed, maxChars);
        if (sanitized.Length == 0)
        {
            return string.Empty;
        }

        sanitized = ScrubGameKnowledgeTags(sanitized);
        if (sanitized.Length == 0 || ContainsForbiddenGameKnowledgeTag(sanitized))
        {
            return string.Empty;
        }

        string resanitized = MemoryDefenseFilter.Shared.SanitizeForPromptBlock(sanitized, maxChars);
        resanitized = resanitized.Trim();
        if (resanitized.Length == 0)
        {
            return string.Empty;
        }

        return resanitized.Length <= maxChars
            ? resanitized
            : TruncateRunes(resanitized, maxChars).Trim();
    }

    private static string EscapeCargoLiteralCore(string? raw, bool escapeLikeWildcards)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        var normalized = new StringBuilder(Math.Min(raw.Length, MaxQueryChars + 16));
        bool pendingSpace = false;
        foreach (Rune rune in raw.EnumerateRunes())
        {
            int value = rune.Value;
            if (value is 0 or 0xFFFD)
            {
                continue;
            }

            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (AdditionalHiddenCodePoints.Contains(value)
                || category is UnicodeCategory.Format
                    or UnicodeCategory.Surrogate
                    or UnicodeCategory.OtherNotAssigned
                    or UnicodeCategory.PrivateUse)
            {
                continue;
            }

            if (value == ' ' || category == UnicodeCategory.SpaceSeparator)
            {
                pendingSpace = normalized.Length > 0;
                continue;
            }

            if (category is UnicodeCategory.Control
                or UnicodeCategory.Format
                or UnicodeCategory.Surrogate
                or UnicodeCategory.OtherNotAssigned
                or UnicodeCategory.PrivateUse
                or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator)
            {
                continue;
            }

            if (pendingSpace)
            {
                normalized.Append(' ');
                pendingSpace = false;
            }

            normalized.Append(rune.ToString());
        }

        string cleaned = normalized.ToString().Trim();
        if (cleaned.Length == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder(MaxQueryChars);
        foreach (Rune rune in cleaned.EnumerateRunes())
        {
            string escaped = rune.Value switch
            {
                '\\' => "\\\\",
                '"' => "\\\"",
                '\'' => "\\'",
                '%' => escapeLikeWildcards ? "\\%" : "%",
                '_' => escapeLikeWildcards ? "\\_" : "_",
                _ => rune.ToString(),
            };
            if (builder.Length + escaped.Length > MaxQueryChars)
            {
                break;
            }

            builder.Append(escaped);
        }

        return builder.ToString();
    }

    private static string ReplaceBreaks(string input)
    {
        if (input.IndexOf("<br", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return input;
        }

        var builder = new StringBuilder(input.Length);
        int index = 0;
        while (index < input.Length)
        {
            int lt = input.IndexOf("<br", index, StringComparison.OrdinalIgnoreCase);
            if (lt < 0)
            {
                builder.Append(input, index, input.Length - index);
                break;
            }

            int after = lt + 3;
            if (after >= input.Length)
            {
                builder.Append(input, index, input.Length - index);
                break;
            }

            int cursor = after;
            while (cursor < input.Length && input[cursor] == ' ')
            {
                cursor++;
            }

            if (cursor < input.Length && input[cursor] == '/')
            {
                cursor++;
            }

            while (cursor < input.Length && input[cursor] == ' ')
            {
                cursor++;
            }

            if (cursor < input.Length && input[cursor] == '>')
            {
                builder.Append(input, index, lt - index);
                builder.Append('\n');
                index = cursor + 1;
            }
            else
            {
                builder.Append(input, index, after - index);
                index = after;
            }
        }

        return builder.ToString();
    }

    private static string StripHtmlTagsFixedPoint(string input)
    {
        string current = input;
        for (int pass = 0; pass < 32; pass++)
        {
            string next = StripHtmlTagsOnce(current);
            if (string.Equals(next, current, StringComparison.Ordinal))
            {
                return next;
            }

            current = next;
        }

        return string.Empty;
    }

    private static string StripHtmlTagsOnce(string input)
    {
        var builder = new StringBuilder(input.Length);
        bool changed = false;
        int index = 0;
        while (index < input.Length)
        {
            int lt = input.IndexOf('<', index);
            if (lt < 0)
            {
                builder.Append(input, index, input.Length - index);
                break;
            }

            int start = lt + 1;
            if (start < input.Length
                && (input[start] == '/'
                    || input[start] == '!'
                    || input[start] == '?'
                    || char.IsAsciiLetter(input[start])))
            {
                int cursor = start;
                char quote = '\0';
                int maxScan = Math.Min(input.Length, lt + 512);
                bool removed = false;
                while (cursor < maxScan)
                {
                    char c = input[cursor];
                    if (quote != '\0')
                    {
                        if (c == quote)
                        {
                            quote = '\0';
                        }

                        cursor++;
                        continue;
                    }

                    if (c is '"' or '\'')
                    {
                        quote = c;
                        cursor++;
                        continue;
                    }

                    if (c == '>')
                    {
                        builder.Append(input, index, lt - index);
                        index = cursor + 1;
                        changed = true;
                        removed = true;
                        break;
                    }

                    cursor++;
                }

                if (removed)
                {
                    continue;
                }
            }

            builder.Append(input, index, lt - index + 1);
            index = lt + 1;
        }

        return changed ? builder.ToString() : input;
    }

    private static string ReplaceWikiLinks(string input)
    {
        if (!input.Contains("[[", StringComparison.Ordinal))
        {
            return input;
        }

        try
        {
            return WikiLinkRegex.Replace(input, static match =>
            {
                string label = match.Groups[2].Success ? match.Groups[2].Value.Trim() : string.Empty;
                if (label.Length > 0)
                {
                    return label;
                }

                return match.Groups[1].Value.Trim();
            });
        }
        catch (RegexMatchTimeoutException)
        {
            return string.Empty;
        }
    }

    private static string NormalizeLines(string input)
    {
        string normalized = input.Replace('\u00A0', ' ');
        string[] lines = normalized.Split('\n');
        var builder = new StringBuilder(normalized.Length);
        bool previousBlank = false;
        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
            {
                if (!previousBlank && builder.Length > 0)
                {
                    builder.Append('\n');
                }

                previousBlank = true;
                continue;
            }

            if (builder.Length > 0 && builder[^1] != '\n')
            {
                builder.Append('\n');
            }

            builder.Append(line);
            previousBlank = false;
        }

        return builder.ToString();
    }

    private static string ScrubGameKnowledgeTags(string input)
    {
        string current = input;
        try
        {
            for (int pass = 0; pass < 8; pass++)
            {
                string next = GameKnowledgeTagRegex.Replace(current, " ");
                if (string.Equals(next, current, StringComparison.Ordinal))
                {
                    return next;
                }

                current = next;
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return string.Empty;
        }

        return ContainsForbiddenGameKnowledgeTag(current) ? string.Empty : current;
    }

    private static bool ContainsForbiddenGameKnowledgeTag(string text)
    {
        try
        {
            return GameKnowledgeTagOpenRegex.IsMatch(text);
        }
        catch (RegexMatchTimeoutException)
        {
            return true;
        }
    }
}

/// <summary>
/// Read-only structured lookup client for www.poe2wiki.net. Queries Cargo
/// tables first, falls back to MediaWiki search plus extracts, resolves icon
/// URLs through imageinfo, and sanitizes every returned field.
/// </summary>
public sealed class Poe2WikiClient : IDisposable
{
    public const string ItemsCargoFields =
        "items._pageName=page,items.name=name,items.class=itemClass,items.rarity=rarity,"
        + "items.base_item=baseItem,items.required_level=requiredLevel,"
        + "items.implicit_stat_text=implicitStats,items.explicit_stat_text=explicitStats,"
        + "items.stat_text=statText,items.description=description,items.inventory_icon=icon";

    public const string SkillCargoFields =
        "skill._pageName=page,skill.active_skill_name=name,skill.description=description,"
        + "skill.stat_text=statText,skill.cast_time=castTime,skill.skill_icon=icon";

    public static string EscapeCargoStringLiteral(string raw) =>
        Poe2WikiTextSanitizer.EscapeCargoStringLiteral(raw);

    public static string EscapeCargoExactLiteral(string raw) =>
        Poe2WikiTextSanitizer.EscapeCargoExactLiteral(raw);

    public static string CleanWikiText(string? raw) =>
        Poe2WikiTextSanitizer.CleanWikiText(raw);

    private const string AcceptJson = "application/json";
    private const string AcceptImage = "image/png,image/webp,image/jpeg,image/gif";

    private static readonly JsonDocumentOptions ApiJsonOptions = new JsonDocumentOptions
    {
        MaxDepth = 32,
    };

    private readonly HttpClient _client;
    private readonly Func<string, CancellationToken, ValueTask<IPAddress[]>>? _dnsResolver;
    private readonly TimeSpan _apiTimeout;
    private readonly TimeSpan _iconTimeout;
    private readonly IClock _clock;
    private bool _disposed;

    public Poe2WikiClient(
        HttpMessageHandler? handler = null,
        Func<string, CancellationToken, ValueTask<IPAddress[]>>? dnsResolver = null,
        TimeSpan? apiTimeout = null,
        TimeSpan? iconTimeout = null,
        IClock? clock = null)
    {
        _apiTimeout = NormalizeTimeout(apiTimeout, Poe2WikiNetworkGuard.DefaultApiTimeout);
        _iconTimeout = NormalizeTimeout(iconTimeout, Poe2WikiNetworkGuard.DefaultIconTimeout);
        _dnsResolver = dnsResolver;
        _clock = clock ?? new SystemClock();

        HttpMessageHandler effectiveHandler = handler
            ?? Poe2WikiNetworkGuard.CreateHandler(dnsResolver);
        _client = new HttpClient(effectiveHandler, disposeHandler: handler is null)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    public Task<Poe2WikiLookupResult> LookupAsync(
        string query,
        GameKnowledgeKind kindHint = GameKnowledgeKind.Unknown,
        CancellationToken ct = default) =>
        LookupCoreAsync(query, kindHint, ct);

    public Task<Poe2WikiLookupResult> LookupAsync(Poe2WikiQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return LookupCoreAsync(query.Query, query.KindHint, ct);
    }

    public async Task<Uri?> ResolveIconUrlAsync(string fileTitle, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!Poe2WikiIconCache.IsSafeIconFileTitle(fileTitle))
        {
            return null;
        }

        string trimmed = fileTitle.Trim();
        Uri uri;
        try
        {
            uri = BuildApiUri(
                string.Concat(
                    "action=query&prop=imageinfo&iiprop=url|size|mime&titles=",
                    Uri.EscapeDataString(trimmed),
                    "&format=json"));
        }
        catch (Poe2WikiClientException)
        {
            return null;
        }

        try
        {
            using JsonDocument document = await FetchApiJsonAsync(uri, ct).ConfigureAwait(false);
            ThrowIfApiError(document.RootElement);
            return ParseIconInfoUri(document.RootElement);
        }
        catch (Poe2WikiClientException)
        {
            return null;
        }
    }

    public async Task<byte[]> FetchIconBytesAsync(Uri iconUri, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!Poe2WikiNetworkGuard.IsAllowedUri(iconUri, Poe2WikiUrlScope.Icon))
        {
            throw new Poe2WikiClientException("The wiki icon URL is not allowed.");
        }

        return await FetchBytesAsync(
            iconUri,
            Poe2WikiUrlScope.Icon,
            _iconTimeout,
            AcceptImage,
            Poe2WikiNetworkGuard.MaxIconResponseBytes,
            "wiki icon",
            ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _client.Dispose();
    }

    private async Task<Poe2WikiLookupResult> LookupCoreAsync(
        string? query,
        GameKnowledgeKind kindHint,
        CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string normalized = Poe2WikiTextSanitizer.NormalizeQuery(query);
        if (normalized.Length == 0)
        {
            return new Poe2WikiLookupResult(false, null, [], "The wiki query is empty.");
        }

        try
        {
            Poe2WikiLookupResult? result = kindHint switch
            {
                GameKnowledgeKind.SkillGem =>
                    await LookupSkillGemCascadeAsync(normalized, ct).ConfigureAwait(false),
                GameKnowledgeKind.Boss or GameKnowledgeKind.Mechanic =>
                    await LookupBossCascadeAsync(normalized, kindHint, ct).ConfigureAwait(false),
                _ => await LookupItemCascadeAsync(normalized, kindHint, ct).ConfigureAwait(false),
            };
            return result ?? new Poe2WikiLookupResult(false, null, [], null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new Poe2WikiLookupResult(false, null, [], "The Path of Exile 2 wiki request timed out.");
        }
        catch (Poe2WikiClientException ex)
        {
            return new Poe2WikiLookupResult(false, null, [], ex.Message);
        }
        catch (HttpRequestException)
        {
            return new Poe2WikiLookupResult(false, null, [], "Could not reach the Path of Exile 2 wiki.");
        }
        catch (Exception ex) when (
            ex is InvalidOperationException
                or IOException
                or JsonException
                or InvalidDataException
                or UnauthorizedAccessException
                or NotSupportedException
                or ArgumentException
                or System.Security.SecurityException)
        {
            return new Poe2WikiLookupResult(false, null, [], "The Path of Exile 2 wiki lookup failed.");
        }
    }

    private async Task<Poe2WikiLookupResult?> LookupSkillGemCascadeAsync(
        string query,
        CancellationToken ct)
    {
        Poe2WikiLookupResult? result = await TryFetchCargoExactAsync(query, skillTable: true, ct)
            .ConfigureAwait(false);
        if (result is not null)
        {
            return result;
        }

        result = await TryFetchCargoExactAsync(query, skillTable: false, ct).ConfigureAwait(false);
        if (result is not null)
        {
            return result;
        }

        return await SearchAndExtractAsync(query, GameKnowledgeKind.SkillGem, ct).ConfigureAwait(false);
    }

    private async Task<Poe2WikiLookupResult?> LookupItemCascadeAsync(
        string query,
        GameKnowledgeKind kindHint,
        CancellationToken ct)
    {
        Poe2WikiLookupResult? result = await TryFetchCargoExactAsync(query, skillTable: false, ct)
            .ConfigureAwait(false);
        if (result is not null)
        {
            return result;
        }

        result = await TryFetchCargoExactAsync(query, skillTable: true, ct).ConfigureAwait(false);
        if (result is not null)
        {
            return result;
        }

        return await SearchAndExtractAsync(query, kindHint, ct).ConfigureAwait(false);
    }

    private async Task<Poe2WikiLookupResult?> LookupBossCascadeAsync(
        string query,
        GameKnowledgeKind kindHint,
        CancellationToken ct)
    {
        Poe2WikiLookupResult? result = await SearchAndExtractAsync(query, kindHint, ct)
            .ConfigureAwait(false);
        if (result is not null)
        {
            return result;
        }

        result = await TryFetchCargoExactAsync(query, skillTable: false, ct).ConfigureAwait(false);
        if (result is not null)
        {
            return result;
        }

        return await TryFetchCargoExactAsync(query, skillTable: true, ct).ConfigureAwait(false);
    }

    private async Task<Poe2WikiLookupResult?> TryFetchCargoExactAsync(
        string query,
        bool skillTable,
        CancellationToken ct)
    {
        string escaped = Poe2WikiTextSanitizer.EscapeCargoExactLiteral(query);
        if (escaped.Length == 0)
        {
            return null;
        }

        string table = skillTable ? "skill" : "items";
        string fields = skillTable ? SkillCargoFields : ItemsCargoFields;
        string nameColumn = skillTable ? "skill.active_skill_name" : "items.name";
        string whereClause = string.Concat(nameColumn, "=\"", escaped, "\"");
        Uri uri = BuildApiUri(
            string.Concat(
                "action=cargoquery&tables=",
                table,
                "&fields=",
                fields,
                "&where=",
                Uri.EscapeDataString(whereClause),
                "&limit=5&format=json"));

        using JsonDocument document = await FetchApiJsonAsync(uri, ct).ConfigureAwait(false);
        ThrowIfApiError(document.RootElement);
        if (!TryGetCargoRows(document.RootElement, out List<JsonElement> rows))
        {
            return null;
        }

        var entries = new List<GameKnowledgeEntry>();
        foreach (JsonElement row in rows)
        {
            if (TryBuildCargoEntry(row, skillTable, out GameKnowledgeEntry? entry)
                && entry is not null)
            {
                entries.Add(entry);
            }
        }

        if (entries.Count == 0)
        {
            return null;
        }

        var related = new List<GameKnowledgeEntry>();
        for (int i = 1; i < entries.Count && related.Count < 4; i++)
        {
            related.Add(entries[i]);
        }

        return new Poe2WikiLookupResult(true, entries[0], related, null);
    }

    private async Task<Poe2WikiLookupResult?> SearchAndExtractAsync(
        string query,
        GameKnowledgeKind kindHint,
        CancellationToken ct)
    {
        string searchTerm = Poe2WikiTextSanitizer.NormalizeQuery(query);
        if (searchTerm.Length == 0)
        {
            return null;
        }

        Uri searchUri = BuildApiUri(
            string.Concat(
                "action=query&list=search&srsearch=",
                Uri.EscapeDataString(searchTerm),
                "&srnamespace=0&srlimit=3&format=json"));
        using JsonDocument searchDocument = await FetchApiJsonAsync(searchUri, ct).ConfigureAwait(false);
        ThrowIfApiError(searchDocument.RootElement);
        List<string> titles = ParseSearchTitles(searchDocument.RootElement);
        titles.RemoveAll(title => !Poe2WikiTitleMatch.IsRelevant(searchTerm, title));
        if (titles.Count == 0)
        {
            return null;
        }

        string primaryTitle = string.Empty;
        string primaryRequestTitle = string.Empty;
        foreach (string candidate in titles)
        {
            string normalizedCandidate = Poe2WikiTextSanitizer.NormalizeQuery(candidate);
            if (normalizedCandidate.Length > 0)
            {
                primaryTitle = candidate;
                primaryRequestTitle = normalizedCandidate;
                break;
            }
        }

        if (primaryRequestTitle.Length == 0)
        {
            return null;
        }

        Uri extractUri = BuildApiUri(
            string.Concat(
                "action=query&prop=extracts|info&exintro=1&explaintext=1&inprop=url&titles=",
                Uri.EscapeDataString(primaryRequestTitle),
                "&format=json"));
        string? extractText = null;
        string? fullUrl = null;
        try
        {
            using JsonDocument extractDocument = await FetchApiJsonAsync(extractUri, ct).ConfigureAwait(false);
            ThrowIfApiError(extractDocument.RootElement);
            ParseExtractPage(
                extractDocument.RootElement,
                primaryRequestTitle,
                out extractText,
                out fullUrl);
        }
        catch (Poe2WikiClientException)
        {
            throw;
        }

        string safeTitle = Poe2WikiTextSanitizer.SanitizeField(
            primaryTitle,
            Poe2WikiTextSanitizer.MaxTitleChars);
        if (safeTitle.Length == 0)
        {
            return null;
        }

        string safeExtract = Poe2WikiTextSanitizer.SanitizeField(
            extractText,
            Poe2WikiTextSanitizer.MaxSummaryChars);
        string summary = safeExtract;
        if (summary.Length == 0)
        {
            summary = Poe2WikiTextSanitizer.SanitizeField(
                string.Concat("Path of Exile 2 wiki entry: ", safeTitle, "."),
                Poe2WikiTextSanitizer.MaxSummaryChars);
            if (summary.Length == 0)
            {
                summary = "Path of Exile 2 wiki entry.";
            }
        }

        Uri? sourceUri = TryParseAllowedWikiPageUri(fullUrl)
            ?? Poe2WikiNetworkGuard.BuildWikiPageUri(primaryRequestTitle);
        GameKnowledgeKind kind = kindHint is GameKnowledgeKind.Unknown or GameKnowledgeKind.General
            ? GameKnowledgeKind.General
            : kindHint;
        DateTimeOffset fetchedAt = _clock.UtcNow;
        var entry = new GameKnowledgeEntry(
            safeTitle,
            kind,
            summary,
            [],
            sourceUri,
            null,
            null,
            fetchedAt,
            FromCache: false);

        var related = new List<GameKnowledgeEntry>();
        foreach (string candidate in titles)
        {
            if (related.Count >= 2)
            {
                break;
            }

            if (string.Equals(candidate, primaryTitle, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string relatedRequestTitle = Poe2WikiTextSanitizer.NormalizeQuery(candidate);
            if (relatedRequestTitle.Length == 0)
            {
                continue;
            }

            string relatedTitle = Poe2WikiTextSanitizer.SanitizeField(
                candidate,
                Poe2WikiTextSanitizer.MaxTitleChars);
            if (relatedTitle.Length == 0)
            {
                continue;
            }

            related.Add(new GameKnowledgeEntry(
                relatedTitle,
                kind,
                string.Empty,
                [],
                Poe2WikiNetworkGuard.BuildWikiPageUri(relatedRequestTitle),
                null,
                null,
                fetchedAt,
                FromCache: false));
        }

        return new Poe2WikiLookupResult(true, entry, related, null);
    }

    private Uri BuildApiUri(string queryString)
    {
        if (string.IsNullOrWhiteSpace(queryString))
        {
            throw new Poe2WikiClientException("The wiki API query is empty.");
        }

        string url = string.Concat(Poe2WikiNetworkGuard.ApiEndpoint, "?", queryString);
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            || !Poe2WikiNetworkGuard.IsAllowedUri(uri, Poe2WikiUrlScope.Api))
        {
            throw new Poe2WikiClientException("The wiki API URL is not allowed.");
        }

        return uri;
    }

    private async Task<JsonDocument> FetchApiJsonAsync(Uri uri, CancellationToken ct)
    {
        if (!Poe2WikiNetworkGuard.IsAllowedUri(uri, Poe2WikiUrlScope.Api))
        {
            throw new Poe2WikiClientException("The wiki API URL is not allowed.");
        }

        byte[] bytes = await FetchBytesAsync(
            uri,
            Poe2WikiUrlScope.Api,
            _apiTimeout,
            AcceptJson,
            Poe2WikiNetworkGuard.MaxApiResponseBytes,
            "wiki API",
            ct).ConfigureAwait(false);
        try
        {
            return JsonDocument.Parse(bytes, ApiJsonOptions);
        }
        catch (JsonException ex)
        {
            throw new Poe2WikiClientException(
                "The Path of Exile 2 wiki returned invalid JSON.",
                ex);
        }
    }

    private async Task<byte[]> FetchBytesAsync(
        Uri uri,
        Poe2WikiUrlScope scope,
        TimeSpan timeout,
        string accept,
        int maxBytes,
        string label,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        CancellationToken token = linkedCts.Token;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.TryAddWithoutValidation("User-Agent", Poe2WikiNetworkGuard.UserAgent);
            request.Headers.TryAddWithoutValidation("Accept", accept);
            using HttpResponseMessage response = await Poe2WikiNetworkGuard.SendWithValidatedRedirectsAsync(
                _client,
                request,
                scope,
                _dnsResolver,
                useSystemDnsWhenResolverMissing: false,
                token).ConfigureAwait(false);
            int statusCode = (int)response.StatusCode;
            if (statusCode is < 200 or >= 300)
            {
                throw new Poe2WikiClientException(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"The Path of Exile 2 wiki returned HTTP {statusCode}."));
            }

            try
            {
                return await Poe2WikiNetworkGuard
                    .ReadBytesBoundedAsync(response.Content, maxBytes, token)
                    .ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
                throw new Poe2WikiClientException(
                    string.Concat("The ", label, " response exceeded the maximum allowed size."));
            }
        }
        catch (Poe2WikiClientException)
        {
            throw;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new Poe2WikiClientException(string.Concat("The ", label, " request timed out."));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (HttpRequestException ex)
        {
            throw new Poe2WikiClientException(
                string.Concat("Could not reach the Path of Exile 2 wiki for the ", label, "."),
                ex);
        }
        catch (InvalidOperationException ex)
        {
            throw new Poe2WikiClientException(
                string.Concat("The ", label, " request was blocked."),
                ex);
        }
        catch (IOException ex)
        {
            throw new Poe2WikiClientException(
                string.Concat("Could not read the ", label, " response."),
                ex);
        }
        catch (System.Security.SecurityException ex)
        {
            throw new Poe2WikiClientException(
                string.Concat("The ", label, " request was blocked."),
                ex);
        }
    }

    private bool TryBuildCargoEntry(
        JsonElement row,
        bool skillTable,
        out GameKnowledgeEntry? entry)
    {
        entry = null;
        if (row.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        Dictionary<string, JsonElement> values = BuildRowMap(row);
        string rawPage = FindRowValue(values, "page", "_pageName", "pageName");
        string rawName = skillTable
            ? FindRowValue(values, "name", "active_skill_name", "activeSkillName")
            : FindRowValue(values, "name");
        string titleRaw = string.IsNullOrWhiteSpace(rawName) ? rawPage : rawName;
        string title = Poe2WikiTextSanitizer.SanitizeField(
            titleRaw,
            Poe2WikiTextSanitizer.MaxTitleChars);
        if (title.Length == 0)
        {
            return false;
        }

        string rawIcon = FindRowValue(
            values,
            "icon",
            "inventory_icon",
            "skill_icon",
            "inventoryIcon",
            "skillIcon");
        string? iconFileTitle = Poe2WikiIconCache.IsSafeIconFileTitle(rawIcon)
            ? rawIcon.Trim()
            : null;

        string description = Poe2WikiTextSanitizer.SanitizeField(
            FindRowValue(values, "description"),
            Poe2WikiTextSanitizer.MaxSummaryChars);
        string statText = Poe2WikiTextSanitizer.SanitizeField(
            FindRowValue(values, "statText", "stat_text"),
            Poe2WikiTextSanitizer.MaxSummaryChars);

        string summary;
        var facts = new List<string>();
        GameKnowledgeKind kind;
        if (skillTable)
        {
            kind = GameKnowledgeKind.SkillGem;
            string castTime = Poe2WikiTextSanitizer.SanitizeField(
                FindRowValue(values, "castTime", "cast_time"),
                120);
            AddFact(facts, castTime, prefix: "Cast time: ");
            AddFactLines(facts, statText);
            summary = description;
            if (summary.Length == 0)
            {
                summary = statText;
            }

            if (summary.Length == 0)
            {
                summary = Poe2WikiTextSanitizer.SanitizeField(
                    string.Concat("Path of Exile 2 skill: ", title, "."),
                    Poe2WikiTextSanitizer.MaxSummaryChars);
            }
        }
        else
        {
            kind = GameKnowledgeKind.Item;
            string itemClass = Poe2WikiTextSanitizer.SanitizeField(
                FindRowValue(values, "itemClass", "class"),
                120);
            string rarity = Poe2WikiTextSanitizer.SanitizeField(
                FindRowValue(values, "rarity"),
                120);
            string baseItem = Poe2WikiTextSanitizer.SanitizeField(
                FindRowValue(values, "baseItem", "base_item"),
                120);
            string requiredLevel = Poe2WikiTextSanitizer.SanitizeField(
                FindRowValue(values, "requiredLevel", "required_level"),
                60);
            string implicitStats = Poe2WikiTextSanitizer.SanitizeField(
                FindRowValue(values, "implicitStats", "implicit_stat_text"),
                Poe2WikiTextSanitizer.MaxSummaryChars);
            string explicitStats = Poe2WikiTextSanitizer.SanitizeField(
                FindRowValue(values, "explicitStats", "explicit_stat_text"),
                Poe2WikiTextSanitizer.MaxSummaryChars);

            AddFact(facts, itemClass, prefix: "Class: ");
            AddFact(facts, rarity, prefix: "Rarity: ");
            AddFact(facts, baseItem, prefix: "Base item: ");
            AddFact(facts, requiredLevel, prefix: "Required level: ");
            AddFactLines(facts, implicitStats);
            AddFactLines(facts, explicitStats);
            AddFactLines(facts, statText);

            summary = description;
            if (summary.Length == 0)
            {
                summary = FirstNonEmpty(explicitStats, statText, implicitStats);
            }

            if (summary.Length == 0)
            {
                string fallback = rarity.Length > 0 && baseItem.Length > 0
                    ? string.Concat("Path of Exile 2 ", rarity, " ", baseItem, ".")
                    : itemClass.Length > 0
                        ? string.Concat("Path of Exile 2 ", itemClass, " item.")
                        : "Path of Exile 2 item.";
                summary = Poe2WikiTextSanitizer.SanitizeField(
                    fallback,
                    Poe2WikiTextSanitizer.MaxSummaryChars);
                if (summary.Length == 0)
                {
                    summary = "Path of Exile 2 item.";
                }
            }
        }

        if (summary.Length == 0)
        {
            summary = "Path of Exile 2 wiki entry.";
        }

        if (facts.Count > Poe2WikiTextSanitizer.MaxFacts)
        {
            facts.RemoveRange(Poe2WikiTextSanitizer.MaxFacts, facts.Count - Poe2WikiTextSanitizer.MaxFacts);
        }

        Uri? sourceUri = Poe2WikiNetworkGuard.BuildWikiPageUri(rawPage)
            ?? Poe2WikiNetworkGuard.BuildWikiPageUri(titleRaw);
        entry = new GameKnowledgeEntry(
            title,
            kind,
            summary,
            facts,
            sourceUri,
            iconFileTitle,
            null,
            _clock.UtcNow,
            FromCache: false);
        return true;
    }

    private static void AddFact(List<string> facts, string value, string? prefix = null)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        string formatted = string.IsNullOrEmpty(prefix)
            ? value
            : string.Concat(prefix, value);
        string cleaned = Poe2WikiTextSanitizer.SanitizeField(
            formatted,
            Poe2WikiTextSanitizer.MaxFactChars);
        if (cleaned.Length == 0
            || facts.Exists(existing => string.Equals(
                existing,
                cleaned,
                StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        facts.Add(cleaned);
    }

    private static void AddFactLines(List<string> facts, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        foreach (string rawLine in value.Split('\n'))
        {
            if (facts.Count >= Poe2WikiTextSanitizer.MaxFacts)
            {
                return;
            }

            string line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            AddFact(facts, line);
        }
    }

    private static string FirstNonEmpty(params string[] candidates)
    {
        foreach (string candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                return candidate;
            }
        }

        return string.Empty;
    }

    private static Dictionary<string, JsonElement> BuildRowMap(JsonElement row)
    {
        var map = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (JsonProperty property in row.EnumerateObject())
        {
            string key = NormalizeRowKey(property.Name);
            if (key.Length == 0)
            {
                continue;
            }

            map[key] = property.Value;
        }

        return map;
    }

    private static string NormalizeRowKey(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return string.Empty;
        }

        string trimmed = key.Trim();
        int dot = trimmed.LastIndexOf('.');
        if (dot >= 0 && dot + 1 < trimmed.Length)
        {
            trimmed = trimmed[(dot + 1)..];
        }

        var builder = new StringBuilder(trimmed.Length);
        foreach (char c in trimmed)
        {
            if (c is ' ' or '_' or '-' or '\t')
            {
                continue;
            }

            builder.Append(char.ToLowerInvariant(c));
        }

        return builder.ToString();
    }

    private static string FindRowValue(
        Dictionary<string, JsonElement> values,
        params string[] candidates)
    {
        var normalizedCandidates = new List<string>(candidates.Length);
        foreach (string candidate in candidates)
        {
            string normalized = NormalizeRowKey(candidate);
            if (normalized.Length > 0)
            {
                normalizedCandidates.Add(normalized);
            }
        }

        foreach (string candidate in normalizedCandidates)
        {
            if (values.TryGetValue(candidate, out JsonElement exact)
                && TryElementToString(exact, out string exactText))
            {
                return exactText;
            }
        }

        foreach (string candidate in normalizedCandidates)
        {
            foreach (KeyValuePair<string, JsonElement> pair in values)
            {
                if (pair.Key.EndsWith(candidate, StringComparison.Ordinal)
                    && TryElementToString(pair.Value, out string suffixText))
                {
                    return suffixText;
                }
            }
        }

        return string.Empty;
    }

    private static bool TryElementToString(JsonElement element, out string value)
    {
        value = string.Empty;
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                value = element.GetString() ?? string.Empty;
                return value.Length > 0;
            case JsonValueKind.Number:
                value = element.GetRawText();
                return value.Length > 0;
            case JsonValueKind.True:
                value = "true";
                return true;
            case JsonValueKind.False:
                value = "false";
                return true;
            default:
                return false;
        }
    }

    private static bool TryGetCargoRows(JsonElement root, out List<JsonElement> rows)
    {
        rows = [];
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("cargoquery", out JsonElement cargo)
            || cargo.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (JsonElement element in cargo.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            JsonElement row = element;
            if (element.TryGetProperty("title", out JsonElement title)
                && title.ValueKind == JsonValueKind.Object)
            {
                row = title;
            }

            rows.Add(row);
        }

        return rows.Count > 0;
    }

    private static void ThrowIfApiError(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("error", out JsonElement error)
            || error.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        string info = GetRawString(error, "info")
            ?? GetRawString(error, "code")
            ?? "unknown error";
        string safeInfo = Poe2WikiTextSanitizer.SanitizeField(info, 160);
        throw new Poe2WikiClientException(
            string.Concat("The Path of Exile 2 wiki API returned an error: ", safeInfo, "."));
    }

    private static List<string> ParseSearchTitles(JsonElement root)
    {
        var titles = new List<string>();
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("query", out JsonElement query)
            || query.ValueKind != JsonValueKind.Object
            || !query.TryGetProperty("search", out JsonElement search)
            || search.ValueKind != JsonValueKind.Array)
        {
            return titles;
        }

        foreach (JsonElement item in search.EnumerateArray())
        {
            if (titles.Count >= 3)
            {
                break;
            }

            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string? title = GetRawString(item, "title");
            if (string.IsNullOrWhiteSpace(title))
            {
                continue;
            }

            string trimmed = Poe2WikiTextSanitizer.TruncateRunes(title.Trim(), 200).Trim();
            if (trimmed.Length == 0
                || titles.Exists(existing => string.Equals(
                    existing,
                    trimmed,
                    StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            titles.Add(trimmed);
        }

        return titles;
    }

    private static void ParseExtractPage(
        JsonElement root,
        string expectedTitle,
        out string? extract,
        out string? fullUrl)
    {
        extract = null;
        fullUrl = null;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("query", out JsonElement query)
            || query.ValueKind != JsonValueKind.Object
            || !query.TryGetProperty("pages", out JsonElement pages))
        {
            return;
        }

        JsonElement? selected = null;
        if (pages.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in pages.EnumerateObject())
            {
                JsonElement page = property.Value;
                if (page.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                selected ??= page;
                string? title = GetRawString(page, "title");
                if (title is not null
                    && string.Equals(title, expectedTitle, StringComparison.OrdinalIgnoreCase))
                {
                    selected = page;
                    break;
                }
            }
        }
        else if (pages.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement page in pages.EnumerateArray())
            {
                if (page.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                selected ??= page;
                string? title = GetRawString(page, "title");
                if (title is not null
                    && string.Equals(title, expectedTitle, StringComparison.OrdinalIgnoreCase))
                {
                    selected = page;
                    break;
                }
            }
        }

        if (selected is not JsonElement pageElement)
        {
            return;
        }

        extract = GetRawString(pageElement, "extract");
        fullUrl = GetRawString(pageElement, "fullurl")
            ?? GetRawString(pageElement, "canonicalurl");
    }

    private static Uri? ParseIconInfoUri(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("query", out JsonElement query)
            || query.ValueKind != JsonValueKind.Object
            || !query.TryGetProperty("pages", out JsonElement pages))
        {
            return null;
        }

        if (pages.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in pages.EnumerateObject())
            {
                Uri? candidate = TryParseIconInfoPage(property.Value);
                if (candidate is not null)
                {
                    return candidate;
                }
            }
        }
        else if (pages.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement page in pages.EnumerateArray())
            {
                Uri? candidate = TryParseIconInfoPage(page);
                if (candidate is not null)
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static Uri? TryParseIconInfoPage(JsonElement page)
    {
        if (page.ValueKind != JsonValueKind.Object
            || !page.TryGetProperty("imageinfo", out JsonElement imageInfos)
            || imageInfos.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (JsonElement info in imageInfos.EnumerateArray())
        {
            if (info.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string? url = GetRawString(info, "url");
            string? mime = GetRawString(info, "mime");
            if (string.IsNullOrWhiteSpace(url)
                || !Uri.TryCreate(url, UriKind.Absolute, out Uri? iconUri)
                || !Poe2WikiNetworkGuard.IsAllowedUri(iconUri, Poe2WikiUrlScope.Icon))
            {
                continue;
            }

            if (!TryGetInt64(info, "size", out long size)
                || size <= 0
                || size > Poe2WikiIconCache.MaxIconBytes)
            {
                continue;
            }

            if (!IsAllowedImageMime(mime))
            {
                continue;
            }

            return iconUri;
        }

        return null;
    }

    private static bool IsAllowedImageMime(string? mime)
    {
        if (string.IsNullOrWhiteSpace(mime))
        {
            return false;
        }

        string normalized = mime.Trim();
        return string.Equals(normalized, "image/png", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, "image/webp", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, "image/jpeg", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, "image/gif", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryGetInt64(JsonElement element, string propertyName, out long value)
    {
        value = 0;
        if (!element.TryGetProperty(propertyName, out JsonElement property))
        {
            return false;
        }

        if (property.ValueKind == JsonValueKind.Number && property.TryGetInt64(out value))
        {
            return true;
        }

        if (property.ValueKind == JsonValueKind.String
            && long.TryParse(
                property.GetString(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out value))
        {
            return true;
        }

        return false;
    }

    private static string? GetRawString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement property)
            || property.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return property.GetString();
    }

    private static Uri? TryParseAllowedWikiPageUri(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)
            || !Uri.TryCreate(raw, UriKind.Absolute, out Uri? uri)
            || !Poe2WikiNetworkGuard.IsAllowedUri(uri, Poe2WikiUrlScope.WikiPage))
        {
            return null;
        }

        return uri;
    }

    private static TimeSpan NormalizeTimeout(TimeSpan? timeout, TimeSpan fallback) =>
        timeout is { } value && value > TimeSpan.Zero ? value : fallback;
}
