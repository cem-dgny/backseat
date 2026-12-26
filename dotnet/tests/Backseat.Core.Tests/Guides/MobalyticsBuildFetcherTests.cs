using System.Net;
using System.Net.Http;
using System.Text;
using Backseat.Core.Guides;
using Xunit;

namespace Backseat.Core.Tests.Guides;

public sealed class MobalyticsBuildFetcherTests
{
    private const string ValidBuildUrl = "https://mobalytics.gg/poe-2/builds/ed-contagion-lich";

    public static TheoryData<string> ValidUrls => new()
    {
        "https://mobalytics.gg/poe-2/builds/ed-contagion-lich",
        "https://www.mobalytics.gg/poe-2/profile/deadrabb1t/builds/ed-contagion-lich",
        "https://mobalytics.gg/poe2/builds/spark-archmage",
        "  https://mobalytics.gg/poe-2/builds/spark-archmage?tab=gear#skills  ",
        "https://MOBALYTICS.GG/poe-2/builds/spark-archmage",
    };

    public static TheoryData<string?> InvalidUrls => new()
    {
        null,
        "",
        "   ",
        "not a url",
        "http://mobalytics.gg/poe-2/builds/ed-contagion-lich",
        "ftp://mobalytics.gg/poe-2/builds/ed-contagion-lich",
        "file:///poe-2/builds/ed-contagion-lich",
        "https://evil-mobalytics.gg/poe-2/builds/ed-contagion-lich",
        "https://mobalytics.gg.evil.com/poe-2/builds/ed-contagion-lich",
        "https://evil.com/mobalytics.gg/poe-2/builds/ed-contagion-lich",
        "https://localhost/poe-2/builds/ed-contagion-lich",
        "https://127.0.0.1/poe-2/builds/ed-contagion-lich",
        "https://mobalytics.gg/",
        "https://mobalytics.gg/poe-2",
        "https://mobalytics.gg/poe-2/",
        "https://mobalytics.gg/poe-2/builds",
        "https://mobalytics.gg/poe-2/builds/",
        "https://mobalytics.gg/poe-2/tier-list",
        "https://mobalytics.gg/poe-2/tier-list/poe2",
        "https://mobalytics.gg:8443/poe-2/builds/ed-contagion-lich",
        "https://user:pass@mobalytics.gg/poe-2/builds/ed-contagion-lich",
    };

    [Theory]
    [MemberData(nameof(ValidUrls))]
    public void TryValidateBuildUrl_accepts_public_https_poe2_build_urls(string rawUrl)
    {
        bool ok = MobalyticsBuildFetcher.TryValidateBuildUrl(rawUrl, out Uri? normalizedUri, out string? errorMessage);

        Assert.True(ok);
        Assert.NotNull(normalizedUri);
        Assert.Equal("https", normalizedUri.Scheme);
        Assert.Null(errorMessage);
        Assert.DoesNotContain("#", normalizedUri.AbsoluteUri, StringComparison.Ordinal);
        Assert.StartsWith("https://", normalizedUri.AbsoluteUri, StringComparison.Ordinal);
        Assert.True(
            normalizedUri.Host == "mobalytics.gg" || normalizedUri.Host == "www.mobalytics.gg");
    }

    [Theory]
    [MemberData(nameof(InvalidUrls))]
    public void TryValidateBuildUrl_rejects_non_mobalytics_or_non_build_urls(string? rawUrl)
    {
        bool ok = MobalyticsBuildFetcher.TryValidateBuildUrl(rawUrl, out Uri? normalizedUri, out string? errorMessage);

        Assert.False(ok);
        Assert.Null(normalizedUri);
        Assert.False(string.IsNullOrWhiteSpace(errorMessage));
        Assert.DoesNotContain("\u2014", errorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void TryValidateBuildUrl_trims_whitespace_and_drops_fragment()
    {
        bool ok = MobalyticsBuildFetcher.TryValidateBuildUrl(
            "  https://mobalytics.gg/poe-2/builds/spark-archmage?tab=gear#skills  ",
            out Uri? normalizedUri,
            out string? errorMessage);

        Assert.True(ok);
        Assert.Null(errorMessage);
        Assert.NotNull(normalizedUri);
        Assert.Equal("https://mobalytics.gg/poe-2/builds/spark-archmage?tab=gear", normalizedUri.AbsoluteUri);
    }

    [Fact]
    public async Task FetchBuildAsync_rejects_invalid_url_without_calling_handler()
    {
        var handler = new FakeHttpMessageHandler(
            (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        using var fetcher = new MobalyticsBuildFetcher(handler);

        MobalyticsFetchResult result = await fetcher.FetchBuildAsync(
            "https://evil-mobalytics.gg/poe-2/builds/ed-contagion-lich");

        Assert.False(result.Ok);
        Assert.False(result.BlockedBySite);
        Assert.Null(result.Title);
        Assert.Null(result.Markdown);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.DoesNotContain("\u2014", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public async Task FetchBuildAsync_extracts_realistic_next_data_html_build()
    {
        var handler = new FakeHttpMessageHandler(
            (_, _) => RespondAsync(HttpStatusCode.OK, NextDataHtml(), "text/html"));
        using var fetcher = new MobalyticsBuildFetcher(handler);

        MobalyticsFetchResult result = await fetcher.FetchBuildAsync(ValidBuildUrl);

        Assert.True(result.Ok, result.ErrorMessage);
        Assert.False(result.BlockedBySite);
        Assert.Null(result.ErrorMessage);
        Assert.Equal("ED Contagion Lich", result.Title);
        Assert.Equal(ValidBuildUrl, result.SourceUrl);
        Assert.NotNull(result.Markdown);
        Assert.StartsWith("# ED Contagion Lich", result.Markdown, StringComparison.Ordinal);
        Assert.Contains($"Source: {ValidBuildUrl}", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("## Active Build: ED Contagion Lich", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Essence Drain", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Swift Affliction", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Withered Wand", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Ghostwrithe", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Whispers of Doom", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Cap chaos resistance before maps.", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Freezing Shards", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Add Essence Drain once you unlock it.", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("## Notes", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("## Leveling", result.Markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", result.Markdown, StringComparison.Ordinal);
        Assert.NotEmpty(BuildStageParser.Parse(result.Markdown));
    }

    [Fact]
    public async Task FetchBuildAsync_extracts_direct_mobalytics_json_compatible_with_importer()
    {
        const string json = """
        {
          "name": "Spark Archmage",
          "author": "Builder",
          "link": "https://mobalytics.gg/poe-2/builds/spark-archmage",
          "class": "Sorceress",
          "ascendancy": "Stormweaver",
          "description": "Lightning caster with mana stacking.",
          "skillGroups": [
            {
              "name": "Endgame",
              "skills": [
                {
                  "name": "Spark",
                  "supports": ["Unleash", "Inspiration"],
                  "level": 20
                }
              ]
            }
          ],
          "inventory_slots": [
            {
              "inventory_id": "Weapon1",
              "unique_name": "Saffell's Frame",
              "additional_text": "+2 to Level of all Lightning Spell Skills"
            }
          ]
        }
        """;
        var handler = new FakeHttpMessageHandler(
            (_, _) => RespondAsync(HttpStatusCode.OK, json, "application/json"));
        using var fetcher = new MobalyticsBuildFetcher(handler);
        const string url = "https://mobalytics.gg/poe-2/builds/spark-archmage";

        MobalyticsFetchResult result = await fetcher.FetchBuildAsync(url);

        Assert.True(result.Ok, result.ErrorMessage);
        Assert.Equal("Spark Archmage", result.Title);
        Assert.Equal(url, result.SourceUrl);
        Assert.NotNull(result.Markdown);
        (string Markdown, string Name)? importer = BuildGuideImporter.ParseBuildJsonMarkdown(json);
        Assert.NotNull(importer);
        Assert.Contains(importer.Value.Markdown, result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Spark", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Unleash", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Saffell's Frame", result.Markdown, StringComparison.Ordinal);
        Assert.Contains($"Source: {url}", result.Markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", result.Markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FetchBuildAsync_renders_structured_markdown_when_json_is_not_importer_shaped()
    {
        var handler = new FakeHttpMessageHandler(
            (_, _) => RespondAsync(HttpStatusCode.OK, StructuredNextDataHtml(), "text/html"));
        using var fetcher = new MobalyticsBuildFetcher(handler);
        const string url = "https://mobalytics.gg/poe-2/builds/infernalist-minions";

        MobalyticsFetchResult result = await fetcher.FetchBuildAsync(url);

        Assert.True(result.Ok, result.ErrorMessage);
        Assert.Equal("Infernalist Minions", result.Title);
        Assert.NotNull(result.Markdown);
        Assert.StartsWith("# Infernalist Minions", result.Markdown, StringComparison.Ordinal);
        Assert.Contains($"Source: {url}", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("- **Class:** Witch", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("- **Ascendancy:** Infernalist", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("- **Author:** NecroKing", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("## Build Overview", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Minion army build for mapping and bosses.", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("## Notes", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Keep minions alive with Bone Offering.", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("## Skill & Support Progression", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Skeleton Sniper", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Martial Tempo", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("4-link", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("## Passives", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Minion Mastery", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Necromantic Conduit", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("weapon set 2", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("## Gear & Mod Priorities", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Trenchtimbre", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Bone Helmet", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("## Leveling", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Act 1", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Grab Skeleton Warriors early.", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Add Skeletal Arsonists.", result.Markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", result.Markdown, StringComparison.Ordinal);
        Assert.NotEmpty(BuildStageParser.Parse(result.Markdown));
    }

    [Fact]
    public async Task FetchBuildAsync_extracts_embedded_apollo_state_html()
    {
        var handler = new FakeHttpMessageHandler(
            (_, _) => RespondAsync(HttpStatusCode.OK, ApolloStateHtml(), "text/html"));
        using var fetcher = new MobalyticsBuildFetcher(handler);
        const string url = "https://mobalytics.gg/poe-2/builds/poison-ranger";

        MobalyticsFetchResult result = await fetcher.FetchBuildAsync(url);

        Assert.True(result.Ok, result.ErrorMessage);
        Assert.Equal("Poison Ranger", result.Title);
        Assert.NotNull(result.Markdown);
        Assert.Contains("Poisonous Concoction", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Widowhail", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Master Toxicist", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Keep flasks rolling.", result.Markdown, StringComparison.Ordinal);
        Assert.Contains($"Source: {url}", result.Markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", result.Markdown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task FetchBuildAsync_treats_blocked_status_codes_as_blocked_by_site(HttpStatusCode statusCode)
    {
        var handler = new FakeHttpMessageHandler(
            (_, _) => RespondAsync(statusCode, "<html><body>blocked</body></html>", "text/html"));
        using var fetcher = new MobalyticsBuildFetcher(handler);

        MobalyticsFetchResult result = await fetcher.FetchBuildAsync(ValidBuildUrl);

        Assert.False(result.Ok);
        Assert.True(result.BlockedBySite);
        Assert.Null(result.Title);
        Assert.Null(result.Markdown);
        Assert.Equal(MobalyticsBuildFetcher.BlockedMessage, result.ErrorMessage);
        Assert.Equal(ValidBuildUrl, result.SourceUrl);
    }

    [Theory]
    [InlineData("<!doctype html><html><head><title>Just a moment...</title></head><body>Checking your browser</body></html>")]
    [InlineData("<!doctype html><html><body><div id=\"cf-browser-verification\">Please wait</div></body></html>")]
    [InlineData("<!doctype html><html><body><div class=\"challenge-platform\">Verify</div></body></html>")]
    [InlineData("<!doctype html><html><body><p>Please complete the captcha to continue.</p></body></html>")]
    public async Task FetchBuildAsync_detects_challenge_interstitial_html_without_bypassing(string html)
    {
        var handler = new FakeHttpMessageHandler(
            (_, _) => RespondAsync(HttpStatusCode.OK, html, "text/html"));
        using var fetcher = new MobalyticsBuildFetcher(handler);

        MobalyticsFetchResult result = await fetcher.FetchBuildAsync(ValidBuildUrl);

        Assert.False(result.Ok);
        Assert.True(result.BlockedBySite);
        Assert.Null(result.Markdown);
        Assert.Equal(MobalyticsBuildFetcher.BlockedMessage, result.ErrorMessage);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task FetchBuildAsync_handles_not_found_with_clear_error()
    {
        var handler = new FakeHttpMessageHandler(
            (_, _) => RespondAsync(HttpStatusCode.NotFound, "<html><body>Not found</body></html>", "text/html"));
        using var fetcher = new MobalyticsBuildFetcher(handler);

        MobalyticsFetchResult result = await fetcher.FetchBuildAsync(ValidBuildUrl);

        Assert.False(result.Ok);
        Assert.False(result.BlockedBySite);
        Assert.Null(result.Markdown);
        Assert.Contains("HTTP 404", result.ErrorMessage ?? "", StringComparison.Ordinal);
        Assert.Contains("local build file", result.ErrorMessage ?? "", StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", result.ErrorMessage ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task FetchBuildAsync_handles_network_request_failure()
    {
        var handler = new FakeHttpMessageHandler(
            (_, _) => throw new HttpRequestException("offline"));
        using var fetcher = new MobalyticsBuildFetcher(handler);

        MobalyticsFetchResult result = await fetcher.FetchBuildAsync(ValidBuildUrl);

        Assert.False(result.Ok);
        Assert.False(result.BlockedBySite);
        Assert.Null(result.Markdown);
        Assert.Contains("Could not reach Mobalytics", result.ErrorMessage ?? "", StringComparison.Ordinal);
        Assert.Equal(ValidBuildUrl, result.SourceUrl);
    }

    [Fact]
    public async Task FetchBuildAsync_handles_operation_canceled_exception()
    {
        var handler = new FakeHttpMessageHandler(
            (_, _) => throw new OperationCanceledException());
        using var fetcher = new MobalyticsBuildFetcher(handler);

        MobalyticsFetchResult result = await fetcher.FetchBuildAsync(ValidBuildUrl);

        Assert.False(result.Ok);
        Assert.False(result.BlockedBySite);
        Assert.Null(result.Markdown);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }

    [Fact]
    public async Task FetchBuildAsync_handles_timeout()
    {
        var handler = new FakeHttpMessageHandler(async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var fetcher = new MobalyticsBuildFetcher(handler, TimeSpan.FromMilliseconds(50));

        MobalyticsFetchResult result = await fetcher.FetchBuildAsync(ValidBuildUrl);

        Assert.False(result.Ok);
        Assert.False(result.BlockedBySite);
        Assert.Null(result.Markdown);
        Assert.Contains("did not respond in time", result.ErrorMessage ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task FetchBuildAsync_handles_caller_cancellation()
    {
        var handler = new FakeHttpMessageHandler(
            (_, _) => RespondAsync(HttpStatusCode.OK, "{}", "application/json"));
        using var fetcher = new MobalyticsBuildFetcher(handler);

        MobalyticsFetchResult result = await fetcher.FetchBuildAsync(
            ValidBuildUrl,
            new CancellationToken(canceled: true));

        Assert.False(result.Ok);
        Assert.False(result.BlockedBySite);
        Assert.Null(result.Markdown);
        Assert.Contains("canceled", result.ErrorMessage ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FetchBuildAsync_rejects_oversized_content_length_payload()
    {
        byte[] payload = new byte[MobalyticsBuildFetcher.MaxResponseBytes + 1];
        var handler = new FakeHttpMessageHandler(
            (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new MemoryStream(payload)),
            }));
        using var fetcher = new MobalyticsBuildFetcher(handler);

        MobalyticsFetchResult result = await fetcher.FetchBuildAsync(ValidBuildUrl);

        Assert.False(result.Ok);
        Assert.False(result.BlockedBySite);
        Assert.Null(result.Markdown);
        Assert.Contains("5 MiB", result.ErrorMessage ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task FetchBuildAsync_stops_reading_oversized_stream_without_content_length()
    {
        GeneratedByteStream? stream = null;
        var handler = new FakeHttpMessageHandler((_, _) =>
        {
            stream = new GeneratedByteStream(MobalyticsBuildFetcher.MaxResponseBytes + (1024 * 1024));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new GeneratedStreamContent(stream),
            });
        });
        using var fetcher = new MobalyticsBuildFetcher(handler);

        MobalyticsFetchResult result = await fetcher.FetchBuildAsync(ValidBuildUrl);

        Assert.False(result.Ok);
        Assert.False(result.BlockedBySite);
        Assert.Null(result.Markdown);
        Assert.Contains("5 MiB", result.ErrorMessage ?? "", StringComparison.Ordinal);
        Assert.NotNull(stream);
        Assert.True(stream.BytesRead <= MobalyticsBuildFetcher.MaxResponseBytes + 81920);
        Assert.True(stream.BytesRead < stream.TotalLength);
    }

    [Fact]
    public async Task FetchBuildAsync_fails_gracefully_for_html_without_build_data()
    {
        var handler = new FakeHttpMessageHandler(
            (_, _) => RespondAsync(HttpStatusCode.OK, GenericPageHtml(), "text/html"));
        using var fetcher = new MobalyticsBuildFetcher(handler);

        MobalyticsFetchResult result = await fetcher.FetchBuildAsync(ValidBuildUrl);

        Assert.False(result.Ok);
        Assert.False(result.BlockedBySite);
        Assert.Null(result.Title);
        Assert.Null(result.Markdown);
        Assert.Contains("PoE2 build page URL", result.ErrorMessage ?? "", StringComparison.Ordinal);
        Assert.Contains("import a local file", result.ErrorMessage ?? "", StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", result.ErrorMessage ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task FetchBuildAsync_extracts_static_html_build_sections_fallback()
    {
        var handler = new FakeHttpMessageHandler(
            (_, _) => RespondAsync(HttpStatusCode.OK, StaticBuildHtml(), "text/html"));
        using var fetcher = new MobalyticsBuildFetcher(handler);
        const string url = "https://mobalytics.gg/poe-2/builds/ice-strike-monk";

        MobalyticsFetchResult result = await fetcher.FetchBuildAsync(url);

        Assert.True(result.Ok, result.ErrorMessage);
        Assert.Equal("Ice Strike Monk", result.Title);
        Assert.NotNull(result.Markdown);
        Assert.StartsWith("# Ice Strike Monk", result.Markdown, StringComparison.Ordinal);
        Assert.Contains($"Source: {url}", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Fast quarterstaff build for Path of Exile 2.", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("- **Author:** FrozenFist", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("## Skills", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Ice Strike", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Tempest Bell", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("## Gear", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Dual quarterstaffs with cold damage", result.Markdown, StringComparison.Ordinal);
        Assert.Contains("Freeze bosses before they can act.", result.Markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", result.Markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FetchBuildAsync_rejects_json_ld_metadata_without_build_sections()
    {
        var handler = new FakeHttpMessageHandler(
            (_, _) => RespondAsync(HttpStatusCode.OK, JsonLdMetadataOnlyHtml(), "text/html"));
        using var fetcher = new MobalyticsBuildFetcher(handler);

        MobalyticsFetchResult result = await fetcher.FetchBuildAsync(ValidBuildUrl);

        Assert.False(result.Ok);
        Assert.False(result.BlockedBySite);
        Assert.Null(result.Markdown);
        Assert.Contains("PoE2 build page URL", result.ErrorMessage ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task FetchBuildAsync_never_emits_em_dashes_from_source_data()
    {
        const string json = """
        {
          "name": "Fast \u2014 Build",
          "class": "Witch",
          "ascendancy": "Lich",
          "description": "Fast \u2014 chaotic damage.",
          "notes": ["Use \u2014 carefully."],
          "skillGroups": [
            {
              "name": "Act 1",
              "skills": [
                {"name": "Essence Drain", "supports": ["Chain"]}
              ]
            }
          ],
          "inventory_slots": [
            {"inventory_id": "Weapon1", "unique_name": "Wand \u2014 of Doom"}
          ]
        }
        """;
        var handler = new FakeHttpMessageHandler(
            (_, _) => RespondAsync(HttpStatusCode.OK, json, "application/json"));
        using var fetcher = new MobalyticsBuildFetcher(handler);

        MobalyticsFetchResult result = await fetcher.FetchBuildAsync(ValidBuildUrl);

        Assert.True(result.Ok, result.ErrorMessage);
        Assert.NotNull(result.Markdown);
        Assert.DoesNotContain("\u2014", result.Title ?? "", StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", result.Markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", result.ErrorMessage ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task FetchBuildAsync_follows_same_site_redirect()
    {
        const string json = """
        {
          "name": "Redirected Build",
          "class": "Witch",
          "ascendancy": "Lich",
          "skillGroups": [
            {"name": "Act 1", "skills": [{"name": "Essence Drain"}]}
          ]
        }
        """;
        var handler = new FakeHttpMessageHandler((request, _) =>
        {
            if (request.RequestUri?.Host == "www.mobalytics.gg")
            {
                return RespondAsync(HttpStatusCode.OK, json, "application/json");
            }

            var redirect = new HttpResponseMessage(HttpStatusCode.MovedPermanently);
            redirect.Headers.Location = new Uri("https://www.mobalytics.gg/poe-2/builds/redirected-build");
            return Task.FromResult(redirect);
        });
        using var fetcher = new MobalyticsBuildFetcher(handler);
        const string url = "https://mobalytics.gg/poe-2/builds/redirected-build";

        MobalyticsFetchResult result = await fetcher.FetchBuildAsync(url);

        Assert.True(result.Ok, result.ErrorMessage);
        Assert.Equal("Redirected Build", result.Title);
        Assert.Equal(url, result.SourceUrl);
        Assert.Equal(2, handler.RequestCount);
        Assert.Equal(
            "https://www.mobalytics.gg/poe-2/builds/redirected-build",
            handler.LastRequestUri?.AbsoluteUri);
    }

    [Fact]
    public async Task FetchBuildAsync_rejects_off_site_redirect()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri("https://evil.example/poe-2/builds/steal");
            return Task.FromResult(redirect);
        });
        using var fetcher = new MobalyticsBuildFetcher(handler);

        MobalyticsFetchResult result = await fetcher.FetchBuildAsync(ValidBuildUrl);

        Assert.False(result.Ok);
        Assert.False(result.BlockedBySite);
        Assert.Contains("unsupported site", result.ErrorMessage ?? "", StringComparison.Ordinal);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task FetchBuildAsync_sends_polite_get_request_to_normalized_url()
    {
        const string json = """
        {
          "name": "Spark Archmage",
          "class": "Sorceress",
          "ascendancy": "Stormweaver",
          "skillGroups": [
            {"name": "Endgame", "skills": [{"name": "Spark"}]}
          ]
        }
        """;
        var handler = new FakeHttpMessageHandler(
            (_, _) => RespondAsync(HttpStatusCode.OK, json, "application/json"));
        using var fetcher = new MobalyticsBuildFetcher(handler);

        MobalyticsFetchResult result = await fetcher.FetchBuildAsync(
            "  https://mobalytics.gg/poe-2/builds/spark-archmage?tab=gear#skills  ");

        Assert.True(result.Ok, result.ErrorMessage);
        Assert.Equal("GET", handler.LastMethod);
        Assert.Equal(
            "https://mobalytics.gg/poe-2/builds/spark-archmage?tab=gear",
            handler.LastRequestUri?.AbsoluteUri);
        Assert.Equal(
            "https://mobalytics.gg/poe-2/builds/spark-archmage?tab=gear",
            result.SourceUrl);
        Assert.Contains("Backseat", handler.LastUserAgent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FetchBuildAsync_uses_custom_http_client_without_disposing_it()
    {
        var handler = new FakeHttpMessageHandler(
            (_, _) => RespondAsync(HttpStatusCode.OK, DirectJson(), "application/json"));
        using var client = new HttpClient(handler);
        using var fetcher = new MobalyticsBuildFetcher(client);

        MobalyticsFetchResult result = await fetcher.FetchBuildAsync(ValidBuildUrl);

        Assert.True(result.Ok, result.ErrorMessage);
        Assert.NotNull(result.Markdown);
        Assert.Contains("ED Contagion Lich", result.Markdown, StringComparison.Ordinal);
    }

    private static Task<HttpResponseMessage> RespondAsync(
        HttpStatusCode status,
        string content,
        string mediaType)
    {
        return Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(content, Encoding.UTF8, mediaType),
        });
    }

    private static string DirectJson() =>
        """
        {
          "name": "ED Contagion Lich",
          "class": "Witch",
          "ascendancy": "Lich",
          "description": "Chaos damage over time.",
          "skillGroups": [
            {
              "name": "Act 1",
              "skills": [
                {"name": "Essence Drain", "supports": ["Chain"], "level_interval": [6, 100]}
              ]
            }
          ],
          "inventory_slots": [
            {"inventory_id": "Weapon1", "unique_name": "Withered Wand"}
          ]
        }
        """;

    private static string NextDataHtml() =>
        """
        <!doctype html>
        <html lang="en">
        <head>
          <meta charset="utf-8" />
          <title>ED Contagion Lich - Path of Exile 2 Build Guide | Mobalytics</title>
          <meta name="description" content="Chaos damage over time Lich build for Path of Exile 2." />
        </head>
        <body>
          <div id="__next"><main><h1>ED Contagion Lich</h1></main></div>
          <script id="__NEXT_DATA__" type="application/json">
          {
            "props": {
              "pageProps": {
                "build": {
                  "name": "ED Contagion Lich",
                  "author": { "name": "DEADRABB1T" },
                  "class": "Witch",
                  "ascendancy": "Lich",
                  "description": "Chaos damage over time. Keep Essence Drain linked to Contagion.",
                  "notes": [
                    "Cap chaos resistance before maps.",
                    "Use Blink for mobility."
                  ],
                  "skillGroups": [
                    {
                      "name": "Act 1",
                      "skills": [
                        {
                          "name": "Essence Drain",
                          "supports": ["Swift Affliction", "Chain"],
                          "level_interval": [6, 100]
                        },
                        {
                          "name": "Contagion",
                          "supports": [{"name": "Unleash"}, {"name": "Magnified Effect"}]
                        }
                      ]
                    },
                    {
                      "name": "Endgame",
                      "skills": [
                        {
                          "name": "Essence Drain",
                          "supports": ["Swift Affliction", "Chain", "Controlled Destruction"],
                          "level": 20
                        }
                      ]
                    }
                  ],
                  "passives": {
                    "notables": ["Whispers of Doom", {"id": "Chaos Mastery", "weapon_set": 1}],
                    "keystones": ["Eldritch Battery"]
                  },
                  "gear": {
                    "Weapon1": {
                      "name": "Withered Wand",
                      "rarity": "Rare",
                      "mods": ["+1 to Chaos Spell Skills", "Cast Speed"]
                    },
                    "Body Armour": {
                      "unique_name": "Ghostwrithe",
                      "additional_text": "+100 to maximum Energy Shield"
                    }
                  },
                  "leveling": [
                    {
                      "title": "Act 1",
                      "description": "Freeze enemies with Frost Bomb and spread Contagion.",
                      "skills": [
                        {"name": "Freezing Shards", "supports": ["Arcane Tempo"]}
                      ]
                    },
                    {
                      "title": "Act 2",
                      "notes": "Add Essence Drain once you unlock it."
                    }
                  ]
                }
              }
            }
          }
          </script>
        </body>
        </html>
        """;

    private static string StructuredNextDataHtml() =>
        """
        <!doctype html>
        <html lang="en">
        <head>
          <title>Infernalist Minions | Mobalytics</title>
        </head>
        <body>
          <script id="__NEXT_DATA__" type="application/json">
          {
            "props": {
              "pageProps": {
                "guideData": {
                  "title": "Infernalist Minions",
                  "class": "Witch",
                  "ascendancy": "Infernalist",
                  "author": "NecroKing",
                  "summary": "Minion army build for mapping and bosses.",
                  "notes": ["Keep minions alive with Bone Offering."],
                  "gemLinks": [
                    {
                      "name": "Skeleton Sniper",
                      "supports": ["Martial Tempo", "Fire Infusion"],
                      "level": 12,
                      "links": 4
                    },
                    {
                      "name": "Skeletal Arsonist",
                      "supports": ["Elemental Focus"],
                      "level": 10
                    }
                  ],
                  "gearPriorities": {
                    "Weapon": {
                      "unique_name": "Trenchtimbre",
                      "mods": ["+2 to Level of all Minion Skills"]
                    },
                    "Helmet": "Bone Helmet"
                  },
                  "masteries": [
                    "Minion Mastery",
                    {"id": "Necromantic Conduit", "weapon_set": 2}
                  ],
                  "leveling": [
                    {
                      "title": "Act 1",
                      "description": "Grab Skeleton Warriors early."
                    },
                    {
                      "title": "Act 2",
                      "notes": "Add Skeletal Arsonists."
                    }
                  ]
                }
              }
            }
          }
          </script>
        </body>
        </html>
        """;

    private static string ApolloStateHtml() =>
        """
        <!doctype html>
        <html lang="en">
        <head>
          <title>Poison Ranger | Mobalytics</title>
        </head>
        <body>
          <script id="__APOLLO_STATE__" type="application/json">
          {
            "ROOT_QUERY": {
              "build({\"slug\":\"poison-ranger\"})": {"__ref": "Build:1"}
            },
            "Build:1": {
              "__typename": "Build",
              "name": "Poison Ranger",
              "class": "Ranger",
              "ascendancy": "Pathfinder",
              "author": {"name": "Venom"},
              "summary": "Poison bow build.",
              "skills": [
                {
                  "name": "Poisonous Concoction",
                  "supports": ["Scattershot", "Bursting Plague"]
                }
              ],
              "equipment": [
                {
                  "slot": "Weapon",
                  "unique_name": "Widowhail",
                  "mods": ["+200% bonus to attached quiver"]
                }
              ],
              "passives": {
                "notables": ["Master Toxicist"]
              },
              "notes": ["Keep flasks rolling."]
            }
          }
          </script>
        </body>
        </html>
        """;

    private static string GenericPageHtml() =>
        """
        <!doctype html>
        <html lang="en">
        <head>
          <title>Mobalytics</title>
          <meta name="description" content="Path of Exile 2 builds and tier lists." />
        </head>
        <body>
          <script id="__NEXT_DATA__" type="application/json">
          {"props":{"pageProps":{"user":null,"featuredSlug":"ed-contagion-lich"}}}
          </script>
          <h1>Mobalytics</h1>
          <p>Welcome to the site.</p>
        </body>
        </html>
        """;

    private static string StaticBuildHtml() =>
        """
        <!doctype html>
        <html lang="en">
        <head>
          <title>Ice Strike Monk | Mobalytics</title>
          <meta name="description" content="Fast quarterstaff build for Path of Exile 2." />
          <script type="application/ld+json">
          {
            "@context": "https://schema.org",
            "@type": "Article",
            "headline": "Ice Strike Monk",
            "author": {"@type": "Person", "name": "FrozenFist"}
          }
          </script>
        </head>
        <body>
          <h1>Ice Strike Monk</h1>
          <h2>Skills</h2>
          <ul>
            <li>Ice Strike</li>
            <li>Tempest Bell</li>
          </ul>
          <h2>Gear</h2>
          <ul>
            <li>Dual quarterstaffs with cold damage</li>
          </ul>
          <h2>Notes</h2>
          <p>Freeze bosses before they can act.</p>
        </body>
        </html>
        """;

    private static string JsonLdMetadataOnlyHtml() =>
        """
        <!doctype html>
        <html lang="en">
        <head>
          <title>Mobalytics</title>
          <script type="application/ld+json">
          {
            "@context": "https://schema.org",
            "@type": "WebPage",
            "name": "Path of Exile 2 Builds",
            "description": "Browse builds and tier lists."
          }
          </script>
        </head>
        <body>
          <h1>Mobalytics</h1>
          <p>Browse builds and tier lists.</p>
        </body>
        </html>
        """;

    private sealed class FakeHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

        public FakeHttpMessageHandler(
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        public int RequestCount { get; private set; }

        public Uri? LastRequestUri { get; private set; }

        public string LastMethod { get; private set; } = "";

        public string LastUserAgent { get; private set; } = "";

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
            LastRequestUri = request.RequestUri;
            LastMethod = request.Method.Method;
            LastUserAgent = request.Headers.TryGetValues("User-Agent", out IEnumerable<string>? values)
                ? string.Join(" ", values)
                : "";
            return _handler(request, cancellationToken);
        }
    }

    private sealed class GeneratedStreamContent : HttpContent
    {
        private readonly GeneratedByteStream _stream;

        public GeneratedStreamContent(GeneratedByteStream stream)
        {
            _stream = stream;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            throw new NotSupportedException();
        }

        protected override Task<Stream> CreateContentReadStreamAsync()
        {
            return Task.FromResult<Stream>(_stream);
        }

        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult<Stream>(_stream);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class GeneratedByteStream : Stream
    {
        private long _position;

        public GeneratedByteStream(long length)
        {
            TotalLength = length;
        }

        public long TotalLength { get; }

        public long BytesRead => _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int toRead = (int)Math.Min(count, TotalLength - _position);
            if (toRead <= 0)
            {
                return 0;
            }

            Array.Fill(buffer, (byte)'a', offset, toRead);
            _position += toRead;
            return toRead;
        }

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int toRead = (int)Math.Min(buffer.Length, TotalLength - _position);
            if (toRead <= 0)
            {
                return ValueTask.FromResult(0);
            }

            buffer.Span[..toRead].Fill((byte)'a');
            _position += toRead;
            return ValueTask.FromResult(toRead);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }
    }
}
