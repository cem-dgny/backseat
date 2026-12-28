using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using Backseat.Core.Contracts;
using Backseat.Core.Poe2;
using Backseat.Core.Storage;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Poe2;

public sealed class Pob2LinkFetcherTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 26, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("https://pobb.in/AbCd1234", "AbCd1234")]
    [InlineData("https://pobb.in/AbCd1234/", "AbCd1234")]
    [InlineData("https://pobb.in/AbCd1234/raw", "AbCd1234")]
    [InlineData("https://pobb.in/AbCd1234/raw/", "AbCd1234")]
    [InlineData("  https://pobb.in/a_b-1234/RAW  ", "a_b-1234")]
    [InlineData("HTTPS://POBB.IN/ZzYy_9876", "ZzYy_9876")]
    [InlineData("https://pobb.in/abcd", "abcd")]
    public void TryParsePobbInSlug_accepts_valid_https_pobb_in_links(string input, string expectedSlug)
    {
        Assert.True(Pob2LinkFetcher.TryParsePobbInSlug(input, out string slug));
        Assert.Equal(expectedSlug, slug);
        Assert.Equal($"https://pobb.in/{expectedSlug}/raw", Pob2LinkFetcher.BuildCanonicalRawUri(slug).AbsoluteUri);
    }

    [Fact]
    public void TryParsePobbInSlug_accepts_64_char_slug_and_rejects_65_char_slug()
    {
        string slug64 = new('A', 64);
        string slug65 = new('A', 65);

        Assert.True(Pob2LinkFetcher.TryParsePobbInSlug($"https://pobb.in/{slug64}", out string parsed));
        Assert.Equal(slug64, parsed);
        Assert.False(Pob2LinkFetcher.TryParsePobbInSlug($"https://pobb.in/{slug65}", out _));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("http://pobb.in/AbCd1234")]
    [InlineData("http://pobb.in/AbCd1234/raw")]
    [InlineData("https://evil.com/AbCd1234")]
    [InlineData("https://sub.pobb.in/AbCd1234")]
    [InlineData("https://www.pobb.in/AbCd1234")]
    [InlineData("https://pobb.in.evil.com/AbCd1234")]
    [InlineData("https://pobb.in@evil.com/AbCd1234")]
    [InlineData("https://user@pobb.in/AbCd1234")]
    [InlineData("https://127.0.0.1/AbCd1234")]
    [InlineData("https://localhost/AbCd1234")]
    [InlineData("https://[::1]/AbCd1234")]
    [InlineData("https://pobb.in:443/AbCd1234")]
    [InlineData("https://pobb.in:8443/AbCd1234")]
    [InlineData("https://pobb.in/AbCd1234?foo=bar")]
    [InlineData("https://pobb.in/AbCd1234/raw?x=1")]
    [InlineData("https://pobb.in/AbCd1234#fragment")]
    [InlineData("https://pobb.in/../etc/passwd")]
    [InlineData("https://pobb.in/AbCd1234/../other")]
    [InlineData("https://pobb.in/AbCd%2fraw")]
    [InlineData("https://pobb.in\\AbCd1234")]
    [InlineData("https://pobb.in/abc")]
    [InlineData("https://pobb.in/raw")]
    [InlineData("https://pobb.in/AbCd1234/other")]
    [InlineData("https://pobb.in/AbCd1234//raw")]
    [InlineData("https://pobb.in/AbCd 1234")]
    [InlineData("https://pobb.in/abcd\n")]
    [InlineData("https://pobb.in/abcd\r\n")]
    [InlineData("ftp://pobb.in/AbCd1234")]
    [InlineData("pobb.in/AbCd1234")]
    [InlineData("eNrtWdtu2zAM")]
    public void TryParsePobbInSlug_rejects_non_allowlisted_and_malicious_inputs(string input)
    {
        Assert.False(Pob2LinkFetcher.TryParsePobbInSlug(input, out string slug));
        Assert.Equal(string.Empty, slug);
    }

    [Fact]
    public void BuildCanonicalRawUri_rejects_trailing_newline_and_invalid_slugs()
    {
        Assert.Throws<ArgumentException>(() => Pob2LinkFetcher.BuildCanonicalRawUri("abcd\n"));
        Assert.Throws<ArgumentException>(() => Pob2LinkFetcher.BuildCanonicalRawUri("abcd\r\n"));
        Assert.Throws<ArgumentException>(() => Pob2LinkFetcher.BuildCanonicalRawUri("abc"));
        Assert.False(Pob2LinkFetcher.TryParsePobbInSlug("https://pobb.in/abcd\n", out _));
    }

    [Fact]
    public async Task FetchShareCodeAsync_fetches_canonical_raw_uri_and_trims_bom_and_whitespace()
    {
        var handler = new StubHttpMessageHandler(_ =>
        {
            byte[] payload = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("  eNrtTestCode1234\r\n")];
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload),
            };
        });
        using var fetcher = new Pob2LinkFetcher(handler);

        string code = await fetcher.FetchShareCodeAsync("  HTTPS://POBB.IN/DeadEye_99  ");

        Assert.Equal("eNrtTestCode1234", code);
        HttpRequestMessage sent = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, sent.Method);
        Assert.Equal("https://pobb.in/DeadEye_99/raw", sent.RequestUri!.AbsoluteUri);
        Assert.Contains("Backseat/", sent.Headers.UserAgent.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://pobb.in/AbCd1234", "http:// links are rejected")]
    [InlineData("https://evil.com/AbCd1234", "https://pobb.in/<id>")]
    [InlineData("https://pobb.in@evil.com/AbCd1234", "https://pobb.in/<id>")]
    [InlineData("https://pobb.in/AbCd1234?token=1", "https://pobb.in/<id>")]
    [InlineData("https://pobb.in/../secret", "https://pobb.in/<id>")]
    public async Task FetchShareCodeAsync_rejects_disallowed_urls_without_making_http_requests(
        string url,
        string expectedFragment)
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var fetcher = new Pob2LinkFetcher(handler);

        Pob2LinkFetchException ex = await Assert.ThrowsAsync<Pob2LinkFetchException>(
            () => fetcher.FetchShareCodeAsync(url));

        Assert.Contains(expectedFragment, ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.MovedPermanently)]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    [InlineData(HttpStatusCode.PermanentRedirect)]
    public async Task FetchShareCodeAsync_rejects_redirects(HttpStatusCode status)
    {
        var handler = new StubHttpMessageHandler(_ =>
        {
            var response = new HttpResponseMessage(status);
            response.Headers.Location = new Uri("https://evil.com/steal");
            return response;
        });
        using var fetcher = new Pob2LinkFetcher(handler);

        Pob2LinkFetchException ex = await Assert.ThrowsAsync<Pob2LinkFetchException>(
            () => fetcher.FetchShareCodeAsync("https://pobb.in/AbCd1234"));

        Assert.Contains("redirect", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task FetchShareCodeAsync_accepts_payload_at_exact_2_mib_limit()
    {
        byte[] exactPayload = new byte[Pob2LinkFetcher.MaxResponseBytes];
        Array.Fill(exactPayload, (byte)'A');

        // Case 1: Content-Length header equals exactly 2 MiB.
        var headerHandler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(exactPayload),
        });
        using var headerFetcher = new Pob2LinkFetcher(headerHandler);
        string headerResult = await headerFetcher.FetchShareCodeAsync("https://pobb.in/ExactHdr");
        Assert.Equal(Pob2LinkFetcher.MaxResponseBytes, headerResult.Length);

        // Case 2: Streaming response with no Content-Length equals exactly 2 MiB.
        var streamHandler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ChunkedStreamContent(Pob2LinkFetcher.MaxResponseBytes),
        });
        using var streamFetcher = new Pob2LinkFetcher(streamHandler);
        string streamResult = await streamFetcher.FetchShareCodeAsync("https://pobb.in/ExactStr");
        Assert.Equal(Pob2LinkFetcher.MaxResponseBytes, streamResult.Length);
    }

    [Fact]
    public async Task FetchShareCodeAsync_rejects_payload_exceeding_2_mib_by_content_length_and_streaming()
    {
        // Case 1: Content-Length header exceeds 2 MiB.
        var headerOversizeHandler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(new byte[Pob2LinkFetcher.MaxResponseBytes + 1]),
        });
        using var headerFetcher = new Pob2LinkFetcher(headerOversizeHandler);

        Pob2LinkFetchException headerEx = await Assert.ThrowsAsync<Pob2LinkFetchException>(
            () => headerFetcher.FetchShareCodeAsync("https://pobb.in/TooBigHdr"));
        Assert.Contains("2 MiB", headerEx.Message, StringComparison.Ordinal);

        // Case 2: Streaming response with no Content-Length exceeds 2 MiB.
        var streamOversizeHandler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ChunkedStreamContent(Pob2LinkFetcher.MaxResponseBytes + 4096),
        });
        using var streamFetcher = new Pob2LinkFetcher(streamOversizeHandler);

        Pob2LinkFetchException streamEx = await Assert.ThrowsAsync<Pob2LinkFetchException>(
            () => streamFetcher.FetchShareCodeAsync("https://pobb.in/TooBigStr"));
        Assert.Contains("2 MiB", streamEx.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FetchShareCodeAsync_handles_404_empty_body_network_error_and_timeout()
    {
        using var notFoundFetcher = new Pob2LinkFetcher(
            new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        Pob2LinkFetchException ex404 = await Assert.ThrowsAsync<Pob2LinkFetchException>(
            () => notFoundFetcher.FetchShareCodeAsync("https://pobb.in/Missing1"));
        Assert.Contains("404", ex404.Message, StringComparison.Ordinal);

        using var emptyFetcher = new Pob2LinkFetcher(
            new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("   \r\n  ", Encoding.UTF8),
            }));
        Pob2LinkFetchException exEmpty = await Assert.ThrowsAsync<Pob2LinkFetchException>(
            () => emptyFetcher.FetchShareCodeAsync("https://pobb.in/Empty123"));
        Assert.Contains("empty", exEmpty.Message, StringComparison.OrdinalIgnoreCase);

        using var networkFetcher = new Pob2LinkFetcher(
            new StubHttpMessageHandler(_ => throw new HttpRequestException("offline")));
        Pob2LinkFetchException exNet = await Assert.ThrowsAsync<Pob2LinkFetchException>(
            () => networkFetcher.FetchShareCodeAsync("https://pobb.in/Offline1"));
        Assert.Contains("Could not reach pobb.in", exNet.Message, StringComparison.Ordinal);

        using var timeoutFetcher = new Pob2LinkFetcher(
            new DelayedHttpMessageHandler(TimeSpan.FromSeconds(5)),
            timeout: TimeSpan.FromMilliseconds(50));
        Pob2LinkFetchException exTimeout = await Assert.ThrowsAsync<Pob2LinkFetchException>(
            () => timeoutFetcher.FetchShareCodeAsync("https://pobb.in/Slow1234"));
        Assert.Contains("did not respond in time", exTimeout.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pob2BuildService_imports_pobb_in_link_end_to_end_and_rejects_disallowed_urls()
    {
        using var temp = new TempDirectory();
        string profiles = temp.CreateDirectory("profiles");
        string xml = MakeBuildXml(91, "Stormweaver");
        string rawShareCode = MakeShareCode(xml);
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(rawShareCode, Encoding.UTF8, "text/plain"),
        });
        using var fetcher = new Pob2LinkFetcher(handler);
        var clock = new FixedClock(BaseTime);
        using var service = new Pob2BuildService(profiles, new AtomicFileStore(), null, clock, fetcher);

        Pob2SyncResult imported = await service.ImportShareCodeAsync("poe2", "https://pobb.in/SparkBuild91");

        Assert.True(imported.Succeeded, imported.ErrorMessage);
        Assert.False(imported.Unchanged);
        Assert.NotNull(imported.Snapshot);
        Assert.Equal("pobb_in", imported.Snapshot!.SourceKind);
        Assert.Equal("pobb.in/SparkBuild91", imported.Snapshot.SourceLabel);
        Assert.Equal(string.Empty, imported.Snapshot.SourcePath);
        Assert.Equal(91, imported.Snapshot.Build.Level);
        Assert.Equal("Stormweaver", imported.Snapshot.Build.AscendClassName);
        Assert.Single(handler.Requests);
        Assert.Equal("https://pobb.in/SparkBuild91/raw", handler.Requests[0].RequestUri!.AbsoluteUri);

        // Non-allowlisted URL is rejected cleanly without touching network or overwriting snapshot.
        Pob2SyncResult rejected = await service.ImportShareCodeAsync("poe2", "https://evil.com/SparkBuild91");
        Assert.False(rejected.Succeeded);
        Assert.Contains("https://pobb.in/<id>", rejected.ErrorMessage, StringComparison.Ordinal);
        Assert.Single(handler.Requests);
        Assert.Equal(91, service.GetSnapshot("poe2")!.Build.Level);

        // HTTP pobb.in link is rejected cleanly.
        Pob2SyncResult rejectedHttp = await service.ImportShareCodeAsync("poe2", "http://pobb.in/SparkBuild91");
        Assert.False(rejectedHttp.Succeeded);
        Assert.Contains("http:// links are rejected", rejectedHttp.ErrorMessage, StringComparison.Ordinal);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Pob2BuildService_does_not_recurse_when_pobb_in_body_is_a_url()
    {
        using var temp = new TempDirectory();
        string profiles = temp.CreateDirectory("profiles");
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("https://pobb.in/Loop9999", Encoding.UTF8, "text/plain"),
        });
        using var fetcher = new Pob2LinkFetcher(handler);
        using var service = new Pob2BuildService(profiles, new AtomicFileStore(), null, new FixedClock(BaseTime), fetcher);

        Pob2SyncResult result = await service.ImportShareCodeAsync("poe2", "https://pobb.in/First1234");

        Assert.False(result.Succeeded);
        Assert.Single(handler.Requests);
    }

    private static string MakeBuildXml(int level, string ascendancy) => $$"""
<PathOfBuilding2>
  <Build level="{{level}}" className="Sorceress" ascendClassName="{{ascendancy}}" mainSocketGroup="1" targetVersion="0_2">
    <PlayerStat stat="Life" value="1800"/>
    <PlayerStat stat="EnergyShield" value="3200"/>
    <PlayerStat stat="FireResist" value="75"/>
    <PlayerStat stat="ColdResist" value="75"/>
    <PlayerStat stat="LightningResist" value="75"/>
    <PlayerStat stat="ChaosResist" value="50"/>
    <PlayerStat stat="CombinedDPS" value="250000"/>
  </Build>
</PathOfBuilding2>
""";

    private static string MakeShareCode(string xml)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            byte[] bytes = Encoding.UTF8.GetBytes(xml);
            zlib.Write(bytes, 0, bytes.Length);
        }

        return Convert.ToBase64String(output.ToArray())
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(_responder(request));
        }
    }

    private sealed class DelayedHttpMessageHandler : HttpMessageHandler
    {
        private readonly TimeSpan _delay;

        public DelayedHttpMessageHandler(TimeSpan delay)
        {
            _delay = delay;
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            await Task.Delay(_delay, cancellationToken).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("late"),
            };
        }
    }

    private sealed class ChunkedStreamContent : HttpContent
    {
        private readonly int _totalBytes;

        public ChunkedStreamContent(int totalBytes)
        {
            _totalBytes = totalBytes;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            byte[] chunk = new byte[8192];
            Array.Fill(chunk, (byte)'A');
            int remaining = _totalBytes;
            while (remaining > 0)
            {
                int write = Math.Min(chunk.Length, remaining);
                stream.Write(chunk, 0, write);
                remaining -= write;
            }

            return Task.CompletedTask;
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class FixedClock : IClock
    {
        public FixedClock(DateTimeOffset utcNow)
        {
            UtcNow = utcNow;
        }

        public double MonotonicSeconds => 0;

        public double UnixSeconds => UtcNow.ToUnixTimeMilliseconds() / 1000.0;

        public DateTimeOffset UtcNow { get; }
    }
}
