using Backseat.Core.Knowledge;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Knowledge;

public sealed class Poe2WikiMatchingTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("what does Scroll of Wisdom do?")]
    [InlineData("what does Exalted Orb do?")]
    [InlineData("check the wiki for Divine Orb")]
    public void CanAnswer_rejects_stackable_currency_questions(string text)
    {
        using var temp = new TempDirectory();
        var handler = new KnowledgeHttpHandler(_ => KnowledgeHttp.OkJson(KnowledgeFixtures.EmptyCargoJson()));
        Poe2WikiKnowledgeTool tool = CreateTool(handler, temp, out Poe2WikiClient client);
        using (client)
        using (tool)
        {
            Assert.False(tool.CanAnswer(text, out string query, out GameKnowledgeKind kind));
            Assert.Equal(string.Empty, query);
            Assert.Equal(GameKnowledgeKind.Unknown, kind);
        }
    }

    [Theory]
    [InlineData("what does this item do?")]
    [InlineData("what does this ring do?")]
    [InlineData("what does the ring do?")]
    [InlineData("what does my helmet do?")]
    [InlineData("check the wiki for this ring")]
    public void CanAnswer_rejects_deictic_and_generic_clipboard_queries(string text)
    {
        using var temp = new TempDirectory();
        var handler = new KnowledgeHttpHandler(_ => KnowledgeHttp.OkJson(KnowledgeFixtures.EmptyCargoJson()));
        Poe2WikiKnowledgeTool tool = CreateTool(handler, temp, out Poe2WikiClient client);
        using (client)
        using (tool)
        {
            Assert.False(tool.CanAnswer(text, out _, out _));
        }
    }

    [Fact]
    public async Task TryLookupFromQuestionAsync_suppresses_stackable_currency_without_http()
    {
        using var temp = new TempDirectory();
        var handler = new KnowledgeHttpHandler(_ => KnowledgeHttp.OkJson(KnowledgeFixtures.EmptyCargoJson()));
        Poe2WikiKnowledgeTool tool = CreateTool(handler, temp, out Poe2WikiClient client);
        using (client)
        using (tool)
        {
            GameKnowledgeResult result = await tool.TryLookupFromQuestionAsync(
                "what does Scroll of Wisdom do?");

            Assert.False(result.Found);
            Assert.Null(result.PromptBlock);
            Assert.Null(result.Error);
            Assert.Empty(handler.Requests);
        }
    }

    [Fact]
    public async Task LookupAsync_suppresses_mismatched_search_title_without_extract()
    {
        using var temp = new TempDirectory();
        const string dannigSearch =
            """
            {"query":{"search":[{"title":"Dannig"}]}}
            """;
        var handler = new KnowledgeHttpHandler(request =>
        {
            string? list = KnowledgeHttp.GetQueryParameter(request.RequestUri!, "list");
            return list == "search"
                ? KnowledgeHttp.OkJson(dannigSearch)
                : KnowledgeHttp.OkJson(KnowledgeFixtures.EmptyCargoJson());
        });
        Poe2WikiKnowledgeTool tool = CreateTool(handler, temp, out Poe2WikiClient client);
        using (client)
        using (tool)
        {
            GameKnowledgeResult result = await tool.LookupAsync(
                new GameKnowledgeRequest("Scroll of Wisdom", "poe2", GameKnowledgeKind.Item, IncludeIcon: false));

            Assert.False(result.Found);
            Assert.Null(result.Entry);
            Assert.Null(result.PromptBlock);
            Assert.Null(result.Error);
            Assert.DoesNotContain(
                handler.Requests,
                item => KnowledgeHttp.GetQueryParameter(item.RequestUri, "prop") == "extracts|info");
        }
    }

    [Fact]
    public async Task LookupAsync_ignores_stale_cached_mismatched_entry()
    {
        using var temp = new TempDirectory();
        var clock = new KnowledgeTestClock(BaseTime);
        const string dannigSearch =
            """
            {"query":{"search":[{"title":"Dannig"}]}}
            """;
        var handler = new KnowledgeHttpHandler(request =>
        {
            string? list = KnowledgeHttp.GetQueryParameter(request.RequestUri!, "list");
            return list == "search"
                ? KnowledgeHttp.OkJson(dannigSearch)
                : KnowledgeHttp.OkJson(KnowledgeFixtures.EmptyCargoJson());
        });
        var client = new Poe2WikiClient(handler, clock: clock);
        string cacheDirectory = temp.Combine("cache");
        var cache = new Poe2WikiCacheStore(cacheDirectory, clock: clock);
        var request = new GameKnowledgeRequest(
            "Scroll of Wisdom",
            "poe2",
            GameKnowledgeKind.Item,
            IncludeIcon: false);
        var stale = new GameKnowledgeEntry(
            "Dannig",
            GameKnowledgeKind.Item,
            "NPC.",
            [],
            new Uri("https://www.poe2wiki.net/wiki/Dannig"),
            null,
            null,
            BaseTime,
            false);
        Assert.True(await cache.SaveAsync(request, stale));
        using (client)
        using (var tool = new Poe2WikiKnowledgeTool(client, cache, new Poe2WikiIconCache(cacheDirectory), clock))
        {
            GameKnowledgeResult result = await tool.LookupAsync(request);

            Assert.False(result.Found);
            Assert.Null(result.Entry);
            Assert.Null(result.PromptBlock);
            Assert.NotEmpty(handler.Requests);
        }
    }

    [Theory]
    [InlineData("Headunter", "Headhunter", true)]
    [InlineData("Xesht", "Xesht, We That Are One", true)]
    [InlineData("The Burning Monolith", "Burning Monolith", true)]
    [InlineData("Chaos Inoculation", "Chaos Inoculation", true)]
    [InlineData("Scroll of Wisdom", "Dannig", false)]
    [InlineData("Mageblood", "Headhunter", false)]
    [InlineData("Spark", "Sparkling Flames", false)]
    public void Title_match_accepts_exact_prefix_typo_and_rejects_unrelated(
        string query,
        string title,
        bool expected)
    {
        Assert.Equal(expected, Poe2WikiTitleMatch.IsRelevant(query, title));
    }

    private static Poe2WikiKnowledgeTool CreateTool(
        KnowledgeHttpHandler handler,
        TempDirectory temp,
        out Poe2WikiClient client)
    {
        var clock = new KnowledgeTestClock(BaseTime);
        client = new Poe2WikiClient(handler, clock: clock);
        string cacheDirectory = temp.Combine("cache");
        var cache = new Poe2WikiCacheStore(cacheDirectory, clock: clock);
        var iconCache = new Poe2WikiIconCache(cacheDirectory);
        return new Poe2WikiKnowledgeTool(client, cache, iconCache, clock);
    }
}
