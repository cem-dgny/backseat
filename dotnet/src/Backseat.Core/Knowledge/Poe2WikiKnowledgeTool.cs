using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;

namespace Backseat.Core.Knowledge;

/// <summary>
/// Structured Path of Exile 2 wiki knowledge tool backed by a 24-hour local
/// cache, bounded icon cache, and fail-soft network lookups.
/// </summary>
public sealed partial class Poe2WikiKnowledgeTool : IGameKnowledgeTool, IDisposable
{
    public const string Poe2GameId = "poe2";
    public const int MaxPromptBlockChars = 1200;
    public const int MaxExtractorInputChars = 500;
    public const string PromptBlockOpening = "[GAME KNOWLEDGE]";
    public const string PromptBlockClosing = "[/GAME KNOWLEDGE]";

    private const int ExtractorRegexTimeoutMilliseconds = 1000;

    private static readonly Regex[] RejectPatterns =
    [
        RejectFindListRegex(),
        RejectPriceCapRegex(),
        RejectStatThresholdRegex(),
        RejectGenericChatRegex(),
    ];

    private static readonly (Regex Pattern, GameKnowledgeKind Kind)[] PositivePatterns =
    [
        (WikiLookupRegex(), GameKnowledgeKind.Unknown),
        (HowToBeatBossRegex(), GameKnowledgeKind.Boss),
        (BossMechanicsPossessiveRegex(), GameKnowledgeKind.Boss),
        (BossMechanicsOfRegex(), GameKnowledgeKind.Boss),
        (BossMechanicsAfterNameRegex(), GameKnowledgeKind.Boss),
        (MechanicsOfRegex(), GameKnowledgeKind.Mechanic),
        (SkillGemRegex(), GameKnowledgeKind.SkillGem),
        (HowDoesWorkRegex(), GameKnowledgeKind.Unknown),
        (WhatDoesDoRegex(), GameKnowledgeKind.Item),
        (ItemKeywordRegex(), GameKnowledgeKind.Item),
        (MechanicKeywordRegex(), GameKnowledgeKind.Mechanic),
        (MechanicWorkRegex(), GameKnowledgeKind.Mechanic),
    ];

    private static readonly HashSet<int> AdditionalHiddenCodePoints =
    [
        0x034F,
        0x180E,
        0x00AD,
        0x061C,
    ];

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
    };

    private readonly object _gate = new();
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly Poe2WikiClient _client;
    private readonly bool _ownsClient;
    private readonly Poe2WikiCacheStore _cache;
    private readonly Poe2WikiIconCache _iconCache;
    private readonly IClock _clock;
    private bool _disposed;
    private bool _disposeCompleted;
    private int _activeOperations;

    public Poe2WikiKnowledgeTool(
        Poe2WikiClient? client = null,
        Poe2WikiCacheStore? cache = null,
        Poe2WikiIconCache? iconCache = null,
        IClock? clock = null)
    {
        _clock = clock ?? new SystemClock();
        _ownsClient = client is null;
        _client = client ?? new Poe2WikiClient(clock: _clock);
        _cache = cache ?? new Poe2WikiCacheStore(clock: _clock);
        _iconCache = iconCache ?? new Poe2WikiIconCache();
    }

    public string GameId => Poe2GameId;

    public string CacheDirectory => _cache.CacheDirectory;

    public string IconCacheDirectory => _iconCache.CacheDirectory;

    public bool CanAnswer(
        string? userText,
        out string extractedQuery,
        out GameKnowledgeKind kindHint)
    {
        extractedQuery = string.Empty;
        kindHint = GameKnowledgeKind.Unknown;
        if (string.IsNullOrWhiteSpace(userText))
        {
            return false;
        }

        string trimmed = userText.Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaxExtractorInputChars)
        {
            return false;
        }

        string sanitized = SanitizeExtractorInput(trimmed);
        string normalized = CollapseWhitespace(sanitized);
        if (normalized.Length == 0 || normalized.Length > MaxExtractorInputChars)
        {
            return false;
        }

        foreach (Regex reject in RejectPatterns)
        {
            try
            {
                if (reject.IsMatch(normalized))
                {
                    return false;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        foreach ((Regex pattern, GameKnowledgeKind kind) in PositivePatterns)
        {
            Match match;
            try
            {
                match = pattern.Match(normalized);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }

            if (!match.Success)
            {
                continue;
            }

            string candidate = CleanExtractedQuery(match.Groups["q"].Value);
            if (!IsUsableQuery(candidate))
            {
                continue;
            }

            extractedQuery = candidate;
            kindHint = kind;
            return true;
        }

        return false;
    }

    public async Task<GameKnowledgeResult> LookupAsync(
        GameKnowledgeRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!TryBeginOperation(out OperationLease? lease) || lease is null)
        {
            return GameKnowledgeResult.NotFound("The game knowledge tool is not available.");
        }

        using (lease)
        {
            if (!string.IsNullOrWhiteSpace(request.GameId)
                && !string.Equals(
                    request.GameId.Trim(),
                    Poe2GameId,
                    StringComparison.OrdinalIgnoreCase))
            {
                return GameKnowledgeResult.NotFound("Unsupported game id for wiki knowledge lookup.");
            }

            string normalizedQuery = Poe2WikiTextSanitizer.NormalizeQuery(request.Query);
            if (normalizedQuery.Length == 0)
            {
                return GameKnowledgeResult.NotFound("The wiki query is empty.");
            }

            GameKnowledgeRequest normalizedRequest = request with
            {
                Query = normalizedQuery,
                GameId = Poe2GameId,
            };

            try
            {
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                    ct,
                    _disposeCts.Token);
                CancellationToken token = linkedCts.Token;
                try
                {
                    return await LookupCoreAsync(normalizedRequest, token, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException)
                {
                    return GameKnowledgeResult.NotFound("The wiki lookup was cancelled.");
                }
            }
            catch (ObjectDisposedException)
            {
                return GameKnowledgeResult.NotFound("The game knowledge tool is not available.");
            }
        }
    }

    public async Task<GameKnowledgeResult> TryLookupFromQuestionAsync(
        string? userText,
        bool includeIcon = true,
        CancellationToken ct = default)
    {
        if (!CanAnswer(userText, out string extractedQuery, out GameKnowledgeKind kindHint))
        {
            return GameKnowledgeResult.NotFound();
        }

        return await LookupAsync(
            new GameKnowledgeRequest(extractedQuery, Poe2GameId, kindHint, includeIcon),
            ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        CancellationTokenSource? ctsToDispose = null;
        Poe2WikiClient? clientToDispose = null;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                _disposeCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed by a concurrent completion path.
            }

            if (_activeOperations == 0 && !_disposeCompleted)
            {
                _disposeCompleted = true;
                ctsToDispose = _disposeCts;
                clientToDispose = _ownsClient ? _client : null;
            }
        }

        GC.SuppressFinalize(this);
        DisposeResources(ctsToDispose, clientToDispose);
    }

    private async Task<GameKnowledgeResult> LookupCoreAsync(
        GameKnowledgeRequest request,
        CancellationToken token,
        CancellationToken callerCt)
    {
        GameKnowledgeResult? cached = await TryGetCachedResultAsync(request, token).ConfigureAwait(false);
        if (cached is not null)
        {
            return cached;
        }

        Poe2WikiLookupResult lookup;
        try
        {
            lookup = await _client
                .LookupAsync(request.Query, request.KindHint, token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Poe2WikiClientException ex)
        {
            return GameKnowledgeResult.NotFound(ex.Message);
        }
        catch (Exception ex) when (IsRecoverableClientException(ex))
        {
            return GameKnowledgeResult.NotFound("The Path of Exile 2 wiki lookup failed.");
        }

        if (!lookup.Found || lookup.Entry is null)
        {
            return new GameKnowledgeResult(
                false,
                null,
                lookup.RelatedEntries ?? [],
                null,
                lookup.Error,
                false);
        }

        GameKnowledgeEntry? entry = Poe2WikiCacheStore.SanitizeAndValidateEntry(
            lookup.Entry,
            _cache.CacheDirectory,
            _clock.UtcNow,
            fromCache: false);
        if (entry is null)
        {
            return GameKnowledgeResult.NotFound("No usable wiki entry was found.");
        }

        string? iconPath = null;
        if (request.IncludeIcon && entry.IconFileTitle is not null)
        {
            iconPath = await TryEnsureIconAsync(entry.IconFileTitle, token, callerCt)
                .ConfigureAwait(false);
        }

        entry = entry with { CachedIconPath = iconPath, FromCache = false };

        var related = new List<GameKnowledgeEntry>();
        if (lookup.RelatedEntries is not null)
        {
            foreach (GameKnowledgeEntry rawRelated in lookup.RelatedEntries)
            {
                GameKnowledgeEntry? sanitizedRelated = Poe2WikiCacheStore.SanitizeAndValidateEntry(
                    rawRelated,
                    _cache.CacheDirectory,
                    _clock.UtcNow,
                    fromCache: false);
                if (sanitizedRelated is null)
                {
                    continue;
                }

                related.Add(sanitizedRelated with { CachedIconPath = null });
                if (related.Count >= 4)
                {
                    break;
                }
            }
        }

        string promptBlock = BuildPromptBlock(entry, related);
        try
        {
            await _cache.SaveAsync(request, entry, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!callerCt.IsCancellationRequested)
        {
            // The lookup result is already assembled; skip a cancelled cache write.
        }
        catch (Exception ex) when (IsRecoverableStorageException(ex))
        {
            // Cache persistence is best effort and never fails a lookup.
        }

        return new GameKnowledgeResult(true, entry, related, promptBlock, null, false);
    }

    private async Task<GameKnowledgeResult?> TryGetCachedResultAsync(
        GameKnowledgeRequest request,
        CancellationToken token)
    {
        try
        {
            GameKnowledgeEntry? cached = await _cache.TryGetAsync(request, token).ConfigureAwait(false);
            if (cached is null)
            {
                return null;
            }

            GameKnowledgeEntry entry = cached with { FromCache = true };
            if (!request.IncludeIcon)
            {
                entry = entry with { CachedIconPath = null };
            }
            else if (entry.IconFileTitle is not null
                && _iconCache.TryGetCachedPath(entry.IconFileTitle, out string iconPath))
            {
                entry = entry with { CachedIconPath = iconPath };
            }

            string promptBlock = BuildPromptBlock(entry, []);
            return new GameKnowledgeResult(true, entry, [], promptBlock, null, true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsRecoverableStorageException(ex))
        {
            return null;
        }
    }

    private async Task<string?> TryEnsureIconAsync(
        string iconFileTitle,
        CancellationToken token,
        CancellationToken callerCt)
    {
        try
        {
            if (_iconCache.TryGetCachedPath(iconFileTitle, out string cachedPath))
            {
                return cachedPath;
            }

            Uri? iconUri = await _client.ResolveIconUrlAsync(iconFileTitle, token)
                .ConfigureAwait(false);
            if (iconUri is null)
            {
                return null;
            }

            byte[] bytes = await _client.FetchIconBytesAsync(iconUri, token).ConfigureAwait(false);
            if (bytes.Length == 0)
            {
                return null;
            }

            return await _iconCache.SaveIconAsync(iconFileTitle, bytes, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!callerCt.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex) when (IsRecoverableIconException(ex))
        {
            return null;
        }
    }

    private static string BuildPromptBlock(
        GameKnowledgeEntry entry,
        IReadOnlyList<GameKnowledgeEntry>? related)
    {
        string title = Poe2WikiTextSanitizer.SanitizeField(
            entry.Title,
            Poe2WikiTextSanitizer.MaxTitleChars);
        if (title.Length == 0)
        {
            title = "Path of Exile 2 wiki entry";
        }

        string kindLabel = entry.Kind switch
        {
            GameKnowledgeKind.Item => "item",
            GameKnowledgeKind.SkillGem => "skill gem",
            GameKnowledgeKind.Boss => "boss",
            GameKnowledgeKind.Mechanic => "mechanic",
            GameKnowledgeKind.General => "general",
            _ => "entry",
        };

        string summary = Poe2WikiTextSanitizer.SanitizeField(
            entry.Summary,
            Poe2WikiTextSanitizer.MaxSummaryChars);

        var facts = new List<string>();
        if (entry.KeyFacts is not null)
        {
            foreach (string rawFact in entry.KeyFacts)
            {
                if (facts.Count >= 6)
                {
                    break;
                }

                string fact = Poe2WikiTextSanitizer.SanitizeField(
                    rawFact,
                    Poe2WikiTextSanitizer.MaxFactChars);
                if (fact.Length == 0)
                {
                    continue;
                }

                facts.Add(fact);
            }
        }

        string sourceLine = string.Empty;
        if (entry.SourceUri is Uri sourceUri
            && Poe2WikiNetworkGuard.IsAllowedUri(sourceUri, Poe2WikiUrlScope.WikiPage))
        {
            sourceLine = string.Concat("source: ", sourceUri.AbsoluteUri);
        }

        string relatedLine = string.Empty;
        if (related is not null && related.Count > 0)
        {
            var relatedTitles = new List<string>();
            foreach (GameKnowledgeEntry relatedEntry in related)
            {
                if (relatedTitles.Count >= 3)
                {
                    break;
                }

                string relatedTitle = Poe2WikiTextSanitizer.SanitizeField(
                    relatedEntry.Title,
                    80);
                if (relatedTitle.Length > 0)
                {
                    relatedTitles.Add(relatedTitle);
                }
            }

            if (relatedTitles.Count > 0)
            {
                relatedLine = string.Concat("related: ", string.Join(", ", relatedTitles));
            }
        }

        int bodyBudget = MaxPromptBlockChars
            - PromptBlockOpening.Length
            - PromptBlockClosing.Length
            - 2;
        if (bodyBudget < 1)
        {
            bodyBudget = 1;
        }

        var body = new StringBuilder();
        bool stop = false;

        void AppendLine(string line, bool allowTruncate)
        {
            if (stop || string.IsNullOrWhiteSpace(line))
            {
                return;
            }

            int separator = body.Length > 0 ? 1 : 0;
            int remaining = bodyBudget - body.Length - separator;
            if (remaining <= 0)
            {
                stop = true;
                return;
            }

            string candidate = line;
            if (candidate.Length > remaining)
            {
                if (!allowTruncate)
                {
                    stop = true;
                    return;
                }

                candidate = Poe2WikiTextSanitizer.TruncateRunes(candidate, remaining).TrimEnd();
                stop = true;
            }

            if (candidate.Length == 0)
            {
                stop = true;
                return;
            }

            if (separator > 0)
            {
                body.Append('\n');
            }

            body.Append(candidate);
        }

        AppendLine(string.Concat("entry: ", title, " (", kindLabel, ")"), allowTruncate: true);
        if (summary.Length > 0)
        {
            AppendLine(string.Concat("summary: ", summary), allowTruncate: true);
        }

        if (facts.Count > 0)
        {
            AppendLine("facts:", allowTruncate: false);
            foreach (string fact in facts)
            {
                AppendLine(string.Concat("- ", fact), allowTruncate: false);
            }
        }

        if (sourceLine.Length > 0)
        {
            AppendLine(sourceLine, allowTruncate: false);
        }

        if (relatedLine.Length > 0)
        {
            AppendLine(relatedLine, allowTruncate: false);
        }

        string safeBody = MemoryDefenseFilter.Shared.SanitizeForPromptBlock(
            body.ToString(),
            bodyBudget);
        if (safeBody.Length == 0)
        {
            safeBody = "entry: Path of Exile 2 wiki entry";
        }

        if (safeBody.Length > bodyBudget)
        {
            safeBody = Poe2WikiTextSanitizer.TruncateRunes(safeBody, bodyBudget).TrimEnd();
        }

        return string.Concat(
            PromptBlockOpening,
            "\n",
            safeBody,
            "\n",
            PromptBlockClosing);
    }

    private bool TryBeginOperation(out OperationLease? lease)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                lease = null;
                return false;
            }

            _activeOperations++;
            lease = new OperationLease(this);
            return true;
        }
    }

    private void EndOperation()
    {
        CancellationTokenSource? ctsToDispose = null;
        Poe2WikiClient? clientToDispose = null;
        lock (_gate)
        {
            if (_activeOperations > 0)
            {
                _activeOperations--;
            }

            if (_activeOperations == 0 && _disposed && !_disposeCompleted)
            {
                _disposeCompleted = true;
                ctsToDispose = _disposeCts;
                clientToDispose = _ownsClient ? _client : null;
            }
        }

        DisposeResources(ctsToDispose, clientToDispose);
    }

    private static void DisposeResources(
        CancellationTokenSource? cts,
        Poe2WikiClient? client)
    {
        if (cts is not null)
        {
            try
            {
                cts.Dispose();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed.
            }
        }

        if (client is not null)
        {
            try
            {
                client.Dispose();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed.
            }
        }
    }

    private static bool IsRecoverableClientException(Exception ex) =>
        ex is HttpRequestException
            or InvalidOperationException
            or IOException
            or System.Text.Json.JsonException
            or InvalidDataException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException
            or System.Security.SecurityException;

    private static bool IsRecoverableIconException(Exception ex) =>
        ex is Poe2WikiClientException
            or HttpRequestException
            or InvalidOperationException
            or IOException
            or System.Text.Json.JsonException
            or InvalidDataException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException
            or System.Security.SecurityException;

    private static bool IsRecoverableStorageException(Exception ex) =>
        ex is HttpRequestException
            or InvalidOperationException
            or IOException
            or System.Text.Json.JsonException
            or InvalidDataException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException
            or System.Security.SecurityException;

    private static string SanitizeExtractorInput(string input)
    {
        var builder = new StringBuilder(input.Length);
        foreach (Rune rune in input.EnumerateRunes())
        {
            int value = rune.Value;
            if (value is 0 or 0xFFFD)
            {
                continue;
            }

            if (value is 0x2028 or 0x2029)
            {
                builder.Append(' ');
                continue;
            }

            if (value is >= 0xE0000 and <= 0xE007F)
            {
                continue;
            }

            if (AdditionalHiddenCodePoints.Contains(value))
            {
                continue;
            }

            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Format
                or UnicodeCategory.Surrogate
                or UnicodeCategory.OtherNotAssigned
                or UnicodeCategory.PrivateUse)
            {
                continue;
            }

            if (category == UnicodeCategory.Control)
            {
                builder.Append(' ');
                continue;
            }

            builder.Append(rune.ToString());
        }

        return builder.ToString();
    }

    private static string CollapseWhitespace(string input)
    {
        var builder = new StringBuilder(input.Length);
        bool pendingSpace = false;
        foreach (char c in input)
        {
            if (char.IsWhiteSpace(c))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    private static string CleanExtractedQuery(string raw)
    {
        string trimmed = raw.Trim().Trim('?', '!', '.', ',', ';', ':').Trim();
        while (trimmed.Length > 0)
        {
            if (trimmed.StartsWith("the ", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed[4..].Trim();
            }
            else if (trimmed.StartsWith("a ", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed[2..].Trim();
            }
            else if (trimmed.StartsWith("an ", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed[3..].Trim();
            }
            else
            {
                break;
            }
        }

        string normalized = Poe2WikiTextSanitizer.NormalizeQuery(trimmed);
        if (normalized.Length > 80)
        {
            normalized = Poe2WikiTextSanitizer.TruncateRunes(normalized, 80).Trim();
        }

        return normalized;
    }

    private static bool IsUsableQuery(string query)
    {
        if (query.Length < 2 || query.Length > 80)
        {
            return false;
        }

        return !UnusableQueries.Contains(query);
    }

    [GeneratedRegex(
        @"\A\s*(?:find|search|show|list|get|need|want|buy|sell|trade|price|craft|upgrade|fix|looking)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        ExtractorRegexTimeoutMilliseconds)]
    private static partial Regex RejectFindListRegex();

    [GeneratedRegex(
        @"\b(?:under|below|less\s+than|max|budget)\s*\d+\s*(?:exalts?|divines?|divs?|chaos|ex|orbs?|exalted\s+orbs?|chaos\s+orbs?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        ExtractorRegexTimeoutMilliseconds)]
    private static partial Regex RejectPriceCapRegex();

    [GeneratedRegex(
        @"\b(?:with|having|for)\s+\d+\s*%?\s*(?:to\s+)?(?:life|mana|energy\s+shield|es|resistance|resistances?|resist|spirit|dex|str|int|dexterity|strength|intelligence|damage|armour|armor|evasion)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        ExtractorRegexTimeoutMilliseconds)]
    private static partial Regex RejectStatThresholdRegex();

    [GeneratedRegex(
        @"\A\s*(?:what\s+should\s+i\s+do(?:\s+next)?|what\s+do\s+i\s+do(?:\s+next)?|what\s+next|thanks|thank\s+you|hello|hi|hey|ok|okay|yes|no|cool|nice|great|sure|how\s+are\s+you|good\s+(?:morning|evening|afternoon))\b[\s\S]*\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        ExtractorRegexTimeoutMilliseconds)]
    private static partial Regex RejectGenericChatRegex();

    [GeneratedRegex(
        @"(?:\A|\b)(?:check\s+|look\s+up\s+|lookup\s+|search\s+|ask\s+|query\s+|consult\s+|use\s+)?(?:the\s+)?(?:poe\s*2\s+|path\s+of\s+exile\s*2\s+)?wiki\b(?:\s+(?:for|about|on))?\s+(?<q>[A-Za-z0-9][A-Za-z0-9'’\-, ]{0,80}?)\s*[?!.,;:]*\s*\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        ExtractorRegexTimeoutMilliseconds)]
    private static partial Regex WikiLookupRegex();

    [GeneratedRegex(
        @"\bhow\s+(?:do\s+i|to|can\s+i|should\s+i)\s+(?:beat|kill|defeat|fight|handle|counter)\s+(?:the\s+|a\s+|an\s+)?(?<q>[A-Za-z][A-Za-z0-9'’\-, ]{0,60}?)(?:\s+boss)?(?:\s+(?:in|on|as|with|during|at)\b|\s*[?!.,;:]*\s*\z)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        ExtractorRegexTimeoutMilliseconds)]
    private static partial Regex HowToBeatBossRegex();

    [GeneratedRegex(
        @"\b(?:what\s+(?:are|is)|tell\s+me\s+about|explain|describe|what\s+about)\s+(?:the\s+)?(?<q>[A-Za-z][A-Za-z0-9'’\-, ]{0,60}?)(?:'s|’s|\s+boss'’?s?)\s+(?:boss\s+)?(?:mechanics?|fight|abilities|attacks|phases?|patterns?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        ExtractorRegexTimeoutMilliseconds)]
    private static partial Regex BossMechanicsPossessiveRegex();

    [GeneratedRegex(
        @"\b(?:what\s+are|tell\s+me\s+about|explain|describe)\s+(?:the\s+)?boss\s+mechanics\s+(?:of|for)\s+(?:the\s+)?(?<q>[A-Za-z][A-Za-z0-9'’\-, ]{0,60}?)\s*[?!.,;:]*\s*\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        ExtractorRegexTimeoutMilliseconds)]
    private static partial Regex BossMechanicsOfRegex();

    [GeneratedRegex(
        @"\b(?:what\s+(?:are|is)|tell\s+me\s+about|explain|describe)\s+(?:the\s+)?(?<q>[A-Za-z][A-Za-z0-9'’\-, ]{0,60}?)\s+boss\s+(?:mechanics?|fight|abilities|attacks|phases?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        ExtractorRegexTimeoutMilliseconds)]
    private static partial Regex BossMechanicsAfterNameRegex();

    [GeneratedRegex(
        @"\b(?:what\s+are|tell\s+me\s+about|explain|describe)\s+(?:the\s+)?mechanics\s+(?:of|for)\s+(?:the\s+)?(?<q>[A-Za-z][A-Za-z0-9'’\-, ]{0,60}?)\s*[?!.,;:]*\s*\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        ExtractorRegexTimeoutMilliseconds)]
    private static partial Regex MechanicsOfRegex();

    [GeneratedRegex(
        @"\b(?:how\s+does|how\s+do|what\s+does|what\s+do|tell\s+me\s+about|explain|describe|what\s+is|what's)\s+(?:the\s+)?(?<q>[A-Za-z][A-Za-z0-9'’\-, ]{0,60}?)\s+(?:gem|skill)(?:\s+work|\s+scale|\s+function)?\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        ExtractorRegexTimeoutMilliseconds)]
    private static partial Regex SkillGemRegex();

    [GeneratedRegex(
        @"\bhow\s+does\s+(?:the\s+)?(?<q>[A-Za-z][A-Za-z0-9'’\-, ]{0,60}?)\s+work\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        ExtractorRegexTimeoutMilliseconds)]
    private static partial Regex HowDoesWorkRegex();

    [GeneratedRegex(
        @"\bwhat\s+does\s+(?:the\s+)?(?<q>[A-Za-z][A-Za-z0-9'’\-, ]{0,60}?)\s+do\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        ExtractorRegexTimeoutMilliseconds)]
    private static partial Regex WhatDoesDoRegex();

    [GeneratedRegex(
        @"\b(?:tell\s+me\s+about|explain|describe|what\s+is|what's)\s+(?:the\s+)?(?<q>[A-Za-z][A-Za-z0-9'’\-, ]{0,60}?)\s+(?:body\s+armour|body\s+armor|quarterstaff|crossbow|helmet|helm|boots|gloves|belt|ring|amulet|chest|shield|focus|quiver|wand|bow|staff|mace|sword|axe|dagger|claw|sceptre|scepter|spear|flask|charm|jewel|unique\s+item|unique|item|base)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        ExtractorRegexTimeoutMilliseconds)]
    private static partial Regex ItemKeywordRegex();

    [GeneratedRegex(
        @"\b(?:what\s+are|what\s+is|tell\s+me\s+about|explain|describe)\s+(?:the\s+)?(?<q>[A-Za-z][A-Za-z0-9'’\-, ]{0,60}?)\s+(?:mechanics?|mechanic|league|event|system)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        ExtractorRegexTimeoutMilliseconds)]
    private static partial Regex MechanicKeywordRegex();

    [GeneratedRegex(
        @"\b(?:how\s+do|how\s+does|what\s+are|explain|describe)\s+(?:the\s+)?(?<q>[A-Za-z][A-Za-z0-9'’\-, ]{0,60}?)\s+mechanics?\s+work\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        ExtractorRegexTimeoutMilliseconds)]
    private static partial Regex MechanicWorkRegex();

    private sealed class OperationLease : IDisposable
    {
        private Poe2WikiKnowledgeTool? _owner;

        public OperationLease(Poe2WikiKnowledgeTool owner)
        {
            _owner = owner;
        }

        public void Dispose()
        {
            Poe2WikiKnowledgeTool? owner = Interlocked.Exchange(ref _owner, null);
            owner?.EndOperation();
        }
    }
}
