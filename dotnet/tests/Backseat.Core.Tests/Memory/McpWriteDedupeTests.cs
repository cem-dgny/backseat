using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Rpc;
using Backseat.Core.Tests.Rpc;
using Xunit;
using static Backseat.Core.Tests.Rpc.RpcTestSupport;

namespace Backseat.Core.Tests.Memory;

public sealed class McpWriteDedupeTests
{
    private static void SeedSkills(RpcTestHost host, string skillsJson)
    {
        host.RealService.BindSession("s1", "poe2");
        host.RealService.Apply(
            "poe2",
            new OpsRequest
            {
                Ops = [(JsonObject)JsonNode.Parse(skillsJson)!],
                Reason = "seed",
            },
            MemoryOrigin.Ui);
    }

    [Fact]
    public async Task Mcp_applied_memory_ops_make_matching_side_channel_ops_clean_noops()
    {
        var bus = new RecordingRpcBus { TurnId = "turn-1" };
        await using RpcTestHost host = RpcTestHost.Start(bus: bus);
        SeedSkills(
            host,
            """
            {"op":"skills.set","skills":[
              {"name":"Spark","level":14,"supports":["Fork","Unleash"]}
            ]}
            """);

        await CallToolAsync(
            host,
            MemoryMcpHandler.ApplyTool,
            new JsonObject
            {
                ["reason"] = "player changed Spark support and shared a preference",
                ["ops"] = new JsonArray(
                    new JsonObject
                    {
                        ["op"] = "skills.support_mutate",
                        ["action"] = "swap",
                        ["skill"] = "Spark",
                        ["support"] = "Unleash",
                        ["replacement"] = "Rapid Casting I",
                        ["reason"] = "player swapped support",
                        ["intent_origin"] = "explicit_player",
                    },
                    new JsonObject
                    {
                        ["op"] = "memory.add",
                        ["fact"] = "Player prefers Rapid Casting I on Spark",
                    }),
            });

        Assert.Equal(2, bus.AppliedMutations.Count);
        JsonObject[] appliedOps = bus.AppliedMutations.Select(entry => entry.Op).ToArray();
        int revAfterMcp = host.RealService.View("poe2").Rev;
        int historyAfterMcp = host.RealService.History("poe2").Count;

        const string repeatedPayload =
            """{"reason":"repeated capture","ops":[{"op":"skills.support_mutate","action":"swap","skill":"Spark","support":"Unleash","replacement":"Rapid Casting I"},{"op":"memory.add","fact":"Player prefers Rapid Casting I on Spark"}]}""";
        SideChannelApplyResult result = await MemorySideChannelApplier.ApplyCapturedAsync(
            host.Memory,
            "poe2",
            "s1",
            "turn-1",
            [repeatedPayload],
            default,
            appliedOps);

        Assert.Equal(SideChannelApplyStatus.NoOp, result.Status);
        Assert.Equal(1, result.BlocksCount);
        Assert.Equal(0, result.OpsCount);
        Assert.Null(result.Revision);
        Assert.Null(result.ErrorCode);
        Assert.Null(result.PendingContextNote);
        Assert.Equal(revAfterMcp, host.RealService.View("poe2").Rev);
        Assert.Equal(historyAfterMcp, host.RealService.History("poe2").Count);
        Assert.Single(host.RealService.GetMemoryFacts("poe2"));

        const string mismatchedPayload =
            """{"reason":"wrong support","ops":[{"op":"skills.support_mutate","action":"swap","skill":"Spark","support":"Unleash","replacement":"Inspiration"}]}""";
        SideChannelApplyResult mismatched = await MemorySideChannelApplier.ApplyCapturedAsync(
            host.Memory,
            "poe2",
            "s1",
            "turn-1",
            [mismatchedPayload],
            default,
            appliedOps);
        Assert.Equal(SideChannelApplyStatus.Rejected, mismatched.Status);
        Assert.Equal(MemoryErrorCodes.ValidationError, mismatched.ErrorCode);
        Assert.StartsWith(
            "[BACKSEAT MEMORY NOT SAVED (validation_error):",
            mismatched.PendingContextNote,
            StringComparison.Ordinal);

        SideChannelApplyResult withoutApplied = await MemorySideChannelApplier.ApplyCapturedAsync(
            host.Memory,
            "poe2",
            "s1",
            "turn-1",
            [mismatchedPayload]);
        Assert.Equal(SideChannelApplyStatus.Rejected, withoutApplied.Status);
        Assert.StartsWith(
            "[BACKSEAT MEMORY NOT SAVED (validation_error):",
            withoutApplied.PendingContextNote,
            StringComparison.Ordinal);
        Assert.Equal(revAfterMcp, host.RealService.View("poe2").Rev);
        Assert.Equal(historyAfterMcp, host.RealService.History("poe2").Count);
    }

    [Fact]
    public async Task Omitted_skill_side_channel_support_mutate_matches_mcp_resolved_skill()
    {
        var bus = new RecordingRpcBus { TurnId = "turn-1" };
        await using RpcTestHost host = RpcTestHost.Start(bus: bus);
        SeedSkills(
            host,
            """
            {"op":"skills.set","skills":[
              {"name":"Spark","level":14,"supports":["Fork","Unleash"]}
            ]}
            """);

        JsonObject applied = await CallToolAsync(
            host,
            MemoryMcpHandler.MutateSkillSupportTool,
            new JsonObject
            {
                ["action"] = "swap",
                ["support"] = "Unleash",
                ["replacement"] = "Rapid Casting I",
            });
        Assert.True(applied["ok"]!.GetValue<bool>());
        Assert.Equal("Spark", bus.AppliedMutations[0].Op["skill"]!.GetValue<string>());
        int revAfterMcp = host.RealService.View("poe2").Rev;
        int historyAfterMcp = host.RealService.History("poe2").Count;

        const string repeatedPayload =
            """{"reason":"repeat","ops":[{"op":"skills.support_mutate","action":"swap","support":"Unleash","replacement":"Rapid Casting I"}]}""";
        SideChannelApplyResult result = await MemorySideChannelApplier.ApplyCapturedAsync(
            host.Memory,
            "poe2",
            "s1",
            "turn-1",
            [repeatedPayload],
            default,
            bus.AppliedMutations.Select(entry => entry.Op).ToArray());

        Assert.Equal(SideChannelApplyStatus.NoOp, result.Status);
        Assert.Null(result.ErrorCode);
        Assert.Null(result.PendingContextNote);
        Assert.Equal(revAfterMcp, host.RealService.View("poe2").Rev);
        Assert.Equal(historyAfterMcp, host.RealService.History("poe2").Count);
    }

    [Fact]
    public async Task Support_mutate_dedupe_matches_when_recorded_apply_op_omits_skill()
    {
        var bus = new RecordingRpcBus { TurnId = "turn-1" };
        await using RpcTestHost host = RpcTestHost.Start(bus: bus);
        SeedSkills(
            host,
            """
            {"op":"skills.set","skills":[
              {"name":"Spark","level":14,"supports":["Unleash"]}
            ]}
            """);

        await CallToolAsync(
            host,
            MemoryMcpHandler.ApplyTool,
            new JsonObject
            {
                ["reason"] = "player swapped support",
                ["ops"] = new JsonArray(new JsonObject
                {
                    ["op"] = "skills.support_mutate",
                    ["action"] = "swap",
                    ["support"] = "Unleash",
                    ["replacement"] = "Rapid Casting I",
                }),
            });
        JsonObject appliedOp = Assert.Single(bus.AppliedMutations).Op;
        Assert.False(appliedOp.ContainsKey("skill"));
        int revAfterMcp = host.RealService.View("poe2").Rev;
        int historyAfterMcp = host.RealService.History("poe2").Count;

        const string repeatedPayload =
            """{"reason":"repeat","ops":[{"op":"skills.support_mutate","action":"swap","skill":"Spark","support":"Unleash","replacement":"Rapid Casting I"}]}""";
        SideChannelApplyResult result = await MemorySideChannelApplier.ApplyCapturedAsync(
            host.Memory,
            "poe2",
            "s1",
            "turn-1",
            [repeatedPayload],
            default,
            bus.AppliedMutations.Select(entry => entry.Op).ToArray());

        Assert.Equal(SideChannelApplyStatus.NoOp, result.Status);
        Assert.Null(result.ErrorCode);
        Assert.Null(result.PendingContextNote);
        Assert.Equal(revAfterMcp, host.RealService.View("poe2").Rev);
        Assert.Equal(historyAfterMcp, host.RealService.History("poe2").Count);
    }

    [Fact]
    public async Task Partial_batch_dedupe_applies_only_the_new_op_cleanly()
    {
        var bus = new RecordingRpcBus { TurnId = "turn-1" };
        await using RpcTestHost host = RpcTestHost.Start(bus: bus);
        SeedSkills(
            host,
            """
            {"op":"skills.set","skills":[
              {"name":"Spark","level":14,"supports":["Fork","Unleash"]}
            ]}
            """);
        await CallToolAsync(
            host,
            MemoryMcpHandler.MutateSkillSupportTool,
            new JsonObject
            {
                ["action"] = "swap",
                ["skill"] = "Spark",
                ["support"] = "Unleash",
                ["replacement"] = "Rapid Casting I",
            });
        int revAfterMcp = host.RealService.View("poe2").Rev;
        int historyAfterMcp = host.RealService.History("poe2").Count;

        const string payload =
            """{"reason":"mixed","ops":[{"op":"skills.support_mutate","action":"swap","skill":"Spark","support":"Unleash","replacement":"Rapid Casting I"},{"op":"memory.add","fact":"Player prefers cold damage"}]}""";
        SideChannelApplyResult result = await MemorySideChannelApplier.ApplyCapturedAsync(
            host.Memory,
            "poe2",
            "s1",
            "turn-1",
            [payload],
            default,
            bus.AppliedMutations.Select(entry => entry.Op).ToArray());

        Assert.Equal(SideChannelApplyStatus.Applied, result.Status);
        Assert.Equal(1, result.OpsCount);
        Assert.Equal(revAfterMcp + 1, result.Revision);
        Assert.Null(result.ErrorCode);
        Assert.Null(result.PendingContextNote);
        Assert.Equal(historyAfterMcp + 1, host.RealService.History("poe2").Count);
        Assert.Single(host.RealService.GetMemoryFacts("poe2"));
        Assert.Equal(
            ["Fork", "Rapid Casting I"],
            host.RealService.View("poe2").Skills.Single(skill => skill.Name == "Spark").Supports);
    }

    [Fact]
    public async Task Partial_batch_dedupe_still_rejects_genuine_invalid_op()
    {
        var bus = new RecordingRpcBus { TurnId = "turn-1" };
        await using RpcTestHost host = RpcTestHost.Start(bus: bus);
        SeedSkills(
            host,
            """
            {"op":"skills.set","skills":[
              {"name":"Spark","level":14,"supports":["Fork","Unleash"]}
            ]}
            """);
        await CallToolAsync(
            host,
            MemoryMcpHandler.MutateSkillSupportTool,
            new JsonObject
            {
                ["action"] = "swap",
                ["skill"] = "Spark",
                ["support"] = "Unleash",
                ["replacement"] = "Rapid Casting I",
            });
        int revAfterMcp = host.RealService.View("poe2").Rev;
        int historyAfterMcp = host.RealService.History("poe2").Count;

        const string payload =
            """{"reason":"mixed invalid","ops":[{"op":"skills.support_mutate","action":"swap","skill":"Spark","support":"Unleash","replacement":"Rapid Casting I"},{"op":"skills.upsert","skills":[{"name":"Spark","level":999}]}]}""";
        SideChannelApplyResult result = await MemorySideChannelApplier.ApplyCapturedAsync(
            host.Memory,
            "poe2",
            "s1",
            "turn-1",
            [payload],
            default,
            bus.AppliedMutations.Select(entry => entry.Op).ToArray());

        Assert.Equal(SideChannelApplyStatus.Rejected, result.Status);
        Assert.Equal(MemoryErrorCodes.ValidationError, result.ErrorCode);
        Assert.StartsWith(
            "[BACKSEAT MEMORY NOT SAVED (validation_error):",
            result.PendingContextNote,
            StringComparison.Ordinal);
        Assert.Null(result.Revision);
        Assert.Equal(revAfterMcp, host.RealService.View("poe2").Rev);
        Assert.Equal(historyAfterMcp, host.RealService.History("poe2").Count);
        Assert.Equal(
            14,
            host.RealService.View("poe2").Skills.Single(skill => skill.Name == "Spark").Level);
    }

    [Fact]
    public async Task Support_mutate_dedupe_is_case_insensitive_for_swap_add_and_remove()
    {
        var bus = new RecordingRpcBus { TurnId = "turn-1" };
        await using RpcTestHost host = RpcTestHost.Start(bus: bus);
        SeedSkills(
            host,
            """
            {"op":"skills.set","skills":[
              {"name":"Spark","level":14,"supports":["Unleash"]}
            ]}
            """);

        await CallToolAsync(
            host,
            MemoryMcpHandler.MutateSkillSupportTool,
            new JsonObject
            {
                ["action"] = "swap",
                ["skill"] = "Spark",
                ["support"] = "Unleash",
                ["replacement"] = "Rapid Casting I",
            });
        await CallToolAsync(
            host,
            MemoryMcpHandler.MutateSkillSupportTool,
            new JsonObject
            {
                ["action"] = "add",
                ["skill"] = "Spark",
                ["support"] = "Fork",
            });
        await CallToolAsync(
            host,
            MemoryMcpHandler.MutateSkillSupportTool,
            new JsonObject
            {
                ["action"] = "remove",
                ["skill"] = "Spark",
                ["support"] = "Fork",
            });
        int revAfterMcp = host.RealService.View("poe2").Rev;
        int historyAfterMcp = host.RealService.History("poe2").Count;
        JsonObject[] appliedOps = bus.AppliedMutations.Select(entry => entry.Op).ToArray();

        foreach (string payload in new[]
                 {
                     """{"reason":"repeat swap","ops":[{"op":"skills.support_mutate","action":"SWAP","skill":"SPARK","support":"unleash","replacement":"rapid casting i"}]}""",
                     """{"reason":"repeat add","ops":[{"op":"skills.support_mutate","action":"ADD","skill":"spark","support":"FORK"}]}""",
                     """{"reason":"repeat remove","ops":[{"op":"skills.support_mutate","action":"REMOVE","skill":"sPaRk","support":"fork"}]}""",
                 })
        {
            SideChannelApplyResult result = await MemorySideChannelApplier.ApplyCapturedAsync(
                host.Memory,
                "poe2",
                "s1",
                "turn-1",
                [payload],
                default,
                appliedOps);
            Assert.Equal(SideChannelApplyStatus.NoOp, result.Status);
            Assert.Null(result.ErrorCode);
            Assert.Null(result.PendingContextNote);
        }

        Assert.Equal(revAfterMcp, host.RealService.View("poe2").Rev);
        Assert.Equal(historyAfterMcp, host.RealService.History("poe2").Count);
        Assert.Equal(
            ["Rapid Casting I"],
            host.RealService.View("poe2").Skills.Single(skill => skill.Name == "Spark").Supports);
    }
}
