using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Backseat.Core.Guides;

/// <summary>
/// Read-only, polite fetcher for public Mobalytics Path of Exile 2 build pages.
/// It validates the URL, downloads the public page with a strict size cap, never
/// attempts to bypass anti-bot gates or CAPTCHAs, and converts embedded Mobalytics
/// build state (or a direct JSON payload) into Markdown for <see cref="GuideStore"/>.
/// </summary>
public sealed partial class MobalyticsBuildFetcher : IMobalyticsBuildFetcher, IDisposable
{
    public const int MaxResponseBytes = 5 * 1024 * 1024;

    public const string BlockedMessage =
        "Mobalytics blocked direct download for this page. Open the build in your browser, copy or export it, and use Import guide instead.";

    public static TimeSpan DefaultTimeout => TimeSpan.FromSeconds(15);

    private const int MaxRedirects = 4;
    private const int MaxJsonDepth = 128;
    private const int MaxVisitedJsonNodes = 20000;

    private const string NoBuildContentMessage =
        "Could not find Path of Exile 2 build content on that Mobalytics page. Paste a specific PoE2 build page URL, or import a local file instead.";

    private const string TooLargeMessage =
        "The Mobalytics page was larger than 5 MiB, so it was not downloaded. Open the build in your browser and use Import guide instead.";

    private const string TimeoutMessage =
        "Mobalytics did not respond in time. Try again, or open the build in your browser and use Import guide instead.";

    private const string CanceledMessage =
        "The Mobalytics download was canceled. Try again, or import a local build file instead.";

    private const string UnreachableMessage =
        "Could not reach Mobalytics. Check your internet connection, or open the build in your browser and use Import guide instead.";

    private const string ReadErrorMessage =
        "Could not read the Mobalytics page. Try again, or open the build in your browser and use Import guide instead.";

    private const string EmptyPageMessage =
        "Mobalytics returned an empty page, so no build could be downloaded. Open the build in your browser and use Import guide instead.";

    private const string NotFoundMessage =
        "Mobalytics could not find that build page (HTTP 404). Check the URL, or import a local build file instead.";

    private const string InvalidValidationFallback = "Enter a Mobalytics Path of Exile 2 build URL.";

    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        MaxDepth = MaxJsonDepth,
    };

    private static readonly string[] AllowedHosts = ["mobalytics.gg", "www.mobalytics.gg"];

    private static readonly string[] ChallengeMarkers =
    [
        "cf-browser-verification",
        "just a moment...",
        "challenge-platform",
        "captcha",
    ];

    private static readonly string[] ReservedIndexSegments =
    [
        "builds",
        "build",
        "profile",
        "profiles",
        "tier-list",
        "tierlist",
        "tierlists",
        "guides",
        "guide",
        "meta",
        "leaderboard",
        "home",
        "overview",
    ];

    private static readonly string[] ReservedPrefixSegments =
    [
        "tier-list",
        "tierlist",
        "tierlists",
        "tiers",
        "guides",
        "guide",
        "meta",
        "leaderboard",
        "stats",
        "rankings",
        "home",
        "overview",
    ];

    private static readonly string[] SiteSuffixes =
    [
        " | Mobalytics",
        " - Mobalytics",
        " | mobalytics.gg",
        " - mobalytics.gg",
    ];

    private static readonly string[] InlineStateVariables =
    [
        "__APOLLO_STATE__",
        "__INITIAL_STATE__",
        "__PRELOADED_STATE__",
        "__BUILD_DATA__",
    ];

    private static readonly string[] TitleKeys = ["buildname", "guidename", "name", "title", "metatitle"];

    private static readonly string[] ClassKeys = ["class", "characterclass", "classname"];

    private static readonly string[] AscendancyKeys = ["ascendancy", "ascendancyname"];

    private static readonly string[] AuthorKeys =
        ["author", "authorname", "authorinfo", "createdby", "creator", "owner", "buildauthor"];

    private static readonly string[] LeagueKeys = ["league", "leaguename"];

    private static readonly string[] LevelKeys =
    [
        "level",
        "levelrange",
        "levelinterval",
        "characterlevel",
        "buildlevel",
        "gemlevel",
        "requiredlevel",
        "minlevel",
        "tier",
        "lvl",
    ];

    private static readonly string[] LevelLowKeys = ["min", "from", "start", "low"];

    private static readonly string[] LevelHighKeys = ["max", "to", "end", "high"];

    private static readonly string[] OverviewKeys =
        ["description", "summary", "overview", "builddescription", "guidedescription", "introduction", "intro"];

    private static readonly string[] NotesKeys =
    [
        "notes",
        "note",
        "buildnotes",
        "additionalnotes",
        "importantnotes",
        "tips",
        "tipsandtricks",
        "playstyle",
        "playstylenotes",
        "authornotes",
        "generalnotes",
    ];

    private static readonly string[] SkillSourceKeys =
    [
        "skillgroups",
        "gemgroups",
        "gemlinks",
        "skills",
        "gems",
        "skillprogression",
        "activeskills",
        "skillsetup",
        "skillplan",
        "skilllinks",
        "skillbuild",
        "skillgroupslist",
    ];

    private static readonly string[] GearSourceKeys =
    [
        "inventoryslots",
        "equipment",
        "gear",
        "gearslots",
        "gearpriorities",
        "equipmentpriorities",
        "itempriorities",
        "equipmentplan",
        "gearplan",
        "recommendedgear",
        "recommendedequipment",
        "itemsets",
        "gearsets",
        "inventory",
        "items",
    ];

    private static readonly string[] PassiveSourceKeys =
    [
        "passives",
        "passivetree",
        "passivenodes",
        "passiveskills",
        "passiveskilltree",
        "skilltree",
        "tree",
        "passiveprogression",
        "notables",
        "keystones",
        "allocatedpassives",
        "ascendancynodes",
        "ascendancypassives",
        "masteries",
    ];

    private static readonly string[] LevelingSourceKeys =
    [
        "leveling",
        "levelingguide",
        "levelingprogression",
        "levelingplan",
        "levelingstages",
        "levelingsections",
        "progression",
        "campaign",
        "acts",
        "stages",
        "actprogression",
        "levelplan",
        "campaignprogression",
    ];

    private static readonly string[] VariantKeys = ["variants", "builds", "phases"];

    private static readonly string[] ExtraSectionKeys =
    [
        "buildsections",
        "guidesections",
        "contentsections",
        "guidecontent",
        "buildcontent",
        "sections",
    ];

    private static readonly string[] ScoringExtraSectionKeys =
        ["buildsections", "guidesections", "contentsections", "guidecontent", "buildcontent"];

    private static readonly string[] MetadataKeys =
    [
        "name",
        "title",
        "buildname",
        "guidename",
        "metatitle",
        "class",
        "characterclass",
        "classname",
        "ascendancy",
        "ascendancyname",
        "author",
        "authorname",
        "createdby",
        "creator",
        "description",
        "summary",
        "overview",
        "notes",
        "note",
        "link",
        "url",
        "sourceurl",
        "guideurl",
        "league",
        "level",
        "slug",
        "buildslug",
    ];

    private static readonly string[] DisplayNameKeys =
    [
        "name",
        "displayname",
        "title",
        "label",
        "gemname",
        "gem",
        "skillname",
        "skill",
        "supportname",
        "supportgem",
        "itemname",
        "uniquename",
        "basetype",
        "type",
        "text",
    ];

    private static readonly string[] IdentifierKeys = ["id", "slug", "key"];

    private static readonly string[] SupportKeys =
    [
        "supports",
        "supportskills",
        "supportgems",
        "supportlist",
        "linkedsupports",
        "support",
        "links",
        "linkedgems",
        "linkgems",
        "supportgemslist",
    ];

    private static readonly string[] SupportNameKeys = ["name", "gemname", "skillname", "supportname", "id"];

    private static readonly string[] SkillChildKeys = ["skills", "gems", "activeskills", "groups", "entries", "items"];

    private static readonly string[] SkillGroupTitleKeys =
        ["name", "title", "label", "phase", "act", "variant", "stage"];

    private static readonly string[] SkillNoteKeys =
    [
        "additionaltext",
        "notes",
        "note",
        "description",
        "effect",
        "comment",
        "reason",
        "explanation",
        "role",
        "purpose",
    ];

    private static readonly string[] LinksKeys = ["links"];

    private static readonly string[] GearNestedKeys =
        ["items", "entries", "slots", "equipment", "gearslots", "inventoryslots"];

    private static readonly string[] GearSlotKeys =
    [
        "inventoryid",
        "inventoryslot",
        "slotname",
        "slot",
        "equipmentslot",
        "location",
        "slotlabel",
        "slotkey",
    ];

    private static readonly string[] GearNameKeys =
        ["uniquename", "itemname", "name", "basetype", "displayname", "title", "label"];

    private static readonly string[] GearRarityKeys = ["rarity"];

    private static readonly string[] GearDetailKeys =
    [
        "additionaltext",
        "mods",
        "stats",
        "explicits",
        "implicits",
        "affixes",
        "properties",
        "requirements",
        "description",
        "notes",
        "note",
        "text",
        "priority",
        "priorities",
        "reason",
        "comment",
        "why",
        "recommendation",
    ];

    private static readonly string[] GearItemWrapperKeys = ["item", "gearitem", "equippeditem"];

    private static readonly string[] GearItemKeys =
    [
        "inventoryid",
        "inventoryslot",
        "slotname",
        "slot",
        "equipmentslot",
        "location",
        "slotlabel",
        "slotkey",
        "uniquename",
        "itemname",
        "name",
        "basetype",
        "displayname",
        "title",
        "label",
        "id",
        "slug",
        "key",
        "rarity",
        "additionaltext",
        "mods",
        "stats",
        "explicits",
        "implicits",
        "affixes",
        "properties",
        "requirements",
        "description",
        "notes",
        "note",
        "text",
        "priority",
        "priorities",
        "reason",
        "comment",
        "why",
        "recommendation",
        "level",
        "levelrange",
        "levelinterval",
        "characterlevel",
        "buildlevel",
        "gemlevel",
        "requiredlevel",
        "minlevel",
        "tier",
        "lvl",
    ];

    private static readonly string[] PassiveGroupKeys =
    [
        "nodes",
        "allocated",
        "passives",
        "clusters",
        "notables",
        "keystones",
        "ascendancy",
        "ascendancynodes",
        "masteries",
        "jewels",
        "allocatednodes",
    ];

    private static readonly string[] PassiveGroupTitleKeys = ["name", "title", "label", "group"];

    private static readonly string[] PassiveNoteKeys = ["additionaltext", "description", "notes", "note", "effect"];

    private static readonly string[] WeaponSetKeys = ["weaponset", "weaponsetid", "weapon"];

    private static readonly string[] LevelingTextKeys =
    [
        "description",
        "summary",
        "notes",
        "note",
        "text",
        "guide",
        "instructions",
        "details",
        "overview",
        "tips",
        "content",
        "body",
    ];

    private static readonly string[] StageTitleKeys = ["stage", "phase", "title", "name", "label", "heading"];

    private static readonly string[] NoteObjectTextKeys =
        ["text", "content", "body", "note", "notes", "description", "tip"];

    private static readonly string[] NoteObjectTitleKeys = ["title", "name", "label", "heading"];

    private static readonly string[] SectionTitleKeys = ["title", "name", "heading", "label"];

    private static readonly string[] SectionContentKeys =
    [
        "content",
        "body",
        "text",
        "html",
        "markdown",
        "description",
        "contenthtml",
        "contentmarkdown",
        "richtext",
    ];

    private static readonly string[] JsonLdArticleBodyKeys = ["articlebody", "text"];

    private readonly HttpClient _client;

    private readonly bool _ownsClient;

    private readonly TimeSpan _timeout;

    private bool _disposed;

    public MobalyticsBuildFetcher(HttpMessageHandler? handler = null, TimeSpan? timeout = null)
    {
        _timeout = NormalizeTimeout(timeout);
        HttpMessageHandler effectiveHandler = handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = _timeout,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        };
        _client = new HttpClient(effectiveHandler, disposeHandler: handler is null)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        _ownsClient = true;
    }

    public MobalyticsBuildFetcher(HttpClient httpClient, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _client = httpClient;
        _timeout = NormalizeTimeout(timeout);
        _ownsClient = false;
    }

    public static bool TryValidateBuildUrl(string? rawUrl, out Uri? normalizedUri, out string? errorMessage)
    {
        normalizedUri = null;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            errorMessage = InvalidValidationFallback;
            return false;
        }

        string trimmed = rawUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
        {
            errorMessage = "Enter a valid Mobalytics Path of Exile 2 build URL.";
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = "The Mobalytics build URL must use https://.";
            return false;
        }

        if (!uri.IsDefaultPort || uri.UserInfo.Length > 0)
        {
            errorMessage = "Only standard https://mobalytics.gg build URLs are supported.";
            return false;
        }

        if (!IsAllowedHost(uri.Host))
        {
            errorMessage = "Only public Mobalytics build pages on mobalytics.gg are supported.";
            return false;
        }

        if (!TryParsePoe2BuildPath(uri.AbsolutePath))
        {
            errorMessage =
                "Enter a Mobalytics Path of Exile 2 build page URL (for example https://mobalytics.gg/poe-2/builds/your-build).";
            return false;
        }

        normalizedUri = new Uri(uri.GetLeftPart(UriPartial.Query));
        return true;
    }

    public async Task<MobalyticsFetchResult> FetchBuildAsync(string url, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!TryValidateBuildUrl(url, out Uri? normalizedUri, out string? validationError) || normalizedUri is null)
        {
            return new MobalyticsFetchResult(
                false,
                null,
                null,
                null,
                EnsureNoEmDash(validationError ?? InvalidValidationFallback),
                false);
        }

        string sourceUrl = EnsureNoEmDash(normalizedUri.AbsoluteUri);

        using var timeoutCts = new CancellationTokenSource(_timeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        CancellationToken token = linkedCts.Token;

        try
        {
            (HttpResponseMessage? response, string? requestError) = await SendWithRedirectsAsync(normalizedUri, token);
            if (response is null)
            {
                return Failure(
                    sourceUrl,
                    requestError
                        ?? "Could not download the Mobalytics page. Open the build in your browser and use Import guide instead.");
            }

            using (response)
            {
                if (IsBlockedStatus(response.StatusCode) || HasChallengeHeader(response))
                {
                    return Blocked(sourceUrl);
                }

                if (!response.IsSuccessStatusCode)
                {
                    string message = response.StatusCode == HttpStatusCode.NotFound
                        ? NotFoundMessage
                        : $"Mobalytics returned HTTP {((int)response.StatusCode).ToString(CultureInfo.InvariantCulture)}. Check the URL, or import a local build file instead.";
                    return Failure(sourceUrl, message);
                }

                (string? body, bool tooLarge) = await ReadBodyAsync(response.Content, token);
                if (tooLarge)
                {
                    return Failure(sourceUrl, TooLargeMessage);
                }

                if (body is null || body.Trim().Length == 0)
                {
                    return Failure(sourceUrl, EmptyPageMessage);
                }

                if (ContainsChallengeMarker(body))
                {
                    return Blocked(sourceUrl);
                }

                if (!TryExtractBuild(body, normalizedUri, sourceUrl, out MobalyticsFetchResult extracted))
                {
                    return Failure(sourceUrl, NoBuildContentMessage);
                }

                return extracted;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failure(sourceUrl, TimeoutMessage);
        }
        catch (OperationCanceledException)
        {
            return Failure(sourceUrl, CanceledMessage);
        }
        catch (HttpRequestException)
        {
            return Failure(sourceUrl, UnreachableMessage);
        }
        catch (IOException)
        {
            return Failure(sourceUrl, ReadErrorMessage);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_ownsClient)
        {
            _client.Dispose();
        }
    }

    private static TimeSpan NormalizeTimeout(TimeSpan? timeout)
    {
        if (timeout is { } value && value > TimeSpan.Zero)
        {
            return value;
        }

        return DefaultTimeout;
    }

    private static bool IsAllowedHost(string host)
    {
        foreach (string allowed in AllowedHosts)
        {
            if (string.Equals(host, allowed, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryParsePoe2BuildPath(string absolutePath)
    {
        if (string.IsNullOrEmpty(absolutePath))
        {
            return false;
        }

        string trimmed = absolutePath.TrimEnd('/');
        string lower = trimmed.ToLowerInvariant();
        string remainder;
        if (lower.StartsWith("/poe-2/", StringComparison.Ordinal))
        {
            remainder = trimmed["/poe-2/".Length..];
        }
        else if (lower.StartsWith("/poe2/", StringComparison.Ordinal))
        {
            remainder = trimmed["/poe2/".Length..];
        }
        else
        {
            return false;
        }

        string[] segments = remainder.Split(
            '/',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Length == 0)
        {
            return false;
        }

        if (segments.Length == 1
            && Array.IndexOf(ReservedIndexSegments, segments[0].ToLowerInvariant()) >= 0)
        {
            return false;
        }

        if (Array.IndexOf(ReservedPrefixSegments, segments[0].ToLowerInvariant()) >= 0)
        {
            return false;
        }

        return true;
    }

    private async Task<(HttpResponseMessage? Response, string? ErrorMessage)> SendWithRedirectsAsync(
        Uri uri,
        CancellationToken ct)
    {
        Uri current = uri;
        for (int redirectCount = 0; redirectCount <= MaxRedirects; redirectCount++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json", 0.9));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*", 0.5));
            request.Headers.TryAddWithoutValidation(
                "User-Agent",
                "Backseat/1.0 (Path of Exile 2 build guide importer)");
            request.Headers.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");

            HttpResponseMessage response = await _client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                ct);
            if (IsRedirectStatus(response.StatusCode) && response.Headers.Location is { } location)
            {
                Uri next = location.IsAbsoluteUri ? location : new Uri(current, location);
                response.Dispose();
                if (redirectCount >= MaxRedirects)
                {
                    return (
                        null,
                        "Mobalytics redirected too many times. Open the build in your browser and use Import guide instead.");
                }

                if (!string.Equals(next.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                    || !next.IsDefaultPort
                    || !IsAllowedHost(next.Host))
                {
                    return (null, "Mobalytics redirected to an unsupported site, so the download was stopped.");
                }

                current = next;
                continue;
            }

            return (response, null);
        }

        return (
            null,
            "Mobalytics redirected too many times. Open the build in your browser and use Import guide instead.");
    }

    private static bool IsRedirectStatus(HttpStatusCode statusCode)
    {
        return statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;
    }

    private static bool IsBlockedStatus(HttpStatusCode statusCode)
    {
        return statusCode is HttpStatusCode.Forbidden
            or HttpStatusCode.TooManyRequests
            or HttpStatusCode.ServiceUnavailable;
    }

    private static bool HasChallengeHeader(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("cf-mitigated", out IEnumerable<string>? values))
        {
            return false;
        }

        foreach (string value in values)
        {
            if (value.Contains("challenge", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsChallengeMarker(string body)
    {
        foreach (string marker in ChallengeMarkers)
        {
            if (body.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static async Task<(string? Text, bool TooLarge)> ReadBodyAsync(HttpContent content, CancellationToken ct)
    {
        if (content.Headers.ContentLength is long declaredLength && declaredLength > MaxResponseBytes)
        {
            return (null, true);
        }

        await using Stream stream = await content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[81920];
        long total = 0;
        while (true)
        {
            int read = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length), ct);
            if (read <= 0)
            {
                break;
            }

            total += read;
            if (total > MaxResponseBytes)
            {
                return (null, true);
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), ct);
        }

        string? charset = content.Headers.ContentType?.CharSet;
        string text = DecodeText(buffer.ToArray(), charset);
        return (text, false);
    }

    private static string DecodeText(byte[] bytes, string? charset)
    {
        Encoding encoding = Encoding.UTF8;
        if (!string.IsNullOrWhiteSpace(charset))
        {
            try
            {
                encoding = Encoding.GetEncoding(charset.Trim().Trim('"'));
            }
            catch (ArgumentException)
            {
                encoding = Encoding.UTF8;
            }
        }

        string text = encoding.GetString(bytes);
        return text.Length > 0 && text[0] == '\uFEFF' ? text[1..] : text;
    }

    private static MobalyticsFetchResult Success(string title, string markdown, string sourceUrl)
    {
        return new MobalyticsFetchResult(
            true,
            EnsureNoEmDash(title).Trim(),
            EnsureNoEmDash(markdown).Trim(),
            EnsureNoEmDash(sourceUrl).Trim(),
            null,
            false);
    }

    private static MobalyticsFetchResult Failure(string? sourceUrl, string message)
    {
        return new MobalyticsFetchResult(
            false,
            null,
            null,
            sourceUrl is null ? null : EnsureNoEmDash(sourceUrl).Trim(),
            EnsureNoEmDash(message),
            false);
    }

    private static MobalyticsFetchResult Blocked(string? sourceUrl)
    {
        return new MobalyticsFetchResult(
            false,
            null,
            null,
            sourceUrl is null ? null : EnsureNoEmDash(sourceUrl).Trim(),
            BlockedMessage,
            true);
    }

    private static string EnsureNoEmDash(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        return text.Replace("\u2014", " - ", StringComparison.Ordinal);
    }

    private static bool TryExtractBuild(
        string body,
        Uri pageUri,
        string sourceUrl,
        out MobalyticsFetchResult result)
    {
        result = default!;
        string trimmed = body.TrimStart('\uFEFF').Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }

        if (trimmed[0] is '{' or '['
            && TryExtractFromJsonText(trimmed, pageUri, sourceUrl, fallbackTitle: null, out result))
        {
            return true;
        }

        if (TryExtractFromHtml(trimmed, pageUri, sourceUrl, out result))
        {
            return true;
        }

        result = default!;
        return false;
    }

    private static bool TryExtractFromJsonText(
        string json,
        Uri pageUri,
        string sourceUrl,
        string? fallbackTitle,
        out MobalyticsFetchResult result)
    {
        result = default!;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, JsonOptions);
        }
        catch (JsonException)
        {
            return false;
        }

        using (document)
        {
            if (!TryExtractFromJsonRoot(document.RootElement, json, pageUri, sourceUrl, fallbackTitle, out result))
            {
                result = default!;
                return false;
            }

            return true;
        }
    }

    private static bool TryExtractFromJsonRoot(
        JsonElement root,
        string rawJson,
        Uri pageUri,
        string sourceUrl,
        string? fallbackTitle,
        out MobalyticsFetchResult result)
    {
        result = default!;

        if (TryRenderWithImporter(rawJson, out string importerMarkdown, out string importerName)
            && ImporterHasBuildSections(importerMarkdown))
        {
            ExtractedBuild extracted = ExtractBuild(root, fallbackTitle);
            string title = ChooseTitle(importerName, extracted.Title, fallbackTitle, pageUri);
            string markdown = ComposeImporterMarkdown(title, sourceUrl, importerMarkdown, extracted);
            result = Success(title, markdown, sourceUrl);
            return true;
        }

        JsonElement? candidate = FindPrimaryBuildElement(root);
        if (candidate is null)
        {
            return false;
        }

        return TryExtractFromElement(candidate.Value, pageUri, sourceUrl, fallbackTitle, out result);
    }

    private static bool TryExtractFromElement(
        JsonElement node,
        Uri pageUri,
        string sourceUrl,
        string? fallbackTitle,
        out MobalyticsFetchResult result)
    {
        result = default!;
        if (node.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        ExtractedBuild extracted = ExtractBuild(node, fallbackTitle);

        if (TryRenderWithImporter(node.GetRawText(), out string importerMarkdown, out string importerName)
            && ImporterHasBuildSections(importerMarkdown))
        {
            string title = ChooseTitle(importerName, extracted.Title, fallbackTitle, pageUri);
            string markdown = ComposeImporterMarkdown(title, sourceUrl, importerMarkdown, extracted);
            result = Success(title, markdown, sourceUrl);
            return true;
        }

        if (extracted.HasBuildSections)
        {
            string title = ChooseTitle(null, extracted.Title, fallbackTitle, pageUri);
            string markdown = RenderStructuredMarkdown(title, sourceUrl, extracted);
            result = Success(title, markdown, sourceUrl);
            return true;
        }

        if (TryExtractVariants(node, pageUri, sourceUrl, fallbackTitle, out result))
        {
            return true;
        }

        result = default!;
        return false;
    }

    private static bool TryExtractVariants(
        JsonElement node,
        Uri pageUri,
        string sourceUrl,
        string? fallbackTitle,
        out MobalyticsFetchResult result)
    {
        result = default!;
        if (!TryLookup(node, VariantKeys, out JsonElement variants))
        {
            return false;
        }

        var items = new List<(string? NameHint, JsonElement Element)>();
        if (variants.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in variants.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object)
                {
                    items.Add((null, item));
                }
            }
        }
        else if (variants.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in variants.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.Object)
                {
                    items.Add((HumanizeIdentifier(property.Name), property.Value));
                }
            }
        }

        if (items.Count == 0)
        {
            return false;
        }

        var bodies = new List<(string Title, string Body)>();
        foreach ((string? nameHint, JsonElement variant) in items)
        {
            ExtractedBuild extracted = ExtractBuild(variant, nameHint);
            if (TryRenderWithImporter(variant.GetRawText(), out string importerMarkdown, out string importerName)
                && ImporterHasBuildSections(importerMarkdown))
            {
                string title = ChooseTitle(importerName, extracted.Title, nameHint, pageUri);
                bodies.Add((title, ComposeImporterBody(importerMarkdown, extracted)));
                continue;
            }

            if (!extracted.HasBuildSections)
            {
                continue;
            }

            string ownTitle = ChooseTitle(null, extracted.Title, nameHint, pageUri);
            string body = $"## {SanitizeHeading(ownTitle)}\n\n{RenderStructuredBody(extracted, "###")}";
            bodies.Add((ownTitle, body.Trim()));
        }

        if (bodies.Count == 0)
        {
            return false;
        }

        string pageTitle = ChooseTitle(null, CleanInline(fallbackTitle ?? ""), fallbackTitle, pageUri);
        if (bodies.Count == 1)
        {
            string title = ChooseTitle(bodies[0].Title, null, fallbackTitle, pageUri);
            string markdown = $"# {SanitizeHeading(title)}\n\nSource: {sourceUrl}\n\n{bodies[0].Body}";
            result = Success(title, markdown, sourceUrl);
            return true;
        }

        var blocks = new List<string>
        {
            $"# {SanitizeHeading(pageTitle)}",
            $"Source: {sourceUrl}",
        };
        foreach ((string _, string body) in bodies)
        {
            blocks.Add(body);
        }

        string combined = string.Join("\n\n", blocks).Trim();
        result = Success(pageTitle, combined, sourceUrl);
        return true;
    }

    private static JsonElement? FindPrimaryBuildElement(JsonElement root)
    {
        BuildCandidate? best = null;
        int visited = 0;

        void Visit(JsonElement element, int depth)
        {
            if (depth > MaxJsonDepth || visited > MaxVisitedJsonNodes)
            {
                return;
            }

            visited++;
            if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in element.EnumerateArray())
                {
                    Visit(item, depth + 1);
                }

                return;
            }

            if (element.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            int score = ScoreBuildCandidate(element);
            if (score > 0
                && (best is null || score > best.Score || (score == best.Score && depth < best.Depth)))
            {
                best = new BuildCandidate(element, score, depth);
            }

            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                {
                    Visit(property.Value, depth + 1);
                }
            }
        }

        Visit(root, 0);
        return best?.Element;
    }

    private static int ScoreBuildCandidate(JsonElement element)
    {
        int sectionSignals = 0;
        int metadataSignals = 0;
        bool hasVariantContainer = false;
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (property.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
                || IsEmptyValue(property.Value))
            {
                continue;
            }

            string key = NormalizeKey(property.Name);
            if (IsKeyIn(key, VariantKeys))
            {
                if (property.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                {
                    sectionSignals++;
                    hasVariantContainer = true;
                }

                continue;
            }

            if (IsKeyIn(key, SkillSourceKeys)
                || IsKeyIn(key, GearSourceKeys)
                || IsKeyIn(key, PassiveSourceKeys)
                || IsKeyIn(key, LevelingSourceKeys)
                || IsKeyIn(key, ScoringExtraSectionKeys))
            {
                sectionSignals++;
                continue;
            }

            if (IsKeyIn(key, MetadataKeys))
            {
                metadataSignals++;
            }
        }

        if (sectionSignals == 0)
        {
            return 0;
        }

        if (sectionSignals < 2 && metadataSignals == 0)
        {
            return 0;
        }

        int score = (sectionSignals * 4) + metadataSignals;
        if (hasVariantContainer)
        {
            score += 12;
        }

        return score;
    }

    private static bool TryRenderWithImporter(string json, out string markdown, out string name)
    {
        markdown = "";
        name = "";
        if (BuildGuideImporter.ParseBuildJsonMarkdown(json) is not { } parsed
            || string.IsNullOrWhiteSpace(parsed.Markdown))
        {
            return false;
        }

        markdown = parsed.Markdown;
        name = parsed.Name;
        return true;
    }

    private static bool ImporterHasBuildSections(string markdown)
    {
        bool inBuildSection = false;
        foreach (string rawLine in markdown.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                string title = line[4..].Trim();
                inBuildSection = title is "Skill & Support Progression" or "Passives" or "Gear & Mod Priorities";
                continue;
            }

            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                inBuildSection = false;
                continue;
            }

            if (inBuildSection && line.Length > 0 && !string.Equals(line, "- Not specified", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static ExtractedBuild ExtractBuild(JsonElement node, string? fallbackTitle)
    {
        var build = new ExtractedBuild();
        if (node.ValueKind != JsonValueKind.Object)
        {
            build.Title = CleanInline(fallbackTitle ?? "");
            return build;
        }

        if (TryLookup(node, TitleKeys, out JsonElement titleValue))
        {
            build.Title = CleanInline(DisplayValue(titleValue));
        }

        if (build.Title.Length == 0)
        {
            build.Title = CleanInline(fallbackTitle ?? "");
        }

        if (TryLookup(node, ClassKeys, out JsonElement classValue))
        {
            build.ClassName = CleanInline(DisplayValue(classValue));
        }

        if (TryLookup(node, AscendancyKeys, out JsonElement ascendancyValue))
        {
            build.Ascendancy = CleanInline(DisplayValue(ascendancyValue));
        }

        if (TryLookup(node, AuthorKeys, out JsonElement authorValue))
        {
            build.Author = CleanInline(DisplayValue(authorValue));
        }

        if (TryLookup(node, LeagueKeys, out JsonElement leagueValue))
        {
            build.League = CleanInline(DisplayValue(leagueValue));
        }

        if (TryLookup(node, LevelKeys, out JsonElement levelValue))
        {
            build.Level = FormatLevel(levelValue);
        }

        if (TryLookup(node, OverviewKeys, out JsonElement overviewValue))
        {
            build.Overview = CleanMultiline(overviewValue);
        }

        CollectNotes(node, build.Notes);

        if (TryLookup(node, SkillSourceKeys, out JsonElement skillsValue))
        {
            RenderSkillValue(skillsValue, build.SkillLines, "", null);
        }

        if (TryLookup(node, PassiveSourceKeys, out JsonElement passivesValue))
        {
            RenderPassiveEntries(passivesValue, build.PassiveLines);
        }

        if (TryLookup(node, GearSourceKeys, out JsonElement gearValue))
        {
            RenderGearValue(gearValue, build.GearLines, null, null);
        }

        if (TryLookup(node, LevelingSourceKeys, out JsonElement levelingValue))
        {
            RenderLevelingValue(levelingValue, build.LevelingLines, 0);
        }

        CollectExtraSections(node, build.ExtraSections);
        return build;
    }

    private static string ChooseTitle(
        string? importerName,
        string? extractedTitle,
        string? htmlTitle,
        Uri pageUri)
    {
        string title = "";
        if (!IsGenericTitle(importerName ?? ""))
        {
            title = (importerName ?? "").Trim();
        }

        if (title.Length == 0 && !IsGenericTitle(extractedTitle ?? ""))
        {
            title = (extractedTitle ?? "").Trim();
        }

        if (title.Length == 0 && !IsGenericTitle(htmlTitle ?? ""))
        {
            title = (htmlTitle ?? "").Trim();
        }

        if (title.Length == 0)
        {
            title = TitleFromUrl(pageUri);
        }

        if (title.Length == 0 || IsGenericTitle(title))
        {
            title = "Path of Exile 2 Build";
        }

        return CleanInline(title);
    }

    private static bool IsGenericTitle(string title)
    {
        string normalized = CleanInline(title).ToLowerInvariant();
        if (normalized.Length == 0)
        {
            return true;
        }

        return normalized is "mobalytics"
            or "mobalytics.gg"
            or "path of exile 2"
            or "poe 2"
            or "poe2"
            or "path of exile 2 build"
            or "path of exile 2 build guide"
            or "imported build"
            or "mobalytics - path of exile 2"
            or "mobalytics | path of exile 2";
    }

    private static string TitleFromUrl(Uri pageUri)
    {
        string[] segments = pageUri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (int index = segments.Length - 1; index >= 0; index--)
        {
            string segment = Uri.UnescapeDataString(segments[index]);
            if (string.Equals(segment, "builds", StringComparison.OrdinalIgnoreCase)
                || string.Equals(segment, "build", StringComparison.OrdinalIgnoreCase)
                || string.Equals(segment, "profile", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string humanized = HumanizeIdentifier(segment);
            if (humanized.Length > 0)
            {
                return humanized;
            }
        }

        return "";
    }

    private static string ComposeImporterMarkdown(
        string title,
        string sourceUrl,
        string importerMarkdown,
        ExtractedBuild extracted)
    {
        var blocks = new List<string>
        {
            $"# {SanitizeHeading(title)}",
            $"Source: {sourceUrl}",
            ComposeImporterBody(importerMarkdown, extracted),
        };
        return string.Join("\n\n", blocks).Trim();
    }

    private static string ComposeImporterBody(string importerMarkdown, ExtractedBuild extracted)
    {
        var blocks = new List<string>();
        string body = importerMarkdown.Trim();
        string normalizedBody = NormalizeForMatch(body);

        if (extracted.Overview.Length > 0
            && !normalizedBody.Contains(NormalizeForMatch(extracted.Overview), StringComparison.OrdinalIgnoreCase))
        {
            blocks.Add("## Build Overview\n" + extracted.Overview);
        }

        blocks.Add(body);

        List<string> notes = UncoveredNoteLines(extracted.Notes, normalizedBody);
        if (notes.Count > 0)
        {
            blocks.Add("## Notes\n" + string.Join("\n", notes));
        }

        if (extracted.LevelingLines.Count > 0 && !BodyHasLevelingSection(body))
        {
            blocks.Add("## Leveling\n" + string.Join("\n", extracted.LevelingLines));
        }

        foreach ((string sectionTitle, List<string> lines) in extracted.ExtraSections)
        {
            if (lines.Count == 0)
            {
                continue;
            }

            string joined = string.Join("\n", lines);
            if (normalizedBody.Contains(NormalizeForMatch(joined), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            blocks.Add($"## {SanitizeHeading(sectionTitle)}\n{joined}");
        }

        return string.Join("\n\n", blocks).Trim();
    }

    private static bool BodyHasLevelingSection(string body)
    {
        return body.Contains("## Leveling", StringComparison.OrdinalIgnoreCase)
            || body.Contains("### Leveling", StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> UncoveredNoteLines(List<string> notes, string normalizedBody)
    {
        var result = new List<string>();
        foreach (string note in notes)
        {
            string clean = note.Trim();
            if (clean.Length == 0)
            {
                continue;
            }

            if (normalizedBody.Contains(NormalizeForMatch(clean), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            result.Add(clean.StartsWith("- ", StringComparison.Ordinal) ? clean : $"- {clean}");
        }

        return result;
    }

    private static string NormalizeForMatch(string text)
    {
        string normalized = text
            .Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace('\r', ' ')
            .Replace('\n', ' ');
        return WhitespaceRegex().Replace(normalized, " ").Trim();
    }

    private static string RenderStructuredMarkdown(string title, string sourceUrl, ExtractedBuild build)
    {
        var blocks = new List<string>
        {
            $"# {SanitizeHeading(title)}",
            $"Source: {sourceUrl}",
        };
        string body = RenderStructuredBody(build, "##");
        if (body.Length > 0)
        {
            blocks.Add(body);
        }

        return string.Join("\n\n", blocks).Trim();
    }

    private static string RenderStructuredBody(ExtractedBuild build, string headingPrefix)
    {
        var blocks = new List<string>();
        string metadata = RenderMetadataBlock(build);
        if (metadata.Length > 0)
        {
            blocks.Add(metadata);
        }

        if (build.Overview.Length > 0)
        {
            blocks.Add($"{headingPrefix} Build Overview\n{build.Overview}");
        }

        List<string> notes = RenderBulletLines(build.Notes);
        if (notes.Count > 0)
        {
            blocks.Add($"{headingPrefix} Notes\n" + string.Join("\n", notes));
        }

        if (build.SkillLines.Count > 0)
        {
            blocks.Add($"{headingPrefix} Skill & Support Progression\n" + string.Join("\n", build.SkillLines));
        }

        if (build.PassiveLines.Count > 0)
        {
            blocks.Add($"{headingPrefix} Passives\n" + string.Join("\n", build.PassiveLines));
        }

        if (build.GearLines.Count > 0)
        {
            blocks.Add($"{headingPrefix} Gear & Mod Priorities\n" + string.Join("\n", build.GearLines));
        }

        if (build.LevelingLines.Count > 0)
        {
            blocks.Add($"{headingPrefix} Leveling\n" + string.Join("\n", build.LevelingLines));
        }

        foreach ((string sectionTitle, List<string> lines) in build.ExtraSections)
        {
            if (lines.Count == 0)
            {
                continue;
            }

            blocks.Add($"{headingPrefix} {SanitizeHeading(sectionTitle)}\n" + string.Join("\n", lines));
        }

        return string.Join("\n\n", blocks).Trim();
    }

    private static string RenderMetadataBlock(ExtractedBuild build)
    {
        var lines = new List<string>();
        if (build.ClassName.Length > 0)
        {
            lines.Add($"- **Class:** {build.ClassName}");
        }

        if (build.Ascendancy.Length > 0)
        {
            lines.Add($"- **Ascendancy:** {build.Ascendancy}");
        }

        if (build.Author.Length > 0)
        {
            lines.Add($"- **Author:** {build.Author}");
        }

        if (build.League.Length > 0)
        {
            lines.Add($"- **League:** {build.League}");
        }

        if (build.Level.Length > 0)
        {
            lines.Add($"- **Level:** {build.Level}");
        }

        return string.Join("\n", lines);
    }

    private static List<string> RenderBulletLines(IEnumerable<string> lines)
    {
        var result = new List<string>();
        foreach (string line in lines)
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            result.Add(trimmed.StartsWith("- ", StringComparison.Ordinal) ? trimmed : $"- {trimmed}");
        }

        return result;
    }

    private static void RenderSkillValue(JsonElement value, List<string> lines, string indent, string? mappingKey)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return;
            case JsonValueKind.String:
            {
                string raw = value.GetString() ?? "";
                if (!string.IsNullOrWhiteSpace(mappingKey))
                {
                    string skillName = HumanizeIdentifier(mappingKey);
                    string supports = CleanInline(raw);
                    string line = $"{indent}- **{skillName}**";
                    if (supports.Length > 0)
                    {
                        line += $": {supports}";
                    }

                    lines.Add(line);
                    return;
                }

                string name = HumanizeIdentifier(raw);
                if (name.Length > 0)
                {
                    lines.Add($"{indent}- **{name}**");
                }

                return;
            }

            case JsonValueKind.Array:
            {
                if (!string.IsNullOrWhiteSpace(mappingKey))
                {
                    bool hasComplexItem = false;
                    foreach (JsonElement item in value.EnumerateArray())
                    {
                        if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                        {
                            hasComplexItem = true;
                            break;
                        }
                    }

                    if (hasComplexItem)
                    {
                        lines.Add($"{indent}- **{HumanizeIdentifier(mappingKey)}**");
                        foreach (JsonElement item in value.EnumerateArray())
                        {
                            RenderSkillValue(item, lines, indent + "  ", null);
                        }

                        return;
                    }

                    string supports = FormatSupports(value);
                    string mappedLine = $"{indent}- **{HumanizeIdentifier(mappingKey)}**";
                    if (supports.Length > 0)
                    {
                        mappedLine += $": {supports}";
                    }

                    lines.Add(mappedLine);
                    return;
                }

                foreach (JsonElement item in value.EnumerateArray())
                {
                    RenderSkillValue(item, lines, indent, null);
                }

                return;
            }

            case JsonValueKind.Object:
            {
                if (TryLookup(value, SkillChildKeys, out JsonElement child)
                    && child.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                {
                    string groupName = "";
                    if (TryLookup(value, SkillGroupTitleKeys, out JsonElement groupTitle))
                    {
                        groupName = CleanInline(DisplayValue(groupTitle));
                    }

                    if (groupName.Length > 0)
                    {
                        lines.Add($"{indent}- **{groupName}**");
                        RenderSkillValue(child, lines, indent + "  ", null);
                    }
                    else
                    {
                        RenderSkillValue(child, lines, indent, null);
                    }

                    return;
                }

                (string Name, string Supports, string Level, string Notes) parts = ExtractSkillParts(value);
                bool hasParts = parts.Name.Length > 0
                    || parts.Supports.Length > 0
                    || parts.Level.Length > 0
                    || parts.Notes.Length > 0;
                if (hasParts)
                {
                    string name = parts.Name.Length > 0
                        ? parts.Name
                        : (!string.IsNullOrWhiteSpace(mappingKey) ? HumanizeIdentifier(mappingKey) : "Skill");
                    lines.Add(SkillLine(name, parts.Level, parts.Supports, parts.Notes, indent));
                    return;
                }

                if (!string.IsNullOrWhiteSpace(mappingKey))
                {
                    string supports = FormatSupports(value);
                    string mappedLine = $"{indent}- **{HumanizeIdentifier(mappingKey)}**";
                    if (supports.Length > 0)
                    {
                        mappedLine += $": {supports}";
                    }

                    lines.Add(mappedLine);
                    return;
                }

                foreach (JsonProperty property in value.EnumerateObject())
                {
                    RenderSkillValue(property.Value, lines, indent, property.Name);
                }

                return;
            }

            default:
                return;
        }
    }

    private static (string Name, string Supports, string Level, string Notes) ExtractSkillParts(JsonElement obj)
    {
        string name = DisplayName(obj);
        string supports = ExtractSupports(obj);
        string level = FormatLevel(LookupOrNull(obj, LevelKeys));
        string notes = ExtractSkillNotes(obj);
        return (name, supports, level, notes);
    }

    private static string ExtractSupports(JsonElement obj)
    {
        if (TryLookup(obj, SupportKeys, out JsonElement supports))
        {
            return FormatSupports(supports);
        }

        return "";
    }

    private static string ExtractSkillNotes(JsonElement obj)
    {
        string notes = TryLookup(obj, SkillNoteKeys, out JsonElement note) ? DisplayValue(note) : "";
        if (TryLookup(obj, LinksKeys, out JsonElement links) && links.ValueKind == JsonValueKind.Number)
        {
            string linkNote = links.GetRawText() + "-link";
            notes = notes.Length > 0 ? $"{linkNote}, {notes}" : linkNote;
        }

        return notes;
    }

    private static string FormatSupports(JsonElement? value)
    {
        if (value is null)
        {
            return "";
        }

        JsonElement element = value.Value;
        switch (element.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
            case JsonValueKind.True:
            case JsonValueKind.False:
            case JsonValueKind.Number:
                return "";
            case JsonValueKind.String:
                return CleanInline(element.GetString() ?? "");
            case JsonValueKind.Object:
            {
                if (HasAnyKey(element, SupportNameKeys))
                {
                    string name = DisplayName(element);
                    if (name.Length > 0)
                    {
                        return name;
                    }
                }

                var parts = new List<string>();
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    string label = HumanizeIdentifier(property.Name);
                    if (property.Value.ValueKind == JsonValueKind.True)
                    {
                        parts.Add(label);
                    }
                    else if (property.Value.ValueKind == JsonValueKind.False)
                    {
                        continue;
                    }
                    else
                    {
                        string display = DisplayValue(property.Value);
                        parts.Add(display.Length > 0 ? $"{label}: {display}" : label);
                    }
                }

                return string.Join(", ", parts);
            }

            case JsonValueKind.Array:
            {
                var parts = new List<string>();
                foreach (JsonElement item in element.EnumerateArray())
                {
                    string display;
                    if (item.ValueKind == JsonValueKind.Object)
                    {
                        display = DisplayName(item);
                        if (display.Length == 0)
                        {
                            display = DisplayValue(item);
                        }
                    }
                    else if (item.ValueKind == JsonValueKind.String)
                    {
                        display = HumanizeIdentifier(item.GetString() ?? "");
                    }
                    else
                    {
                        display = DisplayValue(item);
                    }

                    if (display.Length > 0)
                    {
                        parts.Add(display);
                    }
                }

                return string.Join(", ", parts);
            }

            default:
                return DisplayValue(element);
        }
    }

    private static string SkillLine(string name, string level, string supports, string notes, string indent)
    {
        var builder = new StringBuilder();
        builder.Append(indent).Append("- **").Append(SanitizeBold(name)).Append("**");
        if (level.Length > 0)
        {
            builder.Append(" (").Append(level).Append(')');
        }

        if (supports.Length > 0)
        {
            builder.Append(": ").Append(supports);
        }

        if (notes.Length > 0)
        {
            builder.Append(" - ").Append(notes);
        }

        return builder.ToString();
    }

    private static void RenderGearValue(JsonElement value, List<string> lines, string? slotHint, int? slotPosition)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return;
            case JsonValueKind.String:
            {
                string text = CleanInline(value.GetString() ?? "");
                if (text.Length == 0)
                {
                    return;
                }

                string prefix = "";
                if (!string.IsNullOrEmpty(slotHint))
                {
                    string slotLabel = HumanizeIdentifier(slotHint);
                    if (slotPosition is int position)
                    {
                        slotLabel += " " + position.ToString(CultureInfo.InvariantCulture);
                    }

                    prefix = $"**{slotLabel}:** ";
                }

                lines.Add($"- {prefix}{text}");
                return;
            }

            case JsonValueKind.Array:
            {
                int count = value.GetArrayLength();
                int index = 0;
                foreach (JsonElement item in value.EnumerateArray())
                {
                    index++;
                    RenderGearValue(item, lines, slotHint, count > 1 ? index : slotPosition);
                }

                return;
            }

            case JsonValueKind.Object:
            {
                if (TryLookup(value, GearNestedKeys, out JsonElement nested)
                    && nested.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                {
                    RenderGearValue(nested, lines, slotHint, slotPosition);
                    return;
                }

                if (!HasAnyKey(value, GearItemKeys))
                {
                    foreach (JsonProperty property in value.EnumerateObject())
                    {
                        RenderGearValue(property.Value, lines, property.Name, null);
                    }

                    return;
                }

                string slotLabel = "";
                if (TryLookup(value, GearSlotKeys, out JsonElement slot))
                {
                    slotLabel = CleanInline(DisplayValue(slot));
                }

                if (slotLabel.Length == 0)
                {
                    slotLabel = slotHint ?? "";
                }

                if (slotPosition is int position && !string.IsNullOrEmpty(slotHint))
                {
                    slotLabel = $"{HumanizeIdentifier(slotHint)} {position.ToString(CultureInfo.InvariantCulture)}";
                }
                else if (slotLabel.Length > 0)
                {
                    slotLabel = HumanizeIdentifier(slotLabel);
                }

                string nameText = ExtractGearName(value);
                if (nameText.Length == 0 && TryLookup(value, GearItemWrapperKeys, out JsonElement wrapped)
                    && wrapped.ValueKind == JsonValueKind.Object)
                {
                    RenderGearValue(
                        wrapped,
                        lines,
                        slotLabel.Length > 0 ? slotLabel : slotHint,
                        slotPosition);
                    return;
                }

                string rarity = TryLookup(value, GearRarityKeys, out JsonElement rarityValue)
                    ? CleanInline(DisplayValue(rarityValue))
                    : "";
                string levelText = FormatLevel(LookupOrNull(value, LevelKeys));

                var builder = new StringBuilder("- ");
                if (slotLabel.Length > 0)
                {
                    builder.Append("**").Append(SanitizeBold(slotLabel)).Append(":** ");
                }

                builder.Append(nameText.Length > 0 ? nameText : "Item");
                if (rarity.Length > 0)
                {
                    builder.Append(" [").Append(rarity).Append(']');
                }

                if (levelText.Length > 0)
                {
                    builder.Append(" (").Append(levelText).Append(')');
                }

                lines.Add(builder.ToString());
                if (TryLookup(value, GearDetailKeys, out JsonElement details))
                {
                    RenderGearDetails(details, lines, "  ");
                }

                return;
            }

            default:
            {
                string scalar = DisplayValue(value);
                if (scalar.Length > 0)
                {
                    lines.Add($"- {scalar}");
                }

                return;
            }
        }
    }

    private static string ExtractGearName(JsonElement obj)
    {
        if (TryLookup(obj, GearNameKeys, out JsonElement found))
        {
            if (found.ValueKind == JsonValueKind.String)
            {
                return CleanInline(found.GetString() ?? "");
            }

            return DisplayValue(found);
        }

        if (TryLookup(obj, IdentifierKeys, out JsonElement identifier))
        {
            return HumanizeIdentifier(DisplayValue(identifier));
        }

        return "";
    }

    private static void RenderGearDetails(JsonElement value, List<string> lines, string indent)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return;
            case JsonValueKind.String:
            {
                string cleaned = StripGameMarkup(value.GetString() ?? "")
                    .Replace("\r\n", "\n", StringComparison.Ordinal)
                    .Replace('\r', '\n');
                foreach (string rawLine in cleaned.Split('\n'))
                {
                    string text = CleanInline(rawLine);
                    if (text.Length > 0)
                    {
                        lines.Add($"{indent}- {text}");
                    }
                }

                return;
            }

            case JsonValueKind.Array:
                foreach (JsonElement item in value.EnumerateArray())
                {
                    RenderGearDetails(item, lines, indent);
                }

                return;
            case JsonValueKind.Object:
            {
                foreach (JsonProperty property in value.EnumerateObject())
                {
                    string label = HumanizeIdentifier(property.Name);
                    if (property.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                    {
                        var subLines = new List<string>();
                        RenderGearDetails(property.Value, subLines, indent + "  ");
                        if (subLines.Count > 0)
                        {
                            lines.Add($"{indent}- **{label}:**");
                            lines.AddRange(subLines);
                        }
                    }
                    else
                    {
                        string text = DisplayValue(property.Value);
                        lines.Add(text.Length > 0 ? $"{indent}- **{label}:** {text}" : $"{indent}- **{label}**");
                    }
                }

                return;
            }

            default:
            {
                string scalar = DisplayValue(value);
                if (scalar.Length > 0)
                {
                    lines.Add($"{indent}- {scalar}");
                }

                return;
            }
        }
    }

    private static void RenderPassiveEntries(JsonElement value, List<string> lines)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            RenderPassiveValue(value, lines, null);
            return;
        }

        bool foundGroup = false;
        foreach (string groupKey in PassiveGroupKeys)
        {
            if (!TrySingleKey(value, groupKey, out JsonElement groupValue))
            {
                continue;
            }

            foundGroup = true;
            lines.Add($"- **{HumanizeIdentifier(groupKey)}:**");
            RenderPassiveGroupBody(groupValue, lines);
        }

        if (!foundGroup)
        {
            RenderPassiveObject(value, lines, null);
        }
    }

    private static void RenderPassiveGroupBody(JsonElement groupValue, List<string> lines)
    {
        if (groupValue.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in groupValue.EnumerateArray())
            {
                RenderPassiveValue(item, lines, null);
            }
        }
        else if (groupValue.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in groupValue.EnumerateObject())
            {
                RenderPassiveValue(property.Value, lines, property.Name);
            }
        }
        else
        {
            string scalar = DisplayValue(groupValue);
            if (scalar.Length > 0)
            {
                lines.Add($"- {scalar}");
            }
        }
    }

    private static void RenderPassiveValue(JsonElement value, List<string> lines, string? hint)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return;
            case JsonValueKind.True:
            case JsonValueKind.False:
            {
                if (value.ValueKind == JsonValueKind.True && !string.IsNullOrWhiteSpace(hint))
                {
                    lines.Add($"- **{SanitizeBold(HumanizeIdentifier(hint))}**");
                }

                return;
            }

            case JsonValueKind.String:
            {
                string raw = value.GetString() ?? "";
                if (!string.IsNullOrWhiteSpace(hint))
                {
                    string hintName = SanitizeBold(HumanizeIdentifier(hint));
                    string text = CleanInline(raw);
                    if (hintName.Length > 0)
                    {
                        lines.Add(text.Length > 0 ? $"- **{hintName}** - {text}" : $"- **{hintName}**");
                    }

                    return;
                }

                string name = HumanizeIdentifier(raw);
                if (name.Length > 0)
                {
                    lines.Add($"- **{SanitizeBold(name)}**");
                }

                return;
            }

            case JsonValueKind.Number:
            {
                if (!string.IsNullOrWhiteSpace(hint))
                {
                    lines.Add($"- **{SanitizeBold(HumanizeIdentifier(hint))}:** {DisplayValue(value)}");
                }
                else
                {
                    string scalar = DisplayValue(value);
                    if (scalar.Length > 0)
                    {
                        lines.Add($"- {scalar}");
                    }
                }

                return;
            }

            case JsonValueKind.Array:
                foreach (JsonElement item in value.EnumerateArray())
                {
                    RenderPassiveValue(item, lines, hint);
                }

                return;
            case JsonValueKind.Object:
                RenderPassiveObject(value, lines, hint);
                return;
            default:
                return;
        }
    }

    private static void RenderPassiveObject(JsonElement value, List<string> lines, string? hint)
    {
        if (TryLookup(value, PassiveGroupKeys, out JsonElement group))
        {
            string groupName = "";
            if (TryLookup(value, PassiveGroupTitleKeys, out JsonElement groupTitle))
            {
                groupName = CleanInline(DisplayValue(groupTitle));
            }

            if (groupName.Length == 0 && !string.IsNullOrWhiteSpace(hint))
            {
                groupName = HumanizeIdentifier(hint);
            }

            if (groupName.Length > 0)
            {
                lines.Add($"- **{SanitizeBold(groupName)}:**");
            }

            RenderPassiveGroupBody(group, lines);
            return;
        }

        string name = DisplayName(value);
        if (name.Length == 0 && !string.IsNullOrWhiteSpace(hint))
        {
            name = HumanizeIdentifier(hint);
        }

        if (name.Length == 0)
        {
            foreach (JsonProperty property in value.EnumerateObject())
            {
                if (property.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                {
                    lines.Add($"- **{SanitizeBold(HumanizeIdentifier(property.Name))}:**");
                    RenderPassiveValue(property.Value, lines, null);
                }
                else
                {
                    RenderPassiveValue(property.Value, lines, property.Name);
                }
            }

            return;
        }

        string notes = TryLookup(value, PassiveNoteKeys, out JsonElement noteElement)
            ? DisplayValue(noteElement)
            : "";
        string levelText = FormatLevel(LookupOrNull(value, LevelKeys));
        string weaponSet = "";
        if (TryLookup(value, WeaponSetKeys, out JsonElement weaponElement)
            && weaponElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            weaponSet = DisplayValue(weaponElement);
        }

        var suffixes = new List<string>();
        if (levelText.Length > 0)
        {
            suffixes.Add(levelText);
        }

        if (weaponSet.Length > 0)
        {
            suffixes.Add($"weapon set {weaponSet}");
        }

        var builder = new StringBuilder("- **").Append(SanitizeBold(name)).Append("**");
        if (suffixes.Count > 0)
        {
            builder.Append(" (").Append(string.Join(", ", suffixes)).Append(')');
        }

        if (notes.Length > 0)
        {
            builder.Append(" - ").Append(notes);
        }

        lines.Add(builder.ToString());
    }

    private static void RenderLevelingValue(JsonElement value, List<string> lines, int depth)
    {
        if (depth > 8)
        {
            return;
        }

        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return;
            case JsonValueKind.String:
                AddTextBullets(value.GetString(), lines);
                return;
            case JsonValueKind.Number:
            case JsonValueKind.True:
            case JsonValueKind.False:
            {
                string scalar = DisplayValue(value);
                if (scalar.Length > 0)
                {
                    lines.Add($"- {scalar}");
                }

                return;
            }

            case JsonValueKind.Array:
                foreach (JsonElement item in value.EnumerateArray())
                {
                    RenderLevelingValue(item, lines, depth + 1);
                }

                return;
            case JsonValueKind.Object:
                RenderLevelingObject(value, lines, depth);
                return;
            default:
                return;
        }
    }

    private static void RenderLevelingObject(JsonElement value, List<string> lines, int depth)
    {
        if (!HasLevelingObjectKeys(value))
        {
            foreach (JsonProperty property in value.EnumerateObject())
            {
                string title = FormatStageKey(property.Name);
                var body = new List<string>();
                RenderLevelingValue(property.Value, body, depth + 1);
                if (title.Length > 0)
                {
                    lines.Add($"### {SanitizeHeading(title)}");
                }

                lines.AddRange(body);
            }

            return;
        }

        string stageTitle = ExtractStageTitle(value);
        var content = new List<string>();

        foreach (string textKey in LevelingTextKeys)
        {
            if (TrySingleKey(value, textKey, out JsonElement textValue))
            {
                AddTextLines(textValue, content);
            }
        }

        if (TryLookup(value, SkillSourceKeys, out JsonElement skills))
        {
            content.Add("- **Skills:**");
            RenderSkillValue(skills, content, "  ", null);
        }

        if (TryLookup(value, PassiveSourceKeys, out JsonElement passives))
        {
            content.Add("- **Passives:**");
            RenderPassiveEntries(passives, content);
        }

        if (TryLookup(value, GearSourceKeys, out JsonElement gear))
        {
            content.Add("- **Gear:**");
            RenderGearValue(gear, content, null, null);
        }

        if (content.Count == 0)
        {
            foreach (JsonProperty property in value.EnumerateObject())
            {
                string key = NormalizeKey(property.Name);
                if (IsKeyIn(key, StageTitleKeys) || string.Equals(key, "level", StringComparison.Ordinal))
                {
                    continue;
                }

                var sub = new List<string>();
                RenderLevelingValue(property.Value, sub, depth + 1);
                if (sub.Count == 0)
                {
                    continue;
                }

                string label = FormatStageKey(property.Name);
                if (label.Length > 0)
                {
                    content.Add($"- **{SanitizeBold(label)}:**");
                }

                content.AddRange(sub);
            }
        }

        if (stageTitle.Length > 0)
        {
            lines.Add($"### {SanitizeHeading(stageTitle)}");
        }

        lines.AddRange(content);
    }

    private static bool HasLevelingObjectKeys(JsonElement value)
    {
        return HasAnyKey(value, LevelingTextKeys)
            || HasAnyKey(value, StageTitleKeys)
            || TrySingleKey(value, "level", out _)
            || HasAnyKey(value, SkillSourceKeys)
            || HasAnyKey(value, PassiveSourceKeys)
            || HasAnyKey(value, GearSourceKeys);
    }

    private static string ExtractStageTitle(JsonElement value)
    {
        if (TrySingleKey(value, "act", out JsonElement act))
        {
            string actText = CleanInline(DisplayValue(act));
            if (actText.Length > 0)
            {
                return actText.StartsWith("act", StringComparison.OrdinalIgnoreCase)
                    ? actText
                    : $"Act {actText}";
            }
        }

        foreach (string key in StageTitleKeys)
        {
            if (TrySingleKey(value, key, out JsonElement found))
            {
                string text = CleanInline(DisplayValue(found));
                if (text.Length > 0)
                {
                    return text;
                }
            }
        }

        if (TrySingleKey(value, "level", out JsonElement level))
        {
            string formatted = FormatLevel(level);
            if (formatted.Length > 0)
            {
                return formatted;
            }
        }

        return "";
    }

    private static string FormatStageKey(string rawKey)
    {
        string key = rawKey.Trim();
        Match act = ActKeyRegex().Match(key);
        if (act.Success)
        {
            return $"Act {act.Groups[1].Value}";
        }

        return HumanizeIdentifier(key);
    }

    private static void AddTextBullets(string? text, List<string> lines)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        string normalized = text
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        foreach (string rawLine in normalized.Split('\n'))
        {
            string clean = CleanInline(rawLine);
            if (clean.Length > 0)
            {
                lines.Add($"- {clean}");
            }
        }
    }

    private static void AddTextLines(JsonElement value, List<string> lines)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return;
            case JsonValueKind.String:
                AddTextBullets(value.GetString(), lines);
                return;
            case JsonValueKind.Array:
                foreach (JsonElement item in value.EnumerateArray())
                {
                    AddTextLines(item, lines);
                }

                return;
            case JsonValueKind.Object:
            {
                if (TryLookup(value, LevelingTextKeys, out JsonElement nested))
                {
                    AddTextLines(nested, lines);
                    return;
                }

                string scalar = DisplayValue(value);
                if (scalar.Length > 0)
                {
                    AddTextBullets(scalar, lines);
                }

                return;
            }

            default:
            {
                string scalar = DisplayValue(value);
                if (scalar.Length > 0)
                {
                    lines.Add($"- {scalar}");
                }

                return;
            }
        }
    }

    private static void CollectNotes(JsonElement node, List<string> notes)
    {
        foreach (string key in NotesKeys)
        {
            if (TrySingleKey(node, key, out JsonElement value))
            {
                CollectNoteValue(value, notes, null);
            }
        }
    }

    private static void CollectNoteValue(JsonElement value, List<string> notes, string? label)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return;
            case JsonValueKind.String:
            {
                string raw = (value.GetString() ?? "")
                    .Replace("\r\n", "\n", StringComparison.Ordinal)
                    .Replace('\r', '\n');
                if (!string.IsNullOrWhiteSpace(label))
                {
                    string clean = CleanInline(raw);
                    if (clean.Length > 0)
                    {
                        notes.Add($"**{SanitizeBold(label)}:** {clean}");
                    }

                    return;
                }

                foreach (string rawLine in raw.Split('\n'))
                {
                    string clean = CleanInline(rawLine);
                    if (clean.Length > 0)
                    {
                        notes.Add(clean);
                    }
                }

                return;
            }

            case JsonValueKind.Array:
                foreach (JsonElement item in value.EnumerateArray())
                {
                    CollectNoteValue(item, notes, label);
                }

                return;
            case JsonValueKind.Object:
            {
                if (TryLookup(value, NoteObjectTextKeys, out JsonElement textValue)
                    && textValue.ValueKind == JsonValueKind.String)
                {
                    string titleText = "";
                    if (TryLookup(value, NoteObjectTitleKeys, out JsonElement titleValue))
                    {
                        titleText = CleanInline(DisplayValue(titleValue));
                    }

                    string text = CleanInline(textValue.GetString() ?? "");
                    if (text.Length > 0)
                    {
                        notes.Add(
                            titleText.Length > 0 ? $"**{SanitizeBold(titleText)}:** {text}" : text);
                        return;
                    }
                }

                foreach (JsonProperty property in value.EnumerateObject())
                {
                    CollectNoteValue(property.Value, notes, property.Name);
                }

                return;
            }

            default:
            {
                string scalar = DisplayValue(value);
                if (scalar.Length > 0)
                {
                    notes.Add(string.IsNullOrWhiteSpace(label) ? scalar : $"**{SanitizeBold(label)}:** {scalar}");
                }

                return;
            }
        }
    }

    private static void CollectExtraSections(
        JsonElement node,
        List<(string Title, List<string> Lines)> sections)
    {
        foreach (string key in ExtraSectionKeys)
        {
            if (TrySingleKey(node, key, out JsonElement value))
            {
                CollectExtraSectionValue(value, sections);
            }
        }
    }

    private static void CollectExtraSectionValue(
        JsonElement value,
        List<(string Title, List<string> Lines)> sections)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (JsonElement item in value.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object)
                    {
                        AddExtraSectionObject(item, sections);
                    }
                }

                return;
            case JsonValueKind.Object:
                if (HasAnyKey(value, SectionContentKeys) && HasAnyKey(value, SectionTitleKeys))
                {
                    AddExtraSectionObject(value, sections);
                    return;
                }

                foreach (JsonProperty property in value.EnumerateObject())
                {
                    string title = HumanizeIdentifier(property.Name);
                    if (title.Length == 0 || IsJunkSectionTitle(title))
                    {
                        continue;
                    }

                    List<string> lines = ConvertContentToLines(property.Value);
                    if (lines.Count > 0)
                    {
                        sections.Add((title, lines));
                    }
                }

                return;
            default:
                return;
        }
    }

    private static void AddExtraSectionObject(
        JsonElement item,
        List<(string Title, List<string> Lines)> sections)
    {
        string title = "";
        if (TryLookup(item, SectionTitleKeys, out JsonElement titleValue))
        {
            title = CleanInline(DisplayValue(titleValue));
        }

        if (title.Length == 0 || IsJunkSectionTitle(title))
        {
            return;
        }

        if (!TryLookup(item, SectionContentKeys, out JsonElement contentValue))
        {
            return;
        }

        List<string> lines = ConvertContentToLines(contentValue);
        if (lines.Count > 0)
        {
            sections.Add((title, lines));
        }
    }

    private static bool IsJunkSectionTitle(string title)
    {
        string lower = title.Trim().ToLowerInvariant();
        return lower is "related builds" or "comments" or "advertisement" or "popular builds" or "more builds";
    }

    private static List<string> ConvertContentToLines(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return [];
            case JsonValueKind.String:
                return ConvertContentToLines(value.GetString() ?? "");
            case JsonValueKind.Array:
            {
                var lines = new List<string>();
                foreach (JsonElement item in value.EnumerateArray())
                {
                    lines.AddRange(ConvertContentToLines(item));
                }

                return lines;
            }

            case JsonValueKind.Object:
            {
                if (TryLookup(value, SectionContentKeys, out JsonElement inner))
                {
                    return ConvertContentToLines(inner);
                }

                string scalar = DisplayValue(value);
                return scalar.Length > 0 ? [$"- {scalar}"] : [];
            }

            default:
            {
                string scalar = DisplayValue(value);
                return scalar.Length > 0 ? [$"- {scalar}"] : [];
            }
        }
    }

    private static List<string> ConvertContentToLines(string content)
    {
        string normalized = EnsureNoEmDash(content)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        if (normalized.Trim().Length == 0)
        {
            return [];
        }

        if (HtmlTagRegex().IsMatch(normalized))
        {
            return ExtractHtmlBlocks(normalized);
        }

        var lines = new List<string>();
        foreach (string raw in normalized.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            lines.Add(line);
        }

        return lines;
    }

    private static string CleanMultiline(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            return CleanInline(DisplayValue(value));
        }

        string raw = (value.GetString() ?? "")
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        var lines = new List<string>();
        foreach (string rawLine in raw.Split('\n'))
        {
            string clean = CleanInline(rawLine);
            if (clean.Length > 0)
            {
                lines.Add(clean);
            }
        }

        return string.Join("\n\n", lines);
    }

    private static bool TryExtractFromHtml(
        string html,
        Uri pageUri,
        string sourceUrl,
        out MobalyticsFetchResult result)
    {
        result = default!;
        HtmlMetadata meta = ParseHtmlMetadata(html);
        string fallbackTitle = meta.BestTitle;

        foreach (Match match in ScriptTagRegex().Matches(html))
        {
            string attrs = match.Groups["attrs"].Value;
            string body = match.Groups["body"].Value.Trim();
            if (body.Length == 0 || (body[0] != '{' && body[0] != '['))
            {
                continue;
            }

            if (!LooksLikeJsonStateScript(attrs))
            {
                continue;
            }

            if (TryExtractFromJsonText(body, pageUri, sourceUrl, fallbackTitle, out result))
            {
                return true;
            }
        }

        foreach (string variable in InlineStateVariables)
        {
            if (TryExtractInlineState(html, variable, pageUri, sourceUrl, fallbackTitle, out result))
            {
                return true;
            }
        }

        if (TryExtractStaticHtml(html, meta, pageUri, sourceUrl, out result))
        {
            return true;
        }

        result = default!;
        return false;
    }

    private static bool LooksLikeJsonStateScript(string attrs)
    {
        string lower = attrs.ToLowerInvariant();
        if (lower.Contains("__next_data__", StringComparison.Ordinal))
        {
            return true;
        }

        if (lower.Contains("ld+json", StringComparison.Ordinal))
        {
            return false;
        }

        if (lower.Contains("application/json", StringComparison.Ordinal))
        {
            return true;
        }

        return lower.Contains("__apollo_state__", StringComparison.Ordinal)
            || lower.Contains("__initial_state__", StringComparison.Ordinal)
            || lower.Contains("__preloaded_state__", StringComparison.Ordinal)
            || lower.Contains("__build_state__", StringComparison.Ordinal)
            || lower.Contains("__data__", StringComparison.Ordinal)
            || lower.Contains("state-script", StringComparison.Ordinal);
    }

    private static bool TryExtractInlineState(
        string html,
        string variable,
        Uri pageUri,
        string sourceUrl,
        string? fallbackTitle,
        out MobalyticsFetchResult result)
    {
        result = default!;
        int searchFrom = 0;
        while (searchFrom < html.Length)
        {
            int index = html.IndexOf(variable, searchFrom, StringComparison.Ordinal);
            if (index < 0)
            {
                return false;
            }

            searchFrom = index + variable.Length;
            int cursor = searchFrom;
            while (cursor < html.Length && char.IsWhiteSpace(html[cursor]))
            {
                cursor++;
            }

            if (cursor >= html.Length || html[cursor] != '=')
            {
                continue;
            }

            cursor++;
            while (cursor < html.Length && char.IsWhiteSpace(html[cursor]))
            {
                cursor++;
            }

            if (cursor >= html.Length || (html[cursor] != '{' && html[cursor] != '['))
            {
                continue;
            }

            string? json = ExtractBalancedJson(html, cursor);
            if (json is not null
                && TryExtractFromJsonText(json, pageUri, sourceUrl, fallbackTitle, out result))
            {
                return true;
            }
        }

        return false;
    }

    private static string? ExtractBalancedJson(string text, int start)
    {
        char open = text[start];
        char close = open == '{' ? '}' : ']';
        int depth = 0;
        bool inString = false;
        bool escaped = false;
        for (int index = start; index < text.Length; index++)
        {
            char current = text[index];
            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                    continue;
                }

                if (current == '\\')
                {
                    escaped = true;
                    continue;
                }

                if (current == '"')
                {
                    inString = false;
                }

                continue;
            }

            if (current == '"')
            {
                inString = true;
                continue;
            }

            if (current == open)
            {
                depth++;
            }
            else if (current == close)
            {
                depth--;
                if (depth == 0)
                {
                    return text[start..(index + 1)];
                }
            }
        }

        return null;
    }

    private static HtmlMetadata ParseHtmlMetadata(string html)
    {
        var meta = new HtmlMetadata();
        Match titleMatch = TitleTagRegex().Match(html);
        if (titleMatch.Success)
        {
            meta.Title = CleanPageTitle(titleMatch.Groups["text"].Value);
        }

        foreach (Match tagMatch in MetaTagRegex().Matches(html))
        {
            Dictionary<string, string> attributes = ParseAttributes(tagMatch.Value);
            if (!attributes.TryGetValue("content", out string? content) || string.IsNullOrWhiteSpace(content))
            {
                continue;
            }

            if (attributes.TryGetValue("name", out string? name))
            {
                string lowerName = name.Trim().ToLowerInvariant();
                if (lowerName == "description" && meta.Description.Length == 0)
                {
                    meta.Description = CleanInline(content);
                }
                else if (lowerName == "twitter:title" && meta.TwitterTitle.Length == 0)
                {
                    meta.TwitterTitle = CleanPageTitle(content);
                }
                else if (lowerName == "twitter:description" && meta.TwitterDescription.Length == 0)
                {
                    meta.TwitterDescription = CleanInline(content);
                }
            }

            if (attributes.TryGetValue("property", out string? property))
            {
                string lowerProperty = property.Trim().ToLowerInvariant();
                if (lowerProperty == "og:title" && meta.OgTitle.Length == 0)
                {
                    meta.OgTitle = CleanPageTitle(content);
                }
                else if (lowerProperty == "og:description" && meta.OgDescription.Length == 0)
                {
                    meta.OgDescription = CleanInline(content);
                }
                else if (lowerProperty == "twitter:title" && meta.TwitterTitle.Length == 0)
                {
                    meta.TwitterTitle = CleanPageTitle(content);
                }
                else if (lowerProperty == "twitter:description" && meta.TwitterDescription.Length == 0)
                {
                    meta.TwitterDescription = CleanInline(content);
                }
            }
        }

        foreach (Match scriptMatch in ScriptTagRegex().Matches(html))
        {
            string attrs = scriptMatch.Groups["attrs"].Value;
            if (!attrs.Contains("ld+json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string body = scriptMatch.Groups["body"].Value.Trim();
            if (body.Length == 0)
            {
                continue;
            }

            ParseJsonLd(body, meta);
        }

        return meta;
    }

    private static Dictionary<string, string> ParseAttributes(string tag)
    {
        var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in AttributeRegex().Matches(tag))
        {
            string name = match.Groups["name"].Value;
            string value;
            if (match.Groups["dq"].Success)
            {
                value = match.Groups["dq"].Value;
            }
            else if (match.Groups["sq"].Success)
            {
                value = match.Groups["sq"].Value;
            }
            else
            {
                value = match.Groups["bare"].Value;
            }

            if (name.Length > 0 && !attributes.ContainsKey(name))
            {
                attributes[name] = WebUtility.HtmlDecode(value) ?? "";
            }
        }

        return attributes;
    }

    private static void ParseJsonLd(string body, HtmlMetadata meta)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body, JsonOptions);
        }
        catch (JsonException)
        {
            return;
        }

        using (document)
        {
            VisitJsonLd(document.RootElement, meta);
        }
    }

    private static void VisitJsonLd(JsonElement element, HtmlMetadata meta)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
            {
                VisitJsonLd(item, meta);
            }

            return;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (meta.JsonLdTitle.Length == 0)
        {
            if (TrySingleKey(element, "headline", out JsonElement headline))
            {
                meta.JsonLdTitle = CleanPageTitle(DisplayValue(headline));
            }
            else if (TrySingleKey(element, "name", out JsonElement name))
            {
                meta.JsonLdTitle = CleanPageTitle(DisplayValue(name));
            }
        }

        if (meta.JsonLdDescription.Length == 0 && TrySingleKey(element, "description", out JsonElement description))
        {
            meta.JsonLdDescription = CleanInline(DisplayValue(description));
        }

        if (meta.JsonLdAuthor.Length == 0 && TrySingleKey(element, "author", out JsonElement author))
        {
            meta.JsonLdAuthor = CleanInline(DisplayValue(author));
        }

        if (meta.JsonLdArticleBody.Length == 0)
        {
            foreach (string key in JsonLdArticleBodyKeys)
            {
                if (TrySingleKey(element, key, out JsonElement body) && body.ValueKind == JsonValueKind.String)
                {
                    string text = EnsureNoEmDash(body.GetString() ?? "").Trim();
                    if (text.Length > 0)
                    {
                        meta.JsonLdArticleBody = text;
                        break;
                    }
                }
            }
        }

        if (TrySingleKey(element, "graph", out JsonElement graph))
        {
            VisitJsonLd(graph, meta);
        }
    }

    private static bool TryExtractStaticHtml(
        string html,
        HtmlMetadata meta,
        Uri pageUri,
        string sourceUrl,
        out MobalyticsFetchResult result)
    {
        result = default!;
        string visible = ScriptStyleRegex().Replace(html, "");
        visible = HtmlCommentRegex().Replace(visible, "");

        string headingOne = "";
        var sections = new List<(string Title, List<string> Lines)>();
        MatchCollection headings = HeadingTagRegex().Matches(visible);
        for (int index = 0; index < headings.Count; index++)
        {
            Match heading = headings[index];
            int level = int.Parse(heading.Groups["level"].Value, CultureInfo.InvariantCulture);
            string headingText = CleanHtmlFragment(heading.Groups["text"].Value);
            int contentStart = heading.Index + heading.Length;
            int contentEnd = index + 1 < headings.Count ? headings[index + 1].Index : visible.Length;
            if (contentEnd < contentStart)
            {
                contentEnd = contentStart;
            }

            string fragment = visible[contentStart..contentEnd];
            List<string> lines = ExtractHtmlBlocks(fragment);

            if (level == 1)
            {
                if (headingOne.Length == 0 && headingText.Length > 0 && !IsGenericTitle(headingText))
                {
                    headingOne = headingText;
                }

                continue;
            }

            if (headingText.Length == 0 || lines.Count == 0 || IsJunkSectionTitle(headingText))
            {
                continue;
            }

            if (IsBuildSectionHeading(headingText) || IsNotesSectionHeading(headingText))
            {
                sections.Add((headingText, lines));
            }
        }

        bool hasCoreSection = false;
        foreach ((string sectionTitle, List<string> lines) in sections)
        {
            if (lines.Count > 0 && IsBuildSectionHeading(sectionTitle))
            {
                hasCoreSection = true;
                break;
            }
        }

        string jsonLdBody = meta.JsonLdArticleBody;
        bool hasSubstantialJsonLdBody = IsSubstantialJsonLdBody(jsonLdBody);
        if (!hasCoreSection && !hasSubstantialJsonLdBody)
        {
            return false;
        }

        string title = ChooseTitle(null, meta.BestTitle, headingOne, pageUri);
        var blocks = new List<string>
        {
            $"# {SanitizeHeading(title)}",
            $"Source: {sourceUrl}",
        };

        if (meta.JsonLdAuthor.Length > 0)
        {
            blocks.Add($"- **Author:** {meta.JsonLdAuthor}");
        }

        string overview = meta.BestDescription;
        if (overview.Length > 0)
        {
            blocks.Add("## Build Overview\n" + overview);
        }

        foreach ((string sectionTitle, List<string> lines) in sections)
        {
            blocks.Add($"## {SanitizeHeading(sectionTitle)}\n" + string.Join("\n", lines));
        }

        if (hasSubstantialJsonLdBody)
        {
            List<string> bodyLines = ConvertContentToLines(jsonLdBody);
            if (bodyLines.Count > 0)
            {
                blocks.Add("## Guide Notes\n" + string.Join("\n", bodyLines));
            }
        }

        string markdown = string.Join("\n\n", blocks).Trim();
        result = Success(title, markdown, sourceUrl);
        return true;
    }

    private static bool IsBuildSectionHeading(string title)
    {
        return CoreBuildSectionRegex().IsMatch(title);
    }

    private static bool IsNotesSectionHeading(string title)
    {
        return NotesSectionRegex().IsMatch(title);
    }

    private static bool IsSubstantialJsonLdBody(string body)
    {
        string clean = CleanInline(body);
        if (clean.Length < 80)
        {
            return false;
        }

        var keywords = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in CoreBuildSectionRegex().Matches(body))
        {
            keywords.Add(match.Value.ToLowerInvariant());
        }

        return keywords.Count >= 2;
    }

    private static List<string> ExtractHtmlBlocks(string fragment)
    {
        var lines = new List<string>();
        string stripped = ScriptStyleRegex().Replace(fragment, "");
        MatchCollection listItems = ListItemRegex().Matches(stripped);
        if (listItems.Count > 0)
        {
            foreach (Match item in listItems)
            {
                string text = CleanHtmlFragment(item.Groups["text"].Value);
                if (text.Length > 0)
                {
                    lines.Add($"- {text}");
                }
            }

            return lines;
        }

        MatchCollection paragraphs = ParagraphRegex().Matches(stripped);
        if (paragraphs.Count > 0)
        {
            foreach (Match paragraph in paragraphs)
            {
                string text = CleanHtmlFragment(paragraph.Groups["text"].Value);
                if (text.Length > 0)
                {
                    lines.Add(text);
                }
            }

            return lines;
        }

        string plain = CleanHtmlFragment(stripped);
        if (plain.Length > 0)
        {
            lines.Add(plain);
        }

        return lines;
    }

    private static string CleanHtmlFragment(string html)
    {
        string decoded = WebUtility.HtmlDecode(TagStripRegex().Replace(html, " ")) ?? "";
        return CleanInline(decoded);
    }

    private static string CleanPageTitle(string raw)
    {
        string text = CleanHtmlFragment(raw);
        foreach (string suffix in SiteSuffixes)
        {
            if (text.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                text = text[..^suffix.Length].Trim();
                break;
            }
        }

        return text;
    }

    private static string CleanInline(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "";
        }

        string cleaned = StripGameMarkup(text);
        cleaned = EnsureNoEmDash(cleaned)
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Replace('\t', ' ');
        return WhitespaceRegex().Replace(cleaned, " ").Trim();
    }

    private static string StripGameMarkup(string text)
    {
        if (!GameMarkupRegex().IsMatch(text))
        {
            return text;
        }

        string cleaned = GameMarkupRegex().Replace(text, "");
        return cleaned
            .Replace("{", "", StringComparison.Ordinal)
            .Replace("}", "", StringComparison.Ordinal);
    }

    private static string SanitizeBold(string value)
    {
        return CleanInline(value).Replace("**", "", StringComparison.Ordinal);
    }

    private static string SanitizeHeading(string value)
    {
        string clean = CleanInline(value);
        return clean.Length > 0 ? clean : "Untitled";
    }

    private static string HumanizeIdentifier(string value)
    {
        string text = CleanInline(value);
        int slash = text.LastIndexOf('/');
        if (slash >= 0)
        {
            text = text[(slash + 1)..];
        }

        text = text
            .Replace("_", " ", StringComparison.Ordinal)
            .Replace("-", " ", StringComparison.Ordinal);
        text = CamelSplitRegex().Replace(text, " ");
        return WhitespaceRegex().Replace(text, " ").Trim();
    }

    private static string DisplayValue(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return "";
            case JsonValueKind.True:
                return "yes";
            case JsonValueKind.False:
                return "no";
            case JsonValueKind.Number:
                return value.GetRawText();
            case JsonValueKind.String:
                return CleanInline(value.GetString() ?? "");
            case JsonValueKind.Array:
            {
                var parts = new List<string>();
                foreach (JsonElement item in value.EnumerateArray())
                {
                    string part = DisplayValue(item);
                    if (part.Length > 0)
                    {
                        parts.Add(part);
                    }
                }

                return string.Join(", ", parts);
            }

            case JsonValueKind.Object:
            {
                string named = DisplayName(value);
                if (named.Length > 0)
                {
                    return named;
                }

                foreach (JsonProperty property in value.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.String)
                    {
                        string text = CleanInline(property.Value.GetString() ?? "");
                        if (text.Length > 0)
                        {
                            return text;
                        }
                    }
                }

                return "";
            }

            default:
                return CleanInline(value.GetRawText());
        }
    }

    private static string DisplayName(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String)
        {
            return CleanInline(value.GetString() ?? "");
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            return DisplayValue(value);
        }

        if (TryLookup(value, DisplayNameKeys, out JsonElement named))
        {
            return named.ValueKind == JsonValueKind.String
                ? CleanInline(named.GetString() ?? "")
                : DisplayValue(named);
        }

        if (TryLookup(value, IdentifierKeys, out JsonElement identifier))
        {
            return identifier.ValueKind == JsonValueKind.String
                ? HumanizeIdentifier(identifier.GetString() ?? "")
                : DisplayValue(identifier);
        }

        return "";
    }

    private static string FormatLevel(JsonElement? value)
    {
        if (value is null)
        {
            return "";
        }

        JsonElement element = value.Value;
        switch (element.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
            case JsonValueKind.True:
            case JsonValueKind.False:
                return "";
            case JsonValueKind.String:
            {
                string text = CleanInline(element.GetString() ?? "");
                if (text.Length == 0)
                {
                    return "";
                }

                if (text.Contains("lvl", StringComparison.OrdinalIgnoreCase)
                    || text.Contains("level", StringComparison.OrdinalIgnoreCase))
                {
                    return text;
                }

                return "lvl " + text;
            }

            case JsonValueKind.Number:
                return TryGetInt(element, out long number)
                    ? "lvl " + number.ToString(CultureInfo.InvariantCulture)
                    : "";
            case JsonValueKind.Object:
            {
                JsonElement? low = TryLookup(element, LevelLowKeys, out JsonElement lowValue) ? lowValue : null;
                JsonElement? high = TryLookup(element, LevelHighKeys, out JsonElement highValue) ? highValue : null;
                if (low is null && high is null)
                {
                    return DisplayValue(element);
                }

                return FormatLevelRange(low, high);
            }

            case JsonValueKind.Array:
            {
                int length = element.GetArrayLength();
                if (length == 0)
                {
                    return "";
                }

                if (length == 1)
                {
                    return FormatLevel(element[0]);
                }

                return FormatLevelRange(element[0], element[1]);
            }

            default:
                return DisplayValue(element);
        }
    }

    private static string FormatLevelRange(JsonElement? low, JsonElement? high)
    {
        long lowInt = 0;
        long highInt = 0;
        bool hasLow = low is not null && TryGetInt(low.Value, out lowInt);
        bool hasHigh = high is not null && TryGetInt(high.Value, out highInt);
        if (hasLow && hasHigh)
        {
            if (lowInt <= 0 && highInt >= 100)
            {
                return "";
            }

            if (highInt >= 99)
            {
                return "lvl " + lowInt.ToString(CultureInfo.InvariantCulture) + "+";
            }

            if (lowInt == highInt)
            {
                return "lvl " + lowInt.ToString(CultureInfo.InvariantCulture);
            }

            return "lvl "
                + lowInt.ToString(CultureInfo.InvariantCulture)
                + "-"
                + highInt.ToString(CultureInfo.InvariantCulture);
        }

        string lowText = low is null ? "" : CleanInline(DisplayValue(low.Value));
        string highText = high is null ? "" : CleanInline(DisplayValue(high.Value));
        if (lowText.Length == 0 && highText.Length == 0)
        {
            return "";
        }

        if (highText.Length == 0)
        {
            return "lvl " + lowText;
        }

        if (lowText.Length == 0)
        {
            return "lvl " + highText;
        }

        return $"lvl {lowText} to {highText}";
    }

    private static bool TryGetInt(JsonElement element, out long result)
    {
        result = 0;
        if (element.ValueKind == JsonValueKind.Number)
        {
            if (element.TryGetInt64(out result))
            {
                return true;
            }

            if (element.TryGetDouble(out double number)
                && !double.IsNaN(number)
                && !double.IsInfinity(number)
                && number <= long.MaxValue
                && number >= long.MinValue)
            {
                result = (long)Math.Truncate(number);
                return true;
            }

            return false;
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            return long.TryParse(
                element.GetString()?.Trim(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out result);
        }

        return false;
    }

    private static string NormalizeKey(string key)
    {
        var buffer = new char[key.Length];
        int count = 0;
        foreach (char character in key)
        {
            if (char.IsLetterOrDigit(character))
            {
                buffer[count++] = char.ToLowerInvariant(character);
            }
        }

        return new string(buffer, 0, count);
    }

    private static bool IsKeyIn(string normalizedKey, string[] normalizedKeys)
    {
        foreach (string key in normalizedKeys)
        {
            if (string.Equals(normalizedKey, key, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryLookup(JsonElement mapping, string[] names, out JsonElement value)
    {
        value = default;
        if (mapping.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        foreach (string target in names)
        {
            foreach (JsonProperty property in mapping.EnumerateObject())
            {
                if (string.Equals(NormalizeKey(property.Name), target, StringComparison.Ordinal)
                    && property.Value.ValueKind != JsonValueKind.Null
                    && !IsEmptyValue(property.Value))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        return false;
    }

    private static JsonElement? LookupOrNull(JsonElement mapping, string[] names)
    {
        return TryLookup(mapping, names, out JsonElement value) ? value : null;
    }

    private static bool TrySingleKey(JsonElement mapping, string normalizedKey, out JsonElement value)
    {
        value = default;
        if (mapping.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        foreach (JsonProperty property in mapping.EnumerateObject())
        {
            if (string.Equals(NormalizeKey(property.Name), normalizedKey, StringComparison.Ordinal)
                && property.Value.ValueKind != JsonValueKind.Null
                && !IsEmptyValue(property.Value))
            {
                value = property.Value;
                return true;
            }
        }

        return false;
    }

    private static bool HasAnyKey(JsonElement element, string[] normalizedKeys)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (IsKeyIn(NormalizeKey(property.Name), normalizedKeys))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsEmptyValue(JsonElement value)
    {
        return value.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => true,
            JsonValueKind.String => string.IsNullOrWhiteSpace(value.GetString()),
            JsonValueKind.Array => value.GetArrayLength() == 0,
            JsonValueKind.Object => !value.EnumerateObject().Any(),
            _ => false,
        };
    }

    private static string FirstNonEmpty(params string[] values)
    {
        foreach (string value in values)
        {
            string trimmed = value.Trim();
            if (trimmed.Length > 0)
            {
                return trimmed;
            }
        }

        return "";
    }

    private sealed record BuildCandidate(JsonElement Element, int Score, int Depth);

    private sealed class ExtractedBuild
    {
        public string Title { get; set; } = "";

        public string ClassName { get; set; } = "";

        public string Ascendancy { get; set; } = "";

        public string Author { get; set; } = "";

        public string League { get; set; } = "";

        public string Level { get; set; } = "";

        public string Overview { get; set; } = "";

        public List<string> Notes { get; } = [];

        public List<string> SkillLines { get; } = [];

        public List<string> PassiveLines { get; } = [];

        public List<string> GearLines { get; } = [];

        public List<string> LevelingLines { get; } = [];

        public List<(string Title, List<string> Lines)> ExtraSections { get; } = [];

        public bool HasBuildSections =>
            SkillLines.Count > 0
            || PassiveLines.Count > 0
            || GearLines.Count > 0
            || LevelingLines.Count > 0
            || ExtraSections.Any(section => section.Lines.Count > 0);
    }

    private sealed class HtmlMetadata
    {
        public string Title { get; set; } = "";

        public string OgTitle { get; set; } = "";

        public string TwitterTitle { get; set; } = "";

        public string Description { get; set; } = "";

        public string OgDescription { get; set; } = "";

        public string TwitterDescription { get; set; } = "";

        public string JsonLdTitle { get; set; } = "";

        public string JsonLdDescription { get; set; } = "";

        public string JsonLdAuthor { get; set; } = "";

        public string JsonLdArticleBody { get; set; } = "";

        public string BestTitle =>
            FirstNonEmpty(Title, OgTitle, TwitterTitle, JsonLdTitle);

        public string BestDescription =>
            FirstNonEmpty(Description, OgDescription, TwitterDescription, JsonLdDescription);
    }

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"<(?:rgb\([^)]*\)|[a-zA-Z]+)>", RegexOptions.CultureInvariant)]
    private static partial Regex GameMarkupRegex();

    [GeneratedRegex(@"(?<=[a-z0-9])(?=[A-Z])", RegexOptions.CultureInvariant)]
    private static partial Regex CamelSplitRegex();

    [GeneratedRegex(@"^act[\s_-]*([0-9]+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ActKeyRegex();

    [GeneratedRegex(@"<script\b(?<attrs>[^>]*)>(?<body>[\s\S]*?)</script>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ScriptTagRegex();

    [GeneratedRegex(@"<meta\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MetaTagRegex();

    [GeneratedRegex(@"<title\b[^>]*>(?<text>[\s\S]*?)</title>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TitleTagRegex();

    [GeneratedRegex(
        "(?<name>[a-zA-Z_:][-a-zA-Z0-9_:.]*)\\s*=\\s*(?:\"(?<dq>[^\"]*)\"|'(?<sq>[^']*)'|(?<bare>[^\\s>]+))",
        RegexOptions.CultureInvariant)]
    private static partial Regex AttributeRegex();

    [GeneratedRegex(@"<(?:script|style|noscript)\b[^>]*>[\s\S]*?</(?:script|style|noscript)>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ScriptStyleRegex();

    [GeneratedRegex(@"<!--[\s\S]*?-->", RegexOptions.CultureInvariant)]
    private static partial Regex HtmlCommentRegex();

    [GeneratedRegex(@"<h(?<level>[1-6])\b[^>]*>(?<text>[\s\S]*?)</h\k<level>>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HeadingTagRegex();

    [GeneratedRegex(@"<li\b[^>]*>(?<text>[\s\S]*?)</li>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ListItemRegex();

    [GeneratedRegex(@"<p\b[^>]*>(?<text>[\s\S]*?)</p>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ParagraphRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.CultureInvariant)]
    private static partial Regex TagStripRegex();

    [GeneratedRegex(@"<[a-zA-Z][^>]*>", RegexOptions.CultureInvariant)]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(
        @"\b(?:skills?|gems?|supports?|gear|equipment|items?|passives?|tree|ascendancy|leveling|levelling|progression|flasks?|charms?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CoreBuildSectionRegex();

    [GeneratedRegex(
        @"\b(?:notes?|tips?|playstyle|overview|summary)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NotesSectionRegex();
}
