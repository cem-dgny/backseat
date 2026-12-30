using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Orchestration;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class Poe2F10ClipboardGuardTests
{
    [Theory]
    [InlineData("BM25")]
    [InlineData("just some random chat message")]
    [InlineData("https://example.com/trade?q=headhunter")]
    public async Task F10_on_poe2_skips_non_item_clipboard_but_sends_voice_turn_and_warns(string clipboard)
    {
        var sink = new FakeSink();
        var h = new OrchestratorHarness(clipboard: clipboard, eventSink: sink);
        try
        {
            await h.RunPttAsync(PttMode.Clipboard);

            CopilotRequest request = Assert.Single(Assert.IsType<FakeLlm>(h.Llm).Requests);
            Assert.Equal(PttMode.Clipboard, request.Mode);
            Assert.Equal("what is this?", request.Transcript);
            Assert.Empty(request.ClipboardItems);
            Assert.Empty(request.Images);
            Assert.Single(h.Stt.Calls);
            Assert.Equal(["ptt_clipboard_start", "ptt_stop"], h.Chimes.Cues);

            Assert.Single(sink.Transcripts);
            Assert.Empty(sink.Transcripts[0].Attachments);
            Assert.Single(sink.TurnDone);

            UiNotice notice = Assert.Single(h.Notices);
            Assert.Equal(CopilotOrchestrator.F10ClipboardSkippedWarning, notice.Message);
            Assert.Equal("warning", notice.Severity);
            Assert.Contains("Clipboard skipped on F10", notice.Message, StringComparison.Ordinal);
            Assert.Contains("didn't look like a PoE2 item", notice.Message, StringComparison.Ordinal);
            Assert.Contains("Ctrl+C", notice.Message, StringComparison.Ordinal);
            Assert.Contains("Settings > Path of Exile 2", notice.Message, StringComparison.Ordinal);
            Assert.DoesNotContain('\u2014', notice.Message);

            Assert.Equal(0, h.Clipboard.ReadImageCalls);
            Assert.Equal(0, h.Staging.ClipCount);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task F10_on_poe2_with_guard_attaches_genuine_item_without_warning()
    {
        var sink = new FakeSink();
        var h = new OrchestratorHarness(clipboard: TestItems.Helmet, eventSink: sink);
        try
        {
            await h.RunPttAsync(PttMode.Clipboard);

            CopilotRequest request = Assert.Single(Assert.IsType<FakeLlm>(h.Llm).Requests);
            Assert.Equal(PttMode.Clipboard, request.Mode);
            Assert.Equal([TestItems.Helmet], request.ClipboardItems);
            Assert.Empty(request.Images);
            Assert.Single(h.Stt.Calls);
            Assert.Empty(h.Notices);

            Assert.Single(sink.Transcripts);
            AttachmentSummary attachment = Assert.Single(sink.Transcripts[0].Attachments);
            Assert.Equal("clipboard", attachment.Kind);
            Assert.Single(sink.TurnDone);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task F10_on_poe2_with_guard_skips_only_live_non_item_and_keeps_staged_item()
    {
        var sink = new FakeSink();
        var h = new OrchestratorHarness(clipboard: "BM25", eventSink: sink);
        try
        {
            Assert.Equal(1, h.Orch.StageClipboardText(TestItems.Helmet));

            await h.RunPttAsync(PttMode.Clipboard);

            CopilotRequest request = Assert.Single(Assert.IsType<FakeLlm>(h.Llm).Requests);
            Assert.Equal([TestItems.Helmet], request.ClipboardItems);
            Assert.Single(h.Notices);
            Assert.Single(sink.TurnDone);
            Assert.Equal(0, h.Staging.ClipCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Theory]
    [InlineData("guard_off")]
    [InlineData("poe2_disabled")]
    [InlineData("general_profile")]
    public async Task F10_attaches_non_item_clipboard_when_guard_is_inactive(string scenario)
    {
        var cfg = new AppConfig();
        switch (scenario)
        {
            case "guard_off":
                cfg.Poe2.RequirePoe2ItemOnF10 = false;
                break;
            case "poe2_disabled":
                cfg.Poe2.Enabled = false;
                break;
            case "general_profile":
                cfg.ActiveProfileKey = "general";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "Unknown scenario.");
        }

        var sink = new FakeSink();
        var h = new OrchestratorHarness(cfg: cfg, clipboard: "BM25", eventSink: sink);
        try
        {
            await h.RunPttAsync(PttMode.Clipboard);

            CopilotRequest request = Assert.Single(Assert.IsType<FakeLlm>(h.Llm).Requests);
            Assert.Equal(PttMode.Clipboard, request.Mode);
            Assert.Equal(["BM25"], request.ClipboardItems);
            Assert.Empty(h.Notices);
            Assert.Single(sink.Transcripts);
            AttachmentSummary attachment = Assert.Single(sink.Transcripts[0].Attachments);
            Assert.Equal("clipboard", attachment.Kind);
            Assert.Single(sink.TurnDone);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task F10_guard_hot_reloads_via_ConfigService_between_turns_on_running_orchestrator()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);
        var sink = new FakeSink();
        var h = new OrchestratorHarness(cfg: cfg, clipboard: "BM25", eventSink: sink);
        try
        {
            await h.RunPttAsync(PttMode.Clipboard);

            FakeLlm llm = Assert.IsType<FakeLlm>(h.Llm);
            Assert.Empty(llm.Requests[0].ClipboardItems);
            Assert.Single(h.Notices);

            ConfigPatchResult disabled = await service.PatchAsync(new ConfigPatch
            {
                Poe2 = new Poe2ConfigPatch { RequirePoe2ItemOnF10 = false },
            });
            Assert.Empty(disabled.RestartRequired);
            Assert.False(cfg.Poe2.RequirePoe2ItemOnF10);

            await h.RunPttAsync(PttMode.Clipboard, 2.0, 3.0);

            Assert.Equal(["BM25"], llm.Requests[1].ClipboardItems);
            Assert.Single(h.Notices);
            AttachmentSummary attached = Assert.Single(sink.Transcripts[1].Attachments);
            Assert.Equal("clipboard", attached.Kind);

            ConfigPatchResult enabled = await service.PatchAsync(new ConfigPatch
            {
                Poe2 = new Poe2ConfigPatch { RequirePoe2ItemOnF10 = true },
            });
            Assert.Empty(enabled.RestartRequired);
            Assert.True(cfg.Poe2.RequirePoe2ItemOnF10);

            await h.RunPttAsync(PttMode.Clipboard, 4.0, 5.0);

            Assert.Empty(llm.Requests[2].ClipboardItems);
            Assert.Equal(2, h.Notices.Count);
            Assert.Equal(3, sink.TurnDone.Count);
            Assert.Equal(0, h.Clipboard.ReadImageCalls);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }
}
