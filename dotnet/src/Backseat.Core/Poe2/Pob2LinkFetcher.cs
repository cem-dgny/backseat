using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;

namespace Backseat.Core.Poe2;

/// <summary>
/// Exception raised when a pobb.in share link fails validation, safety checks,
/// size limits, or HTTP download. Messages are user-facing and safe to surface directly.
/// </summary>
public sealed class Pob2LinkFetchException : Exception
{
    public Pob2LinkFetchException(string message)
        : base(message)
    {
    }

    public Pob2LinkFetchException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Strict, allowlisted fetcher for public https://pobb.in share links.
/// </summary>
public interface IPob2LinkFetcher
{
    Task<string> FetchShareCodeAsync(string urlOrInput, CancellationToken ct = default);
}

/// <summary>
/// Fetches raw Path of Building 2 share codes exclusively from allowlisted
/// https://pobb.in/&lt;slug&gt;/raw endpoints with strict SSRF guardrails:
/// HTTPS only, exact host allowlist, regex-validated slug, canonical URL
/// reconstruction, redirects disabled, 10s timeout, and a hard 2 MiB streaming cap.
/// </summary>
public sealed partial class Pob2LinkFetcher : IPob2LinkFetcher, IDisposable
{
    public const int MaxResponseBytes = 2 * 1024 * 1024;

    public const string AllowedPrefix = "https://pobb.in/";

    public static TimeSpan DefaultTimeout => TimeSpan.FromSeconds(10);

    private const string UserAgentHeader = "Backseat/1.0 (Path of Exile 2 PoB2 build importer)";

    private const string HttpRejectedMessage =
        "Only https://pobb.in links are supported (http:// links are rejected for safety).";

    private const string UnsupportedUrlMessage =
        "Only https://pobb.in/<id> share links are supported. Paste a pobb.in link or a raw PoB2 export code.";

    private const string RedirectRejectedMessage =
        "pobb.in returned an unexpected redirect, so the download was stopped for safety.";

    private const string NotFoundMessage =
        "pobb.in could not find that build (HTTP 404). Check the link or paste the raw PoB2 export code.";

    private const string TooLargeMessage =
        "The pobb.in response exceeded the 2 MiB size limit and was rejected.";

    private const string EmptyBodyMessage =
        "pobb.in returned an empty build code.";

    private const string TimeoutMessage =
        "pobb.in did not respond in time. Try again or paste the raw PoB2 export code.";

    private const string UnreachableMessage =
        "Could not reach pobb.in. Check your internet connection or paste the raw PoB2 export code.";

    private const string ReadErrorMessage =
        "Could not read the pobb.in response. Try again or paste the raw PoB2 export code.";

    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    [GeneratedRegex(@"\A(?<slug>[A-Za-z0-9_-]{4,64})(?:/raw)?/?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PobbInPathRegex();

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{4,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ValidSlugRegex();

    private readonly HttpClient _client;
    private readonly bool _ownsClient;
    private readonly TimeSpan _timeout;
    private bool _disposed;

    public Pob2LinkFetcher(HttpMessageHandler? handler = null, TimeSpan? timeout = null)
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

    public static bool IsUrlLike(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        string trimmed = input.Trim();
        return trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("://", StringComparison.Ordinal)
            || trimmed.StartsWith("pobb.in/", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("www.pobb.in/", StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryParsePobbInSlug(string? input, out string slug)
    {
        slug = string.Empty;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        foreach (char c in input)
        {
            if (char.IsControl(c))
            {
                return false;
            }
        }

        string trimmed = input.Trim();
        foreach (char c in trimmed)
        {
            if (char.IsWhiteSpace(c))
            {
                return false;
            }
        }

        if (trimmed.IndexOfAny(['@', '?', '#', '\\', '%']) >= 0
            || trimmed.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        if (!trimmed.StartsWith(AllowedPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(uri.Host, "pobb.in", StringComparison.OrdinalIgnoreCase)
            || !uri.IsDefaultPort
            || uri.UserInfo.Length > 0
            || uri.Query.Length > 0
            || uri.Fragment.Length > 0)
        {
            return false;
        }

        string remainder = trimmed[AllowedPrefix.Length..];
        Match match = PobbInPathRegex().Match(remainder);
        if (!match.Success)
        {
            return false;
        }

        string candidateSlug = match.Groups["slug"].Value;
        if (!ValidSlugRegex().IsMatch(candidateSlug))
        {
            return false;
        }

        slug = candidateSlug;
        return true;
    }

    public static Uri BuildCanonicalRawUri(string slug)
    {
        if (string.IsNullOrEmpty(slug) || !ValidSlugRegex().IsMatch(slug))
        {
            throw new ArgumentException("Invalid pobb.in slug.", nameof(slug));
        }

        return new Uri($"https://pobb.in/{slug}/raw", UriKind.Absolute);
    }

    public static string GetRejectedUrlMessage(string? input)
    {
        string trimmed = (input ?? string.Empty).Trim();
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            return HttpRejectedMessage;
        }

        return UnsupportedUrlMessage;
    }

    public async Task<string> FetchShareCodeAsync(string urlOrInput, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!TryParsePobbInSlug(urlOrInput, out string slug))
        {
            throw new Pob2LinkFetchException(GetRejectedUrlMessage(urlOrInput));
        }

        Uri canonicalUri = BuildCanonicalRawUri(slug);

        using var timeoutCts = new CancellationTokenSource(_timeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        CancellationToken token = linkedCts.Token;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, canonicalUri);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/plain"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*", 0.5));
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgentHeader);

            using HttpResponseMessage response = await _client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);

            int statusCode = (int)response.StatusCode;
            if (statusCode is >= 300 and <= 399)
            {
                throw new Pob2LinkFetchException(RedirectRejectedMessage);
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                throw new Pob2LinkFetchException(NotFoundMessage);
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new Pob2LinkFetchException(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"pobb.in returned HTTP {statusCode}. Try again or paste the raw PoB2 export code."));
            }

            if (response.Content.Headers.ContentLength is long contentLength && contentLength > MaxResponseBytes)
            {
                throw new Pob2LinkFetchException(TooLargeMessage);
            }

            byte[] bytes = await ReadBoundedBytesAsync(response.Content, token).ConfigureAwait(false);
            string body;
            try
            {
                body = DecodeUtf8StripBom(bytes);
            }
            catch (DecoderFallbackException ex)
            {
                throw new Pob2LinkFetchException("pobb.in returned invalid UTF-8 text.", ex);
            }

            string trimmed = body.Trim();
            if (trimmed.Length == 0)
            {
                throw new Pob2LinkFetchException(EmptyBodyMessage);
            }

            return trimmed;
        }
        catch (Pob2LinkFetchException)
        {
            throw;
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new Pob2LinkFetchException(TimeoutMessage, ex);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (HttpRequestException ex)
        {
            throw new Pob2LinkFetchException(UnreachableMessage, ex);
        }
        catch (IOException ex)
        {
            throw new Pob2LinkFetchException(ReadErrorMessage, ex);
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
        return timeout is { } value && value > TimeSpan.Zero
            ? value
            : DefaultTimeout;
    }

    private static async Task<byte[]> ReadBoundedBytesAsync(HttpContent content, CancellationToken ct)
    {
        await using Stream stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var output = new MemoryStream();
        byte[] buffer = new byte[16 * 1024];
        int total = 0;

        while (true)
        {
            int remaining = MaxResponseBytes + 1 - total;
            int toRead = Math.Min(buffer.Length, remaining);
            int read = await stream.ReadAsync(buffer.AsMemory(0, toRead), ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > MaxResponseBytes)
            {
                throw new Pob2LinkFetchException(TooLargeMessage);
            }

            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }

    private static string DecodeUtf8StripBom(byte[] bytes)
    {
        int offset = bytes.Length >= 3
            && bytes[0] == 0xEF
            && bytes[1] == 0xBB
            && bytes[2] == 0xBF
            ? 3
            : 0;
        return StrictUtf8.GetString(bytes, offset, bytes.Length - offset);
    }
}
