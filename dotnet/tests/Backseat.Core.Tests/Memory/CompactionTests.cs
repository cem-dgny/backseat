using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Memory;

public sealed class CompactionTests
{
    private sealed class FakeMemory : IMemoryService
    {
        public List<string> Parts { get; init; } = [];

        public List<(string ProfileKey, Handoff Handoff, MemoryOrigin Origin)> Writes { get; } = [];

        public MemoryOpError? WriteError { get; init; }

        public MemoryView View(string profileKey) => new() { Profile = profileKey };

        public IReadOnlyList<GearSlotInfo> GearSlots(string profileKey) => [];

        public ApplyResult Apply(string profileKey, OpsRequest request, MemoryOrigin origin, string? sessionId = null) =>
            new() { Rev = 0, Summary = "No changes", NoOp = true };

        public ApplyResult Undo(string profileKey, int? rev = null, MemoryOrigin origin = MemoryOrigin.Undo) =>
            new() { Rev = 0, Summary = "No changes", NoOp = true };

        public IReadOnlyList<MemoryHistoryEntry> History(string profileKey, int limit = 20) => [];

        public HandoffInfo? GetHandoff(string profileKey) => null;

        public ApplyResult WriteHandoff(
            string profileKey,
            Handoff handoff,
            MemoryOrigin origin = MemoryOrigin.Compaction)
        {
            if (WriteError is not null)
            {
                throw WriteError;
            }

            Writes.Add((profileKey, handoff, origin));
            return new ApplyResult
            {
                Rev = 9,
                Summary = "Saved session handoff",
                Changes = [],
            };
        }

        public ApplyResult? ClearHandoff(string profileKey, MemoryOrigin origin) => null;

        public IReadOnlyList<string> RenderPromptParts(string profileKey, string liveCharacter = "") =>
            [.. Parts];

        public string RenderUpdateContext(string profileKey, IReadOnlySet<ChangeKind> kinds) => "";

        public void BeginTurn(TurnContext ctx)
        {
        }

        public void EndTurn(string turnId)
        {
        }

        public void BindSession(string sessionId, string profileKey)
        {
        }

        public string? SessionProfile(string sessionId) => null;

        public MemoryEvent? Reconcile(string profileKey) => null;

        public void AddListener(Action<MemoryEvent> listener)
        {
        }

        public void Close()
        {
        }

        public void Dispose()
        {
        }
    }

    private static GameProfile Profile(TempDirectory temp)
    {
        string guide = temp.WriteFile(
            "poe2.md",
            "# Build Guide\nTarget build: Chaos Dot Witch\n");
        return new GameProfile("poe2", "Path of Exile 2")
        {
            PromptFile = guide,
        };
    }

    private static string Reply(
        string[]? currentGoal = null,
        string[]? recentDecisions = null,
        string[]? openQuestions = null,
        string[]? activeWarnings = null)
    {
        static JsonArray Array(string[] items)
        {
            var array = new JsonArray();
            foreach (string item in items)
            {
                array.Add(item);
            }

            return array;
        }

        return new JsonObject
        {
            ["current_goal"] = Array(currentGoal ?? ["Finish Act 3"]),
            ["recent_decisions"] = Array(recentDecisions ?? []),
            ["open_questions"] = Array(openQuestions ?? []),
            ["active_warnings"] = Array(activeWarnings ?? []),
        }.ToJsonString();
    }

    [Fact]
    public void Load_compaction_request_extracts_exact_block()
    {
        const string expected =
            "[BACKSEAT COMPACTION REQUEST]\n"
            + "Do not call any tools. Do not address the player. "
            + "Reply with exactly one JSON object and nothing else:\n"
            + "{\"current_goal\":[],\"recent_decisions\":[],"
            + "\"open_questions\":[],\"active_warnings\":[],"
            + "\"memory_facts\":[],\"journal_entries\":[]}\n"
            + "Rules:\n"
            + "- current_goal (0-2), recent_decisions (0-5), "
            + "open_questions (0-3), active_warnings (0-3): immediate live state "
            + "for resuming this conversation.\n"
            + "- memory_facts (0-5): ONLY durable facts worth keeping in MEMORY.md "
            + "across sessions (player preferences, spoiler rules, long-term build "
            + "choices, lessons learned). Never copy equipped gear, active gems, "
            + "zone, PoB2 stats, or facts already in DURABLE MEMORY.\n"
            + "- journal_entries (0-5): ONLY concrete dated milestones from this "
            + "chat (boss defeated, act completed, major build milestone).\n"
            + "- Each item is one plain sentence under 140 characters. No markdown, "
            + "no em dashes, no secrets.\n"
            + "- Use an empty list when nothing applies.\n"
            + "[/BACKSEAT COMPACTION REQUEST]";

        string actual = Compaction.LoadCompactionRequest();
        Assert.Equal(expected, actual);
        Assert.DoesNotContain("\u2014", expected, StringComparison.Ordinal);
    }

    [Fact]
    public void Extract_compaction_request_requires_both_markers()
    {
        Assert.Throws<InvalidOperationException>(() =>
            Compaction.ExtractCompactionRequest("no markers here"));
        Assert.Throws<InvalidOperationException>(() =>
            Compaction.ExtractCompactionRequest(
                "<!-- backseat:compaction-request:start -->\nblock"));
        Assert.Throws<InvalidOperationException>(() =>
            Compaction.ExtractCompactionRequest(
                "block\n<!-- backseat:compaction-request:end -->"));
    }

    [Fact]
    public void Compact_prewarm_prompt_constant()
    {
        Assert.Equal(
            "[BACKSEAT SESSION SEED]\n"
            + "Do not call any tools. Do not address the player. "
            + "Reply with exactly: OK\n"
            + "[/BACKSEAT SESSION SEED]",
            Compaction.CompactPrewarmPrompt);
    }

    [Fact]
    public void Acceptor_parses_fenced_reply_and_writes_handoff()
    {
        using var temp = new TempDirectory();
        var memory = new FakeMemory();
        Func<string, ApplyResult> accept = Compaction.BuildCompactionAcceptor(
            memory,
            profileKey: "poe2",
            reason: CompactionReason.TurnLimit,
            turns: 16,
            character: "WitchyName");
        string reply = "Here it is:\n```json\n"
            + Reply(
                recentDecisions: ["Dropped Volcano"],
                activeWarnings: ["Chaos resistance is negative"])
            + "\n```";
        ApplyResult result = accept(reply);

        Assert.Equal(9, result.Rev);
        Assert.Single(memory.Writes);
        (string profileKey, Handoff handoff, MemoryOrigin origin) = memory.Writes[0];
        Assert.Equal("poe2", profileKey);
        Assert.Equal(MemoryOrigin.Compaction, origin);
        Assert.Equal(16, handoff.TurnsSummarized);
        Assert.Equal(CompactionReason.TurnLimit, handoff.Reason);
        Assert.Equal("WitchyName", handoff.Character);
        Assert.Equal(["Finish Act 3"], handoff.CurrentGoal);
        Assert.Equal(["Dropped Volcano"], handoff.RecentDecisions);
        Assert.Equal(["Chaos resistance is negative"], handoff.ActiveWarnings);
    }

    [Fact]
    public void Acceptor_dedupes_exact_lines_from_build_guide_and_character_memory()
    {
        using var temp = new TempDirectory();
        var memory = new FakeMemory
        {
            Parts =
            [
                "[CHARACTER MEMORY rev 2, updated 2026-12-15 21:04]\n"
                + "Skills: Essence Drain\n"
                + "[/CHARACTER MEMORY]",
                "[SESSION HANDOFF from just now, after 4 turns]\n"
                + "Current goal: Carry this forward\n"
                + "[/SESSION HANDOFF]",
            ],
        };
        GameProfile profile = Profile(temp);
        Func<string, ApplyResult> accept = Compaction.BuildCompactionAcceptor(
            memory,
            profile,
            reason: CompactionReason.Manual,
            turns: 4);
        accept(Reply(
            currentGoal: ["Essence Drain", "Carry this forward"],
            recentDecisions:
            [
                "Chaos Dot Witch",
                "Bought a Chiming Staff",
                "Skills: Essence Drain",
            ]));

        Assert.Single(memory.Writes);
        Handoff written = memory.Writes[0].Handoff;
        Assert.Equal(["Essence Drain", "Carry this forward"], written.CurrentGoal);
        Assert.Equal(
            ["Chaos Dot Witch", "Bought a Chiming Staff"],
            written.RecentDecisions);
    }

    [Fact]
    public void Acceptor_enforces_1000_char_body_cap()
    {
        using var temp = new TempDirectory();
        static string LongItem(string prefix) => (prefix + " " + new string('x', 138))[..140];

        var memory = new FakeMemory();
        GameProfile profile = Profile(temp);
        Func<string, ApplyResult> accept = Compaction.BuildCompactionAcceptor(
            memory,
            profile,
            reason: CompactionReason.Idle,
            turns: 5);
        accept(Reply(
            currentGoal: ["Short goal"],
            openQuestions: Enumerable.Range(0, 3).Select(index => LongItem($"OQ{index}")).ToArray(),
            recentDecisions: Enumerable.Range(0, 5).Select(index => LongItem($"RD{index}")).ToArray(),
            activeWarnings: Enumerable.Range(0, 3).Select(index => LongItem($"AW{index}")).ToArray()));

        Assert.Single(memory.Writes);
        Handoff handoff = memory.Writes[0].Handoff;
        string body = HandoffCodec.RenderHandoffMarkdown(handoff).Split('\n', 2)[1].TrimEnd('\n');
        Assert.True(body.Length <= 1000);
        Assert.Empty(handoff.OpenQuestions);
        Assert.Equal(3, handoff.ActiveWarnings.Count);
        Assert.InRange(handoff.RecentDecisions.Count, 1, 4);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{broken")]
    public void Acceptor_rejects_malformed_reply(string reply)
    {
        using var temp = new TempDirectory();
        var memory = new FakeMemory();
        GameProfile profile = Profile(temp);
        Func<string, ApplyResult> accept = Compaction.BuildCompactionAcceptor(
            memory,
            profile,
            reason: CompactionReason.Voice,
            turns: 3);
        Assert.Throws<HandoffRejected>(() => accept(reply));
        Assert.Empty(memory.Writes);
    }

    [Fact]
    public void Acceptor_accepts_prompt_compliant_empty_current_goal()
    {
        using var temp = new TempDirectory();
        var memory = new FakeMemory();
        GameProfile profile = Profile(temp);
        Func<string, ApplyResult> accept = Compaction.BuildCompactionAcceptor(
            memory,
            profile,
            reason: CompactionReason.Voice,
            turns: 3);
        accept(Reply(currentGoal: []));
        Assert.Single(memory.Writes);
        Assert.Empty(memory.Writes[0].Handoff.CurrentGoal);
    }

    [Fact]
    public void Acceptor_propagates_memory_op_error_from_write_handoff()
    {
        using var temp = new TempDirectory();
        var expected = new MemoryOpError(MemoryErrorCodes.HistoryConflict, "history conflict");
        var memory = new FakeMemory { WriteError = expected };
        GameProfile profile = Profile(temp);
        Func<string, ApplyResult> accept = Compaction.BuildCompactionAcceptor(
            memory,
            profile,
            reason: CompactionReason.Manual,
            turns: 2);
        MemoryOpError actual = Assert.Throws<MemoryOpError>(() => accept(Reply()));
        Assert.Same(expected, actual);
        Assert.Equal(MemoryErrorCodes.HistoryConflict, actual.Code);
    }
}
