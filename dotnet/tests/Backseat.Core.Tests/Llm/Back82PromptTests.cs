using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Backseat.Core.Llm;
using Backseat.Core.Memory;
using Backseat.Core.Profiles;
using Backseat.Core.Rpc;
using Backseat.Core.Security;
using Backseat.Core.Tests.Config;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Llm;

public sealed class Back82PromptTests
{
    private static string AgyMemoryContract()
    {
        var setup = new BackseatAgySetup(
            new FakeMemoryService(),
            rpcUrl: () => "http://127.0.0.1:8765",
            memToken: "token",
            memoryConfig: new MemoryConfig(),
            memCliPath: "unused");
        IReadOnlyList<string> parts = setup.SystemPromptParts(new GameProfile("poe2", "Path of Exile 2")
        {
            MemorySchema = "poe2",
        });
        return parts[^1];
    }

    [Fact]
    public void Agy_memory_contract_guides_no_double_write_and_explicit_provenance()
    {
        string contract = AgyMemoryContract();

        Assert.DoesNotContain("\u2014", contract, StringComparison.Ordinal);
        Assert.Contains(
            "If you already updated memory with a Backseat MCP tool (such as backseat_mutate_skill_support) in this turn, do NOT emit a <backseat-mem> tag for the same change.",
            contract,
            StringComparison.Ordinal);
        Assert.Contains("intent_origin explicit_player", contract, StringComparison.Ordinal);
        Assert.Contains("fill reason with the player's stated words", contract, StringComparison.Ordinal);
        Assert.Contains(
            "without reading SKILL.md first",
            contract,
            StringComparison.Ordinal);
        Assert.Contains("Rapid Casting I", contract, StringComparison.Ordinal);
        Assert.DoesNotContain("\"support\":\"Arcane Tempo\"", contract, StringComparison.Ordinal);
    }

    [Fact]
    public void Mcp_mutate_skill_support_schema_explains_explicit_player_and_reason()
    {
        JsonArray catalog = MemoryMcpHandler.BuildToolCatalog();
        JsonObject? tool = catalog
            .Select(node => node as JsonObject)
            .FirstOrDefault(node => node?["name"]?.GetValue<string>() == MemoryMcpHandler.MutateSkillSupportTool);

        Assert.NotNull(tool);
        string description = tool!["description"]!.GetValue<string>();
        Assert.Contains("intent_origin explicit_player", description, StringComparison.Ordinal);
        Assert.Contains("reason", description, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", description, StringComparison.Ordinal);

        JsonObject properties = Assert.IsType<JsonObject>(tool["inputSchema"]!["properties"]);
        string reasonDescription = properties["reason"]!["description"]!.GetValue<string>();
        Assert.Contains("player", reasonDescription, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Rapid Casting I", reasonDescription, StringComparison.Ordinal);

        string intentDescription = properties["intent_origin"]!["description"]!.GetValue<string>();
        Assert.Contains("explicit_player", intentDescription, StringComparison.Ordinal);
        Assert.Contains("inferred", intentDescription, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", intentDescription, StringComparison.Ordinal);
    }

    [Fact]
    public void Poe2_prompts_cover_weapon_set_spirit_tightened_search_and_no_em_dashes()
    {
        string poe2Template = File.ReadAllText(Path.Combine(ConfigTestSupport.RepoRoot, "profiles", "poe2.template.md"));
        string defaultHeader = File.ReadAllText(Path.Combine(
            ConfigTestSupport.RepoRoot,
            "dotnet",
            "tests",
            "Backseat.Core.Tests",
            "Fixtures",
            "Guides",
            "default-poe2-header.txt"));
        string[] prompts =
        [
            PromptDefaults.Poe2,
            GuidePrompts.Poe2BaseHeader,
            ProfileTemplateCatalog.Find("poe2")!.StarterPrompt,
            poe2Template,
            defaultHeader,
        ];

        string[] required =
        [
            "Weapon Set I and Set II Spirit separately",
            "missing weapon-set Spirit",
            "exact Spirit shortfall",
            "locking the attack skill to Set I",
            "locking the buff to Set I",
            "which still turns the buff off when attacking on Set II",
            "current patch changes, guides, quest steps, crafting recipes, uniques, or item values",
            "resistance caps",
            "em dashes",
        ];

        foreach (string prompt in prompts)
        {
            Assert.NotEmpty(prompt);
            Assert.DoesNotContain("\u2014", prompt, StringComparison.Ordinal);
            foreach (string term in required)
            {
                Assert.Contains(term, prompt, StringComparison.Ordinal);
            }

            Assert.DoesNotContain("boss mechanics, crafting steps, or current patch and price checks", prompt, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Http_memory_contract_mentions_explicit_player_for_support_mutate_example()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.OpenAiApiKey, HttpTestData.OpenAiKey);
        var handler = new StubHttpHandler();
        handler.EnqueueSse(HttpTestData.OpenAiChunk("Ready."));
        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(),
            store,
            httpMessageHandler: handler,
            memory: new FakeHttpMemoryService(),
            memoryConfig: new MemoryConfig());
        await backend.StartAsync(new GameProfile("poe2", "Path of Exile 2")
        {
            SystemPrompt = "PROFILE PROMPT LINE",
        });
        await HttpTestData.CollectAsync(backend, HttpTestData.Request("Hello"));

        string system = HttpTestData.OpenAiSystemPrompt(handler.Requests[0].Body);
        Assert.Contains("[BACKSEAT MEMORY]", system, StringComparison.Ordinal);
        Assert.Contains(
            "\"op\":\"skills.support_mutate\",\"action\":\"swap\",\"skill\":\"Spark\",\"support\":\"Unleash\",\"replacement\":\"Rapid Casting I\",\"reason\":\"player swapped supports\",\"intent_origin\":\"explicit_player\"",
            system,
            StringComparison.Ordinal);
        Assert.Contains(
            "set intent_origin explicit_player only when the player stated the reason",
            system,
            StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", system, StringComparison.Ordinal);
    }
}
