using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Orchestration;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class CopilotOrchestratorContextUsageTests
{
    private static ContextUsageInfo Usage() => new()
    {
        InputTokens = 14_200,
        OutputTokens = 300,
        CacheReadTokens = 200,
        CacheCreationTokens = 100,
        ThinkingTokens = 50,
        TotalTokens = 14_800,
        ContextWindowTokens = 1_048_576,
        IsEstimatedWindow = true,
        Model = "gemini-4-neon-low",
    };

    [Fact]
    public async Task Session_reset_clears_bus_context_usage()
    {
        var cfg = new AppConfig();
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(cfg));
        var h = new OrchestratorHarness(cfg: cfg, eventSink: bus);
        try
        {
            h.Orch.MarkReady();
            bus.EmitContextUsage(Usage());
            Assert.NotNull(bus.GetSnapshot().ContextUsage);

            await h.Orch.ResetSessionAsync();

            Assert.Null(bus.GetSnapshot().ContextUsage);
            Assert.Equal(0, bus.GetSnapshot().TurnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Profile_switch_clears_bus_context_usage()
    {
        var cfg = new AppConfig();
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(cfg));
        var h = new OrchestratorHarness(cfg: cfg, eventSink: bus);
        try
        {
            h.Orch.MarkReady();
            bus.EmitContextUsage(Usage());
            Assert.NotNull(bus.GetSnapshot().ContextUsage);

            GameProfile profile = await h.Orch.SwitchProfileToAsync("general");

            Assert.Equal("general", profile.Key);
            Assert.Equal("general", bus.GetSnapshot().ActiveProfile);
            Assert.Null(bus.GetSnapshot().ContextUsage);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Backend_recycle_clears_bus_context_usage()
    {
        var cfg = new AppConfig();
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(cfg));
        var h = new OrchestratorHarness(cfg: cfg, eventSink: bus);
        try
        {
            bus.EmitContextUsage(Usage());
            Assert.NotNull(bus.GetSnapshot().ContextUsage);

            h.Orch.HandleBackendRecycle("reached max_turns=20");

            Assert.Null(bus.GetSnapshot().ContextUsage);
            Assert.Equal(0, bus.GetSnapshot().TurnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Successful_compaction_clears_bus_context_usage_and_turn_count()
    {
        var cfg = new AppConfig();
        cfg.Profiles["poe2"].HandoffFile = "profiles/poe2_handoff.md";
        cfg.Llm.CompactIdleSeconds = 0;
        var order = new List<string>();
        var llm = new CompactingFakeLlm(order);
        var memory = new FakeMemory();
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(cfg));
        var h = new OrchestratorHarness(cfg: cfg, llm: llm, memory: memory, eventSink: bus);
        try
        {
            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("one", false));
            await h.Orch.WaitForTurnIdleAsync();
            Assert.True(await h.Orch.SubmitTextTurnAsync("two", false));
            await h.Orch.WaitForTurnIdleAsync();
            Assert.Equal(2, h.Orch.TurnCount);
            Assert.Equal(2, bus.GetSnapshot().TurnCount);

            bus.EmitContextUsage(Usage());
            Assert.NotNull(bus.GetSnapshot().ContextUsage);

            Assert.Equal(
                "started",
                await h.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
            await h.Orch.WaitForCompactionIdleAsync();

            Assert.Equal("done", bus.GetSnapshot().Compaction.LastOutcome);
            Assert.Null(bus.GetSnapshot().ContextUsage);
            Assert.Equal(0, bus.GetSnapshot().TurnCount);
            Assert.Single(memory.WriteCalls);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Compaction_auto_turns_setting_does_not_clear_bus_context_usage()
    {
        var cfg = new AppConfig();
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(cfg));
        var h = new OrchestratorHarness(cfg: cfg, eventSink: bus);
        try
        {
            bus.EmitContextUsage(Usage());
            bus.SetCompactionAutoAtTurns(12);
            Assert.NotNull(bus.GetSnapshot().ContextUsage);
            Assert.Equal(12, bus.GetSnapshot().Compaction.AutoAtTurns);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }
}
