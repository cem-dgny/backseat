using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Backseat.Core.Updates;
using Xunit;

namespace Backseat.Core.Tests.Updates;

public sealed class GitHubReleaseClientTests
{
    private const string SetupUrl =
        "https://github.com/cem-dgny/backseat/releases/download/v0.3.0/Backseat-v0.3.0-Setup.exe";

    [Fact]
    public async Task FetchReleasesAsync_sends_expected_headers_and_parses_release()
    {
        JsonObject release = UpdateTestData.ReleaseNode(
            "v0.3.0",
            name: "Backseat v0.3.0",
            body: "Line 1\r\nLine 2\u0001",
            assets:
            [
                UpdateTestData.AssetNode(
                    "Backseat-v0.3.0-Setup.exe",
                    SetupUrl,
                    111),
                UpdateTestData.AssetNode(
                    "Backseat-v0.3.0-win-x64.zip",
                    "https://github.com/cem-dgny/backseat/releases/download/v0.3.0/Backseat-v0.3.0-win-x64.zip",
                    222),
                UpdateTestData.AssetNode(
                    "SHA256SUMS.txt",
                    "https://github.com/cem-dgny/backseat/releases/download/v0.3.0/SHA256SUMS.txt",
                    333),
            ]);
        string json = UpdateTestData.ReleasesJson(release);
        var handler = new StubHttpMessageHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
            response.Headers.ETag = new EntityTagHeaderValue("\"etag-123\"");
            return response;
        });
        using var client = new GitHubReleaseClient(handler, userAgent: "Backseat/9.9.9");

        GitHubReleaseFetchResult result = await client.FetchReleasesAsync("\"old-etag\"");

        Assert.False(result.NotModified);
        Assert.Equal("\"etag-123\"", result.ETag);
        Assert.Equal(json, result.RawJson);
        GitHubReleaseInfo info = Assert.Single(result.Releases);
        Assert.Equal("v0.3.0", info.TagName);
        Assert.Equal(SemVer.Parse("0.3.0"), info.Version);
        Assert.False(info.IsPrerelease);
        Assert.Equal("Backseat v0.3.0", info.Title);
        Assert.Equal("Line 1\nLine 2", info.Body);
        Assert.Equal("https://github.com/cem-dgny/backseat/releases/tag/v0.3.0", info.HtmlUrl.AbsoluteUri);
        Assert.Equal(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), info.PublishedAtUtc);
        Assert.NotNull(info.SetupAsset);
        Assert.Equal("Backseat-v0.3.0-Setup.exe", info.SetupAsset!.Name);
        Assert.Equal(SetupUrl, info.SetupAsset.DownloadUrl.AbsoluteUri);
        Assert.Equal(111, info.SetupAsset.SizeBytes);
        Assert.Equal("Backseat-v0.3.0-win-x64.zip", info.PortableZipAsset!.Name);
        Assert.Equal(222, info.PortableZipAsset.SizeBytes);
        Assert.Equal("SHA256SUMS.txt", info.ChecksumsAsset!.Name);
        Assert.Equal(333, info.ChecksumsAsset.SizeBytes);

        CapturedRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(UpdateLimits.ReleasesApiUrl, request.RequestUri.AbsoluteUri);
        Assert.Contains("application/vnd.github+json", request.GetHeaderValues("Accept"));
        Assert.Equal("2022-11-28", request.GetHeaderValue("X-GitHub-Api-Version"));
        Assert.Equal("Backseat/9.9.9", request.GetHeaderValue("User-Agent"));
        Assert.Equal("\"old-etag\"", request.GetHeaderValue("If-None-Match"));
    }

    [Fact]
    public async Task FetchReleasesAsync_omits_if_none_match_without_etag()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("[]", Encoding.UTF8, "application/json"),
        });
        using var client = new GitHubReleaseClient(handler);

        GitHubReleaseFetchResult result = await client.FetchReleasesAsync(null);

        Assert.Empty(result.Releases);
        CapturedRequest request = Assert.Single(handler.Requests);
        Assert.False(request.HasHeader("If-None-Match"));
        Assert.StartsWith("Backseat/", request.GetHeaderValue("User-Agent"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task FetchReleasesAsync_handles_not_modified_response()
    {
        var handler = new StubHttpMessageHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.NotModified);
            response.Headers.ETag = new EntityTagHeaderValue("\"etag-304\"");
            return response;
        });
        using var client = new GitHubReleaseClient(handler);

        GitHubReleaseFetchResult result = await client.FetchReleasesAsync("\"etag-old\"");

        Assert.True(result.NotModified);
        Assert.Empty(result.Releases);
        Assert.Null(result.RawJson);
        Assert.Equal("\"etag-304\"", result.ETag);
        Assert.Equal("\"etag-old\"", Assert.Single(handler.Requests).GetHeaderValue("If-None-Match"));
    }

    [Fact]
    public async Task FetchReleasesAsync_not_modified_without_etag_echoes_request_etag()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotModified));
        using var client = new GitHubReleaseClient(handler);

        GitHubReleaseFetchResult result = await client.FetchReleasesAsync("\"etag-old\"");

        Assert.True(result.NotModified);
        Assert.Equal("\"etag-old\"", result.ETag);
    }

    [Theory]
    [InlineData("\"etag-1\"")]
    [InlineData("W/\"etag-1\"")]
    [InlineData("etag")]
    public void IsValidETag_accepts_reasonable_header_values(string etag)
    {
        Assert.True(GitHubReleaseClient.IsValidETag(etag));
    }

    [Fact]
    public void IsValidETag_rejects_control_characters_and_oversized_values()
    {
        Assert.False(GitHubReleaseClient.IsValidETag(null));
        Assert.False(GitHubReleaseClient.IsValidETag(string.Empty));
        Assert.False(GitHubReleaseClient.IsValidETag("bad\retag"));
        Assert.False(GitHubReleaseClient.IsValidETag("bad\netag"));
        Assert.False(GitHubReleaseClient.IsValidETag("bad\u0000etag"));
        Assert.False(GitHubReleaseClient.IsValidETag("bad\u001fetag"));
        Assert.False(GitHubReleaseClient.IsValidETag("bad\u007fetag"));
        Assert.False(GitHubReleaseClient.IsValidETag(new string('a', 257)));
        Assert.True(GitHubReleaseClient.IsValidETag(new string('a', 256)));
    }

    [Fact]
    public async Task FetchReleasesAsync_ignores_invalid_cached_etag()
    {
        string[] invalidEtags =
        [
            "bad\retag",
            "bad\netag",
            "bad\u0001etag",
            "bad\u007fetag",
            new string('a', 257),
        ];

        foreach (string invalidEtag in invalidEtags)
        {
            var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[]", Encoding.UTF8, "application/json"),
            });
            using var client = new GitHubReleaseClient(handler);

            await client.FetchReleasesAsync(invalidEtag);

            CapturedRequest request = Assert.Single(handler.Requests);
            Assert.False(request.HasHeader("If-None-Match"));
        }
    }

    [Fact]
    public async Task FetchReleasesAsync_discards_invalid_response_etag()
    {
        string[] invalidResponseEtags =
        [
            "bad\retag",
            "bad\netag",
            "bad\u0001etag",
            "\"" + new string('a', 300) + "\"",
        ];

        foreach (string invalidEtag in invalidResponseEtags)
        {
            var handler = new StubHttpMessageHandler(_ =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("[]", Encoding.UTF8, "application/json"),
                };
                response.Headers.TryAddWithoutValidation("ETag", invalidEtag);
                return response;
            });
            using var client = new GitHubReleaseClient(handler);

            GitHubReleaseFetchResult result = await client.FetchReleasesAsync(null);

            Assert.False(GitHubReleaseClient.IsValidETag(result.ETag));
            Assert.Null(result.ETag);
        }
    }

    [Fact]
    public async Task FetchReleasesAsync_not_modified_with_invalid_response_etag_returns_null()
    {
        var handler = new StubHttpMessageHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.NotModified);
            response.Headers.TryAddWithoutValidation("ETag", "bad\r\ninjected");
            return response;
        });
        using var client = new GitHubReleaseClient(handler);

        GitHubReleaseFetchResult result = await client.FetchReleasesAsync(null);

        Assert.True(result.NotModified);
        Assert.Null(result.ETag);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task FetchReleasesAsync_throws_api_exception_for_error_status(HttpStatusCode statusCode)
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(statusCode));
        using var client = new GitHubReleaseClient(handler);

        GitHubReleaseApiException exception = await Assert.ThrowsAsync<GitHubReleaseApiException>(
            () => client.FetchReleasesAsync(null));

        Assert.Equal(statusCode, exception.StatusCode);
        Assert.False(exception.IsRateLimited);
    }

    [Fact]
    public async Task FetchReleasesAsync_flags_rate_limit_from_remaining_header()
    {
        var handler = new StubHttpMessageHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Forbidden);
            response.Headers.TryAddWithoutValidation("X-RateLimit-Remaining", "0");
            return response;
        });
        using var client = new GitHubReleaseClient(handler);

        GitHubReleaseApiException exception = await Assert.ThrowsAsync<GitHubReleaseApiException>(
            () => client.FetchReleasesAsync(null));

        Assert.Equal(HttpStatusCode.Forbidden, exception.StatusCode);
        Assert.True(exception.IsRateLimited);
    }

    [Fact]
    public async Task FetchReleasesAsync_flags_rate_limit_from_429_status()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        using var client = new GitHubReleaseClient(handler);

        GitHubReleaseApiException exception = await Assert.ThrowsAsync<GitHubReleaseApiException>(
            () => client.FetchReleasesAsync(null));

        Assert.True(exception.IsRateLimited);
    }

    [Fact]
    public async Task FetchReleasesAsync_does_not_flag_plain_forbidden_as_rate_limit()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        using var client = new GitHubReleaseClient(handler);

        GitHubReleaseApiException exception = await Assert.ThrowsAsync<GitHubReleaseApiException>(
            () => client.FetchReleasesAsync(null));

        Assert.False(exception.IsRateLimited);
    }

    [Fact]
    public async Task FetchReleasesAsync_rejects_oversized_releases_json()
    {
        byte[] oversized = new byte[UpdateLimits.MaxReleasesJsonBytes + 1];
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(oversized),
        });
        using var client = new GitHubReleaseClient(handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.FetchReleasesAsync(null));
    }

    [Fact]
    public async Task FetchReleasesAsync_rejects_redirect_to_untrusted_host()
    {
        var handler = new StubHttpMessageHandler(_ =>
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri("https://evil.com/releases", UriKind.Absolute);
            return redirect;
        });
        using var client = new GitHubReleaseClient(handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.FetchReleasesAsync(null));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task FetchReleasesAsync_rejects_invalid_utf8_response()
    {
        byte[] invalidUtf8 = [0xFF, 0xFE, 0xFD];
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(invalidUtf8),
        });
        using var client = new GitHubReleaseClient(handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.FetchReleasesAsync(null));
    }

    [Fact]
    public void ParseReleases_skips_drafts_and_invalid_tags()
    {
        string json = UpdateTestData.ReleasesJson(
            UpdateTestData.ReleaseNode("v0.4.0", draft: true),
            UpdateTestData.ReleaseNode("nightly"),
            UpdateTestData.ReleaseNode("v0.3.0-rc.1", prerelease: true),
            UpdateTestData.ReleaseNode("v0.2.0"),
            UpdateTestData.ReleaseNode("v0.5.0-alpha.1", prerelease: false));

        IReadOnlyList<GitHubReleaseInfo> releases = GitHubReleaseClient.ParseReleases(json);

        Assert.Equal(3, releases.Count);
        Assert.Equal("v0.3.0-rc.1", releases[0].TagName);
        Assert.True(releases[0].IsPrerelease);
        Assert.True(releases[0].Version.IsPrerelease);
        Assert.Equal("v0.2.0", releases[1].TagName);
        Assert.False(releases[1].IsPrerelease);
        Assert.Equal("v0.5.0-alpha.1", releases[2].TagName);
        Assert.False(releases[2].IsPrerelease);
        Assert.True(releases[2].Version.IsPrerelease);
    }

    [Fact]
    public void ParseReleases_uses_tag_name_when_title_missing()
    {
        string json = UpdateTestData.ReleasesJson(UpdateTestData.ReleaseNode("v0.2.0", name: "   "));

        GitHubReleaseInfo release = Assert.Single(GitHubReleaseClient.ParseReleases(json));

        Assert.Equal("v0.2.0", release.Title);
    }

    [Fact]
    public void ParseReleases_matches_release_assets_strictly_and_case_insensitively()
    {
        JsonObject release = UpdateTestData.ReleaseNode(
            "v0.3.0",
            assets:
            [
                UpdateTestData.AssetNode("Backseat-v0.3.0-Setup.exe.sig", "https://github.com/cem-dgny/backseat/releases/download/v0.3.0/Backseat-v0.3.0-Setup.exe.sig", 1),
                UpdateTestData.AssetNode("Backseat-0.3.0-Setup.exe", "https://github.com/cem-dgny/backseat/releases/download/v0.3.0/Backseat-0.3.0-Setup.exe", 2),
                UpdateTestData.AssetNode("Backseat-v0.3.0-Setup.zip", "https://github.com/cem-dgny/backseat/releases/download/v0.3.0/Backseat-v0.3.0-Setup.zip", 3),
                UpdateTestData.AssetNode("backseat-v0.3.0-setup.EXE", "https://github.com/cem-dgny/backseat/releases/download/v0.3.0/backseat-v0.3.0-setup.EXE", 111),
                UpdateTestData.AssetNode("Backseat-v0.3.0-win-x64.zip", "https://github.com/cem-dgny/backseat/releases/download/v0.3.0/Backseat-v0.3.0-win-x64.zip", 222),
                UpdateTestData.AssetNode("sha256sums.txt", "https://github.com/cem-dgny/backseat/releases/download/v0.3.0/sha256sums.txt", 333),
                UpdateTestData.AssetNode("Backseat-v0.3.1-Setup.exe", "https://github.com/cem-dgny/backseat/releases/download/v0.3.0/Backseat-v0.3.1-Setup.exe", 444),
            ]);

        GitHubReleaseInfo parsed = Assert.Single(
            GitHubReleaseClient.ParseReleases(UpdateTestData.ReleasesJson(release)));

        Assert.Equal("backseat-v0.3.0-setup.EXE", parsed.SetupAsset!.Name);
        Assert.Equal(111, parsed.SetupAsset.SizeBytes);
        Assert.Equal("Backseat-v0.3.0-win-x64.zip", parsed.PortableZipAsset!.Name);
        Assert.Equal("sha256sums.txt", parsed.ChecksumsAsset!.Name);
        Assert.Equal(333, parsed.ChecksumsAsset.SizeBytes);
    }

    [Fact]
    public void ParseReleases_drops_assets_with_disallowed_download_urls()
    {
        JsonObject release = UpdateTestData.ReleaseNode(
            "v0.3.0",
            assets:
            [
                UpdateTestData.AssetNode("Backseat-v0.3.0-Setup.exe", "http://github.com/cem-dgny/backseat/releases/download/v0.3.0/Backseat-v0.3.0-Setup.exe", 1),
                UpdateTestData.AssetNode("Backseat-v0.3.0-win-x64.zip", "https://evil.com/Backseat-v0.3.0-win-x64.zip", 2),
                UpdateTestData.AssetNode("SHA256SUMS.txt", "https://user@github.com/cem-dgny/backseat/releases/download/v0.3.0/SHA256SUMS.txt", 3),
                UpdateTestData.AssetNode("Other-Setup.exe", "https://127.0.0.1/Other-Setup.exe", 4),
            ]);

        GitHubReleaseInfo parsed = Assert.Single(
            GitHubReleaseClient.ParseReleases(UpdateTestData.ReleasesJson(release)));

        Assert.Null(parsed.SetupAsset);
        Assert.Null(parsed.PortableZipAsset);
        Assert.Null(parsed.ChecksumsAsset);
    }

    [Theory]
    [InlineData("https://evil.com/cem-dgny/backseat/releases/tag/v0.3.0")]
    [InlineData("http://github.com/cem-dgny/backseat/releases/tag/v0.3.0")]
    [InlineData("https://github.com/other/repo/releases/tag/v0.3.0")]
    public void ParseReleases_replaces_disallowed_html_url_with_canonical_release_page(string htmlUrl)
    {
        string json = UpdateTestData.ReleasesJson(UpdateTestData.ReleaseNode("v0.3.0", htmlUrl: htmlUrl));

        GitHubReleaseInfo parsed = Assert.Single(GitHubReleaseClient.ParseReleases(json));

        Assert.Equal("https://github.com/cem-dgny/backseat/releases/tag/v0.3.0", parsed.HtmlUrl.AbsoluteUri);
        Assert.True(UpdateNetworkGuard.IsAllowedReleasePageUri(parsed.HtmlUrl));
    }

    [Fact]
    public void ParseReleases_falls_back_when_html_url_missing()
    {
        string json = UpdateTestData.ReleasesJson(
            UpdateTestData.ReleaseNode("v0.3.0", includeHtmlUrl: false));

        GitHubReleaseInfo parsed = Assert.Single(GitHubReleaseClient.ParseReleases(json));

        Assert.Equal("https://github.com/cem-dgny/backseat/releases/tag/v0.3.0", parsed.HtmlUrl.AbsoluteUri);
    }

    [Fact]
    public void ParseReleases_caps_body_length_and_strips_control_characters()
    {
        string longBody = new string('a', UpdateLimits.MaxReleaseBodyChars + 5000);
        string json = UpdateTestData.ReleasesJson(
            UpdateTestData.ReleaseNode("v0.3.0", body: longBody));
        string controlJson = UpdateTestData.ReleasesJson(
            UpdateTestData.ReleaseNode("v0.3.1", body: "line1\r\nline2\tend\u0002\u0007"));

        GitHubReleaseInfo longParsed = Assert.Single(GitHubReleaseClient.ParseReleases(json));
        GitHubReleaseInfo controlParsed = Assert.Single(GitHubReleaseClient.ParseReleases(controlJson));

        Assert.Equal(UpdateLimits.MaxReleaseBodyChars, longParsed.Body.Length);
        Assert.Equal("line1\nline2\tend", controlParsed.Body);
    }

    [Fact]
    public void ParseReleases_defaults_missing_or_invalid_published_at()
    {
        string missing = UpdateTestData.ReleasesJson(
            UpdateTestData.ReleaseNode("v0.3.0", includePublishedAt: false));
        string invalid = UpdateTestData.ReleasesJson(
            UpdateTestData.ReleaseNode("v0.3.0", publishedAt: "not-a-date"));

        GitHubReleaseInfo missingParsed = Assert.Single(GitHubReleaseClient.ParseReleases(missing));
        GitHubReleaseInfo invalidParsed = Assert.Single(GitHubReleaseClient.ParseReleases(invalid));

        Assert.Equal(DateTimeOffset.MinValue, missingParsed.PublishedAtUtc);
        Assert.Equal(DateTimeOffset.MinValue, invalidParsed.PublishedAtUtc);
    }

    [Fact]
    public void ParseReleases_defaults_invalid_asset_size_to_zero()
    {
        JsonObject release = UpdateTestData.ReleaseNode(
            "v0.3.0",
            assets:
            [
                UpdateTestData.AssetNodeWithOverride(
                    "Backseat-v0.3.0-Setup.exe",
                    SetupUrl,
                    -5L),
            ]);

        GitHubReleaseInfo parsed = Assert.Single(
            GitHubReleaseClient.ParseReleases(UpdateTestData.ReleasesJson(release)));

        Assert.Equal(0, parsed.SetupAsset!.SizeBytes);
    }

    [Fact]
    public void ParseReleases_handles_missing_assets_array()
    {
        var node = new JsonObject
        {
            ["tag_name"] = "v0.3.0",
            ["draft"] = false,
            ["prerelease"] = false,
        };

        GitHubReleaseInfo parsed = Assert.Single(
            GitHubReleaseClient.ParseReleases(UpdateTestData.ReleasesJson(node)));

        Assert.Null(parsed.SetupAsset);
        Assert.Null(parsed.PortableZipAsset);
        Assert.Null(parsed.ChecksumsAsset);
        Assert.Empty(parsed.Body);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"tag_name\":\"v0.3.0\"}")]
    [InlineData("null")]
    public void ParseReleases_throws_for_malformed_or_non_array_json(string json)
    {
        Assert.Throws<InvalidOperationException>(() => GitHubReleaseClient.ParseReleases(json));
    }

    [Fact]
    public async Task Dispose_is_idempotent_and_disposes_client()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("[]", Encoding.UTF8),
        });
        var client = new GitHubReleaseClient(handler);

        client.Dispose();
        client.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => client.FetchReleasesAsync(null));
    }
}
