using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class OrchestratorRecalledMemoryTests
{
    private static readonly MemoryRecallResult SampleRecall = new(
        [
            new MemoryRecallHit(
                "journal/2026-12-27.md",
                "2026-12-27 Journal",
                "journal",
                new DateOnly(2026, 12, 27),
                4,
                "Beat Jamanra after learning his lightning storm pattern",
                6.5),
        ],
        "[RECALLED MEMORY]\n"
        + "Historical past-session notes for reference only. Current Playthrough Brief, live screen, and equipped gear always override older entries.\n"
        + "- [2026-12-27 Journal] Beat Jamanra after learning his lightning storm pattern\n"
        + "[/RECALLED MEMORY]",
        false);

    [Fact]
    public async Task Recalled_memory_is_injected_into_extra_context_with_user_text()
    {
        var memory = new FakeMemory
        {
            RecallHandler = (_, _, _, _, _) => SampleRecall,
        };
        var harness = new OrchestratorHarness(
            memory: memory,
            transcript: "How do I beat Jamanra?");
        try
        {
            harness.Orch.MarkReady();
            await harness.RunPttAsync(PttMode.Voice);

            var call = Assert.Single(memory.RecallCalls);
            Assert.Equal("poe2", call.ProfileKey);
            Assert.Equal("How do I beat Jamanra?", call.UserText);
            Assert.Equal(3, call.MaxHits);
            Assert.Equal(700, call.MaxChars);

            FakeLlm llm = Assert.IsType<FakeLlm>(harness.Llm);
            CopilotRequest request = Assert.Single(llm.Requests);
            Assert.Contains("[RECALLED MEMORY]", request.ExtraContext, StringComparison.Ordinal);
            Assert.Contains(
                "- [2026-12-27 Journal] Beat Jamanra after learning his lightning storm pattern",
                request.ExtraContext,
                StringComparison.Ordinal);
            Assert.EndsWith("[/RECALLED MEMORY]", request.ExtraContext, StringComparison.Ordinal);
        }
        finally
        {
            await harness.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Recall_failure_is_fail_closed_and_does_not_break_the_turn()
    {
        var memory = new FakeMemory
        {
            RecallError = new InvalidOperationException("sqlite exploded"),
        };
        var harness = new OrchestratorHarness(memory: memory, transcript: "How do I beat Jamanra?");
        try
        {
            harness.Orch.MarkReady();
            await harness.RunPttAsync(PttMode.Voice);

            FakeLlm llm = Assert.IsType<FakeLlm>(harness.Llm);
            CopilotRequest request = Assert.Single(llm.Requests);
            Assert.DoesNotContain("[RECALLED MEMORY]", request.ExtraContext, StringComparison.Ordinal);
            Assert.Single(memory.RecallCalls);
        }
        finally
        {
            await harness.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Recall_is_skipped_when_memory_is_disabled_or_absent()
    {
        var disabledCfg = new AppConfig();
        disabledCfg.Memory.Enabled = false;
        var memory = new FakeMemory
        {
            RecallHandler = (_, _, _, _, _) => SampleRecall,
        };
        var disabled = new OrchestratorHarness(
            cfg: disabledCfg,
            memory: memory,
            transcript: "How do I beat Jamanra?");
        try
        {
            disabled.Orch.MarkReady();
            await disabled.RunPttAsync(PttMode.Voice);
            Assert.Empty(memory.RecallCalls);
            Assert.DoesNotContain(
                "[RECALLED MEMORY]",
                Assert.Single(Assert.IsType<FakeLlm>(disabled.Llm).Requests).ExtraContext,
                StringComparison.Ordinal);
        }
        finally
        {
            await disabled.Orch.CloseAsync();
        }

        var absent = new OrchestratorHarness(memory: null, transcript: "How do I beat Jamanra?");
        try
        {
            absent.Orch.MarkReady();
            await absent.RunPttAsync(PttMode.Voice);
            Assert.DoesNotContain(
                "[RECALLED MEMORY]",
                Assert.Single(Assert.IsType<FakeLlm>(absent.Llm).Requests).ExtraContext,
                StringComparison.Ordinal);
        }
        finally
        {
            await absent.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Real_memory_service_recall_is_wired_end_to_end_for_topic_notes()
    {
        using var temp = new TempDirectory();
        string profiles = temp.CreateDirectory("profiles");
        temp.WriteFile(
            "profiles/memory/poe2/boss-notes.md",
            "# Boss notes\nJamanra weakness is cold damage.\n");
        var cfg = new AppConfig();
        cfg.Poe2.Enabled = false;
        using var memory = new MemoryService(cfg, acquireLock: false, profilesDirectory: profiles);
        var harness = new OrchestratorHarness(
            cfg: cfg,
            memory: memory,
            transcript: "How do I beat Jamanra?");
        try
        {
            harness.Orch.MarkReady();
            await harness.RunPttAsync(PttMode.Voice);

            CopilotRequest request = Assert.Single(Assert.IsType<FakeLlm>(harness.Llm).Requests);
            Assert.Contains("[RECALLED MEMORY]", request.ExtraContext, StringComparison.Ordinal);
            Assert.Contains("Jamanra weakness is cold damage.", request.ExtraContext, StringComparison.Ordinal);
            Assert.Contains("[Topic: Boss Notes]", request.ExtraContext, StringComparison.Ordinal);
        }
        finally
        {
            await harness.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Brief_lines_are_not_repeated_in_recalled_memory_block()
    {
        using var temp = new TempDirectory();
        string profiles = temp.CreateDirectory("profiles");
        temp.WriteFile(
            "profiles/memory/poe2/MEMORY.md",
            "- 2026-12-27 Jamanra weakness is cold\n");
        var cfg = new AppConfig();
        cfg.Poe2.Enabled = false;
        using var memory = new MemoryService(cfg, acquireLock: false, profilesDirectory: profiles);
        var harness = new OrchestratorHarness(
            cfg: cfg,
            memory: memory,
            transcript: "How do I beat Jamanra?");
        try
        {
            harness.Orch.MarkReady();
            await harness.RunPttAsync(PttMode.Voice);

            CopilotRequest request = Assert.Single(Assert.IsType<FakeLlm>(harness.Llm).Requests);
            Assert.Contains("[PLAYTHROUGH BRIEF", request.ExtraContext, StringComparison.Ordinal);
            Assert.Contains("Jamanra weakness is cold", request.ExtraContext, StringComparison.Ordinal);
            Assert.DoesNotContain("[RECALLED MEMORY]", request.ExtraContext, StringComparison.Ordinal);
        }
        finally
        {
            await harness.Orch.CloseAsync();
        }
    }
}
