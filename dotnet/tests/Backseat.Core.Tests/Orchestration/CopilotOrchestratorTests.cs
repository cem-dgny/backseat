using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Orchestration;
using Backseat.Core.Poe2;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class CopilotOrchestratorTests
{
    private static readonly TimeSpan SlowCiTimeout = TimeSpan.FromSeconds(30);

    private static async Task WaitUntilAsync(Func<bool> condition, string message)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(10);
        }

        Assert.True(condition(), message);
    }

    private static AppConfig GearCfg(TempDirectory temp)
    {
        var cfg = new AppConfig();
        cfg.Profiles["poe2"].GearFile = temp.Combine("poe2_gear.md");
        return cfg;
    }

    [Fact]
    public async Task Vision_ptt_happy_path()
    {
        using var temp = new TempDirectory();
        var h = new OrchestratorHarness(cfg: GearCfg(temp));
        try
        {
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Vision, PttAction.Press, 10.0));
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(1, h.Recorder.Begins);

            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Vision, PttAction.Release, 11.0));
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Null(h.Orch.ActiveTurnTask);
            Assert.Single(h.Screen.Calls);
            Assert.Same(h.Cfg.Screen, h.Screen.Calls[0]);
            Assert.Equal(0, h.Clipboard.ReadCalls);
            Assert.Equal(1, h.Recorder.Begins);
            Assert.Equal(1, h.Recorder.Ends);

            GameProfile profile = h.Cfg.ActiveProfile();
            Assert.Single(h.Stt.Calls);
            Assert.Equal(profile.WhisperPrompt, h.Stt.Calls[0].Prompt);
            Assert.Equal(h.Recorder.Audio, h.Stt.Calls[0].Audio);

            FakeLlm llm = Assert.IsType<FakeLlm>(h.Llm);
            Assert.Single(llm.Requests);
            CopilotRequest req = llm.Requests[0];
            Assert.Equal(PttMode.Vision, req.Mode);
            Assert.Equal("what is this?", req.Transcript);
            Assert.Single(req.Images);
            Assert.Equal("screen-bytes", System.Text.Encoding.UTF8.GetString(req.Images[0].Data));
            Assert.Empty(req.ClipboardItems);

            Assert.Equal(["Hello there.", "Next sentence."], h.Tts.Synthesized);
            Assert.Equal(
                ["Hello there.", "Next sentence."],
                h.Tts.SpokenTexts(h.Player.Enqueued));
        }
        finally
        {
            await h.Orch.CloseAsync();
        }

        Assert.True(((FakeLlm)h.Llm).Closed);
        Assert.True(h.Recorder.Closed);
        Assert.True(h.Player.Closed);
    }

    [Fact]
    public async Task Clipboard_ptt_happy_path()
    {
        string clip = TestItems.Item("Rare Boots");
        var h = new OrchestratorHarness(clipboard: clip);
        try
        {
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Clipboard, PttAction.Press, 1.0));
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Clipboard, PttAction.Release, 1.5));
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Empty(h.Screen.Calls);
            Assert.Equal(1, h.Clipboard.ReadCalls);
            FakeLlm llm = Assert.IsType<FakeLlm>(h.Llm);
            Assert.Single(llm.Requests);
            Assert.Equal(PttMode.Clipboard, llm.Requests[0].Mode);
            Assert.Empty(llm.Requests[0].Images);
            Assert.Equal([clip], llm.Requests[0].ClipboardItems);
            Assert.Single(h.Stt.Calls);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Clipboard_empty_guard_does_not_call_llm()
    {
        foreach (string? value in new string?[] { null, "", "   " })
        {
            var h = new OrchestratorHarness(clipboard: value);
            try
            {
                await h.Orch.HandlePttAsync(
                    new PttEvent(PttMode.Clipboard, PttAction.Press, 1.0));
                await h.Orch.HandlePttAsync(
                    new PttEvent(PttMode.Clipboard, PttAction.Release, 1.5));

                Assert.Equal(CopilotState.Idle, h.Orch.State);
                Assert.Null(h.Orch.ActiveTurnTask);
                Assert.Equal(1, h.Clipboard.ReadCalls);
                Assert.Empty(h.Stt.Calls);
                Assert.Empty(((FakeLlm)h.Llm).Requests);
                Assert.Empty(h.Tts.Synthesized);
                Assert.Empty(h.Player.Enqueued);
            }
            finally
            {
                await h.Orch.CloseAsync();
            }
        }
    }

    [Fact]
    public async Task Short_hold_ignored_cleanly()
    {
        var h = new OrchestratorHarness();
        try
        {
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Vision, PttAction.Press, 0.0));
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Vision, PttAction.Release, 0.1));

            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Null(h.Orch.ActiveTurnTask);
            Assert.Equal(1, h.Recorder.Begins);
            Assert.Equal(1, h.Recorder.Ends);
            await WaitUntilAsync(
                () => h.Screen.Calls.Count == 1,
                "vision screenshot capture did not start at the press edge");
            Assert.Single(h.Screen.Calls);
            Assert.Empty(h.Stt.Calls);
            Assert.Empty(((FakeLlm)h.Llm).Requests);
            Assert.Empty(h.Tts.Synthesized);
            Assert.Empty(h.Player.Enqueued);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Barge_in_cancels_speaking_and_begins_recording()
    {
        var h = new OrchestratorHarness(blockPlayer: true);
        try
        {
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Vision, PttAction.Press, 0.0));
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Vision, PttAction.Release, 1.0));
            Task? task1 = h.Orch.ActiveTurnTask;
            Assert.NotNull(task1);

            await h.Player.WaitStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(CopilotState.Speaking, h.Orch.State);
            Assert.Equal(
                ["Hello there.", "Next sentence."],
                h.Tts.SpokenTexts(h.Player.Enqueued));

            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Press, 2.0));
            Assert.True(h.Player.CancelCalls >= 1);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(PttMode.Voice, h.Orch.ActiveMode);
            Assert.Equal(2, h.Recorder.Begins);
            Assert.True(task1!.IsCompleted);
            Assert.Null(h.Orch.ActiveTurnTask);

            h.Player.Block = false;
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Release, 2.5));
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Equal(CopilotState.Idle, h.Orch.State);
            FakeLlm llm = (FakeLlm)h.Llm;
            Assert.Equal(2, llm.Requests.Count);
            Assert.Equal(PttMode.Voice, llm.Requests[1].Mode);
            Assert.Empty(llm.Requests[1].Images);
            Assert.Empty(llm.Requests[1].ClipboardItems);
            Assert.Single(h.Screen.Calls);
            Assert.Equal(0, h.Clipboard.ReadCalls);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Stop_speaking_cancels_playback_and_returns_idle()
    {
        var h = new OrchestratorHarness(blockPlayer: true);
        try
        {
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Press, 0.0));
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Release, 1.0));
            Task? task = h.Orch.ActiveTurnTask;
            Assert.NotNull(task);

            await h.Player.WaitStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(CopilotState.Speaking, h.Orch.State);

            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.StopSpeaking, 2.0));
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.True(h.Player.CancelCalls >= 1);
            Assert.True(task!.IsCompleted);
            Assert.Null(h.Orch.ActiveTurnTask);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Rapid_repress_and_release_during_slow_cancel_starts_new_turn()
    {
        var llm = new SlowCancelLlm { Deltas = ["Answer."] };
        var h = new OrchestratorHarness(llm: llm);
        try
        {
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Vision, PttAction.Press, 0.0));
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Vision, PttAction.Release, 1.0));
            await llm.InFirstTurn.Task.WaitAsync(TimeSpan.FromSeconds(2));

            Task press = h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Press, 2.0));
            Task release = h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Release, 3.0));
            await Task.WhenAll(press, release).WaitAsync(TimeSpan.FromSeconds(3));
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Equal(2, llm.Requests.Count);
            Assert.Equal(PttMode.Voice, llm.Requests[1].Mode);
            Assert.Equal(2, h.Recorder.Begins);
            Assert.Equal(2, h.Recorder.Ends);
            Assert.Equal(["Answer."], h.Tts.Synthesized);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Null(h.Orch.ActiveTurnTask);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Screen_capture_failure_still_answers_without_image()
    {
        var h = new OrchestratorHarness();
        try
        {
            h.Screen.Error = new IOException("BitBlt failed: access denied");
            await h.RunPttAsync(PttMode.Vision, 0.0, 1.0);
            FakeLlm llm = (FakeLlm)h.Llm;
            Assert.Single(llm.Requests);
            Assert.Empty(llm.Requests[0].Images);
            Assert.Equal(CopilotState.Idle, h.Orch.State);

            h.Screen.Error = null;
            await h.RunPttAsync(PttMode.Vision, 2.0, 3.0);
            Assert.Single(llm.Requests[1].Images);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Clipboard_read_failure_returns_to_idle()
    {
        var h = new OrchestratorHarness();
        try
        {
            h.Clipboard.Error = new IOException("OpenClipboard failed");
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Clipboard, PttAction.Press, 0.0));
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Clipboard, PttAction.Release, 1.0));

            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Null(h.Orch.ActiveTurnTask);
            Assert.Empty(((FakeLlm)h.Llm).Requests);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Tts_failure_on_one_sentence_keeps_the_rest_of_the_answer()
    {
        var h = new OrchestratorHarness();
        h.Tts.Handler = text =>
        {
            if (text == "Hello there.")
            {
                throw new InvalidOperationException("Nothing to synthesize");
            }

            return new SpeechPcm([0.25f, text.Length], 24000);
        };
        try
        {
            await h.RunPttAsync(PttMode.Voice, 0.0, 1.0);
            Assert.Equal(["Next sentence."], h.Tts.SpokenTexts(h.Player.Enqueued));
            Assert.Equal(CopilotState.Idle, h.Orch.State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Stop_speaking_while_recording_discards_recording()
    {
        var h = new OrchestratorHarness();
        try
        {
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Press, 0.0));
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.StopSpeaking, 0.5));
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(1, h.Recorder.Ends);

            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Release, 1.0));
            Assert.Null(h.Orch.ActiveTurnTask);
            Assert.Empty(h.Stt.Calls);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Barge_in_closes_llm_stream_before_press_returns()
    {
        var llm = new SlowCancelLlm { Deltas = ["Answer. "] };
        llm.Requests.Add(new CopilotRequest("warm", PttMode.Voice, [], [], ""));
        var h = new OrchestratorHarness(llm: llm);
        var ttsStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseTts = new ManualResetEventSlim(false);
        h.Tts.Handler = text =>
        {
            if (text.StartsWith("Answer", StringComparison.Ordinal))
            {
                ttsStarted.TrySetResult(true);
                releaseTts.Wait(5000);
            }

            return new SpeechPcm([0.5f], 24000);
        };
        try
        {
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Press, 0.0));
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Release, 1.0));
            await ttsStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));

            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Press, 2.0));
            Assert.Equal(1, llm.ClosedStreams);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
        }
        finally
        {
            releaseTts.Set();
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Close_is_idempotent_and_ignores_later_events()
    {
        var h = new OrchestratorHarness();
        await h.Orch.CloseAsync();
        await h.Orch.CloseAsync();
        await h.Orch.HandlePttAsync(
            new PttEvent(PttMode.Voice, PttAction.Press, 0.0));
        Assert.Equal(CopilotState.Idle, h.Orch.State);
        Assert.Equal(0, h.Recorder.Begins);
        Assert.True(h.Orch.Snapshot.Closed);
    }

    [Fact]
    public async Task Snap_vision_then_f9_sends_staged_and_live_in_order()
    {
        var h = new OrchestratorHarness();
        CapturedImage s1 = TestItems.Shot([1], 0x0F);
        CapturedImage s2 = TestItems.Shot([2], 0xF000);
        CapturedImage live = TestItems.Shot([3], 0xFF_0000);
        try
        {
            h.Screen.Image = s1;
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SnapVision, 0.0));
            h.Screen.Image = s2;
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SnapVision, 0.5));
            Assert.Equal(["snap:1", "snap:2"], h.Chimes.Cues);
            Assert.Equal(CopilotState.Idle, h.Orch.State);

            h.Screen.Image = live;
            await h.RunPttAsync(PttMode.Vision, 1.0, 2.0);
            FakeLlm llm = (FakeLlm)h.Llm;
            Assert.Equal(
                [s1.Data, s2.Data, live.Data],
                llm.Requests[0].Images.Select(image => image.Data).ToList());
            Assert.Equal(0, h.Staging.ImageCount);
            Assert.Equal(
                ["ptt_vision_start", "ptt_stop"],
                h.Chimes.Cues.Skip(2).ToList());

            await h.RunPttAsync(PttMode.Vision, 3.0, 4.0);
            Assert.Equal(
                [live.Data],
                llm.Requests[1].Images.Select(image => image.Data).ToList());
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task F9_drops_live_capture_matching_newest_snap()
    {
        var h = new OrchestratorHarness();
        try
        {
            h.Screen.Image = TestItems.Shot([1], 0b1010_1010);
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SnapVision, 0.0));
            h.Screen.Image = TestItems.Shot([2], 0b1010_1001);
            await h.RunPttAsync(PttMode.Vision);
            Assert.Equal(
                [new byte[] { 1 }],
                ((FakeLlm)h.Llm).Requests[0].Images.Select(image => image.Data).ToList());
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task F9_capture_failure_still_sends_staged_screenshots()
    {
        var h = new OrchestratorHarness();
        try
        {
            h.Screen.Image = TestItems.Shot([1], 0x1);
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SnapVision, 0.0));
            h.Screen.Error = new IOException("capture failed");
            await h.RunPttAsync(PttMode.Vision);
            Assert.Equal(
                [new byte[] { 1 }],
                ((FakeLlm)h.Llm).Requests[0].Images.Select(image => image.Data).ToList());
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.DoesNotContain("error", h.Chimes.Cues);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Snap_vision_capture_failure_plays_error_chime()
    {
        var h = new OrchestratorHarness();
        h.Screen.Error = new IOException("capture failed");
        try
        {
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SnapVision, 0.0));
            Assert.Equal(["error"], h.Chimes.Cues);
            Assert.Equal(0, h.Staging.ImageCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Snap_vision_does_not_interrupt_speech()
    {
        var h = new OrchestratorHarness(blockPlayer: true);
        try
        {
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Press, 0.0));
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Release, 1.0));
            await h.Player.WaitStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Task? task = h.Orch.ActiveTurnTask;
            int cancelsBefore = h.Player.CancelCalls;

            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SnapVision, 2.0));
            Assert.Equal(CopilotState.Speaking, h.Orch.State);
            Assert.NotNull(task);
            Assert.False(task.IsCompleted);
            Assert.Equal(cancelsBefore, h.Player.CancelCalls);
            Assert.Equal(1, h.Staging.ImageCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Snap_clipboard_then_f10_sends_items_in_order_with_dedupe()
    {
        var h = new OrchestratorHarness();
        try
        {
            string itemA = TestItems.Item("Item A");
            string itemB = TestItems.Item("Item B");
            string itemC = TestItems.Item("Item C");
            foreach (string text in new[] { itemA, itemB })
            {
                h.Clipboard.Value = text;
                await h.Orch.HandleActionAsync(
                    new ActionEvent(HotkeyActionKind.SnapClipboard, 0.0));
            }

            Assert.Equal(["snap:1", "snap:2"], h.Chimes.Cues);

            await h.RunPttAsync(PttMode.Clipboard);
            FakeLlm llm = (FakeLlm)h.Llm;
            Assert.Equal([itemA, itemB], llm.Requests[0].ClipboardItems);
            Assert.Equal(
                ["ptt_clipboard_start", "ptt_stop"],
                h.Chimes.Cues.Skip(2).ToList());

            h.Clipboard.Value = itemA;
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SnapClipboard, 2.0));
            h.Clipboard.Value = itemC;
            await h.RunPttAsync(PttMode.Clipboard, 3.0, 4.0);
            Assert.Equal([itemA, itemC], llm.Requests[1].ClipboardItems);
            Assert.Equal(0, h.Staging.ClipCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task F10_with_empty_clipboard_uses_staged_items()
    {
        var h = new OrchestratorHarness(clipboard: "Staged item");
        try
        {
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SnapClipboard, 0.0));
            h.Clipboard.Value = "   ";
            await h.RunPttAsync(PttMode.Clipboard);
            Assert.Equal(
                ["Staged item"],
                ((FakeLlm)h.Llm).Requests[0].ClipboardItems);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task F10_with_nothing_to_send_plays_error_chime()
    {
        var h = new OrchestratorHarness(clipboard: null);
        try
        {
            await h.RunPttAsync(PttMode.Clipboard);
            Assert.Empty(((FakeLlm)h.Llm).Requests);
            Assert.Empty(h.Stt.Calls);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(
                ["ptt_clipboard_start", "ptt_stop", "error"],
                h.Chimes.Cues);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Snap_clipboard_empty_plays_error_chime()
    {
        var h = new OrchestratorHarness(clipboard: "  ");
        try
        {
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SnapClipboard, 0.0));
            h.Clipboard.Value = null;
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SnapClipboard, 1.0));
            Assert.Equal(["error", "error"], h.Chimes.Cues);
            Assert.Equal(0, h.Staging.ClipCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Voice_ptt_attaches_staged_items_without_reading_unstaged_clipboard()
    {
        var h = new OrchestratorHarness(clipboard: "top-secret-password");
        try
        {
            h.Staging.AddImage(TestItems.Shot([1]));
            h.Staging.AddClipboard("Staged item");
            await h.RunPttAsync(PttMode.Voice);
            CopilotRequest req = ((FakeLlm)h.Llm).Requests[0];
            Assert.Single(req.Images);
            Assert.Equal(["Staged item"], req.ClipboardItems);
            Assert.Equal(0, h.Staging.ImageCount);
            Assert.Equal(0, h.Staging.ClipCount);
            Assert.Equal(0, h.Clipboard.ReadCalls);
            Assert.DoesNotContain(
                req.ClipboardItems,
                item => item.Contains("top-secret-password", StringComparison.Ordinal));
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Vision_ptt_attaches_staged_clipboard_without_reading_unstaged_clipboard()
    {
        var h = new OrchestratorHarness(clipboard: "top-secret-password");
        try
        {
            h.Screen.Image = TestItems.Shot([7]);
            h.Staging.AddClipboard("Staged item");
            await h.RunPttAsync(PttMode.Vision);
            CopilotRequest req = ((FakeLlm)h.Llm).Requests[0];
            Assert.Single(req.Images);
            Assert.Equal(["Staged item"], req.ClipboardItems);
            Assert.Equal(0, h.Staging.ImageCount);
            Assert.Equal(0, h.Staging.ClipCount);
            Assert.Equal(0, h.Clipboard.ReadCalls);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Superseded_vision_release_keeps_staged_screenshots()
    {
        var h = new OrchestratorHarness();
        using var gate = new ManualResetEventSlim(false);
        using var capturing = new ManualResetEventSlim(false);
        try
        {
            h.Screen.Image = TestItems.Shot([9], 0x1);
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SnapVision, 0.0));

            h.Screen.Handler = _ =>
            {
                capturing.Set();
                gate.Wait(5000);
                return TestItems.Shot([8], 0xF0F0);
            };
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Vision, PttAction.Press, 1.0));
            Task release = h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Vision, PttAction.Release, 2.0));
            await Task.Run(() => capturing.Wait(5000)).WaitAsync(TimeSpan.FromSeconds(2));

            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Vision, PttAction.Press, 2.1));
            gate.Set();
            await release.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(1, h.Staging.ImageCount);
            Assert.Empty(((FakeLlm)h.Llm).Requests);

            h.Screen.Handler = null;
            h.Screen.Image = TestItems.Shot([7], 0xFF00_0000);
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Vision, PttAction.Release, 3.0));
            await h.Orch.WaitForTurnIdleAsync();
            // The live screenshot is captured at the press edge, so the second
            // take uses the handler result that began during press 2.1.
            Assert.Equal(
                [new byte[] { 9 }, new byte[] { 8 }],
                ((FakeLlm)h.Llm).Requests[0].Images.Select(image => image.Data).ToList());
        }
        finally
        {
            gate.Set();
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Switch_profile_resets_session_and_announces()
    {
        var h = new OrchestratorHarness(blockPlayer: true, clipboard: "Item A");
        try
        {
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SnapVision, 0.0));
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SnapClipboard, 0.0));
            h.Orch.Context.Enqueue("[Equipped gear update] old");

            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Press, 1.0));
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Release, 2.0));
            Task? task = h.Orch.ActiveTurnTask;
            await h.Player.WaitStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            int cuesBefore = h.Chimes.Cues.Count;

            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SwitchProfile, 3.0));
            Assert.NotNull(task);
            Assert.True(task.IsCompleted);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal("general", h.Cfg.ActiveProfileKey);
            FakeLlm llm = (FakeLlm)h.Llm;
            Assert.Equal(["general"], llm.Resets.Select(profile => profile.Key).ToList());
            Assert.Equal(0, h.Staging.ImageCount);
            Assert.Equal(0, h.Staging.ClipCount);
            Assert.Empty(h.Orch.Context.Snapshot());
            Assert.Equal(
                ["profile_switch"],
                h.Chimes.Cues.Skip(cuesBefore).ToList());
            Assert.Equal("Switched to General Gaming.", h.Tts.Synthesized[^1]);
            Assert.Equal("Switched to General Gaming.", h.Tts.SpokenTexts(h.Player.Enqueued)[^1]);

            h.Player.Block = false;
            await h.RunPttAsync(PttMode.Voice, 4.0, 5.0);
            GameProfile general = h.Cfg.Profiles["general"];
            Assert.Equal(general.WhisperPrompt, h.Stt.Calls[^1].Prompt);
            Assert.Equal("", llm.Requests[^1].ExtraContext);

            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SwitchProfile, 6.0));
            Assert.Equal("poe2", h.Cfg.ActiveProfileKey);
            Assert.Equal(
                ["general", "poe2"],
                llm.Resets.Select(profile => profile.Key).ToList());
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Switch_profile_announcement_yields_to_barge_in()
    {
        var h = new OrchestratorHarness();
        var synthStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseSynth = new ManualResetEventSlim(false);
        h.Tts.Handler = text =>
        {
            if (text.StartsWith("Switched to", StringComparison.Ordinal))
            {
                synthStarted.TrySetResult(true);
                releaseSynth.Wait(SlowCiTimeout);
            }

            return new SpeechPcm([0.5f, text.Length], 24000);
        };
        try
        {
            Task switchTask = h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SwitchProfile, 0.0));
            await synthStarted.Task.WaitAsync(SlowCiTimeout);
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Press, 0.5));
            releaseSynth.Set();
            await switchTask.WaitAsync(SlowCiTimeout);

            Assert.Empty(h.Player.Enqueued);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(PttMode.Voice, h.Orch.ActiveMode);
            Assert.Equal(["profile_switch", "ptt_voice_start"], h.Chimes.Cues);
        }
        finally
        {
            releaseSynth.Set();
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Switch_profile_reset_failure_plays_error_chime()
    {
        var h = new OrchestratorHarness();
        ((FakeLlm)h.Llm).ResetError = new InvalidOperationException("Failed to launch agy");
        try
        {
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SwitchProfile, 0.0));
            Assert.Equal(["error"], h.Chimes.Cues);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Empty(h.Tts.Synthesized);
            Assert.Empty(h.Player.Enqueued);
            Assert.Equal("poe2", h.Cfg.ActiveProfileKey);

            await h.RunPttAsync(PttMode.Voice);
            Assert.Single(((FakeLlm)h.Llm).Requests);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Switch_profile_tts_failure_is_not_fatal()
    {
        var h = new OrchestratorHarness();
        h.Tts.Handler = _ => throw new InvalidOperationException("kokoro session lost");
        try
        {
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SwitchProfile, 0.0));
            Assert.Equal(["profile_switch"], h.Chimes.Cues);
            Assert.Empty(h.Player.Enqueued);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Rapid_profile_switches_are_serialized()
    {
        var h = new OrchestratorHarness();
        try
        {
            await Task.WhenAll(
                h.Orch.HandleActionAsync(
                    new ActionEvent(HotkeyActionKind.SwitchProfile, 0.0)),
                h.Orch.HandleActionAsync(
                    new ActionEvent(HotkeyActionKind.SwitchProfile, 0.01)));

            FakeLlm llm = (FakeLlm)h.Llm;
            Assert.Equal(
                ["general", "poe2"],
                llm.Resets.Select(profile => profile.Key).ToList());
            Assert.Equal("poe2", h.Cfg.ActiveProfileKey);
            Assert.Equal(
                ["Switched to General Gaming.", "Switched to Path of Exile 2."],
                h.Tts.Synthesized);
            Assert.Equal(["profile_switch", "profile_switch"], h.Chimes.Cues);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Reset_memory_resets_session_and_clears_staging()
    {
        var h = new OrchestratorHarness(blockPlayer: true, clipboard: "Item A");
        try
        {
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SnapVision, 0.0));
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SnapClipboard, 0.0));
            h.Orch.Context.Enqueue("[Equipped gear update] old");
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Press, 1.0));
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Release, 2.0));
            Task? task = h.Orch.ActiveTurnTask;
            await h.Player.WaitStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            int cuesBefore = h.Chimes.Cues.Count;

            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.ResetMemory, 3.0));
            Assert.NotNull(task);
            Assert.True(task.IsCompleted);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal("poe2", h.Cfg.ActiveProfileKey);
            FakeLlm llm = (FakeLlm)h.Llm;
            Assert.Equal(["poe2"], llm.Resets.Select(profile => profile.Key).ToList());
            Assert.Equal(0, h.Staging.ImageCount);
            Assert.Equal(0, h.Staging.ClipCount);
            Assert.Empty(h.Orch.Context.Snapshot());
            Assert.Equal(
                ["memory_reset"],
                h.Chimes.Cues.Skip(cuesBefore).ToList());
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Reset_memory_failure_plays_error_chime()
    {
        var h = new OrchestratorHarness();
        ((FakeLlm)h.Llm).ResetError = new InvalidOperationException("agy exited");
        try
        {
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.ResetMemory, 0.0));
            Assert.Equal(["error"], h.Chimes.Cues);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Save_gear_injects_update_into_next_turn_only()
    {
        using var temp = new TempDirectory();
        AppConfig cfg = GearCfg(temp);
        var h = new OrchestratorHarness(
            cfg: cfg,
            clipboard: TestItems.Helmet,
            gearLockerFactory: path => new GearLocker(path));
        try
        {
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SaveGear, 0.0));
            string expectedUpdate =
                "[EQUIPPED GEAR UPDATED - Helm: Gale Crown]\n" + TestItems.Helmet;
            Assert.Equal(["gear_saved"], h.Chimes.Cues);
            Assert.Equal([expectedUpdate], h.Orch.Context.Snapshot());

            await h.RunPttAsync(PttMode.Voice);
            Assert.Equal(expectedUpdate, ((FakeLlm)h.Llm).Requests[0].ExtraContext);
            Assert.Empty(h.Orch.Context.Snapshot());

            await h.RunPttAsync(PttMode.Voice, 2.0, 3.0);
            Assert.Equal("", ((FakeLlm)h.Llm).Requests[1].ExtraContext);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Save_gear_rejects_non_item_clipboard()
    {
        using var temp = new TempDirectory();
        AppConfig cfg = GearCfg(temp);
        var h = new OrchestratorHarness(
            cfg: cfg,
            clipboard: "just some chat text",
            gearLockerFactory: path => new GearLocker(path));
        try
        {
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SaveGear, 0.0));
            Assert.Equal(["error"], h.Chimes.Cues);
            Assert.Empty(h.Orch.Context.Snapshot());
            Assert.False(File.Exists(cfg.Profiles["poe2"].GearFile));

            h.Clipboard.Value = null;
            int readBefore = h.Clipboard.ReadCalls;
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SaveGear, 1.0));
            Assert.Equal(["error", "error"], h.Chimes.Cues);
            Assert.Equal(readBefore + 1, h.Clipboard.ReadCalls);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Save_gear_without_locker_plays_error_chime()
    {
        var h = new OrchestratorHarness(clipboard: TestItems.Helmet);
        try
        {
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SaveGear, 0.0));
            Assert.Equal(["error"], h.Chimes.Cues);
            Assert.Equal(0, h.Clipboard.ReadCalls);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Save_gear_factory_follows_active_profile()
    {
        using var temp = new TempDirectory();
        AppConfig cfg = GearCfg(temp);
        string generalGear = temp.Combine("general_gear.md");
        cfg.Profiles["general"].GearFile = generalGear;
        var created = new Dictionary<string, GearLocker>(StringComparer.Ordinal);
        GearLocker Factory(string path)
        {
            Assert.False(created.ContainsKey(path), "locker must be cached per gear file");
            var locker = new GearLocker(path);
            created[path] = locker;
            return locker;
        }

        var h = new OrchestratorHarness(
            cfg: cfg,
            clipboard: TestItems.Helmet,
            gearLockerFactory: Factory);
        try
        {
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SaveGear, 0.0));
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SaveGear, 1.0));
            string poe2Gear = cfg.Profiles["poe2"].GearFile;
            Assert.Equal([poe2Gear], created.Keys.ToList());
            Assert.True(File.Exists(poe2Gear));

            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SwitchProfile, 2.0));
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SaveGear, 3.0));
            Assert.Equal([poe2Gear, generalGear], created.Keys.ToList());
            Assert.True(File.Exists(generalGear));
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Save_gear_factory_failure_plays_error_chime()
    {
        using var temp = new TempDirectory();
        AppConfig cfg = GearCfg(temp);
        GearLocker Factory(string path) => throw new IOException("cannot create gear directory");
        var h = new OrchestratorHarness(
            cfg: cfg,
            clipboard: TestItems.Helmet,
            gearLockerFactory: Factory);
        try
        {
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SaveGear, 0.0));
            Assert.Equal(["error"], h.Chimes.Cues);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Gear_saved_across_a_reset_is_not_injected()
    {
        using var temp = new TempDirectory();
        AppConfig cfg = GearCfg(temp);
        using var gate = new ManualResetEventSlim(false);
        var h = new OrchestratorHarness(
            cfg: cfg,
            clipboard: TestItems.Helmet,
            gearLockerFactory: path => new GearLocker(path));
        h.Clipboard.Gate = gate;
        try
        {
            Task save = h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SaveGear, 0.0));
            await Task.Run(() => h.Clipboard.GateEntered.Wait(5000))
                .WaitAsync(TimeSpan.FromSeconds(2));
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.ResetMemory, 0.5));
            gate.Set();
            await save.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.True(File.Exists(cfg.Profiles["poe2"].GearFile));
            Assert.Empty(h.Orch.Context.Snapshot());
            Assert.Equal(["memory_reset", "gear_saved"], h.Chimes.Cues);
        }
        finally
        {
            gate.Set();
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Gear_update_survives_a_turn_cancelled_before_answering()
    {
        using var temp = new TempDirectory();
        AppConfig cfg = GearCfg(temp);
        var llm = new StallingLlm();
        var h = new OrchestratorHarness(
            cfg: cfg,
            llm: llm,
            clipboard: TestItems.Helmet,
            gearLockerFactory: path => new GearLocker(path));
        try
        {
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SaveGear, 0.0));
            string update = "[EQUIPPED GEAR UPDATED - Helm: Gale Crown]\n" + TestItems.Helmet;

            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Press, 1.0));
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Release, 2.0));
            await llm.Stalled.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(update, llm.Requests[0].ExtraContext);
            Assert.Empty(h.Orch.Context.Snapshot());

            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.StopSpeaking, 3.0));
            Assert.Equal([update], h.Orch.Context.Snapshot());

            await h.RunPttAsync(PttMode.Voice, 4.0, 5.0);
            Assert.Equal(update, llm.Requests[1].ExtraContext);
            Assert.Empty(h.Orch.Context.Snapshot());
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Client_log_state_injected_for_poe2_profile()
    {
        using var temp = new TempDirectory();
        string logPath = temp.WriteFile(
            "Client.txt",
            "2026/01/01 12:00:00 [INFO Client 1234] : You have entered The Clearfell.\n");
        var tracker = new ClientLogTracker(logPath);
        var h = new OrchestratorHarness(clientLog: tracker);
        try
        {
            await h.RunPttAsync(PttMode.Voice);
            FakeLlm llm = (FakeLlm)h.Llm;
            Assert.Equal("[LIVE POE2 STATE] Zone: The Clearfell", llm.Requests[0].ExtraContext);

            h.Orch.Context.Enqueue("[Equipped gear update] Helmet: Gale Crown");
            await h.RunPttAsync(PttMode.Voice, 2.0, 3.0);
            Assert.Equal(
                "[LIVE POE2 STATE] Zone: The Clearfell\n\n[Equipped gear update] Helmet: Gale Crown",
                llm.Requests[1].ExtraContext);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Client_log_skipped_for_other_games_and_when_disabled()
    {
        using var temp = new TempDirectory();
        string logPath = temp.WriteFile(
            "Client.txt",
            "2026/01/01 12:00:00 [INFO Client 1234] : You have entered The Clearfell.\n");
        var tracker = new ClientLogTracker(logPath);
        var h = new OrchestratorHarness(clientLog: tracker);
        try
        {
            h.Cfg.ActiveProfileKey = "general";
            await h.RunPttAsync(PttMode.Voice);
            FakeLlm llm = (FakeLlm)h.Llm;
            Assert.Equal("", llm.Requests[0].ExtraContext);

            h.Cfg.Profiles["general"].GearFile = temp.Combine("gear.md");
            await h.RunPttAsync(PttMode.Voice, 2.0, 3.0);
            Assert.Equal("[LIVE POE2 STATE] Zone: The Clearfell", llm.Requests[1].ExtraContext);

            h.Cfg.Poe2.Enabled = false;
            await h.RunPttAsync(PttMode.Voice, 4.0, 5.0);
            Assert.Equal("", llm.Requests[2].ExtraContext);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Client_log_failure_or_blank_state_does_not_block_turn()
    {
        using var temp = new TempDirectory();
        string missing = temp.Combine("missing.txt");
        var tracker = new ClientLogTracker(missing);
        var h = new OrchestratorHarness(clientLog: tracker);
        try
        {
            await h.RunPttAsync(PttMode.Voice);
            FakeLlm llm = (FakeLlm)h.Llm;
            Assert.Single(llm.Requests);
            Assert.Equal("", llm.Requests[0].ExtraContext);
            Assert.Equal(["Hello there.", "Next sentence."], h.Tts.Synthesized);

            await h.RunPttAsync(PttMode.Voice, 2.0, 3.0);
            Assert.Equal("", llm.Requests[1].ExtraContext);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Ptt_chime_sequence_per_mode()
    {
        var h = new OrchestratorHarness(clipboard: TestItems.Item("Item"));
        try
        {
            await h.RunPttAsync(PttMode.Voice);
            await h.RunPttAsync(PttMode.Vision, 2.0, 3.0);
            await h.RunPttAsync(PttMode.Clipboard, 4.0, 5.0);
            Assert.Equal(
                [
                    "ptt_voice_start",
                    "ptt_stop",
                    "ptt_vision_start",
                    "ptt_stop",
                    "ptt_clipboard_start",
                    "ptt_stop",
                ],
                h.Chimes.Cues);

            await h.RunPttAsync(PttMode.Voice, 6.0, 6.1);
            Assert.Equal("ptt_voice_start", h.Chimes.Cues[^1]);
            Assert.Equal(3, ((FakeLlm)h.Llm).Requests.Count);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Recorder_failures_play_error_chime()
    {
        var h = new OrchestratorHarness();
        h.Recorder.BeginError = new IOException("mic unplugged");
        try
        {
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Press, 0.0));
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(["error"], h.Chimes.Cues);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }

        var h2 = new OrchestratorHarness();
        try
        {
            await h2.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Press, 0.0));
            h2.Recorder.EndError = new IOException("stream died");
            await h2.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Release, 1.0));
            Assert.Equal(CopilotState.Idle, h2.Orch.State);
            Assert.Equal(["ptt_voice_start", "error"], h2.Chimes.Cues);
        }
        finally
        {
            await h2.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Failing_chimes_never_break_turns_or_actions()
    {
        using var temp = new TempDirectory();
        AppConfig cfg = GearCfg(temp);
        var h = new OrchestratorHarness(
            cfg: cfg,
            clipboard: TestItems.Helmet,
            failChimes: true,
            gearLockerFactory: path => new GearLocker(path));
        try
        {
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SnapVision, 0.0));
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SaveGear, 0.0));
            await h.RunPttAsync(PttMode.Vision, 1.0, 2.0);

            FakeLlm llm = (FakeLlm)h.Llm;
            Assert.Single(llm.Requests);
            Assert.Equal(
                "[EQUIPPED GEAR UPDATED - Helm: Gale Crown]\n" + TestItems.Helmet,
                llm.Requests[0].ExtraContext);
            Assert.Equal(["Hello there.", "Next sentence."], h.Tts.Synthesized);
            Assert.Equal(CopilotState.Idle, h.Orch.State);

            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SwitchProfile, 3.0));
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.ResetMemory, 4.0));
            Assert.Equal(
                ["general", "general"],
                llm.Resets.Select(profile => profile.Key).ToList());
            foreach (string cue in new[] { "snap:1", "gear_saved", "profile_switch", "memory_reset" })
            {
                Assert.Contains(cue, h.Chimes.Cues);
            }
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Turn_failure_plays_error_chime()
    {
        var llm = new FailingLlm();
        var h = new OrchestratorHarness(llm: llm);
        try
        {
            await h.RunPttAsync(PttMode.Voice);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(UiState.Error, h.Orch.Snapshot.State);
            Assert.Equal(
                ["ptt_voice_start", "ptt_stop", "error"],
                h.Chimes.Cues);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Cancelled_turn_plays_no_error_chime()
    {
        var h = new OrchestratorHarness(blockPlayer: true);
        try
        {
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Press, 0.0));
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Release, 1.0));
            await h.Player.WaitStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.StopSpeaking, 2.0));
            Assert.DoesNotContain("error", h.Chimes.Cues);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Actions_after_close_are_ignored()
    {
        var h = new OrchestratorHarness(clipboard: "Item");
        await h.Orch.CloseAsync();
        foreach (HotkeyActionKind action in new[]
                 {
                     HotkeyActionKind.SnapVision,
                     HotkeyActionKind.SnapClipboard,
                     HotkeyActionKind.SwitchProfile,
                     HotkeyActionKind.ResetMemory,
                     HotkeyActionKind.SaveGear,
                 })
        {
            await h.Orch.HandleActionAsync(new ActionEvent(action, 0.0));
        }

        Assert.Empty(h.Chimes.Cues);
        Assert.Empty(((FakeLlm)h.Llm).Resets);
        Assert.Empty(h.Screen.Calls);
        Assert.Equal(0, h.Clipboard.ReadCalls);
    }

    public static TheoryData<HotkeyActionKind> SnapActions =>
        new() { HotkeyActionKind.SnapVision, HotkeyActionKind.SnapClipboard };

    [Theory]
    [MemberData(nameof(SnapActions))]
    public async Task Snap_during_recording_keeps_recording(HotkeyActionKind action)
    {
        var h = new OrchestratorHarness(clipboard: "Item");
        try
        {
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Press, 0.0));
            await h.Orch.HandleActionAsync(new ActionEvent(action, 0.5));
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(0, h.Recorder.Ends);

            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Release, 1.0));
            await h.Orch.WaitForTurnIdleAsync();
            Assert.Single(((FakeLlm)h.Llm).Requests);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Vision_turn_and_staging_emit_ui_attachments_with_and_without_dimensions()
    {
        var bus = new UiEventBus();
        var h = new OrchestratorHarness(eventSink: bus);
        try
        {
            h.Screen.Image = new CapturedImage(
                new byte[2048],
                "image/jpeg",
                1,
                0.0,
                0,
                0);
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SnapVision, 0.0));
            UiSnapshot snap = bus.GetSnapshot();
            Assert.Single(snap.Staging.Images);
            Assert.Equal("2 KB", snap.Staging.Images[0].Detail);

            h.Screen.Image = new CapturedImage(
                new byte[4096],
                "image/jpeg",
                0xFFFF,
                0.0,
                1600,
                900);
            await h.RunPttAsync(PttMode.Vision, 1.0, 2.0);
            snap = bus.GetSnapshot();
            TurnRecord turn = Assert.Single(snap.Turns);
            Assert.Equal("done", turn.Status);
            Assert.Equal(
                ["2 KB", "1600x900"],
                turn.Attachments.Select(attachment => attachment.Detail).ToList());
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Switch_profile_to_reset_failure_keeps_active_profile()
    {
        var h = new OrchestratorHarness();
        ((FakeLlm)h.Llm).ResetError = new InvalidOperationException("Failed to launch agy");
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => h.Orch.SwitchProfileToAsync("general"));
            Assert.Equal("poe2", h.Cfg.ActiveProfileKey);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Minimal_constructor_works_without_chimes_or_memory()
    {
        var cfg = new AppConfig();
        var stt = new FakeStt();
        var tts = new FakeTts();
        var llm = new FakeLlm();
        var recorder = new FakeRecorder();
        var player = new FakeAudioPlayer();
        var screen = new FakeScreenCapture();
        var clipboard = new FakeClipboard();
        var orch = new CopilotOrchestrator(
            cfg,
            stt,
            tts,
            llm,
            recorder,
            player,
            screen,
            clipboard);
        try
        {
            await orch.HandlePttAsync(
                new PttEvent(PttMode.Vision, PttAction.Press, 0.0));
            await orch.HandlePttAsync(
                new PttEvent(PttMode.Vision, PttAction.Release, 1.0));
            await orch.WaitForTurnIdleAsync();
            Assert.Single(llm.Requests);
            Assert.Equal("", llm.Requests[0].ExtraContext);

            await orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SnapVision, 2.0));
            Assert.Single(orch.GetStagingState().Images);
        }
        finally
        {
            await orch.CloseAsync();
        }
    }
}
