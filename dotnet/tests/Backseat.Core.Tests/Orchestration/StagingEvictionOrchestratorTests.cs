using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Orchestration;
using Backseat.Core.Tests.Orchestration;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class StagingEvictionOrchestratorTests
{
    [Fact]
    public async Task AutoStage_eleventh_poe2_item_evicts_oldest_and_emits_ten_item_notice()
    {
        var sink = new FakeSink();
        var h = new OrchestratorHarness(eventSink: sink);
        try
        {
            for (int index = 1; index <= 10; index++)
            {
                Assert.Equal(index, await h.Orch.AutoStageClipboardTextAsync(MakeItem($"Item {index}")));
            }

            StagingState tenth = h.Orch.GetStagingState();
            Assert.Equal(10, tenth.MaxStagedClips);
            Assert.Equal(10, tenth.Clips.Count);
            Assert.Equal("Item 1", tenth.Clips[0].Label);
            Assert.Equal("", tenth.EvictionNotice);

            Assert.Equal(10, await h.Orch.AutoStageClipboardTextAsync(MakeItem("Item 11")));

            StagingState state = h.Orch.GetStagingState();
            Assert.Equal(10, state.Clips.Count);
            Assert.Equal("Item 2", state.Clips[0].Label);
            Assert.Equal("Item 11", state.Clips[^1].Label);
            Assert.Equal("10-item limit reached; dropped oldest item (Item 1).", state.EvictionNotice);
            Assert.Equal(10, sink.Stagings[^1].MaxStagedClips);
            Assert.Equal(state.EvictionNotice, sink.Stagings[^1].EvictionNotice);
            Assert.Empty(h.Notices);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Eviction_notice_uses_custom_cap_and_clears_on_remove_clear_and_drain()
    {
        var cfg = new AppConfig();
        cfg.Screen.MaxStagedClips = 2;
        var sink = new FakeSink();
        var h = new OrchestratorHarness(cfg: cfg, eventSink: sink);
        try
        {
            Assert.Equal(1, h.Orch.StageClipboardText("first item"));
            Assert.Equal(2, h.Orch.StageClipboardText("second item"));
            Assert.Equal("", h.Orch.GetStagingState().EvictionNotice);

            Assert.Equal(2, h.Orch.StageClipboardText("third item"));
            StagingState evicted = h.Orch.GetStagingState();
            Assert.Equal("2-item limit reached; dropped oldest item (first item).", evicted.EvictionNotice);
            Assert.Equal(["second item", "third item"], evicted.Clips.Select(clip => clip.Label));

            Assert.True(h.Orch.RemoveStagedItem(evicted.Clips[0].Id));
            StagingState afterRemove = h.Orch.GetStagingState();
            Assert.Equal(["third item"], afterRemove.Clips.Select(clip => clip.Label));
            Assert.Equal("", afterRemove.EvictionNotice);

            Assert.Equal(2, h.Orch.StageClipboardText("fourth item"));
            Assert.Equal("", h.Orch.GetStagingState().EvictionNotice);
            Assert.Equal(2, h.Orch.StageClipboardText("fifth item"));
            Assert.NotEqual("", h.Orch.GetStagingState().EvictionNotice);

            h.Orch.ClearStaging();
            StagingState cleared = h.Orch.GetStagingState();
            Assert.Empty(cleared.Clips);
            Assert.Equal("", cleared.EvictionNotice);
            Assert.Equal("", sink.Stagings[^1].EvictionNotice);

            Assert.Equal(1, h.Orch.StageClipboardText("sixth item"));
            Assert.Equal(2, h.Orch.StageClipboardText("seventh item"));
            Assert.Equal("", h.Orch.GetStagingState().EvictionNotice);
            Assert.Equal(2, h.Orch.StageClipboardText("eighth item"));
            Assert.Equal(
                "2-item limit reached; dropped oldest item (sixth item).",
                h.Orch.GetStagingState().EvictionNotice);

            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("describe the staged item", false));
            await h.Orch.WaitForTurnIdleAsync();
            StagingState drained = h.Orch.GetStagingState();
            Assert.Empty(drained.Clips);
            Assert.Equal("", drained.EvictionNotice);
            Assert.Equal("", sink.Stagings[^1].EvictionNotice);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Retry_payload_keeps_eleven_clips_for_default_ten_cap()
    {
        var llm = new FailingLlm();
        var bus = new UiEventBus();
        var h = new OrchestratorHarness(llm: llm, eventSink: bus);
        try
        {
            h.Orch.MarkReady();
            for (int index = 1; index <= 10; index++)
            {
                h.Orch.StageClipboardText($"clip {index}");
            }

            h.Clipboard.Value = MakeItem("Live Clip");
            await h.RunPttAsync(PttMode.Clipboard);

            TurnRecord failed = Assert.Single(bus.GetSnapshot().Turns);
            CopilotRequest first = Assert.Single(llm.Requests);
            Assert.Equal(11, first.ClipboardItems.Count);
            Assert.Contains("Live Clip", first.ClipboardItems[^1], StringComparison.Ordinal);

            Assert.True(await h.Orch.RetryTurnAsync(new RetryTurnRequest
            {
                TurnId = failed.TurnId,
                Prompt = failed.Question,
                Mode = PttMode.Clipboard,
                Attachments = [.. failed.Attachments],
                SpeakReply = false,
            }));
            await h.Orch.WaitForTurnIdleAsync();

            CopilotRequest retried = llm.Requests[1];
            Assert.Equal(11, retried.ClipboardItems.Count);
            Assert.Contains("Live Clip", retried.ClipboardItems[^1], StringComparison.Ordinal);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Non_evicting_add_after_ttl_expiry_clears_stale_eviction_notice()
    {
        var cfg = new AppConfig();
        cfg.Screen.MaxStagedClips = 2;
        cfg.Screen.StagingTtlSeconds = 90;
        var clock = new MutableTestClock();
        var sink = new FakeSink();
        var h = new OrchestratorHarness(cfg: cfg, eventSink: sink, clock: clock);
        try
        {
            Assert.Equal(1, h.Orch.StageClipboardText("A"));
            Assert.Equal(2, h.Orch.StageClipboardText("B"));
            Assert.Equal("", h.Orch.GetStagingState().EvictionNotice);

            clock.Advance(50);
            Assert.Equal(2, h.Orch.StageClipboardText("C"));
            Assert.Equal(
                "2-item limit reached; dropped oldest item (A).",
                h.Orch.GetStagingState().EvictionNotice);

            clock.Advance(45);
            Assert.Equal(2, h.Orch.StageClipboardText("D"));
            StagingState state = h.Orch.GetStagingState();
            Assert.Equal(["C", "D"], state.Clips.Select(clip => clip.Label));
            Assert.Equal("", state.EvictionNotice);
            Assert.Equal("", sink.Stagings[^1].EvictionNotice);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    private sealed class MutableTestClock : IClock
    {
        public double MonotonicSeconds { get; private set; } = 1000.0;

        public double UnixSeconds => MonotonicSeconds;

        public DateTimeOffset UtcNow => DateTimeOffset.UnixEpoch.AddSeconds(MonotonicSeconds);

        public void Advance(double seconds)
        {
            MonotonicSeconds += seconds;
        }
    }

    private static string MakeItem(string name) =>
        $"Item Class: Bows\r\nRarity: Rare\r\n{name}\r\nDualstring Bow\r\n--------\r\nBody";
}
