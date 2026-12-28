using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Backseat.Core.Updates;

public interface IGitHubReleaseClient
{
    Task<GitHubReleaseFetchResult> FetchReleasesAsync(string? etag, CancellationToken ct = default);
}

public sealed record GitHubReleaseFetchResult(
    IReadOnlyList<GitHubReleaseInfo> Releases,
    string? ETag,
    bool NotModified,
    string? RawJson);

public sealed class GitHubReleaseApiException : Exception
{
    public GitHubReleaseApiException(HttpStatusCode statusCode, bool isRateLimited, string message)
        : base(message)
    {
        StatusCode = statusCode;
        IsRateLimited = isRateLimited;
    }

    public HttpStatusCode StatusCode { get; }

    public bool IsRateLimited { get; }
}

/// <summary>
/// Fetches and strictly parses the public GitHub Releases feed for Backseat.
/// Draft releases, invalid tags, and assets with disallowed URLs are dropped.
/// </summary>
public sealed class GitHubReleaseClient : IGitHubReleaseClient, IDisposable
{
    private const string ApiVersion = "2022-11-28";
    private const string AcceptHeader = "application/vnd.github+json";
    private const string ChecksumAssetName = "SHA256SUMS.txt";

    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly HttpClient _client;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>>? _dnsResolver;
    private readonly bool _useSystemDnsWhenResolverMissing;
    private readonly string _userAgent;
    private bool _disposed;

    public GitHubReleaseClient(
        HttpMessageHandler? handler = null,
        Func<string, CancellationToken, Task<IPAddress[]>>? dnsResolver = null,
        string? userAgent = null)
    {
        HttpMessageHandler effectiveHandler = handler ?? UpdateNetworkGuard.CreateHandler(dnsResolver);
        _client = new HttpClient(effectiveHandler, disposeHandler: handler is null)
        {
            Timeout = TimeSpan.FromSeconds(30),
        };
        _dnsResolver = dnsResolver;
        _useSystemDnsWhenResolverMissing = handler is null;
        _userAgent = string.IsNullOrWhiteSpace(userAgent)
            ? $"Backseat/{SemVer.GetCurrentAppVersion()}"
            : userAgent.Trim();
    }

    public async Task<GitHubReleaseFetchResult> FetchReleasesAsync(string? etag, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();

        using var request = new HttpRequestMessage(HttpMethod.Get, UpdateLimits.ReleasesApiUrl);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(AcceptHeader));
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", ApiVersion);
        request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        string? safeRequestEtag = IsValidETag(etag) ? etag : null;
        if (safeRequestEtag is not null)
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", safeRequestEtag);
        }

        using HttpResponseMessage response = await UpdateNetworkGuard.SendWithValidatedRedirectsAsync(
            _client,
            request,
            UpdateUrlScope.Api,
            _dnsResolver,
            _useSystemDnsWhenResolverMissing,
            ct).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotModified)
        {
            string? rawResponseEtag = GetRawResponseEtag(response);
            string? validResponseEtag = IsValidETag(rawResponseEtag) ? rawResponseEtag : null;
            string? notModifiedEtag = rawResponseEtag is null ? safeRequestEtag : validResponseEtag;
            return new GitHubReleaseFetchResult(
                Array.Empty<GitHubReleaseInfo>(),
                notModifiedEtag,
                NotModified: true,
                RawJson: null);
        }

        if (!response.IsSuccessStatusCode)
        {
            bool rateLimited = IsRateLimitResponse(response);
            throw new GitHubReleaseApiException(
                response.StatusCode,
                rateLimited,
                $"GitHub releases request failed with HTTP {(int)response.StatusCode}.");
        }

        byte[] bytes = await UpdateNetworkGuard
            .ReadBytesBoundedAsync(response.Content, UpdateLimits.MaxReleasesJsonBytes, ct)
            .ConfigureAwait(false);
        string json = DecodeUtf8(bytes);
        string? rawNewEtag = GetRawResponseEtag(response);
        string? newEtag = IsValidETag(rawNewEtag) ? rawNewEtag : null;
        IReadOnlyList<GitHubReleaseInfo> releases = ParseReleases(json);
        return new GitHubReleaseFetchResult(releases, newEtag, NotModified: false, json);
    }

    private static string? GetRawResponseEtag(HttpResponseMessage response)
    {
        string? parsed = response.Headers.ETag?.ToString();
        if (parsed is not null)
        {
            return parsed;
        }

        if (response.Headers.TryGetValues("ETag", out IEnumerable<string>? rawValues))
        {
            return string.Join(",", rawValues);
        }

        return null;
    }

    public static bool IsValidETag(string? etag)
    {
        if (string.IsNullOrEmpty(etag) || etag.Length > 256)
        {
            return false;
        }

        foreach (char c in etag)
        {
            if (c < 0x20 || c == 0x7F)
            {
                return false;
            }
        }

        return true;
    }

    public static IReadOnlyList<GitHubReleaseInfo> ParseReleases(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("The GitHub releases response was not valid JSON.", ex);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException("The GitHub releases response was not a JSON array.");
            }

            var releases = new List<GitHubReleaseInfo>();
            foreach (JsonElement element in document.RootElement.EnumerateArray())
            {
                GitHubReleaseInfo? parsed = ParseRelease(element);
                if (parsed is not null)
                {
                    releases.Add(parsed);
                }
            }

            return releases;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _client.Dispose();
        GC.SuppressFinalize(this);
    }

    private static GitHubReleaseInfo? ParseRelease(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (TryGetBoolean(element, "draft", out bool draft) && draft)
        {
            return null;
        }

        string? tagName = TryGetString(element, "tag_name");
        if (string.IsNullOrWhiteSpace(tagName) || !SemVer.TryParse(tagName, out SemVer version))
        {
            return null;
        }

        bool isPrerelease = TryGetBoolean(element, "prerelease", out bool prereleaseFlag) && prereleaseFlag;
        string? name = TryGetString(element, "name");
        string title = string.IsNullOrWhiteSpace(name) ? tagName.Trim() : name.Trim();
        string body = CleanBody(TryGetString(element, "body"));
        Uri htmlUrl = ParseHtmlUrl(element, version);
        DateTimeOffset publishedAt = ParsePublishedAt(TryGetString(element, "published_at"));

        UpdateAssetInfo? setupAsset = null;
        UpdateAssetInfo? portableZipAsset = null;
        UpdateAssetInfo? checksumsAsset = null;
        if (element.TryGetProperty("assets", out JsonElement assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement assetElement in assets.EnumerateArray())
            {
                if (assetElement.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                string? assetName = TryGetString(assetElement, "name");
                string? downloadUrlText = TryGetString(assetElement, "browser_download_url");
                if (string.IsNullOrWhiteSpace(assetName)
                    || string.IsNullOrWhiteSpace(downloadUrlText)
                    || !Uri.TryCreate(downloadUrlText, UriKind.Absolute, out Uri? downloadUri)
                    || !UpdateNetworkGuard.IsAllowedDownloadUri(downloadUri))
                {
                    continue;
                }

                long sizeBytes = 0;
                if (assetElement.TryGetProperty("size", out JsonElement sizeElement)
                    && sizeElement.ValueKind == JsonValueKind.Number
                    && sizeElement.TryGetInt64(out long parsedSize)
                    && parsedSize >= 0)
                {
                    sizeBytes = parsedSize;
                }

                var asset = new UpdateAssetInfo(assetName, downloadUri, sizeBytes);
                if (setupAsset is null && UpdateAssetPatterns.IsValidSetupAssetFileName(assetName))
                {
                    setupAsset = asset;
                }
                else if (portableZipAsset is null && UpdateAssetPatterns.IsValidPortableZipAssetFileName(assetName))
                {
                    portableZipAsset = asset;
                }
                else if (checksumsAsset is null
                    && string.Equals(assetName, ChecksumAssetName, StringComparison.OrdinalIgnoreCase))
                {
                    checksumsAsset = asset;
                }
            }
        }

        return new GitHubReleaseInfo(
            tagName.Trim(),
            version,
            isPrerelease,
            title,
            body,
            htmlUrl,
            publishedAt,
            setupAsset,
            portableZipAsset,
            checksumsAsset);
    }

    private static Uri ParseHtmlUrl(JsonElement element, SemVer version)
    {
        string? htmlUrlText = TryGetString(element, "html_url");
        if (!string.IsNullOrWhiteSpace(htmlUrlText)
            && Uri.TryCreate(htmlUrlText, UriKind.Absolute, out Uri? htmlUri)
            && UpdateNetworkGuard.IsAllowedReleasePageUri(htmlUri))
        {
            return htmlUri;
        }

        return new Uri(
            $"{UpdateLimits.ReleasesHtmlUrl}/tag/{version.ToTagString()}",
            UriKind.Absolute);
    }

    private static DateTimeOffset ParsePublishedAt(string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)
            && DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset parsed))
        {
            return parsed;
        }

        return DateTimeOffset.MinValue;
    }

    private static string CleanBody(string? rawBody)
    {
        if (string.IsNullOrEmpty(rawBody))
        {
            return string.Empty;
        }

        string normalized = rawBody
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        int maxLength = UpdateLimits.MaxReleaseBodyChars;
        var builder = new StringBuilder(Math.Min(normalized.Length, maxLength));
        foreach (char c in normalized)
        {
            if (c is '\n' or '\t' || !char.IsControl(c))
            {
                builder.Append(c);
            }

            if (builder.Length >= maxLength)
            {
                break;
            }
        }

        if (builder.Length > 0 && char.IsHighSurrogate(builder[^1]))
        {
            builder.Length--;
        }

        return builder.ToString();
    }

    private static bool IsRateLimitResponse(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return true;
        }

        if (response.Headers.TryGetValues("X-RateLimit-Remaining", out IEnumerable<string>? remaining)
            && remaining.Any(value => string.Equals(value, "0", StringComparison.Ordinal)))
        {
            return true;
        }

        return response.Headers.TryGetValues("Retry-After", out _);
    }

    private static string DecodeUtf8(byte[] bytes)
    {
        try
        {
            string text = StrictUtf8.GetString(bytes);
            return text.Length > 0 && text[0] == '\uFEFF' ? text[1..] : text;
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidOperationException("The GitHub releases response was not valid UTF-8.", ex);
        }
    }

    private static string? TryGetString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out JsonElement value)
            && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static bool TryGetBoolean(JsonElement element, string propertyName, out bool value)
    {
        value = false;
        if (!element.TryGetProperty(propertyName, out JsonElement property))
        {
            return false;
        }

        if (property.ValueKind == JsonValueKind.True)
        {
            value = true;
            return true;
        }

        if (property.ValueKind == JsonValueKind.False)
        {
            return true;
        }

        return false;
    }
}
