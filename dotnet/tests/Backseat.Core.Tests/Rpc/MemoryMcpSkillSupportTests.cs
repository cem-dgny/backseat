using System.Net.Http;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Rpc;
using Xunit;

namespace Backseat.Core.Tests.Rpc;

public sealed class MemoryMcpSkillSupportTests
{
    private static JsonObject ToolCall(string name, JsonObject arguments, int id = 1) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["method"] = "tools/call",
        ["params"] = new JsonObject
        {
            ["name"] = name,
            ["arguments"] = arguments,
        },
    };

    private static async Task<JsonObject> CallToolAsync(
        RpcTestHost host,
        string name,
        JsonObject arguments)
    {
        JsonObject response = await PostToolCallAsync(host, name, arguments);
        JsonObject result = Assert.IsType<JsonObject>(response["result"]);
        bool isError = result["isError"]!.GetValue<bool>();
        string text = result["content"]!.AsArray()[0]!["text"]!.GetValue<string>();
        JsonObject payload = Assert.IsType<JsonObject>(JsonNode.Parse(text));
        Assert.False(isError, payload.ToJsonString());
        return payload;
    }

    private static async Task<JsonObject> PostToolCallAsync(
        RpcTestHost host,
        string name,
        JsonObject arguments)
    {
        (int status, JsonNode? body) = await host.SendAsync(
            HttpMethod.Post,
            MemoryMcpHandler.EndpointPath,
            ToolCall(name, arguments),
            configure: request =>
                request.Headers.TryAddWithoutValidation(MemoryRpcApp.SessionHeader, "s1"));
        Assert.Equal(200, status);
        return Assert.IsType<JsonObject>(body);
    }

    [Fact]
    public async Task Mutate_skill_support_tool_round_trips_ambiguity_mutation_and_undo()
    {
        await using RpcTestHost host = RpcTestHost.Start();
        host.RealService.BindSession("s1", "poe2");
        host.RealService.Apply(
            "poe2",
            new OpsRequest
            {
                Ops =
                [
                    (JsonObject)JsonNode.Parse(
                        """
                        {"op":"skills.set","skills":[
                          {"name":"Spark","level":14,"supports":["Fork","Arcane Tempo"]},
                          {"name":"Lightning Warp","level":10,"supports":["Arcane Tempo"]}
                        ]}
                        """)!,
                ],
            },
            MemoryOrigin.Ui);

        JsonObject ambiguous = await CallToolAsync(
            host,
            MemoryMcpHandler.MutateSkillSupportTool,
            new JsonObject
            {
                ["action"] = "remove",
                ["support"] = "Arcane Tempo",
                ["reason"] = "dropped for survivability",
            });
        Assert.True(ambiguous["ambiguous"]!.GetValue<bool>());
        Assert.Equal(
            ["Spark", "Lightning Warp"],
            ambiguous["ambiguous_skill_matches"]!.AsArray()
                .Select(node => node!.GetValue<string>())
                .ToArray());
        Assert.Contains("Spark", ambiguous["question"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(
            ["Fork", "Arcane Tempo"],
            host.RealService.View("poe2").Skills.Single(skill => skill.Name == "Spark").Supports);

        JsonObject removed = await CallToolAsync(
            host,
            MemoryMcpHandler.MutateSkillSupportTool,
            new JsonObject
            {
                ["action"] = "remove",
                ["skill"] = "Spark",
                ["support"] = "Arcane Tempo",
                ["reason"] = "dropped for survivability",
                ["intent_origin"] = "explicit_player",
            });

        Assert.False(removed["ambiguous"]!.GetValue<bool>());
        Assert.False(removed["no_op"]!.GetValue<bool>());
        Assert.Equal("Spark", removed["skill"]!.GetValue<string>());
        Assert.Equal("chat", removed["source"]!.GetValue<string>());
        Assert.Equal("confirmed", removed["confidence"]!.GetValue<string>());
        Assert.Equal("explicit_player", removed["intent_origin"]!.GetValue<string>());
        Assert.Equal(
            "Removed Arcane Tempo from Spark (Lightning Warp unchanged)",
            removed["summary"]!.GetValue<string>());
        Assert.Equal("skills", removed["changes"]!.AsArray()[0]!["kind"]!.GetValue<string>());
        Assert.True(removed["changes"]!.AsArray()[0]!["undoable"]!.GetValue<bool>());
        int rev = removed["rev"]!.GetValue<int>();

        MemoryView view = host.RealService.View("poe2");
        Assert.Equal(["Fork"], view.Skills.Single(skill => skill.Name == "Spark").Supports);
        Assert.Equal(FactConfidence.Confirmed, view.Skills.Single(skill => skill.Name == "Spark").Confidence);
        Assert.Equal("dropped for survivability", view.Skills.Single(skill => skill.Name == "Spark").DeviationReason);
        Assert.Equal(["Arcane Tempo"], view.Skills.Single(skill => skill.Name == "Lightning Warp").Supports);

        JsonObject undoneSpark = await CallToolAsync(
            host,
            MemoryMcpHandler.UndoTool,
            new JsonObject { ["rev"] = rev });
        Assert.True(undoneSpark["ok"]!.GetValue<bool>());
        MemoryView restored = host.RealService.View("poe2");
        Assert.Equal(
            ["Fork", "Arcane Tempo"],
            restored.Skills.Single(skill => skill.Name == "Spark").Supports);
        Assert.Equal("", restored.Skills.Single(skill => skill.Name == "Spark").DeviationReason);

        JsonObject swapped = await CallToolAsync(
            host,
            MemoryMcpHandler.MutateSkillSupportTool,
            new JsonObject
            {
                ["action"] = "swap",
                ["skill"] = "Lightning Warp",
                ["support"] = "Arcane Tempo",
                ["replacement"] = "Inspiration",
            });
        Assert.Equal(
            "Swapped Arcane Tempo to Inspiration on Lightning Warp",
            swapped["summary"]!.GetValue<string>());
        Assert.Equal(
            ["Inspiration"],
            host.RealService.View("poe2").Skills.Single(skill => skill.Name == "Lightning Warp").Supports);

        JsonObject undone = await CallToolAsync(
            host,
            MemoryMcpHandler.UndoTool,
            new JsonObject { ["rev"] = swapped["rev"]!.GetValue<int>() });
        Assert.True(undone["ok"]!.GetValue<bool>());
        Assert.Equal(
            ["Arcane Tempo"],
            host.RealService.View("poe2").Skills.Single(skill => skill.Name == "Lightning Warp").Supports);

        JsonObject shown = await CallToolAsync(
            host,
            MemoryMcpHandler.CharacterShowTool,
            new JsonObject { ["section"] = "skills" });
        JsonObject shownSpark = shown["skills"]!.AsArray()
            .Select(node => node!.AsObject())
            .Single(skill => skill["name"]!.GetValue<string>() == "Spark");
        Assert.Equal("confirmed", shownSpark["confidence"]!.GetValue<string>());
        Assert.Equal("Fork, Arcane Tempo", string.Join(", ", shownSpark["supports"]!.AsArray().Select(node => node!.GetValue<string>())));
    }

    [Fact]
    public async Task Mutate_skill_support_tool_defaults_omitted_intent_to_inferred_and_keeps_explicit_unspecified()
    {
        await using RpcTestHost host = RpcTestHost.Start();
        host.RealService.BindSession("s1", "poe2");
        host.RealService.Apply(
            "poe2",
            new OpsRequest
            {
                Ops =
                [
                    (JsonObject)JsonNode.Parse(
                        """
                        {"op":"skills.set","skills":[
                          {"name":"Spark","level":14,"supports":["Fork","Arcane Tempo"]},
                          {"name":"Lightning Warp","level":10,"supports":["Arcane Tempo"]}
                        ]}
                        """)!,
                ],
            },
            MemoryOrigin.Ui);

        JsonObject omitted = await CallToolAsync(
            host,
            MemoryMcpHandler.MutateSkillSupportTool,
            new JsonObject
            {
                ["action"] = "remove",
                ["skill"] = "Spark",
                ["support"] = "Arcane Tempo",
                ["reason"] = "felt like dropping it",
                ["confidence"] = "confirmed",
            });
        Assert.Equal("inferred", omitted["intent_origin"]!.GetValue<string>());
        Assert.Equal(
            IntentOrigin.Inferred,
            host.RealService.View("poe2").Skills.Single(skill => skill.Name == "Spark").IntentOrigin);

        JsonObject explicitUnspecified = await CallToolAsync(
            host,
            MemoryMcpHandler.MutateSkillSupportTool,
            new JsonObject
            {
                ["action"] = "remove",
                ["skill"] = "Lightning Warp",
                ["support"] = "Arcane Tempo",
                ["reason"] = "unknown intent",
                ["confidence"] = "confirmed",
                ["intent_origin"] = "unspecified",
            });
        Assert.Equal("unspecified", explicitUnspecified["intent_origin"]!.GetValue<string>());
        Assert.Equal(
            IntentOrigin.Unspecified,
            host.RealService.View("poe2").Skills.Single(skill => skill.Name == "Lightning Warp").IntentOrigin);
    }

    [Fact]
    public async Task Mutate_skill_support_tool_dry_run_does_not_mutate_and_invalid_arguments_are_rejected()
    {
        await using RpcTestHost host = RpcTestHost.Start();
        host.RealService.BindSession("s1", "poe2");
        host.RealService.Apply(
            "poe2",
            new OpsRequest
            {
                Ops =
                [
                    (JsonObject)JsonNode.Parse(
                        """
                        {"op":"skills.set","skills":[
                          {"name":"Spark","level":14,"supports":["Fork","Arcane Tempo"]},
                          {"name":"Lightning Warp","level":10,"supports":["Arcane Tempo"]}
                        ]}
                        """)!,
                ],
            },
            MemoryOrigin.Ui);
        int revBefore = host.RealService.View("poe2").Rev;
        int historyBefore = host.RealService.History("poe2", 50).Count;

        JsonObject dryRun = await CallToolAsync(
            host,
            MemoryMcpHandler.MutateSkillSupportTool,
            new JsonObject
            {
                ["action"] = "remove",
                ["skill"] = "Spark",
                ["support"] = "Arcane Tempo",
                ["reason"] = "dry run reason",
                ["dry_run"] = true,
            });
        Assert.True(dryRun["dry_run"]!.GetValue<bool>());
        Assert.False(dryRun["no_op"]!.GetValue<bool>());
        Assert.Equal(
            "Removed Arcane Tempo from Spark (Lightning Warp unchanged)",
            dryRun["summary"]!.GetValue<string>());
        Assert.Equal(revBefore, host.RealService.View("poe2").Rev);
        Assert.Equal(historyBefore, host.RealService.History("poe2", 50).Count);
        Assert.Equal(
            ["Fork", "Arcane Tempo"],
            host.RealService.View("poe2").Skills.Single(skill => skill.Name == "Spark").Supports);

        foreach (JsonObject badArgs in new[]
                 {
                     new JsonObject { ["action"] = "explode", ["support"] = "Arcane Tempo" },
                     new JsonObject { ["action"] = "remove" },
                     new JsonObject
                     {
                         ["action"] = "remove",
                         ["skill"] = "Spark",
                         ["support"] = "Arcane Tempo",
                         ["confidence"] = "maybe",
                     },
                     new JsonObject
                     {
                         ["action"] = "remove",
                         ["skill"] = "Spark",
                         ["support"] = "Arcane Tempo",
                         ["intent_origin"] = "wishful",
                     },
                 })
        {
            JsonObject response = await PostToolCallAsync(
                host,
                MemoryMcpHandler.MutateSkillSupportTool,
                badArgs);
            JsonObject error = Assert.IsType<JsonObject>(response["error"]);
            Assert.Equal(-32602, error["code"]!.GetValue<int>());
        }

        JsonObject swapResponse = await PostToolCallAsync(
            host,
            MemoryMcpHandler.MutateSkillSupportTool,
            new JsonObject
            {
                ["action"] = "swap",
                ["skill"] = "Spark",
                ["support"] = "Arcane Tempo",
            });
        JsonObject swapResult = Assert.IsType<JsonObject>(swapResponse["result"]);
        Assert.True(swapResult["isError"]!.GetValue<bool>());
        string swapText = swapResult["content"]!.AsArray()[0]!["text"]!.GetValue<string>();
        JsonObject swapPayload = Assert.IsType<JsonObject>(JsonNode.Parse(swapText));
        Assert.Equal(MemoryErrorCodes.ValidationError, swapPayload["code"]!.GetValue<string>());
        Assert.Equal(
            ["Fork", "Arcane Tempo"],
            host.RealService.View("poe2").Skills.Single(skill => skill.Name == "Spark").Supports);
    }
}
