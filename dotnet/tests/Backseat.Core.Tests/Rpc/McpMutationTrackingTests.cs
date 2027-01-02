using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Rpc;
using Xunit;
using static Backseat.Core.Tests.Rpc.RpcTestSupport;

namespace Backseat.Core.Tests.Rpc;

public sealed class McpMutationTrackingTests
{
    private static void SeedSparkWithUnleash(RpcTestHost host)
    {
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
                          {"name":"Spark","level":14,"supports":["Unleash"]},
                          {"name":"Lightning Warp","level":10,"supports":["Unleash"]}
                        ]}
                        """)!,
                ],
                Reason = "seed",
            },
            MemoryOrigin.Ui);
    }

    [Fact]
    public async Task Mutate_skill_support_records_only_successful_live_mutations_for_active_turn()
    {
        var bus = new RecordingRpcBus { TurnId = "turn-1" };
        await using RpcTestHost host = RpcTestHost.Start(bus: bus);
        SeedSparkWithUnleash(host);

        (bool ambiguousError, JsonObject ambiguous) = await CallToolResultAsync(
            host,
            MemoryMcpHandler.MutateSkillSupportTool,
            new JsonObject
            {
                ["action"] = "remove",
                ["support"] = "Unleash",
            });
        Assert.False(ambiguousError);
        Assert.True(ambiguous["ambiguous"]!.GetValue<bool>());
        Assert.Equal(
            ["Spark", "Lightning Warp"],
            ambiguous["ambiguous_skill_matches"]!.AsArray()
                .Select(node => node!.GetValue<string>())
                .ToArray());
        Assert.Empty(bus.AppliedMutations);

        (bool dryRunError, JsonObject dryRun) = await CallToolResultAsync(
            host,
            MemoryMcpHandler.MutateSkillSupportTool,
            new JsonObject
            {
                ["action"] = "swap",
                ["skill"] = "Spark",
                ["support"] = "Unleash",
                ["replacement"] = "Rapid Casting I",
                ["dry_run"] = true,
            });
        Assert.False(dryRunError);
        Assert.True(dryRun["dry_run"]!.GetValue<bool>());
        Assert.Empty(bus.AppliedMutations);

        (bool invalidError, JsonObject invalid) = await CallToolResultAsync(
            host,
            MemoryMcpHandler.MutateSkillSupportTool,
            new JsonObject
            {
                ["action"] = "swap",
                ["skill"] = "Spark",
                ["support"] = "Missing Support",
                ["replacement"] = "Inspiration",
            });
        Assert.True(invalidError);
        Assert.Equal(MemoryErrorCodes.ValidationError, invalid["code"]!.GetValue<string>());
        Assert.Empty(bus.AppliedMutations);

        (bool swapError, JsonObject swap) = await CallToolResultAsync(
            host,
            MemoryMcpHandler.MutateSkillSupportTool,
            new JsonObject
            {
                ["action"] = "swap",
                ["skill"] = "Spark",
                ["support"] = "Unleash",
                ["replacement"] = "Rapid Casting I",
                ["reason"] = "took Unleash out and put Rapid Casting I in",
                ["intent_origin"] = "explicit_player",
            });
        Assert.False(swapError);
        Assert.False(swap["no_op"]!.GetValue<bool>());

        (bool removeError, JsonObject remove) = await CallToolResultAsync(
            host,
            MemoryMcpHandler.MutateSkillSupportTool,
            new JsonObject
            {
                ["action"] = "remove",
                ["skill"] = "Spark",
                ["support"] = "Rapid Casting I",
            });
        Assert.False(removeError);
        Assert.False(remove["no_op"]!.GetValue<bool>());

        (bool addError, JsonObject add) = await CallToolResultAsync(
            host,
            MemoryMcpHandler.MutateSkillSupportTool,
            new JsonObject
            {
                ["action"] = "add",
                ["skill"] = "Spark",
                ["support"] = "Fork",
            });
        Assert.False(addError);
        Assert.False(add["no_op"]!.GetValue<bool>());

        bus.TurnId = null;
        (bool idleError, _) = await CallToolResultAsync(
            host,
            MemoryMcpHandler.MutateSkillSupportTool,
            new JsonObject
            {
                ["action"] = "remove",
                ["skill"] = "Spark",
                ["support"] = "Fork",
            });
        Assert.False(idleError);

        Assert.Equal(3, bus.AppliedMutations.Count);
        Assert.All(bus.AppliedMutations, entry => Assert.Equal("turn-1", entry.TurnId));

        JsonObject swapOp = bus.AppliedMutations[0].Op;
        Assert.Equal("skills.support_mutate", swapOp["op"]!.GetValue<string>());
        Assert.Equal("swap", swapOp["action"]!.GetValue<string>());
        Assert.Equal("Spark", swapOp["skill"]!.GetValue<string>());
        Assert.Equal("Unleash", swapOp["support"]!.GetValue<string>());
        Assert.Equal("Rapid Casting I", swapOp["replacement"]!.GetValue<string>());

        JsonObject removeOp = bus.AppliedMutations[1].Op;
        Assert.Equal("remove", removeOp["action"]!.GetValue<string>());
        Assert.Equal("Rapid Casting I", removeOp["support"]!.GetValue<string>());
        Assert.False(removeOp.ContainsKey("replacement"));

        JsonObject addOp = bus.AppliedMutations[2].Op;
        Assert.Equal("add", addOp["action"]!.GetValue<string>());
        Assert.Equal("Fork", addOp["support"]!.GetValue<string>());
    }

    [Fact]
    public async Task Memory_apply_records_each_successful_op_for_active_turn()
    {
        var bus = new RecordingRpcBus { TurnId = "turn-2" };
        await using RpcTestHost host = RpcTestHost.Start(bus: bus);
        SeedSparkWithUnleash(host);

        (bool isError, JsonObject payload) = await CallToolResultAsync(
            host,
            MemoryMcpHandler.ApplyTool,
            new JsonObject
            {
                ["reason"] = "player updated skills and notes",
                ["ops"] = new JsonArray(
                    new JsonObject
                    {
                        ["op"] = "skills.upsert",
                        ["skills"] = new JsonArray(
                            new JsonObject
                            {
                                ["name"] = "Spark",
                                ["level"] = 15,
                            }),
                    },
                    new JsonObject
                    {
                        ["op"] = "memory.add",
                        ["fact"] = "Player prefers short skill answers",
                    }),
            });
        Assert.False(isError);
        Assert.True(payload["ok"]!.GetValue<bool>());

        Assert.Equal(2, bus.AppliedMutations.Count);
        Assert.All(bus.AppliedMutations, entry => Assert.Equal("turn-2", entry.TurnId));
        Assert.Equal("skills.upsert", bus.AppliedMutations[0].Op["op"]!.GetValue<string>());
        Assert.Equal("memory.add", bus.AppliedMutations[1].Op["op"]!.GetValue<string>());
    }

    [Fact]
    public async Task Memory_apply_failures_and_confirm_hold_do_not_record_applied_mutations()
    {
        var bus = new RecordingRpcBus { TurnId = "turn-3" };
        await using RpcTestHost host = RpcTestHost.Start(bus: bus);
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
                          {"name":"Spark","level":14},
                          {"name":"Lightning Warp","level":10},
                          {"name":"Flame Wall","level":10}
                        ]}
                        """)!,
                ],
                Reason = "seed",
            },
            MemoryOrigin.Ui);

        (bool invalidError, JsonObject invalid) = await CallToolResultAsync(
            host,
            MemoryMcpHandler.ApplyTool,
            new JsonObject
            {
                ["reason"] = "invalid batch",
                ["ops"] = new JsonArray(new JsonObject
                {
                    ["op"] = "skills.upsert",
                    ["skills"] = new JsonArray(new JsonObject
                    {
                        ["name"] = "Spark",
                        ["level"] = 999,
                    }),
                }),
            });
        Assert.True(invalidError);
        Assert.Equal(MemoryErrorCodes.ValidationError, invalid["code"]!.GetValue<string>());
        Assert.Empty(bus.AppliedMutations);

        (bool holdError, JsonObject hold) = await CallToolResultAsync(
            host,
            MemoryMcpHandler.ApplyTool,
            new JsonObject
            {
                ["reason"] = "wipe build",
                ["ops"] = new JsonArray(new JsonObject
                {
                    ["op"] = "skills.remove",
                    ["names"] = new JsonArray("Spark", "Lightning Warp", "Flame Wall"),
                }),
            });
        Assert.True(holdError);
        Assert.Equal(MemoryErrorCodes.NeedsConfirmation, hold["code"]!.GetValue<string>());
        Assert.Empty(bus.AppliedMutations);
        Assert.Equal(3, host.RealService.View("poe2").Skills.Count);
    }
}
