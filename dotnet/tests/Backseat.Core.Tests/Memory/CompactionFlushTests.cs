using System.Globalization;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Tests.Infrastructure;
using Backseat.Core.Tests.Orchestration;
using Xunit;

namespace Backseat.Core.Tests.Memory;

public sealed class CompactionFlushTests
{
    private static (AppConfig Cfg, string Profiles) MakeCfg(TempDirectory temp)
    {
        string profiles = temp.CreateDirectory("profiles");
        string guide = temp.WriteFile(
            "profiles/poe2.md",
            "# Build Guide\nTarget build: Chaos Dot Witch\n");
        var poe2 = new GameProfile("poe2", "Path of Exile 2")
        {
            PromptFile = guide,
            GearFile = Path.Combine(profiles, "poe2_gear.md"),
            CharacterFile = Path.Combine(profiles, "poe2_character.json"),
            HandoffFile = Path.Combine(profiles, "poe2_handoff.md"),
            MemorySchema = "poe2",
        };
        var general = new GameProfile("general", "General Gaming")
        {
            HandoffFile = Path.Combine(profiles, "general_handoff.md"),
            MemorySchema = "generic",
        };
        var cfg = new AppConfig
        {
            Profiles = new Dictionary<string, GameProfile>(StringComparer.Ordinal)
            {
                ["poe2"] = poe2,
                ["general"] = general,
            },
            ActiveProfileKey = "poe2",
        };
        return (cfg, profiles);
    }

    private static string Reply(
        string[]? memoryFacts = null,
        string[]? journalEntries = null,
        bool includeExtended = true,
        string[]? currentGoal = null)
    {
        static JsonArray Array(IEnumerable<string> items)
        {
            var array = new JsonArray();
            foreach (string item in items)
            {
                array.Add(item);
            }

            return array;
        }

        var obj = new JsonObject
        {
            ["current_goal"] = Array(currentGoal ?? ["Finish Act 3"]),
            ["recent_decisions"] = new JsonArray(),
            ["open_questions"] = new JsonArray(),
            ["active_warnings"] = new JsonArray(),
        };
        if (includeExtended)
        {
            obj["memory_facts"] = Array(memoryFacts ?? []);
            obj["journal_entries"] = Array(journalEntries ?? []);
        }

        return obj.ToJsonString();
    }

    [Fact]
    public void Parse_compaction_reply_accepts_legacy_four_key_json_with_empty_flush()
    {
        CompactionFlushPayload payload = HandoffCodec.ParseCompactionReply(
            Reply(includeExtended: false),
            profile: "poe2",
            createdAt: "2026-12-16T11:46:00Z",
            turnsSummarized: 4,
            reason: CompactionReason.TurnLimit);

        Assert.Equal("poe2", payload.Handoff.Profile);
        Assert.Equal(["Finish Act 3"], payload.Handoff.CurrentGoal);
        Assert.Empty(payload.MemoryFacts);
        Assert.Empty(payload.JournalEntries);
    }

    [Fact]
    public void Acceptor_parses_legacy_reply_writes_handoff_and_skips_flush()
    {
        using var temp = new TempDirectory();
        (AppConfig cfg, string profiles) = MakeCfg(temp);
        using var memory = new MemoryService(cfg, acquireLock: false, profilesDirectory: profiles);
        Func<string, ApplyResult> accept = Compaction.BuildCompactionAcceptor(
            memory,
            cfg.Profiles["poe2"],
            CompactionReason.Manual,
            turns: 4,
            character: "Witchy");

        ApplyResult result = accept(Reply(includeExtended: false));

        Assert.False(result.NoOp);
        string handoff = File.ReadAllText(cfg.Profiles["poe2"].HandoffFile);
        Assert.Contains("## Current Goal\n- Finish Act 3", handoff, StringComparison.Ordinal);
        Assert.Empty(memory.GetMemoryFacts("poe2"));
        Assert.DoesNotContain(
            memory.ListMemoryFiles("poe2"),
            entry => string.Equals(entry.Kind, "journal", StringComparison.Ordinal));
    }

    [Fact]
    public void Acceptor_persists_extended_flush_and_keeps_handoff_focused()
    {
        using var temp = new TempDirectory();
        (AppConfig cfg, string profiles) = MakeCfg(temp);
        using var memory = new MemoryService(cfg, acquireLock: false, profilesDirectory: profiles);
        Func<string, ApplyResult> accept = Compaction.BuildCompactionAcceptor(
            memory,
            cfg.Profiles["poe2"],
            CompactionReason.Manual,
            turns: 6,
            character: "Witchy");

        ApplyResult result = accept(Reply(
            memoryFacts:
            [
                "Prefers spoiler-free boss hints",
                "Follows a chaos dot build",
            ],
            journalEntries:
            [
                "Beat Count Geonor in Act 1",
            ]));

        Assert.False(result.NoOp);
        string handoff = File.ReadAllText(cfg.Profiles["poe2"].HandoffFile);
        Assert.Contains("## Current Goal\n- Finish Act 3", handoff, StringComparison.Ordinal);
        Assert.DoesNotContain("Prefers spoiler-free boss hints", handoff, StringComparison.Ordinal);
        Assert.DoesNotContain("Beat Count Geonor", handoff, StringComparison.Ordinal);

        IReadOnlyList<MemoryFactLine> facts = memory.GetMemoryFacts("poe2");
        Assert.Contains(facts, fact => fact.Text == "Prefers spoiler-free boss hints");
        Assert.Contains(facts, fact => fact.Text == "Follows a chaos dot build");

        string month = DateTimeOffset.UtcNow.UtcDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        string journal = memory.ReadMemoryFile("poe2", $"journal/{month}.md");
        Assert.Matches("- \\d{4}-\\d{2}-\\d{2} Beat Count Geonor in Act 1", journal);
    }

    [Fact]
    public void Acceptor_skips_invalid_secret_duplicate_and_overcap_entries_without_failing()
    {
        using var temp = new TempDirectory();
        (AppConfig cfg, string profiles) = MakeCfg(temp);
        using var memory = new MemoryService(cfg, acquireLock: false, profilesDirectory: profiles);
        memory.AddMemoryFact("poe2", "Prefers spoiler-free boss hints", "2026-12-19");
        Func<string, ApplyResult> accept = Compaction.BuildCompactionAcceptor(
            memory,
            cfg.Profiles["poe2"],
            CompactionReason.Manual,
            turns: 6);

        ApplyResult result = accept(Reply(
            memoryFacts:
            [
                "prefers SPOILER-FREE boss hints",
                "my token is sk-live-1234567890abcdef123456",
                "Bad \u2014 em dash fact",
                "Follows a chaos dot build",
                "Plays with keyboard and mouse",
                "Over cap memory fact",
            ],
            journalEntries:
            [
                "journal secret sk-proj-abcdef1234567890",
                "Bad \u2014 journal entry",
                "Beat Count Geonor in Act 1",
                "Completed Act 1",
                "Unlocked Ascendancy",
                "Over cap journal entry",
            ]));

        Assert.False(result.NoOp);
        string handoff = File.ReadAllText(cfg.Profiles["poe2"].HandoffFile);
        Assert.Contains("## Current Goal\n- Finish Act 3", handoff, StringComparison.Ordinal);

        IReadOnlyList<MemoryFactLine> facts = memory.GetMemoryFacts("poe2");
        Assert.Equal(3, facts.Count);
        Assert.Single(facts, fact => fact.Text == "Prefers spoiler-free boss hints");
        Assert.Contains(facts, fact => fact.Text == "Follows a chaos dot build");
        Assert.Contains(facts, fact => fact.Text == "Plays with keyboard and mouse");
        Assert.DoesNotContain(
            facts,
            fact => fact.Text.Contains("sk-", StringComparison.OrdinalIgnoreCase)
                || fact.Text.Contains("Over cap", StringComparison.Ordinal));

        string month = DateTimeOffset.UtcNow.UtcDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        string journal = memory.ReadMemoryFile("poe2", $"journal/{month}.md");
        Assert.DoesNotContain("sk-proj-abcdef1234567890", journal, StringComparison.Ordinal);
        Assert.DoesNotContain("Bad \u2014 journal entry", journal, StringComparison.Ordinal);
        Assert.DoesNotContain("Over cap journal entry", journal, StringComparison.Ordinal);
        Assert.Matches("- \\d{4}-\\d{2}-\\d{2} Beat Count Geonor in Act 1", journal);
        Assert.Matches("- \\d{4}-\\d{2}-\\d{2} Completed Act 1", journal);
        Assert.Matches("- \\d{4}-\\d{2}-\\d{2} Unlocked Ascendancy", journal);
    }

    [Fact]
    public async Task Compaction_controller_is_available_for_generic_profile_with_handoff_file()
    {
        var cfg = new AppConfig { ActiveProfileKey = "general" };
        cfg.Llm.CompactIdleSeconds = 0;
        cfg.Profiles["general"].HandoffFile = "profiles/general_handoff.md";
        var h = new CompactionHarness(cfg: cfg);
        try
        {
            await h.TwoTurnsAsync();

            Assert.Equal(
                "started",
                await h.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
            await h.WaitCompactionIdleAsync();

            Assert.Single(h.Llm.CompactCalls);
            Assert.Equal("done", h.Sink.LastCompaction.State.LastOutcome);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }
}
