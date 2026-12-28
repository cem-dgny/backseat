using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Backseat.Core.Tests.Infrastructure;
using Backseat.Core.Updates;
using Xunit;

namespace Backseat.Core.Tests.Updates;

public sealed class UpdateNetworkGuardTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose()
    {
        _temp.Dispose();
        GC.SuppressFinalize(this);
    }

    [Theory]
    [InlineData("http://api.github.com/repos/cem-dgny/backseat/releases")]
    [InlineData("https://api.github.com:8443/repos/cem-dgny/backseat/releases")]
    [InlineData("https://user:pass@api.github.com/repos/cem-dgny/backseat/releases")]
    [InlineData("https://user@api.github.com/repos/cem-dgny/backseat/releases")]
    [InlineData("https://127.0.0.1/repos/cem-dgny/backseat/releases")]
    [InlineData("https://[::1]/repos/cem-dgny/backseat/releases")]
    [InlineData("https://api.github.com./repos/cem-dgny/backseat/releases")]
    [InlineData("https://evil.com/repos/cem-dgny/backseat/releases")]
    [InlineData("https://api.github.com.evil.com/repos/cem-dgny/backseat/releases")]
    [InlineData("https://api.github.com@evil.com/repos/cem-dgny/backseat/releases")]
    [InlineData("ftp://api.github.com/repos/cem-dgny/backseat/releases")]
    [InlineData("https://api.github.com/repos/attacker/evil/releases")]
    [InlineData("https://api.github.com/repos/cem-dgny/backseat/releases/tags")]
    [InlineData("https://api.github.com/repos/cem-dgny/backseat/issues")]
    [InlineData("https://api.github.com/repos/cem-dgny/backseat/releases/")]
    [InlineData("https://api.github.com/repos/cem-dgny/backseat/releases/%2e%2e/evil")]
    [InlineData("https://api.github.com/repos/cem-dgny/backseat/releases%2f..%2fevil")]
    public void IsAllowedApiUri_rejects_unsafe_urls(string url)
    {
        Assert.True(Uri.TryCreate(url, UriKind.Absolute, out Uri? uri));
        Assert.False(UpdateNetworkGuard.IsAllowedApiUri(uri));
    }

    [Theory]
    [InlineData("https://api.github.com/repos/cem-dgny/backseat/releases?per_page=15")]
    [InlineData("https://api.github.com:443/repos/cem-dgny/backseat/releases")]
    public void IsAllowedApiUri_accepts_canonical_api_urls(string url)
    {
        Assert.True(Uri.TryCreate(url, UriKind.Absolute, out Uri? uri));
        Assert.True(UpdateNetworkGuard.IsAllowedApiUri(uri));
    }

    [Theory]
    [InlineData("https://github.com/cem-dgny/backseat/releases/tag/v0.2.0", true)]
    [InlineData("https://github.com/cem-dgny/backseat/releases/download/v0.2.0/Backseat-v0.2.0-Setup.exe", true)]
    [InlineData("https://github.com/cem-dgny/backseat", true)]
    [InlineData("https://github.com/ceM-dGny/Backseat/releases", true)]
    [InlineData("https://github.com/cem-dgny/backseat-evil/releases", false)]
    [InlineData("https://github.com/other/backseat/releases", false)]
    [InlineData("https://github.com/cem-dgny/backseat2", false)]
    [InlineData("https://github.com/", false)]
    [InlineData("https://raw.githubusercontent.com/cem-dgny/backseat/main/README.md", false)]
    [InlineData("https://github.com./cem-dgny/backseat/releases", false)]
    [InlineData("http://github.com/cem-dgny/backseat/releases", false)]
    [InlineData("https://github.com:444/cem-dgny/backseat/releases", false)]
    [InlineData("https://user@github.com/cem-dgny/backseat/releases", false)]
    [InlineData("https://github.com/attacker/evil/releases/tag/v0.2.0", false)]
    [InlineData("https://github.com/cem-dgny/backseat/%2e%2e/evil", false)]
    [InlineData("https://github.com/cem-dgny/backseat/%2E%2E/evil", false)]
    [InlineData("https://github.com/cem-dgny/backseat/%2fevil", false)]
    [InlineData("https://github.com/cem-dgny/backseat/%5cevil", false)]
    [InlineData("https://github.com/cem-dgny/backseat//evil", false)]
    [InlineData("https://github.com/cem-dgny/backseat/../evil", false)]
    [InlineData("https://github.com/cem-dgny/backseat\\evil", false)]
    public void IsAllowedReleasePageUri_enforces_host_and_repository_path(string url, bool expected)
    {
        Assert.True(Uri.TryCreate(url, UriKind.Absolute, out Uri? uri));
        Assert.Equal(expected, UpdateNetworkGuard.IsAllowedReleasePageUri(uri));
    }

    [Theory]
    [InlineData("https://github.com/cem-dgny/backseat/releases/download/v0.2.0/Backseat-v0.2.0-Setup.exe", true)]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset/1/2", true)]
    [InlineData("https://release-assets.githubusercontent.com/some/path", true)]
    [InlineData("https://github-releases.githubusercontent.com/some/path", true)]
    [InlineData("https://api.github.com/repos/cem-dgny/backseat/releases", false)]
    [InlineData("https://codeload.github.com/cem-dgny/backseat/zip/refs/tags/v0.2.0", false)]
    [InlineData("https://raw.githubusercontent.com/cem-dgny/backseat/main/file", false)]
    [InlineData("https://github.com.evil.com/cem-dgny/backseat/file", false)]
    [InlineData("https://evil.com/cem-dgny/backseat/file", false)]
    [InlineData("https://127.0.0.1/file", false)]
    [InlineData("http://github.com/cem-dgny/backseat/file", false)]
    [InlineData("https://github.com./cem-dgny/backseat/file", false)]
    [InlineData("https://github.com/attacker/evil/releases/download/v1.0.0/Backseat-v1.0.0-Setup.exe", false)]
    [InlineData("https://github.com/cem-dgny/backseat/releases/download-evil/Backseat-v0.2.0-Setup.exe", false)]
    [InlineData("https://github.com/cem-dgny/backseat/releases/download", false)]
    [InlineData("https://github.com/cem-dgny/backseat/%2e%2e/evil/Backseat-v0.2.0-Setup.exe", false)]
    [InlineData("https://github.com/cem-dgny/backseat/releases/download/v0.2.0/%2e%2e/evil.exe", false)]
    [InlineData("https://github.com/cem-dgny/backseat/releases/download/v0.2.0/%2fevil.exe", false)]
    [InlineData("https://github.com/cem-dgny/backseat/releases/download/v0.2.0/%5cevil.exe", false)]
    [InlineData("https://github.com/cem-dgny/backseat/releases/download/v0.2.0//evil.exe", false)]
    [InlineData("https://github.com/cem-dgny/backseat/releases/download/v0.2.0/../evil.exe", false)]
    [InlineData("https://github.com/cem-dgny/backseat/releases/download/v0.2.0/evil\\file.exe", false)]
    public void IsAllowedDownloadUri_enforces_exact_host_allowlist(string url, bool expected)
    {
        Assert.True(Uri.TryCreate(url, UriKind.Absolute, out Uri? uri));
        Assert.Equal(expected, UpdateNetworkGuard.IsAllowedDownloadUri(uri));
    }

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("0.1.2.3")]
    [InlineData("10.0.0.1")]
    [InlineData("10.255.255.255")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.1.1")]
    [InlineData("100.64.0.1")]
    [InlineData("100.127.255.255")]
    [InlineData("127.0.0.1")]
    [InlineData("127.1.2.3")]
    [InlineData("169.254.169.254")]
    [InlineData("224.0.0.1")]
    [InlineData("239.255.255.255")]
    [InlineData("255.255.255.255")]
    [InlineData("192.0.2.10")]
    [InlineData("198.18.0.1")]
    [InlineData("198.19.255.254")]
    [InlineData("198.51.100.7")]
    [InlineData("203.0.113.9")]
    [InlineData("240.0.0.1")]
    [InlineData("::")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("fc00::1")]
    [InlineData("fd12:3456:789a::1")]
    [InlineData("ff02::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:10.0.0.5")]
    [InlineData("::ffff:192.168.0.1")]
    [InlineData("2001:db8::1")]
    public void IsDisallowedIpAddress_rejects_non_public_addresses(string address)
    {
        Assert.True(UpdateNetworkGuard.IsDisallowedIpAddress(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("1.1.1.1")]
    [InlineData("93.184.216.34")]
    [InlineData("172.32.0.1")]
    [InlineData("100.63.255.255")]
    [InlineData("100.128.0.1")]
    [InlineData("192.169.0.1")]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("2001:4860:4860::8888")]
    public void IsDisallowedIpAddress_allows_public_addresses(string address)
    {
        Assert.False(UpdateNetworkGuard.IsDisallowedIpAddress(IPAddress.Parse(address)));
    }

    [Fact]
    public void IsDisallowedIpAddress_rejects_null()
    {
        Assert.Throws<ArgumentNullException>(() => UpdateNetworkGuard.IsDisallowedIpAddress(null!));
    }

    [Fact]
    public void CreateHandler_disables_automatic_redirects_cookies_and_enables_decompression()
    {
        using SocketsHttpHandler handler = UpdateNetworkGuard.CreateHandler();

        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
        Assert.True(handler.AutomaticDecompression.HasFlag(DecompressionMethods.GZip));
        Assert.True(handler.AutomaticDecompression.HasFlag(DecompressionMethods.Deflate));
    }

    [Fact]
    public async Task SendWithValidatedRedirects_follows_allowed_redirect_manually()
    {
        const string startUrl = "https://github.com/cem-dgny/backseat/releases/download/v0.2.0/Backseat-v0.2.0-Setup.exe";
        const string redirectUrl = "https://objects.githubusercontent.com/github-production-release-asset/1/2";
        var handler = new StubHttpMessageHandler(request =>
        {
            if (request.RequestUri!.AbsoluteUri == startUrl)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri(redirectUrl, UriKind.Absolute);
                return redirect;
            }

            if (request.RequestUri.AbsoluteUri == redirectUrl)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("payload"),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.BadGateway);
        });
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, startUrl);

        using HttpResponseMessage response = await UpdateNetworkGuard.SendWithValidatedRedirectsAsync(
            client,
            request,
            UpdateUrlScope.Download,
            dnsResolver: null,
            useSystemDnsWhenResolverMissing: false);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("payload", await response.Content.ReadAsStringAsync());
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(startUrl, handler.Requests[0].RequestUri.AbsoluteUri);
        Assert.Equal(redirectUrl, handler.Requests[1].RequestUri.AbsoluteUri);
    }

    [Theory]
    [InlineData(HttpStatusCode.MovedPermanently)]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.SeeOther)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    [InlineData(HttpStatusCode.PermanentRedirect)]
    public async Task SendWithValidatedRedirects_handles_all_redirect_status_codes(HttpStatusCode redirectStatus)
    {
        const string startUrl = "https://api.github.com/repos/cem-dgny/backseat/releases";
        const string nextUrl = "https://api.github.com/repos/cem-dgny/backseat/releases?page=2";
        var handler = new StubHttpMessageHandler(request =>
        {
            if (request.RequestUri!.AbsoluteUri == startUrl)
            {
                var redirect = new HttpResponseMessage(redirectStatus);
                redirect.Headers.Location = new Uri(nextUrl, UriKind.Absolute);
                return redirect;
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, startUrl);

        using HttpResponseMessage response = await UpdateNetworkGuard.SendWithValidatedRedirectsAsync(
            client,
            request,
            UpdateUrlScope.Api,
            dnsResolver: null,
            useSystemDnsWhenResolverMissing: false);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task SendWithValidatedRedirects_resolves_relative_location_against_current_uri()
    {
        const string startUrl = "https://github.com/cem-dgny/backseat/releases/latest";
        const string expectedUrl = "https://github.com/cem-dgny/backseat/releases/tag/v0.2.0";
        var handler = new StubHttpMessageHandler(request =>
        {
            if (request.RequestUri!.AbsoluteUri == startUrl)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("/cem-dgny/backseat/releases/tag/v0.2.0", UriKind.Relative);
                return redirect;
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, startUrl);

        using HttpResponseMessage response = await UpdateNetworkGuard.SendWithValidatedRedirectsAsync(
            client,
            request,
            UpdateUrlScope.ReleasePage,
            dnsResolver: null,
            useSystemDnsWhenResolverMissing: false);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expectedUrl, handler.Requests[1].RequestUri.AbsoluteUri);
    }

    [Theory]
    [InlineData("https://evil.com/steal")]
    [InlineData("http://github.com/cem-dgny/backseat/releases/download/v0.2.0/file.bin")]
    [InlineData("https://127.0.0.1/file.bin")]
    [InlineData("https://github.com@evil.com/steal")]
    public async Task SendWithValidatedRedirects_blocks_disallowed_redirect_without_following(string location)
    {
        var handler = new StubHttpMessageHandler(_ =>
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri(location, UriKind.Absolute);
            return redirect;
        });
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            "https://github.com/cem-dgny/backseat/releases/download/v0.2.0/file.bin");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            UpdateNetworkGuard.SendWithValidatedRedirectsAsync(
                client,
                request,
                UpdateUrlScope.Download,
                dnsResolver: null,
                useSystemDnsWhenResolverMissing: false));

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task SendWithValidatedRedirects_rejects_redirect_without_location()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Found));
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            "https://api.github.com/repos/cem-dgny/backseat/releases");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            UpdateNetworkGuard.SendWithValidatedRedirectsAsync(
                client,
                request,
                UpdateUrlScope.Api,
                dnsResolver: null,
                useSystemDnsWhenResolverMissing: false));
    }

    [Fact]
    public async Task SendWithValidatedRedirects_rejects_handler_that_followed_redirect_itself()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://evil.com/redirected"),
        });
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            "https://api.github.com/repos/cem-dgny/backseat/releases");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            UpdateNetworkGuard.SendWithValidatedRedirectsAsync(
                client,
                request,
                UpdateUrlScope.Api,
                dnsResolver: null,
                useSystemDnsWhenResolverMissing: false));
    }

    [Fact]
    public async Task SendWithValidatedRedirects_enforces_max_redirects()
    {
        const string url = "https://api.github.com/repos/cem-dgny/backseat/releases";
        var handler = new StubHttpMessageHandler(_ =>
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri(url, UriKind.Absolute);
            return redirect;
        });
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            UpdateNetworkGuard.SendWithValidatedRedirectsAsync(
                client,
                request,
                UpdateUrlScope.Api,
                dnsResolver: null,
                useSystemDnsWhenResolverMissing: false));

        Assert.Equal(UpdateLimits.MaxRedirects + 1, handler.Requests.Count);
    }

    [Fact]
    public async Task SendWithValidatedRedirects_blocks_private_dns_resolution_for_initial_url()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            "https://api.github.com/repos/cem-dgny/backseat/releases");
        var resolverCalls = new List<string>();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            UpdateNetworkGuard.SendWithValidatedRedirectsAsync(
                client,
                request,
                UpdateUrlScope.Api,
                dnsResolver: (host, _) =>
                {
                    resolverCalls.Add(host);
                    return Task.FromResult(new[] { IPAddress.Parse("10.0.0.8") });
                },
                useSystemDnsWhenResolverMissing: false));

        Assert.Equal(new[] { "api.github.com" }, resolverCalls);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task SendWithValidatedRedirects_blocks_private_dns_resolution_for_redirect_target()
    {
        const string startUrl = "https://github.com/cem-dgny/backseat/releases/download/v0.2.0/file.bin";
        const string nextUrl = "https://objects.githubusercontent.com/asset";
        var handler = new StubHttpMessageHandler(_ =>
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri(nextUrl, UriKind.Absolute);
            return redirect;
        });
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, startUrl);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            UpdateNetworkGuard.SendWithValidatedRedirectsAsync(
                client,
                request,
                UpdateUrlScope.Download,
                dnsResolver: (host, _) => Task.FromResult(
                    string.Equals(host, "objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
                        ? new[] { IPAddress.Parse("192.168.10.20") }
                        : new[] { IPAddress.Parse("93.184.216.34") }),
                useSystemDnsWhenResolverMissing: false));

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task SendWithValidatedRedirects_allows_public_dns_resolution()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            "https://api.github.com/repos/cem-dgny/backseat/releases");

        using HttpResponseMessage response = await UpdateNetworkGuard.SendWithValidatedRedirectsAsync(
            client,
            request,
            UpdateUrlScope.Api,
            dnsResolver: (_, _) => Task.FromResult(new[] { IPAddress.Parse("140.82.112.6") }),
            useSystemDnsWhenResolverMissing: false);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task ValidateDnsAsync_rejects_empty_resolver_result()
    {
        var uri = new Uri(
            "https://api.github.com/repos/cem-dgny/backseat/releases",
            UriKind.Absolute);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            UpdateNetworkGuard.ValidateDnsAsync(
                uri,
                (_, _) => Task.FromResult(Array.Empty<IPAddress>()),
                useSystemDnsWhenResolverMissing: false,
                CancellationToken.None));
    }

    [Fact]
    public async Task CreateHandler_connect_callback_fails_closed_for_empty_or_private_dns()
    {
        IPAddress[][] results =
        [
            Array.Empty<IPAddress>(),
            [IPAddress.Parse("10.0.0.5")],
        ];

        foreach (IPAddress[] addresses in results)
        {
            using SocketsHttpHandler handler = UpdateNetworkGuard.CreateHandler(
                (_, _) => Task.FromResult(addresses));
            handler.UseProxy = false;
            using var client = new HttpClient(handler);

            await Assert.ThrowsAsync<HttpRequestException>(() =>
                client.GetAsync("https://api.github.com/repos/cem-dgny/backseat/releases"));
        }
    }

    [Fact]
    public async Task SendWithValidatedRedirects_skips_dns_when_no_resolver_and_system_dns_disabled()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            "https://api.github.com/repos/cem-dgny/backseat/releases");

        using HttpResponseMessage response = await UpdateNetworkGuard.SendWithValidatedRedirectsAsync(
            client,
            request,
            UpdateUrlScope.Api,
            dnsResolver: null,
            useSystemDnsWhenResolverMissing: false);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task SendWithValidatedRedirects_strips_sensitive_headers_on_cross_host_redirect()
    {
        const string startUrl = "https://github.com/cem-dgny/backseat/releases/download/v0.2.0/file.bin";
        const string nextUrl = "https://release-assets.githubusercontent.com/asset";
        var handler = new StubHttpMessageHandler(request =>
        {
            if (request.RequestUri!.AbsoluteUri == startUrl)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri(nextUrl, UriKind.Absolute);
                return redirect;
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, startUrl);
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer secret-token");
        request.Headers.TryAddWithoutValidation("Cookie", "session=abc");
        request.Headers.TryAddWithoutValidation("User-Agent", "Backseat/0.2.0");
        request.Headers.TryAddWithoutValidation("X-Custom", "kept");

        using HttpResponseMessage response = await UpdateNetworkGuard.SendWithValidatedRedirectsAsync(
            client,
            request,
            UpdateUrlScope.Download,
            dnsResolver: null,
            useSystemDnsWhenResolverMissing: false);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("Bearer secret-token", handler.Requests[0].GetHeaderValue("Authorization"));
        Assert.Equal("session=abc", handler.Requests[0].GetHeaderValue("Cookie"));
        Assert.False(handler.Requests[1].HasHeader("Authorization"));
        Assert.False(handler.Requests[1].HasHeader("Cookie"));
        Assert.Equal("Backseat/0.2.0", handler.Requests[1].GetHeaderValue("User-Agent"));
        Assert.Equal("kept", handler.Requests[1].GetHeaderValue("X-Custom"));
    }

    [Fact]
    public async Task SendWithValidatedRedirects_strips_if_none_match_and_proxy_authorization_cross_host()
    {
        const string startUrl = "https://github.com/cem-dgny/backseat/releases/download/v0.2.0/file.bin";
        const string nextUrl = "https://objects.githubusercontent.com/asset";
        var handler = new StubHttpMessageHandler(request =>
        {
            if (request.RequestUri!.AbsoluteUri == startUrl)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri(nextUrl, UriKind.Absolute);
                return redirect;
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, startUrl);
        request.Headers.TryAddWithoutValidation("If-None-Match", "\"etag-1\"");
        request.Headers.TryAddWithoutValidation("Proxy-Authorization", "Basic secret");
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer token");
        request.Headers.TryAddWithoutValidation("Cookie", "session=abc");
        request.Headers.TryAddWithoutValidation("User-Agent", "Backseat/0.2.0");

        using HttpResponseMessage response = await UpdateNetworkGuard.SendWithValidatedRedirectsAsync(
            client,
            request,
            UpdateUrlScope.Download,
            dnsResolver: null,
            useSystemDnsWhenResolverMissing: false);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("\"etag-1\"", handler.Requests[0].GetHeaderValue("If-None-Match"));
        Assert.Equal("Basic secret", handler.Requests[0].GetHeaderValue("Proxy-Authorization"));
        Assert.False(handler.Requests[1].HasHeader("If-None-Match"));
        Assert.False(handler.Requests[1].HasHeader("Proxy-Authorization"));
        Assert.False(handler.Requests[1].HasHeader("Authorization"));
        Assert.False(handler.Requests[1].HasHeader("Cookie"));
        Assert.Equal("Backseat/0.2.0", handler.Requests[1].GetHeaderValue("User-Agent"));
    }

    [Fact]
    public async Task SendWithValidatedRedirects_keeps_sensitive_headers_on_same_host_redirect()
    {
        const string startUrl = "https://api.github.com/repos/cem-dgny/backseat/releases";
        const string nextUrl = "https://api.github.com/repos/cem-dgny/backseat/releases?page=2";
        var handler = new StubHttpMessageHandler(request =>
        {
            if (request.RequestUri!.AbsoluteUri == startUrl)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri(nextUrl, UriKind.Absolute);
                return redirect;
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, startUrl);
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer same-host");
        request.Headers.TryAddWithoutValidation("Cookie", "session=keep");

        using HttpResponseMessage response = await UpdateNetworkGuard.SendWithValidatedRedirectsAsync(
            client,
            request,
            UpdateUrlScope.Api,
            dnsResolver: null,
            useSystemDnsWhenResolverMissing: false);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Bearer same-host", handler.Requests[1].GetHeaderValue("Authorization"));
        Assert.Equal("session=keep", handler.Requests[1].GetHeaderValue("Cookie"));
    }

    [Fact]
    public async Task ReadBytesBoundedAsync_reads_exact_limit()
    {
        byte[] payload = Encoding.UTF8.GetBytes("0123456789");
        using var content = new ByteArrayContent(payload);

        byte[] result = await UpdateNetworkGuard.ReadBytesBoundedAsync(content, payload.Length);

        Assert.Equal(payload, result);
    }

    [Fact]
    public async Task ReadBytesBoundedAsync_rejects_declared_oversized_content()
    {
        using var content = new ByteArrayContent(new byte[20]);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            UpdateNetworkGuard.ReadBytesBoundedAsync(content, 10));
    }

    [Fact]
    public async Task ReadBytesBoundedAsync_enforces_limit_while_streaming_without_content_length()
    {
        using var content = new NoLengthContent(new byte[11]);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            UpdateNetworkGuard.ReadBytesBoundedAsync(content, 10));
    }

    [Fact]
    public async Task ReadBytesBoundedAsync_rejects_oversized_stream_even_when_content_length_lies()
    {
        var content = new LyingLengthContent(new byte[20], declaredLength: 5);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            UpdateNetworkGuard.ReadBytesBoundedAsync(content, 10));
    }

    [Fact]
    public async Task DownloadToFileWithSha256Async_writes_file_hashes_and_reports_progress()
    {
        byte[] payload = new byte[200 * 1024];
        new Random(42).NextBytes(payload);
        string partPath = _temp.Combine("download.part");
        var progress = new RecordingProgress();
        using var content = new ByteArrayContent(payload);

        byte[] hash = await UpdateNetworkGuard.DownloadToFileWithSha256Async(
            content,
            partPath,
            UpdateLimits.MaxInstallerBytes,
            progress);

        Assert.Equal(SHA256.HashData(payload), hash);
        Assert.Equal(32, hash.Length);
        Assert.Equal(payload, await File.ReadAllBytesAsync(partPath));
        Assert.NotEmpty(progress.Reports);
        Assert.Equal(0, progress.Reports[0].BytesDownloaded);
        UpdateDownloadProgress last = progress.Reports[^1];
        Assert.Equal(payload.Length, last.BytesDownloaded);
        Assert.Equal(payload.Length, last.TotalBytes);
        Assert.Equal(1.0, last.Fraction);
        Assert.True(progress.Reports.Count < payload.Length);
    }

    [Fact]
    public async Task DownloadToFileWithSha256Async_handles_unknown_total_length()
    {
        byte[] payload = Encoding.UTF8.GetBytes("no-length-body");
        string partPath = _temp.Combine("unknown.part");
        var progress = new RecordingProgress();
        using var content = new NoLengthContent(payload);

        byte[] hash = await UpdateNetworkGuard.DownloadToFileWithSha256Async(
            content,
            partPath,
            UpdateLimits.MaxInstallerBytes,
            progress);

        Assert.Equal(SHA256.HashData(payload), hash);
        Assert.Equal(payload, await File.ReadAllBytesAsync(partPath));
        Assert.All(progress.Reports, report =>
        {
            Assert.Null(report.TotalBytes);
            Assert.Null(report.Fraction);
        });
    }

    [Fact]
    public async Task DownloadToFileWithSha256Async_rejects_oversized_download_and_deletes_partial_file()
    {
        byte[] payload = new byte[11];
        string partPath = _temp.Combine("oversized.part");
        using var content = new NoLengthContent(payload);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            UpdateNetworkGuard.DownloadToFileWithSha256Async(
                content,
                partPath,
                maxBytes: 10,
                progress: null));

        Assert.False(File.Exists(partPath));
    }

    [Fact]
    public async Task DownloadToFileWithSha256Async_rejects_declared_oversized_content_without_creating_file()
    {
        string partPath = _temp.Combine("declared-oversized.part");
        using var content = new ByteArrayContent(new byte[11]);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            UpdateNetworkGuard.DownloadToFileWithSha256Async(
                content,
                partPath,
                maxBytes: 10,
                progress: null));

        Assert.False(File.Exists(partPath));
    }

    private sealed class LyingLengthContent : HttpContent
    {
        private readonly byte[] _payload;

        public LyingLengthContent(byte[] payload, long declaredLength)
        {
            _payload = payload;
            Headers.ContentLength = declaredLength;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(_payload, 0, _payload.Length);

        protected override bool TryComputeLength(out long length)
        {
            length = 5;
            return true;
        }
    }
}
