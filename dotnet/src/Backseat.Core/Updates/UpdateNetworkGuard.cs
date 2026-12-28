using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace Backseat.Core.Updates;

public enum UpdateUrlScope
{
    Api,
    ReleasePage,
    Download,
}

/// <summary>
/// SSRF, redirect, DNS, URL allowlist, and bounded streaming defenses for all
/// outbound updater traffic.
/// </summary>
public static class UpdateNetworkGuard
{
    private const int CopyBufferSize = 81920;
    private const int ProgressReportIntervalBytes = 64 * 1024;
    private static readonly TimeSpan ProgressReportInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromSeconds(15);

    private static readonly string[] DownloadAllowedHosts =
    [
        "github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "github-releases.githubusercontent.com",
    ];

    private static readonly string[] SensitiveCrossHostHeaders =
    [
        "Authorization",
        "Cookie",
        "If-None-Match",
        "Proxy-Authorization",
    ];

    public static SocketsHttpHandler CreateHandler(
        Func<string, CancellationToken, Task<IPAddress[]>>? dnsResolver = null) => new()
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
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

        string host = uri.DnsSafeHost;
        if (string.IsNullOrWhiteSpace(host))
        {
            error = "URL host is missing.";
            return false;
        }

        if (host.EndsWith(".", StringComparison.Ordinal))
        {
            error = "URL hosts must not end with a dot.";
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

        return true;
    }

    public static bool IsAllowedApiUri(
        Uri? uri,
        string repositoryOwner = UpdateLimits.DefaultRepositoryOwner,
        string repositoryName = UpdateLimits.DefaultRepositoryName)
    {
        if (!IsStrictHttpsUri(uri, out _)
            || !string.Equals(uri!.DnsSafeHost, "api.github.com", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(repositoryOwner)
            || string.IsNullOrWhiteSpace(repositoryName)
            || !HasSafeUrlPath(uri))
        {
            return false;
        }

        string expectedPath = $"/repos/{repositoryOwner}/{repositoryName}/releases";
        return string.Equals(uri.AbsolutePath, expectedPath, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsAllowedReleasePageUri(
        Uri? uri,
        string repositoryOwner = UpdateLimits.DefaultRepositoryOwner,
        string repositoryName = UpdateLimits.DefaultRepositoryName)
    {
        if (!IsStrictHttpsUri(uri, out _)
            || !string.Equals(uri!.DnsSafeHost, "github.com", StringComparison.OrdinalIgnoreCase)
            || !HasSafeUrlPath(uri))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(repositoryOwner) || string.IsNullOrWhiteSpace(repositoryName))
        {
            return false;
        }

        string prefix = $"/{repositoryOwner}/{repositoryName}";
        string path = uri.AbsolutePath;
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return path.Length == prefix.Length || path[prefix.Length] == '/';
    }

    public static bool IsAllowedDownloadUri(
        Uri? uri,
        string repositoryOwner = UpdateLimits.DefaultRepositoryOwner,
        string repositoryName = UpdateLimits.DefaultRepositoryName)
    {
        if (!IsStrictHttpsUri(uri, out _) || !HasSafeUrlPath(uri!))
        {
            return false;
        }

        string host = uri!.DnsSafeHost;
        if (string.Equals(host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(repositoryOwner) || string.IsNullOrWhiteSpace(repositoryName))
            {
                return false;
            }

            string expectedPrefix = $"/{repositoryOwner}/{repositoryName}/releases/download/";
            return uri.AbsolutePath.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase);
        }

        foreach (string allowedHost in DownloadAllowedHosts)
        {
            if (!string.Equals(allowedHost, "github.com", StringComparison.OrdinalIgnoreCase)
                && string.Equals(host, allowedHost, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsUriAllowedForScope(
        Uri? uri,
        UpdateUrlScope scope,
        string repositoryOwner = UpdateLimits.DefaultRepositoryOwner,
        string repositoryName = UpdateLimits.DefaultRepositoryName) =>
        scope switch
        {
            UpdateUrlScope.Api => IsAllowedApiUri(uri, repositoryOwner, repositoryName),
            UpdateUrlScope.ReleasePage => IsAllowedReleasePageUri(uri, repositoryOwner, repositoryName),
            UpdateUrlScope.Download => IsAllowedDownloadUri(uri, repositoryOwner, repositoryName),
            _ => false,
        };

    public static bool IsDisallowedIpAddress(IPAddress ip)
    {
        ArgumentNullException.ThrowIfNull(ip);

        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] bytes = ip.GetAddressBytes();
            if (bytes.Length != 4)
            {
                return true;
            }

            if (bytes[0] == 0)
            {
                return true;
            }

            if (bytes[0] == 10)
            {
                return true;
            }

            if (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127)
            {
                return true;
            }

            if (bytes[0] == 127)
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

            if (bytes[0] >= 224)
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

            if (ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.IPv6Loopback))
            {
                return true;
            }

            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast)
            {
                return true;
            }

            if ((bytes[0] & 0xFE) == 0xFC)
            {
                return true;
            }

            if (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x0D && bytes[3] == 0xB8)
            {
                // 2001:db8::/32 documentation prefix.
                return true;
            }

            bool firstTenZero = true;
            for (int i = 0; i < 10; i++)
            {
                if (bytes[i] != 0)
                {
                    firstTenZero = false;
                    break;
                }
            }

            if (firstTenZero && bytes[10] == 0 && bytes[11] == 0)
            {
                // ::/96 (unspecified, loopback, and deprecated IPv4-compatible).
                return true;
            }

            if (firstTenZero && bytes[10] == 0xFF && bytes[11] == 0xFF)
            {
                return IsDisallowedIpAddress(new IPAddress([bytes[12], bytes[13], bytes[14], bytes[15]]));
            }

            return false;
        }

        return true;
    }

    public static async Task ValidateDnsAsync(
        Uri uri,
        Func<string, CancellationToken, Task<IPAddress[]>>? dnsResolver,
        bool useSystemDnsWhenResolverMissing,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (dnsResolver is null && !useSystemDnsWhenResolverMissing)
        {
            return;
        }

        _ = await ResolveAndValidateAddressesAsync(uri.DnsSafeHost, dnsResolver, ct).ConfigureAwait(false);
    }

    public static async Task<HttpResponseMessage> SendWithValidatedRedirectsAsync(
        HttpClient client,
        HttpRequestMessage request,
        UpdateUrlScope scope,
        Func<string, CancellationToken, Task<IPAddress[]>>? dnsResolver = null,
        bool useSystemDnsWhenResolverMissing = true,
        CancellationToken ct = default,
        string repositoryOwner = UpdateLimits.DefaultRepositoryOwner,
        string repositoryName = UpdateLimits.DefaultRepositoryName)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(request);
        if (request.Content is not null)
        {
            throw new NotSupportedException("Request content is not supported for validated redirects.");
        }

        Uri? initialUri = request.RequestUri;
        if (!IsUriAllowedForScope(initialUri, scope, repositoryOwner, repositoryName))
        {
            throw new InvalidOperationException("The update URL is not an allowed GitHub URL.");
        }

        await ValidateDnsAsync(initialUri!, dnsResolver, useSystemDnsWhenResolverMissing, ct).ConfigureAwait(false);

        List<KeyValuePair<string, string[]>> headers = SnapshotHeaders(request.Headers);
        HttpMethod method = request.Method;
        Uri currentUri = initialUri!;
        bool includeSensitiveHeaders = true;
        int redirectCount = 0;

        while (true)
        {
            using var currentRequest = CreateRequest(method, currentUri, headers, includeSensitiveHeaders);
            HttpResponseMessage response = await client
                .SendAsync(currentRequest, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);

            if (response.RequestMessage?.RequestUri is Uri responseUri && !responseUri.Equals(currentUri))
            {
                response.Dispose();
                throw new InvalidOperationException("Automatic redirects are not permitted.");
            }

            if (!IsRedirectStatus(response.StatusCode))
            {
                return response;
            }

            Uri? location = response.Headers.Location;
            int statusCode = (int)response.StatusCode;
            response.Dispose();
            if (location is null)
            {
                throw new InvalidOperationException("The update server returned a redirect without a target URL.");
            }

            Uri nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
            if (!IsUriAllowedForScope(nextUri, scope, repositoryOwner, repositoryName))
            {
                throw new InvalidOperationException("The update server tried to redirect to a disallowed URL.");
            }

            await ValidateDnsAsync(nextUri, dnsResolver, useSystemDnsWhenResolverMissing, ct).ConfigureAwait(false);

            redirectCount++;
            if (redirectCount > UpdateLimits.MaxRedirects)
            {
                throw new InvalidOperationException("The update server returned too many redirects.");
            }

            if (!string.Equals(currentUri.DnsSafeHost, nextUri.DnsSafeHost, StringComparison.OrdinalIgnoreCase))
            {
                includeSensitiveHeaders = false;
            }

            if (statusCode == 303
                || ((statusCode == 301 || statusCode == 302)
                    && method != HttpMethod.Get
                    && method != HttpMethod.Head))
            {
                method = HttpMethod.Get;
            }

            currentUri = nextUri;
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
                $"The update response exceeded the maximum allowed size of {maxBytes} bytes.");
        }

        await using Stream stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var output = new MemoryStream();
        byte[] buffer = new byte[16 * 1024];
        long total = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int toRead = (int)Math.Min(buffer.Length, (long)maxBytes + 1 - total);
                int read = await stream.ReadAsync(buffer.AsMemory(0, toRead), ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                throw new InvalidOperationException(
                    $"The update response exceeded the maximum allowed size of {maxBytes} bytes.");
            }

            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }

    public static async Task<byte[]> DownloadToFileWithSha256Async(
        HttpContent content,
        string destinationPartPath,
        long maxBytes,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPartPath);
        if (maxBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBytes));
        }

        long? totalBytes = content.Headers.ContentLength is long declaredLength && declaredLength >= 0
            ? declaredLength
            : null;
        if (totalBytes is long knownTotal && knownTotal > maxBytes)
        {
            throw new InvalidOperationException(
                $"The installer download exceeded the maximum allowed size of {maxBytes} bytes.");
        }

        bool completed = false;
        try
        {
            await using Stream input = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var output = new FileStream(
                destinationPartPath,
                new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    BufferSize = CopyBufferSize,
                    Options = FileOptions.Asynchronous,
                });

            byte[] buffer = new byte[CopyBufferSize];
            long totalRead = 0;
            long lastReportedBytes = 0;
            var sinceReport = Stopwatch.StartNew();
            ReportProgress(progress, totalRead, totalBytes);

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                long remaining = maxBytes - totalRead;
                int toRead = remaining >= buffer.Length
                    ? buffer.Length
                    : (int)remaining + 1;
                int read = await input.ReadAsync(buffer.AsMemory(0, toRead), ct).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                totalRead += read;
                if (totalRead > maxBytes)
                {
                    throw new InvalidOperationException(
                        $"The installer download exceeded the maximum allowed size of {maxBytes} bytes.");
                }

                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                hash.AppendData(buffer, 0, read);

                if (progress is not null
                    && (totalRead - lastReportedBytes >= ProgressReportIntervalBytes
                        || sinceReport.Elapsed >= ProgressReportInterval))
                {
                    ReportProgress(progress, totalRead, totalBytes);
                    lastReportedBytes = totalRead;
                    sinceReport.Restart();
                }
            }

            await output.FlushAsync(ct).ConfigureAwait(false);
            output.Flush(flushToDisk: true);
            byte[] result = hash.GetHashAndReset();
            ReportProgress(progress, totalRead, totalBytes);
            completed = true;
            return result;
        }
        finally
        {
            if (!completed)
            {
                UpdatePathSafety.TryDeleteFile(destinationPartPath);
            }
        }
    }

    private static void ReportProgress(IProgress<UpdateDownloadProgress>? progress, long bytesDownloaded, long? totalBytes)
    {
        if (progress is null)
        {
            return;
        }

        double? fraction = totalBytes is long total && total > 0
            ? Math.Clamp((double)bytesDownloaded / total, 0d, 1d)
            : null;
        progress.Report(new UpdateDownloadProgress(bytesDownloaded, totalBytes, fraction));
    }

    private static async Task<IPAddress[]> ResolveAndValidateAddressesAsync(
        string host,
        Func<string, CancellationToken, Task<IPAddress[]>>? dnsResolver,
        CancellationToken ct)
    {
        IPAddress[] addresses = dnsResolver is not null
            ? await dnsResolver(host, ct).ConfigureAwait(false)
            : await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
        if (addresses is null || addresses.Length == 0)
        {
            throw new InvalidOperationException("The update server host could not be resolved.");
        }

        foreach (IPAddress address in addresses)
        {
            if (IsDisallowedIpAddress(address))
            {
                throw new InvalidOperationException(
                    "The update server resolved to a non-public network address, so the request was blocked.");
            }
        }

        return addresses;
    }

    private static async ValueTask<Stream> ConnectAsync(
        SocketsHttpConnectionContext context,
        Func<string, CancellationToken, Task<IPAddress[]>>? dnsResolver,
        CancellationToken cancellationToken)
    {
        string host = context.DnsEndPoint.Host;
        int port = context.DnsEndPoint.Port;
        IPAddress[] addresses;
        try
        {
            addresses = await ResolveAndValidateAddressesAsync(host, dnsResolver, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or SocketException)
        {
            throw new HttpRequestException(
                "The update server could not be resolved to a public network address.",
                ex);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(DefaultConnectTimeout);
        Exception? lastError = null;

        foreach (IPAddress address in addresses)
        {
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp)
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

        throw new HttpRequestException("Could not connect to the update server.", lastError);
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

        return path.Contains('\\', StringComparison.Ordinal)
            || path.Contains("..", StringComparison.Ordinal)
            || path.Contains("//", StringComparison.Ordinal)
            || path.Contains("%2e", StringComparison.OrdinalIgnoreCase)
            || path.Contains("%2f", StringComparison.OrdinalIgnoreCase)
            || path.Contains("%5c", StringComparison.OrdinalIgnoreCase);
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
        List<KeyValuePair<string, string[]>> headers,
        bool includeSensitiveHeaders)
    {
        var request = new HttpRequestMessage(method, uri);
        foreach (KeyValuePair<string, string[]> header in headers)
        {
            if (!includeSensitiveHeaders && IsSensitiveCrossHostHeader(header.Key))
            {
                continue;
            }

            request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        return request;
    }

    private static bool IsSensitiveCrossHostHeader(string name)
    {
        foreach (string sensitiveHeader in SensitiveCrossHostHeaders)
        {
            if (string.Equals(name, sensitiveHeader, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
