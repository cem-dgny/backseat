using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Rpc;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Memory;

public sealed class MemorySideChannelSoulTests
{
    [Fact]
    public void Partition_extracts_soul_update_and_keeps_memory_ops()
    {
        const string payload =
            """{"reason":"Player asked for dry tone","ops":[{"op":"soul.update","tone":"dry_tactical","add_focus_areas":["Boss Mechanics"]},{"op":"notes.add","text":"Keep this"}]}""";

        (
            IReadOnlyList<string> memoryPayloads,
            IReadOnlyList<SoulUpdateRequest> soulUpdates,
            IReadOnlyList<string> parseErrors) =
            MemorySideChannelApplier.PartitionCapturedPayloads([payload]);

        Assert.Empty(parseErrors);
        SoulUpdateRequest soul = Assert.Single(soulUpdates);
        Assert.Equal("dry_tactical", soul.Tone);
        Assert.Equal(["Boss Mechanics"], soul.AddFocusAreas);
        Assert.Equal("Player asked for dry tone", soul.Reason);
        Assert.Null(soul.ReplyLength);
        Assert.Null(soul.SpoilerGuard);

        string memoryPayload = Assert.Single(memoryPayloads);
        JsonObject rebuilt = Assert.IsType<JsonObject>(JsonNode.Parse(memoryPayload));
        Assert.Equal("Player asked for dry tone", rebuilt["reason"]!.GetValue<string>());
        JsonArray ops = Assert.IsType<JsonArray>(rebuilt["ops"]);
        JsonObject op = Assert.IsType<JsonObject>(Assert.Single(ops));
        Assert.Equal("notes.add", op["op"]!.GetValue<string>());
        Assert.Equal("Keep this", op["text"]!.GetValue<string>());
    }

    [Fact]
    public void Partition_supports_standalone_soul_update_forms_without_memory_payloads()
    {
        string[] payloads =
        [
            """{"ops":[{"op":"soul.update","spoiler_guard":"no_spoilers","add_custom_instruction":"Keep callouts short","reason":"Player asked"}]}""",
            """{"op":"soul.update","tone":"hype_friendly","remove_focus_areas":["Story & Quests"]}""",
            """[{"op":"soul.update","reply_length":"balanced"}]""",
        ];

        (
            IReadOnlyList<string> memoryPayloads,
            IReadOnlyList<SoulUpdateRequest> soulUpdates,
            IReadOnlyList<string> parseErrors) =
            MemorySideChannelApplier.PartitionCapturedPayloads(payloads);

        Assert.Empty(parseErrors);
        Assert.Empty(memoryPayloads);
        Assert.Equal(3, soulUpdates.Count);
        Assert.Equal("no_spoilers", soulUpdates[0].SpoilerGuard);
        Assert.Equal("Keep callouts short", soulUpdates[0].AddCustomInstruction);
        Assert.Equal("Player asked", soulUpdates[0].Reason);
        Assert.Equal("hype_friendly", soulUpdates[1].Tone);
        Assert.Equal(["Story & Quests"], soulUpdates[1].RemoveFocusAreas);
        Assert.Equal("balanced", soulUpdates[2].ReplyLength);
    }

    [Fact]
    public void Partition_preserves_non_soul_and_malformed_payloads_for_memory_validation()
    {
        const string soulReplace =
            """{"reason":"edit soul","ops":[{"op":"soul.replace","content":"new soul"}]}""";
        const string invalidJson = "{\"reason\":\"broken\",\"ops\":[";

        (
            IReadOnlyList<string> memoryPayloads,
            IReadOnlyList<SoulUpdateRequest> soulUpdates,
            IReadOnlyList<string> parseErrors) =
            MemorySideChannelApplier.PartitionCapturedPayloads([soulReplace, invalidJson]);

        Assert.Empty(soulUpdates);
        Assert.Empty(parseErrors);
        Assert.Equal([soulReplace, invalidJson], memoryPayloads);
    }

    [Fact]
    public void Partition_reports_soul_field_type_errors_and_drops_the_bad_soul_op()
    {
        const string payload =
            """{"reason":"Player asked","ops":[{"op":"soul.update","tone":42},{"op":"notes.add","text":"Still saved"}]}""";

        (
            IReadOnlyList<string> memoryPayloads,
            IReadOnlyList<SoulUpdateRequest> soulUpdates,
            IReadOnlyList<string> parseErrors) =
            MemorySideChannelApplier.PartitionCapturedPayloads([payload]);

        Assert.Empty(soulUpdates);
        string error = Assert.Single(parseErrors);
        Assert.Contains("tone must be a string", error, StringComparison.Ordinal);
        string memoryPayload = Assert.Single(memoryPayloads);
        JsonObject rebuilt = Assert.IsType<JsonObject>(JsonNode.Parse(memoryPayload));
        JsonArray ops = Assert.IsType<JsonArray>(rebuilt["ops"]);
        JsonObject op = Assert.IsType<JsonObject>(Assert.Single(ops));
        Assert.Equal("notes.add", op["op"]!.GetValue<string>());
    }

    [Fact]
    public void Partition_envelope_reason_applies_only_when_soul_op_has_no_reason()
    {
        const string payload =
            """{"reason":"Envelope reason","ops":[{"op":"soul.update","tone":"dry_tactical"},{"op":"soul.update","tone":"calm_direct","reason":"Explicit"}]}""";

        (
            IReadOnlyList<string> memoryPayloads,
            IReadOnlyList<SoulUpdateRequest> soulUpdates,
            IReadOnlyList<string> parseErrors) =
            MemorySideChannelApplier.PartitionCapturedPayloads([payload]);

        Assert.Empty(memoryPayloads);
        Assert.Empty(parseErrors);
        Assert.Equal(2, soulUpdates.Count);
        Assert.Equal("Envelope reason", soulUpdates[0].Reason);
        Assert.Equal("Explicit", soulUpdates[1].Reason);
    }

    [Fact]
    public async Task ApplyCapturedAsync_still_rejects_raw_soul_replace_ops()
    {
        using var temp = new TempDirectory();
        string profiles = temp.CreateDirectory("profiles");
        string guide = temp.WriteFile("profiles/poe2.md", "# Build Guide\n");
        var profile = new GameProfile("poe2", "Path of Exile 2")
        {
            PromptFile = guide,
            GearFile = Path.Combine(profiles, "poe2_gear.md"),
            CharacterFile = Path.Combine(profiles, "poe2_character.json"),
            HandoffFile = Path.Combine(profiles, "poe2_handoff.md"),
            MemorySchema = "poe2",
        };
        var cfg = new AppConfig
        {
            Profiles = new Dictionary<string, GameProfile>(StringComparer.Ordinal)
            {
                ["poe2"] = profile,
            },
            ActiveProfileKey = "poe2",
        };
        using var service = new MemoryService(cfg);

        const string payload =
            """{"reason":"edit soul","ops":[{"op":"soul.replace","content":"new soul"}]}""";
        SideChannelApplyResult result = await MemorySideChannelApplier.ApplyCapturedAsync(
            service,
            "poe2",
            null,
            "turn-1",
            [payload]);

        Assert.Equal(SideChannelApplyStatus.Rejected, result.Status);
        Assert.Equal(MemoryErrorCodes.ValidationError, result.ErrorCode);
        Assert.Contains("Soul is owner-controlled", result.ErrorMessage, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(temp.Root, "SOUL.md")));
    }
}
