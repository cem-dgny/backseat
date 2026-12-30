using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;

namespace Backseat.Core.Knowledge;

/// <summary>
/// URL scopes permitted for outbound poe2wiki.net traffic.
/// </summary>
public enum Poe2WikiUrlScope
{
    Api,
    Icon,
    WikiPage,
}

/// <summary>
/// SSRF, DNS-rebinding, redirect, URL allowlist, and bounded streaming
/// defenses for all outbound www.poe2wiki.net traffic.
/// </summary>
public static class Poe2WikiNetworkGuard
{
    public const string AllowedHost = "www.poe2wiki.net";
    public const string ApiEndpoint = "https://www.poe2wiki.net/w/api.php";
    public const string ApiPath = "/w/api.php";
    public const string ImagesPathPrefix = "/images/";
    public const string WikiPathPrefix = "/wiki/";
    public const string UserAgent = "Backseat-GameCopilot/0.1 (read-only PoE2 wiki lookup)";
    public const int MaxApiResponseBytes = 512 * 1024;
    public const int MaxIconResponseBytes = 512 * 1024;
    public const int MaxRedirects = 3;
    public const int MaxLocationHeaderLength = 2048;

    public static readonly TimeSpan DefaultApiTimeout = TimeSpan.FromSeconds(6);
    public static readonly TimeSpan DefaultIconTimeout = TimeSpan.FromSeconds(6);
    public static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromSeconds(6);

    private static readonly string[] UnsafeEncodedPathTokens =
    [
        "%2e",
        "%2f",
        "%5c",
    ];

    private static readonly string[] SensitiveCrossHostHeaders =
    [
        "Authorization",
        "Cookie",
        "Proxy-Authorization",
    ];

    /// <summary>
    /// Creates a handler that refuses redirects, cookies, proxies, and
    /// automatic decompression, and pins each TCP connection to a validated
    /// public IP address resolved through <paramref name="dnsResolver"/>.
    /// </summary>
    public static SocketsHttpHandler CreateHandler(
        Func<string, CancellationToken, ValueTask<IPAddress[]>>? dnsResolver = null) => new()
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = DefaultConnectTimeout,
            ConnectCallback = (context, cancellationToken) =>
                ConnectAsync(context, dnsResolver, cancellationToken),
        };

    public static bool IsStrictHttpsUri(Uri? uri, out string error)
    {
        error = string.Empty;
        if (uri is null)
        {
            error = "URL is missing.";
            return false;
        }

        if (!uri.IsAbsoluteUri)
        {
            error = "URL must be absolute.";
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            error = "Only https URLs are allowed.";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            error = "URLs with embedded credentials are not allowed.";
            return false;
        }

        if (!uri.IsDefaultPort)
        {
            error = "Only the default https port is allowed.";
            return false;
        }

        if (uri.Fragment.Length > 0 || uri.OriginalString.Contains('#'))
        {
            error = "URL fragments are not allowed.";
            return false;
        }

        string host = uri.DnsSafeHost;
        if (string.IsNullOrWhiteSpace(host))
        {
            error = "URL host is missing.";
            return false;
        }

        if (!string.Equals(host, AllowedHost, StringComparison.OrdinalIgnoreCase))
        {
            error = "The URL host is not allowed.";
            return false;
        }

        if (uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6
            || IPAddress.TryParse(host, out _))
        {
            error = "IP literal URLs are not allowed.";
            return false;
        }

        foreach (char c in host)
        {
            if (char.IsControl(c) || char.IsWhiteSpace(c) || c == '%' || c == '\\')
            {
                error = "URL host contains invalid characters.";
                return false;
            }
        }

        foreach (char c in uri.OriginalString)
        {
            if (char.IsControl(c) || char.IsWhiteSpace(c) || c == '\\')
            {
                error = "URL contains invalid characters.";
                return false;
            }
        }

        return true;
    }

    public static bool IsAllowedApiUri(Uri? uri) => IsAllowedUri(uri, Poe2WikiUrlScope.Api);

    public static bool IsAllowedIconUri(Uri? uri) => IsAllowedUri(uri, Poe2WikiUrlScope.Icon);

    public static bool IsAllowedWikiPageUri(Uri? uri) => IsAllowedUri(uri, Poe2WikiUrlScope.WikiPage);

    public static bool IsAllowedUri(Uri? uri, Poe2WikiUrlScope scope)
    {
        if (!IsStrictHttpsUri(uri, out _) || !HasSafeUrlPath(uri!))
        {
            return false;
        }

        string path = uri!.AbsolutePath;
        return scope switch
        {
            Poe2WikiUrlScope.Api => string.Equals(path, ApiPath, StringComparison.Ordinal),
            Poe2WikiUrlScope.Icon =>
                path.StartsWith(ImagesPathPrefix, StringComparison.Ordinal)
                && path.Length > ImagesPathPrefix.Length,
            Poe2WikiUrlScope.WikiPage =>
                path.StartsWith(WikiPathPrefix, StringComparison.Ordinal)
                && path.Length > WikiPathPrefix.Length,
            _ => false,
        };
    }

    public static Uri? BuildWikiPageUri(string? pageTitle)
    {
        if (string.IsNullOrWhiteSpace(pageTitle))
        {
            return null;
        }

        string trimmed = pageTitle.Trim();
        if (trimmed.Length > 200
            || string.Equals(trimmed, ".", StringComparison.Ordinal))
        {
            return null;
        }

        foreach (char c in trimmed)
        {
            if (char.IsControl(c))
            {
                return null;
            }
        }

        if (trimmed.Contains("..", StringComparison.Ordinal)
            || trimmed.Contains('\\', StringComparison.Ordinal)
            || trimmed.Contains('/', StringComparison.Ordinal))
        {
            return null;
        }

        string underscored = trimmed.Replace(' ', '_');
        string encoded = Uri.EscapeDataString(underscored);
        string url = $"https://{AllowedHost}{WikiPathPrefix}{encoded}";
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            || !IsAllowedUri(uri, Poe2WikiUrlScope.WikiPage))
        {
            return null;
        }

        return uri;
    }

    public static bool IsSafeRedirectLocationHeader(string? rawLocation)
    {
        if (string.IsNullOrWhiteSpace(rawLocation))
        {
            return false;
        }

        if (rawLocation.Length > MaxLocationHeaderLength
            || !string.Equals(rawLocation, rawLocation.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        if (rawLocation.Contains('#', StringComparison.Ordinal)
            || rawLocation.StartsWith("//", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char c in rawLocation)
        {
            if (char.IsControl(c) || char.IsWhiteSpace(c) || c == '\\')
            {
                return false;
            }
        }

        string candidate = rawLocation;
        bool converged = false;
        for (int pass = 0; pass < 4; pass++)
        {
            if (HasUnsafeDecodedPathText(candidate, rejectDoubleSlash: false))
            {
                return false;
            }

            string decoded = candidate.Replace("%25", "%", StringComparison.OrdinalIgnoreCase);
            if (string.Equals(decoded, candidate, StringComparison.Ordinal))
            {
                converged = true;
                break;
            }

            candidate = decoded;
        }

        return converged;
    }

    public static bool IsDisallowedIpAddress(IPAddress ip)
    {
        ArgumentNullException.ThrowIfNull(ip);

        // Reject every IPv4-mapped IPv6 address, including ones that map to
        // otherwise public IPv4 addresses, so the form can never bypass checks.
        if (ip.IsIPv4MappedToIPv6)
        {
            return true;
        }

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] bytes = ip.GetAddressBytes();
            if (bytes.Length != 4)
            {
                return true;
            }

            if (bytes[0] == 0
                || bytes[0] == 10
                || bytes[0] == 127
                || bytes[0] >= 224)
            {
                return true;
            }

            if (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127)
            {
                return true;
            }

            if (bytes[0] == 169 && bytes[1] == 254)
            {
                return true;
            }

            if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
            {
                return true;
            }

            if (bytes[0] == 192 && bytes[1] == 168)
            {
                return true;
            }

            // 192.0.0.0/24 IETF protocol assignments.
            if (bytes[0] == 192 && bytes[1] == 0 && bytes[2] == 0)
            {
                return true;
            }

            if (bytes[0] == 192 && bytes[1] == 0 && bytes[2] == 2)
            {
                return true;
            }

            if (bytes[0] == 198 && (bytes[1] == 18 || bytes[1] == 19))
            {
                return true;
            }

            if (bytes[0] == 198 && bytes[1] == 51 && bytes[2] == 100)
            {
                return true;
            }

            if (bytes[0] == 203 && bytes[1] == 0 && bytes[2] == 113)
            {
                return true;
            }

            return false;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            byte[] bytes = ip.GetAddressBytes();
            if (bytes.Length != 16)
            {
                return true;
            }

            if (ip.Equals(IPAddress.IPv6Any)
                || ip.Equals(IPAddress.IPv6Loopback)
                || ip.IsIPv6LinkLocal
                || ip.IsIPv6SiteLocal
                || ip.IsIPv6Multicast)
            {
                return true;
            }

            // Unique local addresses fc00::/7.
            if ((bytes[0] & 0xFE) == 0xFC)
            {
                return true;
            }

            // Documentation prefix 2001:db8::/32.
            if (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x0D && bytes[3] == 0xB8)
            {
                return true;
            }

            // Discard-only prefix 100::/64.
            if (bytes[0] == 0x01 && bytes[1] == 0x00 && AllZero(bytes, 2, 6))
            {
                return true;
            }

            // Documentation prefix 3fff::/20.
            if (bytes[0] == 0x3F && (bytes[1] & 0xF0) == 0xF0)
            {
                return true;
            }

            // NAT64 well-known prefix 64:ff9b::/96.
            if (bytes[0] == 0x00
                && bytes[1] == 0x64
                && bytes[2] == 0xFF
                && bytes[3] == 0x9B
                && AllZero(bytes, 4, 8))
            {
                return true;
            }

            // Local-use NAT64 prefix 64:ff9b:1::/48.
            if (bytes[0] == 0x00
                && bytes[1] == 0x64
                && bytes[2] == 0xFF
                && bytes[3] == 0x9B
                && bytes[4] == 0x00
                && bytes[5] == 0x01)
            {
                return true;
            }

            // 6to4 prefix 2002::/16.
            if (bytes[0] == 0x20 && bytes[1] == 0x02)
            {
                return true;
            }

            // Teredo prefix 2001::/32.
            if (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x00 && bytes[3] == 0x00)
            {
                return true;
            }

            // Benchmarking prefix 2001:2::/48.
            if (bytes[0] == 0x20
                && bytes[1] == 0x01
                && bytes[2] == 0x00
                && bytes[3] == 0x02
                && bytes[4] == 0x00
                && bytes[5] == 0x00)
            {
                return true;
            }

            // ::/96 covers unspecified, loopback, and IPv4-compatible forms.
            if (AllZero(bytes, 0, 10) && bytes[10] == 0 && bytes[11] == 0)
            {
                return true;
            }

            // IPv4-mapped range ::ffff:0:0/96.
            if (AllZero(bytes, 0, 10) && bytes[10] == 0xFF && bytes[11] == 0xFF)
            {
                return true;
            }

            // IPv4-translated range ::ffff:0:0:0/96.
            if (AllZero(bytes, 0, 8)
                && bytes[8] == 0xFF
                && bytes[9] == 0xFF
                && bytes[10] == 0x00
                && bytes[11] == 0x00)
            {
                return true;
            }

            return false;
        }

        return true;
    }

    public static async Task ValidateDnsAsync(
        Uri uri,
        Func<string, CancellationToken, ValueTask<IPAddress[]>>? dnsResolver,
        bool useSystemDnsWhenResolverMissing,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!string.Equals(uri.DnsSafeHost, AllowedHost, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The wiki host is not allowed.");
        }

        if (dnsResolver is null && !useSystemDnsWhenResolverMissing)
        {
            return;
        }

        _ = await ResolveAndValidateAddressesAsync(uri.DnsSafeHost, dnsResolver, ct).ConfigureAwait(false);
    }

    public static async ValueTask<IPAddress[]> ResolveAndValidateAddressesAsync(
        string host,
        Func<string, CancellationToken, ValueTask<IPAddress[]>>? dnsResolver,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(host)
            || !string.Equals(host, AllowedHost, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The wiki host is not allowed.");
        }

        ct.ThrowIfCancellationRequested();
        IPAddress[] addresses = dnsResolver is not null
            ? await dnsResolver(host, ct).ConfigureAwait(false)
            : await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
        if (addresses is null || addresses.Length == 0)
        {
            throw new InvalidOperationException("The wiki host could not be resolved.");
        }

        foreach (IPAddress address in addresses)
        {
            if (address is null || IsDisallowedIpAddress(address))
            {
                throw new InvalidOperationException(
                    "The wiki host resolved to a non-public network address.");
            }
        }

        return addresses;
    }

    public static async Task<HttpResponseMessage> SendWithValidatedRedirectsAsync(
        HttpClient client,
        HttpRequestMessage request,
        Poe2WikiUrlScope scope,
        Func<string, CancellationToken, ValueTask<IPAddress[]>>? dnsResolver = null,
        bool useSystemDnsWhenResolverMissing = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(request);
        if (request.Content is not null)
        {
            throw new NotSupportedException("Request content is not supported for wiki lookups.");
        }

        Uri? initialUri = request.RequestUri;
        if (!IsAllowedUri(initialUri, scope))
        {
            throw new InvalidOperationException("The wiki URL is not allowed.");
        }

        await ValidateDnsAsync(initialUri!, dnsResolver, useSystemDnsWhenResolverMissing, ct)
            .ConfigureAwait(false);

        List<KeyValuePair<string, string[]>> headers = SnapshotHeaders(request.Headers);
        HttpMethod method = request.Method;
        Uri currentUri = initialUri!;
        int redirectCount = 0;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            using var currentRequest = CreateRequest(method, currentUri, headers);
            HttpResponseMessage response = await client
                .SendAsync(currentRequest, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            bool disposeResponse = true;
            try
            {
                if (response.RequestMessage?.RequestUri is Uri responseUri
                    && !responseUri.Equals(currentUri))
                {
                    throw new InvalidOperationException("Automatic redirects are not permitted.");
                }

                if (!IsRedirectStatus(response.StatusCode))
                {
                    disposeResponse = false;
                    return response;
                }

                string rawLocation = ReadSingleLocationHeader(response);
                if (!IsSafeRedirectLocationHeader(rawLocation))
                {
                    throw new InvalidOperationException(
                        "The wiki server returned a disallowed redirect target URL.");
                }

                if (!Uri.TryCreate(rawLocation, UriKind.RelativeOrAbsolute, out Uri? parsedLocation))
                {
                    throw new InvalidOperationException(
                        "The wiki server returned an invalid redirect target URL.");
                }

                if (parsedLocation.IsAbsoluteUri && !IsAllowedUri(parsedLocation, scope))
                {
                    throw new InvalidOperationException(
                        "The wiki server tried to redirect to a disallowed URL.");
                }

                Uri nextUri = parsedLocation.IsAbsoluteUri
                    ? parsedLocation
                    : new Uri(currentUri, parsedLocation);
                if (!IsAllowedUri(nextUri, scope))
                {
                    throw new InvalidOperationException(
                        "The wiki server tried to redirect to a disallowed URL.");
                }

                if (redirectCount >= MaxRedirects)
                {
                    throw new InvalidOperationException("The wiki server returned too many redirects.");
                }

                await ValidateDnsAsync(nextUri, dnsResolver, useSystemDnsWhenResolverMissing, ct)
                    .ConfigureAwait(false);
                redirectCount++;
                currentUri = nextUri;
            }
            finally
            {
                if (disposeResponse)
                {
                    response.Dispose();
                }
            }
        }
    }

    public static async Task<byte[]> ReadBytesBoundedAsync(
        HttpContent content,
        int maxBytes,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (maxBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBytes));
        }

        if (content.Headers.ContentLength is long declaredLength && declaredLength > maxBytes)
        {
            throw new InvalidOperationException(
                $"The wiki response exceeded the maximum allowed size of {maxBytes} bytes.");
        }

        await using Stream stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var output = new MemoryStream();
        byte[] buffer = new byte[16 * 1024];
        int total = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            int toRead = Math.Min(buffer.Length, maxBytes + 1 - total);
            if (toRead <= 0)
            {
                throw new InvalidOperationException(
                    $"The wiki response exceeded the maximum allowed size of {maxBytes} bytes.");
            }

            int read = await stream.ReadAsync(buffer.AsMemory(0, toRead), ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                throw new InvalidOperationException(
                    $"The wiki response exceeded the maximum allowed size of {maxBytes} bytes.");
            }

            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }

    private static async ValueTask<Stream> ConnectAsync(
        SocketsHttpConnectionContext context,
        Func<string, CancellationToken, ValueTask<IPAddress[]>>? dnsResolver,
        CancellationToken cancellationToken)
    {
        string host = context.DnsEndPoint.Host;
        int port = context.DnsEndPoint.Port;
        IPAddress[] addresses;
        try
        {
            if (!string.Equals(host, AllowedHost, StringComparison.OrdinalIgnoreCase)
                || port != 443)
            {
                throw new InvalidOperationException("The wiki connection target is not allowed.");
            }

            addresses = await ResolveAndValidateAddressesAsync(host, dnsResolver, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or SocketException)
        {
            throw new HttpRequestException(
                "The wiki host could not be resolved to a public network address.",
                ex);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(DefaultConnectTimeout);
        Exception? lastError = null;

        foreach (IPAddress address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true,
            };
            try
            {
                await socket.ConnectAsync(address, port, timeoutCts.Token).ConfigureAwait(false);
                try
                {
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
            catch (Exception ex) when (
                ex is SocketException
                    or OperationCanceledException
                    or IOException
                    or ObjectDisposedException)
            {
                socket.Dispose();
                if (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }

                lastError = ex;
                if (timeoutCts.IsCancellationRequested)
                {
                    break;
                }
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw new HttpRequestException("Could not connect to the wiki server.", lastError);
    }

    private static string ReadSingleLocationHeader(HttpResponseMessage response)
    {
        if (!response.Headers.NonValidated.TryGetValues("Location", out HeaderStringValues values)
            || values.Count == 0)
        {
            throw new InvalidOperationException(
                "The wiki server returned a redirect without a target URL.");
        }

        if (values.Count > 1)
        {
            throw new InvalidOperationException(
                "The wiki server returned multiple redirect Location headers.");
        }

        string? location = null;
        foreach (string value in values)
        {
            location = value;
            break;
        }

        return location ?? string.Empty;
    }

    private static bool HasSafeUrlPath(Uri uri)
    {
        string rawPath = ExtractRawPath(uri);
        return !HasUnsafeUrlPathSegment(rawPath) && !HasUnsafeUrlPathSegment(uri.AbsolutePath);
    }

    private static string ExtractRawPath(Uri uri)
    {
        string original = uri.OriginalString;
        int schemeIndex = original.IndexOf("://", StringComparison.Ordinal);
        if (schemeIndex < 0)
        {
            return uri.AbsolutePath;
        }

        int authorityStart = schemeIndex + 3;
        int pathStart = -1;
        for (int i = authorityStart; i < original.Length; i++)
        {
            char c = original[i];
            if (c == '/')
            {
                pathStart = i;
                break;
            }

            if (c is '?' or '#')
            {
                break;
            }
        }

        if (pathStart < 0)
        {
            return string.Empty;
        }

        int pathEnd = original.Length;
        for (int i = pathStart; i < original.Length; i++)
        {
            if (original[i] is '?' or '#')
            {
                pathEnd = i;
                break;
            }
        }

        return original[pathStart..pathEnd];
    }

    private static bool HasUnsafeUrlPathSegment(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        string candidate = path;
        bool converged = false;
        for (int pass = 0; pass < 4; pass++)
        {
            if (HasUnsafeDecodedPathText(candidate, rejectDoubleSlash: true))
            {
                return true;
            }

            string decoded = candidate.Replace("%25", "%", StringComparison.OrdinalIgnoreCase);
            if (string.Equals(decoded, candidate, StringComparison.Ordinal))
            {
                converged = true;
                break;
            }

            candidate = decoded;
        }

        return !converged;
    }

    private static bool HasUnsafeDecodedPathText(string candidate, bool rejectDoubleSlash)
    {
        if (candidate.Contains("..", StringComparison.Ordinal)
            || candidate.Contains('\\', StringComparison.Ordinal)
            || (rejectDoubleSlash && candidate.Contains("//", StringComparison.Ordinal))
            || HasSingleDotSegment(candidate))
        {
            return true;
        }

        foreach (char c in candidate)
        {
            if (char.IsControl(c))
            {
                return true;
            }
        }

        foreach (string token in UnsafeEncodedPathTokens)
        {
            if (candidate.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasSingleDotSegment(string value)
    {
        string[] segments = value.Split('/');
        foreach (string segment in segments)
        {
            if (string.Equals(segment, ".", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsRedirectStatus(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static List<KeyValuePair<string, string[]>> SnapshotHeaders(HttpRequestHeaders headers)
    {
        var snapshot = new List<KeyValuePair<string, string[]>>();
        foreach (KeyValuePair<string, IEnumerable<string>> header in headers)
        {
            if (string.Equals(header.Key, "Host", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            snapshot.Add(new KeyValuePair<string, string[]>(header.Key, header.Value.ToArray()));
        }

        return snapshot;
    }

    private static HttpRequestMessage CreateRequest(
        HttpMethod method,
        Uri uri,
        List<KeyValuePair<string, string[]>> headers)
    {
        var request = new HttpRequestMessage(method, uri);
        foreach (KeyValuePair<string, string[]> header in headers)
        {
            if (SensitiveCrossHostHeaders.Any(
                sensitive => string.Equals(sensitive, header.Key, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        return request;
    }

    private static bool AllZero(byte[] bytes, int start, int count)
    {
        int end = start + count;
        for (int i = start; i < end; i++)
        {
            if (bytes[i] != 0)
            {
                return false;
            }
        }

        return true;
    }
}
