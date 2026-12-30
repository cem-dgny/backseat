using System.Net;
using System.Net.Http;
using Backseat.Core.Knowledge;
using Xunit;

namespace Backseat.Core.Tests.Knowledge;

public sealed class Poe2WikiNetworkGuardTests
{
    private const string ApiUrl = "https://www.poe2wiki.net/w/api.php?action=query&format=json";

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
    [InlineData("192.0.0.1")]
    [InlineData("192.0.0.255")]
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
    [InlineData("::ffff:8.8.8.8")]
    [InlineData("64:ff9b::1")]
    [InlineData("64:ff9b::a00:1")]
    [InlineData("64:ff9b:1::1")]
    [InlineData("100::1")]
    [InlineData("2002:c000:0201::1")]
    [InlineData("2001:db8::1")]
    [InlineData("2001::1")]
    [InlineData("2001:2::1")]
    [InlineData("3fff::1")]
    [InlineData("::ffff:0:0:0")]
    [InlineData("::ffff:0:0:1")]
    public void IsDisallowedIpAddress_rejects_non_public_addresses(string address)
    {
        Assert.True(Poe2WikiNetworkGuard.IsDisallowedIpAddress(IPAddress.Parse(address)));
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
        Assert.False(Poe2WikiNetworkGuard.IsDisallowedIpAddress(IPAddress.Parse(address)));
    }

    [Fact]
    public void IsDisallowedIpAddress_rejects_null()
    {
        Assert.Throws<ArgumentNullException>(() => Poe2WikiNetworkGuard.IsDisallowedIpAddress(null!));
    }

    [Fact]
    public void CreateHandler_disables_redirects_cookies_proxy_and_decompression()
    {
        using SocketsHttpHandler handler = Poe2WikiNetworkGuard.CreateHandler();

        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
        Assert.False(handler.UseProxy);
        Assert.Equal(DecompressionMethods.None, handler.AutomaticDecompression);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.5")]
    [InlineData("172.16.4.4")]
    [InlineData("192.168.1.20")]
    [InlineData("169.254.169.254")]
    [InlineData("100.64.0.10")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("fc00::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("64:ff9b::1")]
    [InlineData("2002:c000:0201::1")]
    [InlineData("224.0.0.1")]
    public async Task CreateHandler_connect_callback_fails_closed_for_non_public_dns(
        string address)
    {
        var resolverCalls = new List<string>();
        using SocketsHttpHandler handler = Poe2WikiNetworkGuard.CreateHandler((host, _) =>
        {
            resolverCalls.Add(host);
            return ValueTask.FromResult(new[] { IPAddress.Parse(address) });
        });
        using var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(5),
        };

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(ApiUrl));
        Assert.Equal(new[] { Poe2WikiNetworkGuard.AllowedHost }, resolverCalls);
    }

    [Fact]
    public async Task CreateHandler_connect_callback_fails_closed_for_empty_dns()
    {
        var resolverCalls = new List<string>();
        using SocketsHttpHandler handler = Poe2WikiNetworkGuard.CreateHandler((host, _) =>
        {
            resolverCalls.Add(host);
            return ValueTask.FromResult(Array.Empty<IPAddress>());
        });
        using var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(5),
        };

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(ApiUrl));
        Assert.Equal(new[] { Poe2WikiNetworkGuard.AllowedHost }, resolverCalls);
    }

    [Fact]
    public async Task CreateHandler_connect_callback_fails_closed_for_mixed_public_and_private_dns()
    {
        var resolverCalls = new List<string>();
        using SocketsHttpHandler handler = Poe2WikiNetworkGuard.CreateHandler((host, _) =>
        {
            resolverCalls.Add(host);
            return ValueTask.FromResult(new[]
            {
                IPAddress.Parse("93.184.216.34"),
                IPAddress.Parse("10.0.0.5"),
            });
        });
        using var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(5),
        };

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(ApiUrl));
        Assert.Equal(new[] { Poe2WikiNetworkGuard.AllowedHost }, resolverCalls);
    }

    [Fact]
    public async Task ValidateDnsAsync_rejects_empty_and_private_resolver_results()
    {
        var uri = new Uri(ApiUrl, UriKind.Absolute);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Poe2WikiNetworkGuard.ValidateDnsAsync(
                uri,
                (_, _) => ValueTask.FromResult(Array.Empty<IPAddress>()),
                useSystemDnsWhenResolverMissing: false,
                CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Poe2WikiNetworkGuard.ValidateDnsAsync(
                uri,
                (_, _) => ValueTask.FromResult(new[] { IPAddress.Parse("10.0.0.5") }),
                useSystemDnsWhenResolverMissing: false,
                CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Poe2WikiNetworkGuard.ValidateDnsAsync(
                uri,
                (_, _) => ValueTask.FromResult(new[]
                {
                    IPAddress.Parse("93.184.216.34"),
                    IPAddress.Parse("192.168.1.1"),
                }),
                useSystemDnsWhenResolverMissing: false,
                CancellationToken.None));
    }

    [Fact]
    public async Task ResolveAndValidateAddressesAsync_allows_public_resolution()
    {
        IPAddress[] resolved = await Poe2WikiNetworkGuard.ResolveAndValidateAddressesAsync(
            Poe2WikiNetworkGuard.AllowedHost,
            (_, _) => ValueTask.FromResult(new[] { IPAddress.Parse("93.184.216.34") }),
            CancellationToken.None);

        Assert.Equal(new[] { IPAddress.Parse("93.184.216.34") }, resolved);
    }

    [Fact]
    public async Task ValidateDnsAsync_skips_when_no_resolver_and_system_dns_disabled()
    {
        await Poe2WikiNetworkGuard.ValidateDnsAsync(
            new Uri(ApiUrl, UriKind.Absolute),
            dnsResolver: null,
            useSystemDnsWhenResolverMissing: false,
            CancellationToken.None);
    }

    [Theory]
    [InlineData("https://www.poe2wiki.net/w/api.php", Poe2WikiUrlScope.Api, true)]
    [InlineData(
        "https://www.poe2wiki.net/w/api.php?action=cargoquery&tables=items&format=json",
        Poe2WikiUrlScope.Api,
        true)]
    [InlineData(
        "https://www.poe2wiki.net/w/api.php?action=query&list=search&srsearch=Head%20hunter&format=json",
        Poe2WikiUrlScope.Api,
        true)]
    [InlineData("https://www.poe2wiki.net:443/w/api.php", Poe2WikiUrlScope.Api, true)]
    [InlineData("https://WWW.POE2WIKI.NET/w/api.php", Poe2WikiUrlScope.Api, true)]
    [InlineData(
        "https://www.poe2wiki.net/images/Headhunter_inventory_icon.png",
        Poe2WikiUrlScope.Icon,
        true)]
    [InlineData(
        "https://www.poe2wiki.net/images/thumb/a/ab/Icon.png/64px-Icon.png",
        Poe2WikiUrlScope.Icon,
        true)]
    [InlineData(
        "https://www.poe2wiki.net/wiki/Path_of_Exile_2_Wiki",
        Poe2WikiUrlScope.WikiPage,
        true)]
    [InlineData("http://www.poe2wiki.net/w/api.php", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://evil.com/w/api.php", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://www.poe2wiki.net.evil.com/w/api.php", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://sub.www.poe2wiki.net/w/api.php", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://www.poe2wiki.net./w/api.php", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://user:pass@www.poe2wiki.net/w/api.php", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://user@www.poe2wiki.net/w/api.php", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://www.poe2wiki.net@evil.com/w/api.php", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://www.poe2wiki.net:8443/w/api.php", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://127.0.0.1/w/api.php", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://[::1]/w/api.php", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://www.poe2wiki.net/w/api.php#fragment", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://www.poe2wiki.net/w/api.php#", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://www.poe2wiki.net/w/api.php/../evil", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://www.poe2wiki.net/w/../w/api.php", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://www.poe2wiki.net/w/%2e%2e/api.php", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://www.poe2wiki.net/w/%2E%2E/api.php", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://www.poe2wiki.net/w/%252e%252e/api.php", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://www.poe2wiki.net/w/%2fapi.php", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://www.poe2wiki.net/w/%5capi.php", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://www.poe2wiki.net/w/%252fapi.php", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://www.poe2wiki.net/w/%255capi.php", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://www.poe2wiki.net/w/api.php//evil", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://www.poe2wiki.net/w/./api.php", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://www.poe2wiki.net/images/./icon.png", Poe2WikiUrlScope.Icon, false)]
    [InlineData("https://www.poe2wiki.net/wiki/.", Poe2WikiUrlScope.WikiPage, false)]
    [InlineData(
        "https://www.poe2wiki.net/images/%252525252e%252525252e/icon.png",
        Poe2WikiUrlScope.Icon,
        false)]
    [InlineData(
        "https://www.poe2wiki.net/images/%2525252525252e%2525252525252e/icon.png",
        Poe2WikiUrlScope.Icon,
        false)]
    [InlineData("https://www.poe2wiki.net/w\\api.php", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://www.poe2wiki.net/w/api.php?x=1\n", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://www.poe2wiki.net/w/api.php?x=\u0001", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://www.poe2wiki.net/wiki/Headhunter", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://www.poe2wiki.net/w/api.php", Poe2WikiUrlScope.Icon, false)]
    [InlineData("https://www.poe2wiki.net/images/", Poe2WikiUrlScope.Icon, false)]
    [InlineData("https://www.poe2wiki.net/images", Poe2WikiUrlScope.Icon, false)]
    [InlineData("https://www.poe2wiki.net/w/api.php", Poe2WikiUrlScope.WikiPage, false)]
    [InlineData("https://www.poe2wiki.net/wiki/", Poe2WikiUrlScope.WikiPage, false)]
    [InlineData("https://www.poe2wiki.net/other/path", Poe2WikiUrlScope.Api, false)]
    [InlineData("https://www.poe2wiki.net/", Poe2WikiUrlScope.WikiPage, false)]
    public void IsAllowedUri_enforces_exact_host_and_path_allowlist(
        string url,
        Poe2WikiUrlScope scope,
        bool expected)
    {
        bool allowed = Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            && Poe2WikiNetworkGuard.IsAllowedUri(uri, scope);
        Assert.Equal(expected, allowed);
    }

    [Fact]
    public void Scope_helper_methods_match_IsAllowedUri()
    {
        Uri api = new(ApiUrl, UriKind.Absolute);
        Uri icon = new("https://www.poe2wiki.net/images/icon.png", UriKind.Absolute);
        Uri page = new("https://www.poe2wiki.net/wiki/Headhunter", UriKind.Absolute);

        Assert.True(Poe2WikiNetworkGuard.IsAllowedApiUri(api));
        Assert.False(Poe2WikiNetworkGuard.IsAllowedApiUri(icon));
        Assert.True(Poe2WikiNetworkGuard.IsAllowedIconUri(icon));
        Assert.False(Poe2WikiNetworkGuard.IsAllowedIconUri(api));
        Assert.True(Poe2WikiNetworkGuard.IsAllowedWikiPageUri(page));
        Assert.False(Poe2WikiNetworkGuard.IsAllowedWikiPageUri(api));
    }

    [Fact]
    public async Task SendWithValidatedRedirects_follows_allowed_relative_redirect_manually()
    {
        var handler = new KnowledgeHttpHandler(request =>
        {
            if (request.RequestUri!.AbsoluteUri == ApiUrl)
            {
                return KnowledgeHttp.RedirectRaw(
                    HttpStatusCode.Found,
                    "/w/api.php?action=query&page=2");
            }

            return KnowledgeHttp.OkJson("""{"ok":true}""");
        });
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, ApiUrl);

        using HttpResponseMessage response = await Poe2WikiNetworkGuard.SendWithValidatedRedirectsAsync(
            client,
            request,
            Poe2WikiUrlScope.Api);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(
            "https://www.poe2wiki.net/w/api.php?action=query&page=2",
            handler.Requests[1].RequestUri.AbsoluteUri);
    }

    [Theory]
    [InlineData("https://evil.com/w/api.php")]
    [InlineData("http://www.poe2wiki.net/w/api.php")]
    [InlineData("https://www.poe2wiki.net/images/icon.png")]
    [InlineData("https://www.poe2wiki.net/w/api.php/../evil")]
    [InlineData("//evil.com/w/api.php")]
    [InlineData("https://www.poe2wiki.net/w/api.php?x=%2e%2e")]
    [InlineData("https://www.poe2wiki.net/w/%252e%252e/api.php")]
    [InlineData("https://www.poe2wiki.net/w/api.php\n")]
    [InlineData(" https://www.poe2wiki.net/w/api.php")]
    [InlineData("https://www.poe2wiki.net/w/api.php#frag")]
    [InlineData("https://www.poe2wiki.net/w\\api.php")]
    [InlineData("/w/./api.php")]
    [InlineData("/w/api.php/.")]
    [InlineData("https://www.poe2wiki.net/images/./icon.png")]
    [InlineData("https://www.poe2wiki.net/w/api.php/%2525252525252e%2525252525252e")]
    public async Task SendWithValidatedRedirects_blocks_disallowed_redirect_targets(
        string location)
    {
        var handler = new KnowledgeHttpHandler(_ =>
            KnowledgeHttp.RedirectRaw(HttpStatusCode.Found, location));
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, ApiUrl);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Poe2WikiNetworkGuard.SendWithValidatedRedirectsAsync(
                client,
                request,
                Poe2WikiUrlScope.Api));

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task SendWithValidatedRedirects_rejects_multiple_location_headers()
    {
        var handler = new KnowledgeHttpHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.TryAddWithoutValidation(
                "Location",
                new[]
                {
                    "https://www.poe2wiki.net/w/api.php?x=1",
                    "https://www.poe2wiki.net/w/api.php?x=2",
                });
            return response;
        });
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, ApiUrl);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Poe2WikiNetworkGuard.SendWithValidatedRedirectsAsync(
                client,
                request,
                Poe2WikiUrlScope.Api));

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task SendWithValidatedRedirects_rejects_missing_location()
    {
        var handler = new KnowledgeHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.Found));
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, ApiUrl);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Poe2WikiNetworkGuard.SendWithValidatedRedirectsAsync(
                client,
                request,
                Poe2WikiUrlScope.Api));

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task SendWithValidatedRedirects_enforces_max_three_redirect_hops()
    {
        var handler = new KnowledgeHttpHandler(_ =>
            KnowledgeHttp.RedirectRaw(
                HttpStatusCode.Found,
                "/w/api.php?action=query&page=next"));
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, ApiUrl);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Poe2WikiNetworkGuard.SendWithValidatedRedirectsAsync(
                client,
                request,
                Poe2WikiUrlScope.Api));

        Assert.Equal(Poe2WikiNetworkGuard.MaxRedirects + 1, handler.Requests.Count);
    }

    [Fact]
    public async Task SendWithValidatedRedirects_rejects_handler_that_followed_redirect_itself()
    {
        var handler = new KnowledgeHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://evil.com/redirected"),
        });
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, ApiUrl);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Poe2WikiNetworkGuard.SendWithValidatedRedirectsAsync(
                client,
                request,
                Poe2WikiUrlScope.Api));

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task SendWithValidatedRedirects_rejects_disallowed_initial_uri_without_http()
    {
        var handler = new KnowledgeHttpHandler(_ => KnowledgeHttp.OkJson("{}"));
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://evil.com/w/api.php");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Poe2WikiNetworkGuard.SendWithValidatedRedirectsAsync(
                client,
                request,
                Poe2WikiUrlScope.Api));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task SendWithValidatedRedirects_revalidates_dns_on_each_redirect_hop()
    {
        var handler = new KnowledgeHttpHandler(_ =>
            KnowledgeHttp.RedirectRaw(HttpStatusCode.Found, "/w/api.php?action=query&page=2"));
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, ApiUrl);
        int resolverCalls = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Poe2WikiNetworkGuard.SendWithValidatedRedirectsAsync(
                client,
                request,
                Poe2WikiUrlScope.Api,
                dnsResolver: (_, _) =>
                {
                    resolverCalls++;
                    IPAddress[] result = resolverCalls == 1
                        ? new[] { IPAddress.Parse("93.184.216.34") }
                        : new[] { IPAddress.Parse("10.0.0.5") };
                    return ValueTask.FromResult(result);
                }));

        Assert.Equal(2, resolverCalls);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task ReadBytesBoundedAsync_reads_exact_limit()
    {
        byte[] payload = new byte[10];
        new Random(7).NextBytes(payload);
        using var content = new ByteArrayContent(payload);

        byte[] result = await Poe2WikiNetworkGuard.ReadBytesBoundedAsync(content, payload.Length);

        Assert.Equal(payload, result);
    }

    [Fact]
    public async Task ReadBytesBoundedAsync_rejects_declared_oversized_content()
    {
        using var content = new ByteArrayContent(new byte[20]);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Poe2WikiNetworkGuard.ReadBytesBoundedAsync(content, 10));
    }

    [Fact]
    public async Task ReadBytesBoundedAsync_rejects_oversized_stream_without_content_length()
    {
        using var content = new KnowledgeNoLengthContent(new byte[11]);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Poe2WikiNetworkGuard.ReadBytesBoundedAsync(content, 10));
    }

    [Fact]
    public async Task ReadBytesBoundedAsync_rejects_oversized_stream_when_content_length_lies()
    {
        using var content = new KnowledgeLyingLengthContent(new byte[20], declaredLength: 5);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Poe2WikiNetworkGuard.ReadBytesBoundedAsync(content, 10));
    }

    [Fact]
    public async Task ReadBytesBoundedAsync_rejects_streams_above_512_kb_cap()
    {
        byte[] payload = new byte[Poe2WikiNetworkGuard.MaxApiResponseBytes + 1];
        using var content = new KnowledgeNoLengthContent(payload);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Poe2WikiNetworkGuard.ReadBytesBoundedAsync(
                content,
                Poe2WikiNetworkGuard.MaxApiResponseBytes));
    }

    [Fact]
    public void BuildWikiPageUri_builds_allowed_canonical_page_urls()
    {
        Uri? uri = Poe2WikiNetworkGuard.BuildWikiPageUri("Xesht, We That Are One");

        Assert.NotNull(uri);
        Assert.StartsWith("https://www.poe2wiki.net/wiki/", uri!.AbsoluteUri, StringComparison.Ordinal);
        Assert.True(Poe2WikiNetworkGuard.IsAllowedUri(uri, Poe2WikiUrlScope.WikiPage));
        Assert.Null(Poe2WikiNetworkGuard.BuildWikiPageUri("../evil"));
        Assert.Null(Poe2WikiNetworkGuard.BuildWikiPageUri("bad\\title"));
        Assert.Null(Poe2WikiNetworkGuard.BuildWikiPageUri("."));
    }
}
