using Backseat.Core.Contracts;
using Backseat.Core.Imaging;
using Backseat.Core.Orchestration;
using Backseat.Core.Sessions;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class OrchestratorPlayerProfileTests
{
    private const string StarterPrompt =
        "Let's personalize my coaching profile for Path of Exile 2 with a quick 3 to 4 question interview.";

    private sealed class ProfileHarness : IAsyncDisposable
    {
        public ProfileHarness(TempDirectory temp, AppConfig? cfg = null, string? updateText = null)
        {
            Cfg = cfg ?? new AppConfig();
            Memory = new FakeMemory();
            if (updateText is not null)
            {
                Memory.UpdateText = updateText;
            }

            Store = new FileChatSessionStore(temp.Combine(".backseat-sessions"));
            Orch = new CopilotOrchestrator(
                Cfg,
                Stt,
                Tts,
                Llm,
                Recorder,
                Player,
                Screen,
                Clipboard,
                chimes: Chimes.Player,
                staging: new StagingManager(Cfg.Screen),
                memory: Memory,
                eventSink: Sink,
                sessions: Store);
        }

        public AppConfig Cfg { get; }

        public FakeStt Stt { get; } = new();

        public FakeTts Tts { get; } = new();

        public FakeLlm Llm { get; } = new();

        public FakeAudioPlayer Player { get; } = new();

        public FakeRecorder Recorder { get; } = new();

        public FakeScreenCapture Screen { get; } = new();

        public FakeClipboard Clipboard { get; } = new();

        public FakeChimes Chimes { get; } = new();

        public FakeSink Sink { get; } = new();

        public FakeMemory Memory { get; }

        public FileChatSessionStore Store { get; }

        public CopilotOrchestrator Orch { get; }

        public ValueTask DisposeAsync() => new(Orch.CloseAsync());
    }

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

    private static MemoryEvent MakeProfileEvent(
        MemoryOrigin origin,
        int rev,
        string label,
        int? undoes = null,
        string? turnId = null,
        bool fromCurrentSession = false)
    {
        var change = new ChangeSummary
        {
            Kind = ChangeKind.PlayerProfile,
            Label = label,
            Rev = rev,
            Origin = origin,
            Undoable = origin != MemoryOrigin.Undo,
            Undoes = undoes,
        };
        return new MemoryEvent
        {
            ProfileKey = "poe2",
            Rev = rev,
            Origin = origin,
            Changes = [change],
            TurnId = turnId,
            SessionId = "s-0123456789ab",
            FromCurrentSession = fromCurrentSession,
            Kinds = new HashSet<ChangeKind> { ChangeKind.PlayerProfile },
        };
    }

    [Fact]
    public async Task Start_interview_submits_clean_starter_prompt_without_clearing_chat()
    {
        using var temp = new TempDirectory();
        await using var h = new ProfileHarness(temp);
        h.Orch.MarkReady();

        Assert.True(await h.Orch.SubmitTextTurnAsync("What should I do next?", false));
        await h.Orch.WaitForTurnIdleAsync();
        await WaitUntilAsync(
            () => h.Store.LoadLatestActiveSession("poe2")?.TurnCount == 1,
            "seed turn was not persisted");
        string sessionId = h.Store.LoadLatestActiveSession("poe2")!.Meta.Id;

        Assert.True(await h.Orch.StartPlayerProfileInterviewAsync(false));
        await h.Orch.WaitForTurnIdleAsync();
        await WaitUntilAsync(
            () => h.Store.LoadLatestActiveSession("poe2")?.TurnCount == 2,
            "interview turn was not appended to the active session");

        Assert.Equal(2, h.Llm.Requests.Count);
        Assert.Equal("What should I do next?", h.Llm.Requests[0].Transcript);
        Assert.Equal(StarterPrompt, h.Llm.Requests[1].Transcript);
        Assert.Equal(PttMode.Typed, h.Llm.Requests[1].Mode);
        Assert.Contains("[PLAYER PROFILE INTERVIEW]", h.Llm.Requests[1].ExtraContext, StringComparison.Ordinal);
        Assert.Contains("memory.add", h.Llm.Requests[1].ExtraContext, StringComparison.Ordinal);
        Assert.Equal(2, h.Sink.Transcripts.Count);
        Assert.Equal("What should I do next?", h.Sink.Transcripts[0].Text);
        Assert.Equal(StarterPrompt, h.Sink.Transcripts[1].Text);
        Assert.DoesNotContain("[BACKSEAT", h.Sink.Transcripts[1].Text, StringComparison.Ordinal);
        Assert.Equal(2, h.Orch.TurnCount);
        Assert.Empty(h.Stt.Calls);
        Assert.Empty(h.Tts.Synthesized);
        Assert.Empty(h.Player.Enqueued);
        Assert.Empty(h.Llm.Resets);
        Assert.Empty(h.Sink.SessionResets);

        ChatSessionRecord latest = Assert.IsType<ChatSessionRecord>(
            h.Store.LoadLatestActiveSession("poe2"));
        Assert.Equal(sessionId, latest.Meta.Id);
        Assert.False(latest.Meta.Closed);
        Assert.Equal(2, latest.Turns.Count);
        Assert.Equal("What should I do next?", latest.Turns[0].Question);
        Assert.Equal(StarterPrompt, latest.Turns[1].Question);
        Assert.Equal("typed", latest.Turns[1].Mode);
    }

    [Fact]
    public async Task Start_interview_with_speak_reply_runs_tts_and_uses_same_prompt()
    {
        using var temp = new TempDirectory();
        await using var h = new ProfileHarness(temp);
        h.Orch.MarkReady();

        Assert.True(await h.Orch.StartPlayerProfileInterviewAsync(true));
        await h.Orch.WaitForTurnIdleAsync();

        CopilotRequest request = Assert.Single(h.Llm.Requests);
        Assert.Equal(StarterPrompt, request.Transcript);
        Assert.Equal(PttMode.Typed, request.Mode);
        Assert.Empty(h.Stt.Calls);
        Assert.NotEmpty(h.Tts.Synthesized);
        Assert.NotEmpty(h.Player.Enqueued);
        Assert.Contains(h.Sink.States, state => state.State == UiState.Speaking);
        Assert.Empty(h.Llm.Resets);
        Assert.Empty(h.Sink.SessionResets);
    }

    [Fact]
    public async Task Start_interview_preserves_active_conversation_mode()
    {
        using var temp = new TempDirectory();
        var cfg = new AppConfig();
        cfg.Audio.RecordingMode = "hold";
        cfg.Audio.SilenceDetector = "rms";
        cfg.Audio.SilenceStopMs = 100;
        cfg.Audio.MinSpeechMs = 60;
        cfg.Audio.TtsMuted = false;
        await using var h = new ProfileHarness(temp, cfg);
        h.Orch.MarkReady();

        await h.Orch.ToggleConversationAsync();
        Assert.True(h.Orch.ConversationActive);
        Assert.Equal(CopilotState.Recording, h.Orch.State);

        Assert.True(await h.Orch.StartPlayerProfileInterviewAsync(false));
        await h.Orch.WaitForTurnIdleAsync();

        CopilotRequest request = Assert.Single(h.Llm.Requests);
        Assert.Equal(StarterPrompt, request.Transcript);
        Assert.Equal(PttMode.Typed, request.Mode);
        Assert.True(h.Orch.ConversationActive);
        Assert.Empty(h.Llm.Resets);
        Assert.Empty(h.Sink.SessionResets);
    }

    [Fact]
    public async Task Ui_edit_and_undo_hot_reload_profile_context_without_resetting_session()
    {
        const string edited =
            "[PLAYER PROFILE UPDATED rev 2]\n- New to PoE2, experienced with Diablo 4.\n- Avoid boss spoilers.\n[/PLAYER PROFILE]";
        const string undone =
            "[PLAYER PROFILE UPDATED rev 3]\n(cleared)\n[/PLAYER PROFILE]";
        using var temp = new TempDirectory();
        await using var h = new ProfileHarness(temp, updateText: edited);
        h.Orch.MarkReady();

        Assert.True(await h.Orch.SubmitTextTurnAsync("hello", false));
        await h.Orch.WaitForTurnIdleAsync();
        await WaitUntilAsync(
            () => h.Store.LoadLatestActiveSession("poe2")?.TurnCount == 1,
            "seed turn was not persisted");
        string sessionId = h.Store.LoadLatestActiveSession("poe2")!.Meta.Id;

        h.Memory.Emit(MakeProfileEvent(MemoryOrigin.Ui, rev: 2, label: "Saved player profile"));
        Assert.Equal([edited], h.Orch.Context.Snapshot());
        MemoryChangeInfo saved = Assert.Single(Assert.Single(h.Sink.MemoryUpdates).Changes);
        Assert.Equal(ChangeKind.PlayerProfile, saved.Kind);
        Assert.Equal("Saved player profile", saved.Label);
        Assert.Equal(MemoryOrigin.Ui, saved.Origin);
        Assert.Empty(h.Llm.Resets);
        Assert.Empty(h.Sink.SessionResets);

        Assert.True(await h.Orch.SubmitTextTurnAsync("what next?", false));
        await h.Orch.WaitForTurnIdleAsync();
        await WaitUntilAsync(
            () => h.Store.LoadLatestActiveSession("poe2")?.TurnCount == 2,
            "post-edit turn was not appended to the active session");
        Assert.Equal(edited, h.Llm.Requests[1].ExtraContext);
        Assert.Empty(h.Llm.Resets);
        Assert.Empty(h.Sink.SessionResets);

        h.Memory.UpdateText = undone;
        h.Memory.Emit(MakeProfileEvent(
            MemoryOrigin.Undo,
            rev: 3,
            label: "Undid rev 2",
            undoes: 2));
        Assert.Equal([undone], h.Orch.Context.Snapshot());
        MemoryChangeInfo undo = Assert.Single(h.Sink.MemoryUpdates[^1].Changes);
        Assert.Equal(ChangeKind.PlayerProfile, undo.Kind);
        Assert.Equal(MemoryOrigin.Undo, undo.Origin);
        Assert.Equal(2, undo.Undoes);
        Assert.Empty(h.Llm.Resets);
        Assert.Empty(h.Sink.SessionResets);

        Assert.True(await h.Orch.SubmitTextTurnAsync("undo check", false));
        await h.Orch.WaitForTurnIdleAsync();
        await WaitUntilAsync(
            () => h.Store.LoadLatestActiveSession("poe2")?.TurnCount == 3,
            "post-undo turn was not appended to the active session");
        Assert.Equal(undone, h.Llm.Requests[2].ExtraContext);
        Assert.Equal(3, h.Llm.Requests.Count);
        Assert.Equal(2, h.Memory.RenderCalls.Count);
        Assert.All(h.Memory.RenderCalls, call =>
        {
            Assert.Equal("poe2", call.ProfileKey);
            Assert.Equal(new HashSet<ChangeKind> { ChangeKind.PlayerProfile }, call.Kinds);
        });
        Assert.Empty(h.Llm.Resets);
        Assert.Empty(h.Sink.SessionResets);

        ChatSessionRecord latest = Assert.IsType<ChatSessionRecord>(
            h.Store.LoadLatestActiveSession("poe2"));
        Assert.Equal(sessionId, latest.Meta.Id);
        Assert.False(latest.Meta.Closed);
        Assert.Equal(3, latest.Turns.Count);
    }

    [Fact]
    public async Task Start_interview_rejects_unready_closed_and_cancelled_calls()
    {
        using var temp = new TempDirectory();
        await using var h = new ProfileHarness(temp);

        Assert.False(await h.Orch.StartPlayerProfileInterviewAsync(false));
        h.Orch.MarkReady();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.False(await h.Orch.StartPlayerProfileInterviewAsync(false, cts.Token));
        Assert.Empty(h.Llm.Requests);

        await h.Orch.CloseAsync();
        Assert.False(await h.Orch.StartPlayerProfileInterviewAsync(false));
        Assert.Empty(h.Llm.Requests);
    }
}
