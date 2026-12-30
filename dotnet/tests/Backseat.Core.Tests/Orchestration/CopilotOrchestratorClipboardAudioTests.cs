using System.Text;
using Backseat.Core.Contracts;
using Backseat.Core.Orchestration;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class CopilotOrchestratorClipboardAudioTests
{
    [Fact]
    public async Task Clipboard_ptt_with_staged_image_sends_audio_and_image_without_error()
    {
        var h = new OrchestratorHarness(clipboard: null);
        try
        {
            h.Clipboard.Image = TestItems.Shot(
                Encoding.UTF8.GetBytes("staged-clipboard-image"),
                dhash: 3,
                width: 320,
                height: 200);
            Assert.True(await h.Orch.StageClipboardImageAsync());
            Assert.Equal(1, h.Staging.ImageCount);
            Assert.Equal(0, h.Staging.ClipCount);

            await h.RunPttAsync(PttMode.Clipboard);

            CopilotRequest request = Assert.Single(Assert.IsType<FakeLlm>(h.Llm).Requests);
            Assert.Equal(PttMode.Clipboard, request.Mode);
            Assert.Empty(request.ClipboardItems);
            CapturedImage image = Assert.Single(request.Images);
            Assert.Equal("staged-clipboard-image", Encoding.UTF8.GetString(image.Data));
            Assert.Equal("image/jpeg", image.Mime);
            Assert.Equal("what is this?", request.Transcript);

            Assert.Single(h.Stt.Calls);
            Assert.Equal(h.Recorder.Audio, h.Stt.Calls[0].Audio);
            Assert.Equal(["snap:1", "ptt_clipboard_start", "ptt_stop"], h.Chimes.Cues);
            Assert.Equal(1, h.Clipboard.ReadImageCalls);
            Assert.Equal(0, h.Staging.ImageCount);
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
    public async Task Clipboard_ptt_with_staged_clip_and_staged_image_sends_both()
    {
        var h = new OrchestratorHarness(clipboard: null);
        try
        {
            h.Clipboard.Image = TestItems.Shot(
                Encoding.UTF8.GetBytes("staged-image"),
                dhash: 5,
                width: 100,
                height: 50);
            Assert.True(await h.Orch.StageClipboardImageAsync());
            Assert.Equal(1, h.Orch.StageClipboardText("RARE BOOTS\n+30% movement speed"));
            Assert.Equal(1, h.Staging.ImageCount);
            Assert.Equal(1, h.Staging.ClipCount);

            await h.RunPttAsync(PttMode.Clipboard);

            CopilotRequest request = Assert.Single(Assert.IsType<FakeLlm>(h.Llm).Requests);
            Assert.Equal(PttMode.Clipboard, request.Mode);
            Assert.Equal(
                ["RARE BOOTS\n+30% movement speed"],
                request.ClipboardItems);
            CapturedImage image = Assert.Single(request.Images);
            Assert.Equal("staged-image", Encoding.UTF8.GetString(image.Data));
            Assert.DoesNotContain("error", h.Chimes.Cues);
            Assert.Equal(1, h.Clipboard.ReadImageCalls);
            Assert.Equal(0, h.Staging.ImageCount);
            Assert.Equal(0, h.Staging.ClipCount);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Clipboard_ptt_with_live_clipboard_image_attaches_image_and_sends_audio()
    {
        var h = new OrchestratorHarness(clipboard: null);
        try
        {
            h.Clipboard.Image = TestItems.Shot(
                Encoding.UTF8.GetBytes("live-clipboard-image"),
                dhash: 7,
                width: 640,
                height: 360);
            Assert.Equal(0, h.Staging.ImageCount);
            Assert.Equal(0, h.Staging.ClipCount);

            await h.RunPttAsync(PttMode.Clipboard);

            CopilotRequest request = Assert.Single(Assert.IsType<FakeLlm>(h.Llm).Requests);
            Assert.Equal(PttMode.Clipboard, request.Mode);
            Assert.Empty(request.ClipboardItems);
            CapturedImage image = Assert.Single(request.Images);
            Assert.Equal("live-clipboard-image", Encoding.UTF8.GetString(image.Data));
            Assert.Single(h.Stt.Calls);
            Assert.Equal(1, h.Clipboard.ReadImageCalls);
            Assert.Equal(["ptt_clipboard_start", "ptt_stop"], h.Chimes.Cues);
            Assert.Equal(0, h.Staging.ImageCount);
            Assert.Equal(0, h.Staging.ClipCount);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Clipboard_ptt_with_empty_clipboard_and_nothing_staged_rejects_cleanly()
    {
        var h = new OrchestratorHarness(clipboard: null);
        try
        {
            await h.RunPttAsync(PttMode.Clipboard);

            FakeLlm llm = Assert.IsType<FakeLlm>(h.Llm);
            Assert.Empty(llm.Requests);
            Assert.Empty(h.Stt.Calls);
            Assert.Equal(
                ["ptt_clipboard_start", "ptt_stop", "error"],
                h.Chimes.Cues);
            Assert.Equal(1, h.Clipboard.ReadImageCalls);
            Assert.Equal(0, h.Staging.ImageCount);
            Assert.Equal(0, h.Staging.ClipCount);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);

            await h.RunPttAsync(PttMode.Voice);
            CopilotRequest voice = Assert.Single(llm.Requests);
            Assert.Equal(PttMode.Voice, voice.Mode);
            Assert.Equal(1, h.Orch.TurnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Snap_clipboard_with_image_only_clipboard_stages_image()
    {
        var h = new OrchestratorHarness(clipboard: null);
        try
        {
            h.Clipboard.Image = TestItems.Shot(
                Encoding.UTF8.GetBytes("clipboard-image"),
                dhash: 9,
                width: 200,
                height: 120);

            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SnapClipboard, 0.0));

            Assert.Equal(1, h.Clipboard.ReadImageCalls);
            Assert.Equal(1, h.Staging.ImageCount);
            Assert.Equal(0, h.Staging.ClipCount);
            Assert.Equal(["snap:1"], h.Chimes.Cues);
            StagedItemInfo staged = Assert.Single(h.Orch.GetStagingState().Images);
            Assert.Equal("image", staged.Kind);
            Assert.Contains("200x120", staged.Detail, StringComparison.Ordinal);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Snap_clipboard_with_text_prefers_text_and_does_not_read_image()
    {
        var h = new OrchestratorHarness(clipboard: "plain clipboard text");
        try
        {
            h.Clipboard.Image = TestItems.Shot(
                Encoding.UTF8.GetBytes("ignored-image"),
                dhash: 11,
                width: 50,
                height: 50);

            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SnapClipboard, 0.0));

            Assert.Equal(0, h.Clipboard.ReadImageCalls);
            Assert.Equal(0, h.Staging.ImageCount);
            Assert.Equal(1, h.Staging.ClipCount);
            Assert.Equal(["snap:1"], h.Chimes.Cues);
            StagedItemInfo staged = Assert.Single(h.Orch.GetStagingState().Clips);
            Assert.Equal("plain clipboard text", staged.Label);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Voice_ptt_attaches_staged_image_without_scraping_live_clipboard()
    {
        var h = new OrchestratorHarness(clipboard: null);
        try
        {
            h.Clipboard.Image = TestItems.Shot(
                Encoding.UTF8.GetBytes("staged-for-later"),
                dhash: 13,
                width: 160,
                height: 90);
            Assert.True(await h.Orch.StageClipboardImageAsync());
            string liveItem = TestItems.Item("Live Clipboard Item");
            h.Clipboard.Value = liveItem;

            await h.RunPttAsync(PttMode.Voice, 0.0, 1.0);
            FakeLlm llm = Assert.IsType<FakeLlm>(h.Llm);
            CapturedImage attached = Assert.Single(llm.Requests[0].Images);
            Assert.Equal("staged-for-later", Encoding.UTF8.GetString(attached.Data));
            Assert.Empty(llm.Requests[0].ClipboardItems);
            Assert.Equal(0, h.Staging.ImageCount);
            Assert.Equal(0, h.Clipboard.ReadCalls);

            await h.RunPttAsync(PttMode.Clipboard, 2.0, 3.0);
            Assert.Equal([liveItem], llm.Requests[1].ClipboardItems);
            Assert.Empty(llm.Requests[1].Images);
            Assert.Equal(0, h.Staging.ImageCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }
}
