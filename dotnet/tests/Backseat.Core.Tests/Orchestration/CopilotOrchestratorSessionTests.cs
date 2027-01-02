using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Orchestration;
using Backseat.Core.Sessions;
using Backseat.Core.Tests.Infrastructure;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class CopilotOrchestratorSessionTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 18, 9, 45, 12, TimeSpan.Zero);
    private static readonly TimeSpan SlowCiTimeout = TimeSpan.FromSeconds(15);

    private static string Timestamp(DateTimeOffset value) => ChatSessionPath.FormatTimestamp(value);

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = BaseTime;

        public double UnixSeconds => UtcNow.ToUnixTimeMilliseconds() / 1000.0;

        public double MonotonicSeconds => 1000.0 + (UtcNow - BaseTime).TotalSeconds;
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (Entries)
            {
                Entries.Add((logLevel, formatter(state, exception)));
            }
        }
    }

    private sealed class RecordingSessionSink : IUiEventSink
    {
        private readonly object _gate = new();

        public List<string> EventOrder { get; } = [];

        public List<(string SessionId, string Title, string UpdatedAt, IReadOnlyList<TurnRecord> Turns, IReadOnlyList<CompactionMarker> Markers)> Restores { get; } = [];

        public List<(string TurnId, string Answer, TurnTimings Timings, string Model, int TurnCount, int MaxTurns)> TurnDone { get; } = [];

        public List<(string TurnId, string Text, PttMode Mode, IReadOnlyList<AttachmentSummary> Attachments)> Transcripts { get; } = [];

        public List<(string ActiveKey, IReadOnlyList<ProfileSummary> Profiles, int TurnCount, int MaxTurns)> ProfileChanges { get; } = [];

        public List<(int TurnCount, int MaxTurns)> SessionResets { get; } = [];

        public List<UiErrorInfo?> Errors { get; } = [];

        public List<(CompactionState State, HandoffInfo? Handoff, int? TurnCount, int? MaxTurns, CompactionMarker? Marker)> Compactions { get; } = [];

        public List<(string Reason, string? Label, int? TurnCount, int? MaxTurns)> ContextReloads { get; } = [];

        public List<(UiState State, PttMode? Mode, string Detail, double? StartedAt)> States { get; } = [];

        public void EmitState(UiState state, PttMode? mode = null, string detail = "", double? startedAt = null)
        {
            lock (_gate)
            {
                States.Add((state, mode, detail, startedAt));
            }
        }

        public void EmitMicLevel(double level, double elapsedSeconds)
        {
        }

        public void EmitTranscript(
            string turnId,
            string text,
            PttMode mode,
            IReadOnlyList<AttachmentSummary> attachments)
        {
            lock (_gate)
            {
                Transcripts.Add((turnId, text, mode, [.. attachments]));
            }
        }

        public void EmitToolStep(string turnId, string label, bool done)
        {
        }

        public void EmitToken(string turnId, string text)
        {
        }

        public void EmitTurnDone(
            string turnId,
            string answer,
            TurnTimings timings,
            string model,
            int turnCount,
            int maxTurns)
        {
            lock (_gate)
            {
                TurnDone.Add((turnId, answer, timings, model, turnCount, maxTurns));
            }
        }

        public void EmitStaging(StagingState staging)
        {
        }

        public void EmitClientLog(ClientLogState state)
        {
        }

        public void EmitGearUpdated(IReadOnlyList<GearSlotInfo> slots, string? savedSlot = null)
        {
        }

        public void EmitProfileChanged(
            string activeKey,
            IReadOnlyList<ProfileSummary> profiles,
            int turnCount,
            int maxTurns)
        {
            lock (_gate)
            {
                ProfileChanges.Add((activeKey, [.. profiles], turnCount, maxTurns));
                EventOrder.Add("profile_changed:" + activeKey);
            }
        }

        public void EmitEngine(EngineStatus engine)
        {
        }

        public void EmitError(UiErrorInfo? error)
        {
            lock (_gate)
            {
                Errors.Add(error);
            }
        }

        public void EmitSessionReset(int turnCount, int maxTurns)
        {
            lock (_gate)
            {
                SessionResets.Add((turnCount, maxTurns));
                EventOrder.Add("session_reset");
            }
        }

        public void EmitMemoryUpdated(
            MemoryView memory,
            IReadOnlyList<MemoryChangeInfo> changes,
            string? turnId = null,
            bool handoffProvided = false,
            HandoffInfo? handoff = null)
        {
        }

        public void EmitCompaction(
            CompactionState state,
            HandoffInfo? handoff = null,
            int? turnCount = null,
            int? maxTurns = null,
            CompactionMarker? marker = null)
        {
            lock (_gate)
            {
                Compactions.Add((state, handoff, turnCount, maxTurns, marker));
            }
        }

        public void EmitContextReloaded(
            string reason,
            string? label = null,
            int? turnCount = null,
            int? maxTurns = null)
        {
            lock (_gate)
            {
                ContextReloads.Add((reason, label, turnCount, maxTurns));
                EventOrder.Add("context_reloaded:" + reason);
            }
        }

        public void EmitSessionRestored(
            string sessionId,
            string title,
            string updatedAt,
            IReadOnlyList<TurnRecord> turns,
            IReadOnlyList<CompactionMarker> markers)
        {
            lock (_gate)
            {
                Restores.Add((sessionId, title, updatedAt, [.. turns], [.. markers]));
                EventOrder.Add("session_restored:" + sessionId);
            }
        }
    }

    private sealed class SessionHarness : IAsyncDisposable
    {
        public SessionHarness(
            TempDirectory temp,
            AppConfig? cfg = null,
            ILlmBackend? llm = null,
            IMemoryService? memory = null,
            FixedClock? clock = null,
            ILogger? logger = null,
            IChatSessionStore? store = null,
            bool useStore = true,
            IUiEventSink? eventSink = null,
            FakeChimes? chimes = null)
        {
            Temp = temp;
            Cfg = cfg ?? new AppConfig();
            Clock = clock ?? new FixedClock();
            Stt = new FakeStt { Transcript = "what is this?" };
            Tts = new FakeTts();
            Llm = llm ?? new FakeLlm();
            Player = new FakeAudioPlayer();
            Recorder = new FakeRecorder();
            Screen = new FakeScreenCapture();
            Clipboard = new FakeClipboard();
            Chimes = chimes ?? new FakeChimes();
            Logger = logger as RecordingLogger ?? new RecordingLogger();
            Store = useStore
                ? store ?? new FileChatSessionStore(temp.Combine(".backseat-sessions"), Clock, logger: Logger)
                : null;
            Sink = new RecordingSessionSink();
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
                memory: memory,
                eventSink: eventSink ?? Sink,
                clock: Clock,
                logger: Logger,
                sessions: Store);
        }

        public TempDirectory Temp { get; }

        public AppConfig Cfg { get; }

        public FixedClock Clock { get; }

        public FakeStt Stt { get; }

        public FakeTts Tts { get; }

        public ILlmBackend Llm { get; }

        public FakeAudioPlayer Player { get; }

        public FakeRecorder Recorder { get; }

        public FakeScreenCapture Screen { get; }

        public FakeClipboard Clipboard { get; }

        public FakeChimes Chimes { get; }

        public RecordingLogger Logger { get; }

        public IChatSessionStore? Store { get; }

        public FileChatSessionStore? FileStore => Store as FileChatSessionStore;

        public RecordingSessionSink Sink { get; }

        public CopilotOrchestrator Orch { get; }

        public ValueTask DisposeAsync() => new(Orch.CloseAsync());
    }

    private sealed class PartialThrowLlm : FakeLlm
    {
        public string Partial { get; set; } = "Partial answer";

        public override async IAsyncEnumerable<string> AskStreamAsync(
            CopilotRequest request,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            lock (Requests)
            {
                Requests.Add(request);
            }

            await Task.Yield();
            yield return Partial;
            await Task.Yield();
            throw new InvalidOperationException("stream failed");
        }
    }

    private sealed class PartialStallLlm : FakeLlm
    {
        public TaskCompletionSource<bool> Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async IAsyncEnumerable<string> AskStreamAsync(
            CopilotRequest request,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            lock (Requests)
            {
                Requests.Add(request);
            }

            await Task.Yield();
            yield return "Partial";
            Started.TrySetResult(true);
            await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
        }
    }

    private sealed class ThrowingTurnStore : IChatSessionStore
    {
        public ChatSessionRecord? LoadLatestActiveSession(string profileKey) => null;

        public IReadOnlyList<ChatSessionSummary> ListSessions(
            string profileKey,
            string? searchQuery = null,
            int limit = 50) => [];

        public ChatSessionRecord? LoadSession(string profileKey, string sessionId) => null;

        public bool AppendTurn(string profileKey, string sessionId, ChatSessionTurnRecord turn) =>
            throw new InvalidOperationException("session write failed");

        public bool AppendCompaction(
            string profileKey,
            string sessionId,
            ChatSessionCompactionRecord compaction) => false;

        public bool CloseSession(string profileKey, string sessionId) => true;

        public bool DeleteSession(string profileKey, string sessionId) => false;

        public string ExportSessionMarkdown(ChatSessionRecord session) => "";
    }

    private sealed class BlockingFileSessionStore : IChatSessionStore
    {
        private readonly FileChatSessionStore _inner;
        private readonly ManualResetEventSlim _gate = new(false);

        public BlockingFileSessionStore(FileChatSessionStore inner)
        {
            _inner = inner;
        }

        public TaskCompletionSource<bool> AppendStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _gate.Set();

        public ChatSessionRecord? LoadLatestActiveSession(string profileKey) =>
            _inner.LoadLatestActiveSession(profileKey);

        public IReadOnlyList<ChatSessionSummary> ListSessions(
            string profileKey,
            string? searchQuery = null,
            int limit = 50) => _inner.ListSessions(profileKey, searchQuery, limit);

        public ChatSessionRecord? LoadSession(string profileKey, string sessionId) =>
            _inner.LoadSession(profileKey, sessionId);

        public bool AppendTurn(string profileKey, string sessionId, ChatSessionTurnRecord turn)
        {
            AppendStarted.TrySetResult(true);
            _gate.Wait(TimeSpan.FromSeconds(10));
            return _inner.AppendTurn(profileKey, sessionId, turn);
        }

        public bool AppendCompaction(
            string profileKey,
            string sessionId,
            ChatSessionCompactionRecord compaction) =>
            _inner.AppendCompaction(profileKey, sessionId, compaction);

        public bool CloseSession(string profileKey, string sessionId) =>
            _inner.CloseSession(profileKey, sessionId);

        public bool DeleteSession(string profileKey, string sessionId) =>
            _inner.DeleteSession(profileKey, sessionId);

        public string ExportSessionMarkdown(ChatSessionRecord session) =>
            _inner.ExportSessionMarkdown(session);
    }

    private sealed class BlockingAppendStore : IChatSessionStore
    {
        private readonly ManualResetEventSlim _gate = new(false);

        public TaskCompletionSource<bool> AppendStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<bool> AppendCompleted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _gate.Set();

        public ChatSessionRecord? LoadLatestActiveSession(string profileKey) => null;

        public IReadOnlyList<ChatSessionSummary> ListSessions(
            string profileKey,
            string? searchQuery = null,
            int limit = 50) => [];

        public ChatSessionRecord? LoadSession(string profileKey, string sessionId) => null;

        public bool AppendTurn(string profileKey, string sessionId, ChatSessionTurnRecord turn)
        {
            AppendStarted.TrySetResult(true);
            _gate.Wait(TimeSpan.FromSeconds(10));
            AppendCompleted.TrySetResult(true);
            return true;
        }

        public bool AppendCompaction(
            string profileKey,
            string sessionId,
            ChatSessionCompactionRecord compaction) => false;

        public bool CloseSession(string profileKey, string sessionId) => true;

        public bool DeleteSession(string profileKey, string sessionId) => false;

        public string ExportSessionMarkdown(ChatSessionRecord session) => "";
    }

    private static ChatSessionTurnRecord SeedTurn(
        string turnId,
        string question = "Seed question",
        string answer = "Seed answer",
        string mode = "vision",
        string status = "done",
        string model = "gemini-4-neon-low",
        string? createdAt = null,
        IReadOnlyList<ChatSessionAttachmentRecord>? attachments = null)
    {
        return new ChatSessionTurnRecord
        {
            TurnId = turnId,
            Question = question,
            Answer = answer,
            Mode = mode,
            Status = status,
            Model = model,
            CreatedAt = createdAt ?? Timestamp(BaseTime),
            TtftMs = 12,
            TotalMs = 34,
            Attachments = attachments ?? [],
        };
    }

    private static async Task RunTypedTurnAsync(
        SessionHarness h,
        string question,
        bool speakReply = false)
    {
        Assert.True(await h.Orch.SubmitTextTurnAsync(question, speakReply));
        await h.Orch.WaitForTurnIdleAsync();
    }

    private static async Task WaitUntilAsync(
        Func<bool> condition,
        string message = "Condition was not met in time.",
        TimeSpan? timeout = null)
    {
        var stopwatch = Stopwatch.StartNew();
        TimeSpan limit = timeout ?? SlowCiTimeout;
        while (!condition())
        {
            if (stopwatch.Elapsed > limit)
            {
                throw new TimeoutException(message);
            }

            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task Startup_with_seeded_store_restores_turns_and_markers()
    {
        using var temp = new TempDirectory();
        var clock = new FixedClock();
        string profile = "poe2";
        string sessionId = "20261218-094512-a1b2c3d4";
        var store = new FileChatSessionStore(temp.Combine(".backseat-sessions"), clock);
        Assert.True(store.AppendTurn(
            profile,
            sessionId,
            SeedTurn(
                "turn-1",
                "Where should I go?",
                "Go **north**.",
                mode: "clipboard",
                model: "model-one",
                createdAt: Timestamp(BaseTime.AddSeconds(1)),
                attachments:
                [
                    new ChatSessionAttachmentRecord
                    {
                        Kind = "image",
                        Label = "Screenshot 1",
                        Detail = "1600x900",
                    },
                ])));
        Assert.True(store.AppendTurn(
            profile,
            sessionId,
            SeedTurn(
                "turn-2",
                "And then?",
                "Open the map.",
                mode: "voice",
                status: "error",
                model: "",
                createdAt: Timestamp(BaseTime.AddSeconds(2)))));
        Assert.True(store.AppendCompaction(
            profile,
            sessionId,
            new ChatSessionCompactionRecord
            {
                Id = "cmp-a1b2c3d4e5",
                Summary = "Goal: Reach maps",
                CreatedAt = Timestamp(BaseTime.AddSeconds(3)),
                TurnsCompacted = 2,
            }));

        var h = new SessionHarness(temp, store: store, clock: clock);
        await using (h)
        {
            await h.Orch.StartAsync(CancellationToken.None);

            (string restoredId, string title, string updatedAt, IReadOnlyList<TurnRecord> turns, IReadOnlyList<CompactionMarker> markers) =
                Assert.Single(h.Sink.Restores);
            Assert.Equal(sessionId, restoredId);
            Assert.Equal("Where should I go?", title);
            Assert.Equal(Timestamp(BaseTime.AddSeconds(3)), updatedAt);
            Assert.Equal(2, turns.Count);
            Assert.Equal("turn-1", turns[0].TurnId);
            Assert.Equal("Where should I go?", turns[0].Question);
            Assert.Equal("Go **north**.", turns[0].Answer);
            Assert.Equal(PttMode.Clipboard, turns[0].Mode);
            Assert.Equal("done", turns[0].Status);
            Assert.Equal("model-one", turns[0].Model);
            Assert.Equal(12, turns[0].TtftMs);
            Assert.Equal(34, turns[0].TotalMs);
            Assert.Single(turns[0].Attachments);
            Assert.Equal("image", turns[0].Attachments[0].Kind);
            Assert.Equal("Screenshot 1", turns[0].Attachments[0].Label);
            Assert.Equal("1600x900", turns[0].Attachments[0].Detail);
            Assert.Null(turns[0].Attachments[0].Preview);
            Assert.Empty(turns[0].ToolSteps);
            Assert.True(turns[0].CreatedAt > 1_700_000_000);
            Assert.Equal("turn-2", turns[1].TurnId);
            Assert.Equal(PttMode.Voice, turns[1].Mode);
            Assert.Equal("error", turns[1].Status);
            Assert.Equal("model-one", turns[1].Model);
            Assert.Equal(2, store.LoadLatestActiveSession(profile)!.TurnCount);
            CompactionMarker marker = Assert.Single(markers);
            Assert.Equal("turn-2", marker.AfterTurnId);
            Assert.Equal("compaction", marker.Reason);
            Assert.Equal(0, h.Orch.TurnCount);
        }
    }

    [Fact]
    public async Task Startup_restore_through_event_bus_keeps_turn_count_zero()
    {
        using var temp = new TempDirectory();
        var clock = new FixedClock();
        string profile = "poe2";
        string sessionId = "20261218-094512-a1b2c3d4";
        var store = new FileChatSessionStore(temp.Combine(".backseat-sessions"), clock);
        Assert.True(store.AppendTurn(profile, sessionId, SeedTurn("turn-1", "First", "Answer one")));
        Assert.True(store.AppendTurn(profile, sessionId, SeedTurn("turn-2", "Second", "Answer two")));
        var cfg = new AppConfig();
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(cfg));
        var h = new SessionHarness(temp, cfg: cfg, store: store, clock: clock, eventSink: bus);
        await using (h)
        {
            await h.Orch.StartAsync(CancellationToken.None);

            UiSnapshot snapshot = bus.GetSnapshot();
            Assert.NotNull(snapshot.SessionRestored);
            Assert.Equal(sessionId, snapshot.SessionRestored!.SessionId);
            Assert.Equal(2, snapshot.SessionRestored.TurnCount);
            Assert.Equal(0, snapshot.TurnCount);
            Assert.Equal(2, snapshot.Turns.Count);
            Assert.Equal(0, h.Orch.TurnCount);
        }
    }

    [Fact]
    public async Task Startup_with_no_store_or_no_saved_session_emits_no_restore()
    {
        using var temp = new TempDirectory();
        var empty = new SessionHarness(temp);
        await using (empty)
        {
            await empty.Orch.StartAsync(CancellationToken.None);
            Assert.Empty(empty.Sink.Restores);
        }

        var noStore = new SessionHarness(temp, useStore: false);
        await using (noStore)
        {
            await noStore.Orch.StartAsync(CancellationToken.None);
            Assert.Empty(noStore.Sink.Restores);
            noStore.Orch.MarkReady();
            await RunTypedTurnAsync(noStore, "no store question");
            Assert.Equal(1, noStore.Orch.TurnCount);
            Assert.Single(noStore.Sink.TurnDone);
            Assert.Null(noStore.Store);
        }
    }

    [Fact]
    public async Task Startup_with_more_than_50_turns_restores_newest_50_and_filters_markers()
    {
        using var temp = new TempDirectory();
        var clock = new FixedClock();
        string profile = "poe2";
        string sessionId = "20261218-094512-a1b2c3d4";
        var store = new FileChatSessionStore(temp.Combine(".backseat-sessions"), clock);
        for (int i = 1; i <= 5; i++)
        {
            Assert.True(store.AppendTurn(
                profile,
                sessionId,
                SeedTurn($"turn-{i}", $"Question {i}", $"Answer {i}", createdAt: Timestamp(BaseTime.AddSeconds(i)))));
        }

        Assert.True(store.AppendCompaction(
            profile,
            sessionId,
            new ChatSessionCompactionRecord
            {
                Id = "cmp-early",
                Summary = "Early",
                CreatedAt = Timestamp(BaseTime.AddSeconds(6)),
                TurnsCompacted = 5,
            }));
        for (int i = 6; i <= 52; i++)
        {
            Assert.True(store.AppendTurn(
                profile,
                sessionId,
                SeedTurn($"turn-{i}", $"Question {i}", $"Answer {i}", createdAt: Timestamp(BaseTime.AddSeconds(i)))));
        }

        Assert.True(store.AppendCompaction(
            profile,
            sessionId,
            new ChatSessionCompactionRecord
            {
                Id = "cmp-late",
                Summary = "Late",
                CreatedAt = Timestamp(BaseTime.AddSeconds(53)),
                TurnsCompacted = 47,
            }));
        for (int i = 53; i <= 55; i++)
        {
            Assert.True(store.AppendTurn(
                profile,
                sessionId,
                SeedTurn($"turn-{i}", $"Question {i}", $"Answer {i}", createdAt: Timestamp(BaseTime.AddSeconds(i)))));
        }

        var h = new SessionHarness(temp, store: store, clock: clock);
        await using (h)
        {
            await h.Orch.StartAsync(CancellationToken.None);

            (_, _, _, IReadOnlyList<TurnRecord> turns, IReadOnlyList<CompactionMarker> markers) =
                Assert.Single(h.Sink.Restores);
            Assert.Equal(50, turns.Count);
            Assert.Equal("turn-6", turns[0].TurnId);
            Assert.Equal("turn-55", turns[^1].TurnId);
            CompactionMarker marker = Assert.Single(markers);
            Assert.Equal("turn-52", marker.AfterTurnId);
            Assert.Equal("compaction", marker.Reason);
            Assert.Equal(0, h.Orch.TurnCount);
        }
    }

    [Fact]
    public async Task First_live_turn_after_restore_persists_to_restored_session_and_increments_turn_count()
    {
        using var temp = new TempDirectory();
        var clock = new FixedClock();
        string profile = "poe2";
        string sessionId = "20261218-094512-a1b2c3d4";
        var store = new FileChatSessionStore(temp.Combine(".backseat-sessions"), clock);
        Assert.True(store.AppendTurn(profile, sessionId, SeedTurn("turn-1", "First", "Answer one")));
        Assert.True(store.AppendTurn(profile, sessionId, SeedTurn("turn-2", "Second", "Answer two")));

        var h = new SessionHarness(temp, store: store, clock: clock);
        await using (h)
        {
            await h.Orch.StartAsync(CancellationToken.None);
            h.Orch.MarkReady();
            Assert.Equal(0, h.Orch.TurnCount);
            Assert.Single(h.Sink.Restores);

            await RunTypedTurnAsync(h, "follow up");

            Assert.Equal(1, h.Orch.TurnCount);
            (_, _, _, _, int turnCount, _) = Assert.Single(h.Sink.TurnDone);
            Assert.Equal(1, turnCount);
            await h.Orch.CloseAsync();

            ChatSessionRecord? updated = store.LoadSession(profile, sessionId);
            Assert.NotNull(updated);
            Assert.Equal(3, updated!.TurnCount);
            Assert.Equal("follow up", updated.Turns[2].Question);
            ChatSessionSummary summary = Assert.Single(store.ListSessions(profile));
            Assert.Equal(sessionId, summary.Id);
            Assert.Equal(3, summary.TurnCount);
        }
    }

    [Fact]
    public async Task Successful_turn_persists_done_fields_and_metadata_only_attachments()
    {
        using var temp = new TempDirectory();
        string profile = "poe2";
        var h = new SessionHarness(temp);
        await using (h)
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 1.0));
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Release, 2.0));
            await h.Orch.WaitForTurnIdleAsync();
            Assert.Equal(1, h.Orch.TurnCount);

            (string transcriptTurnId, string transcript, PttMode transcriptMode, IReadOnlyList<AttachmentSummary> transcriptAttachments) =
                Assert.Single(h.Sink.Transcripts);
            (string turnId, string answer, TurnTimings timings, string model, int turnCount, int maxTurns) =
                Assert.Single(h.Sink.TurnDone);
            Assert.Equal(transcriptTurnId, turnId);
            Assert.Equal("what is this?", transcript);
            Assert.Equal(PttMode.Vision, transcriptMode);
            Assert.Single(transcriptAttachments);
            Assert.NotNull(transcriptAttachments[0].Preview);
            Assert.Equal(1, turnCount);
            Assert.Equal(h.Cfg.Llm.MaxTurns, maxTurns);

            await h.Orch.CloseAsync();

            ChatSessionSummary summary = Assert.Single(h.Store!.ListSessions(profile));
            Assert.Equal("what is this?", summary.Title);
            Assert.True(summary.IsActive);
            ChatSessionRecord record = Assert.IsType<ChatSessionRecord>(h.Store.LoadSession(profile, summary.Id));
            ChatSessionTurnRecord turn = Assert.Single(record.Turns);
            Assert.Equal(turnId, turn.TurnId);
            Assert.Equal("what is this?", turn.Question);
            Assert.Equal(answer, turn.Answer);
            Assert.Equal("Hello there. Next sentence.", turn.Answer);
            Assert.Equal("vision", turn.Mode);
            Assert.Equal("done", turn.Status);
            Assert.Equal(h.Cfg.Llm.Model, turn.Model);
            Assert.NotNull(ChatSessionPath.ParseTimestamp(turn.CreatedAt));
            Assert.NotNull(turn.TtftMs);
            Assert.NotNull(turn.TotalMs);
            Assert.Single(turn.Attachments);
            Assert.Equal("image", turn.Attachments[0].Kind);
            Assert.Equal("Screenshot 1", turn.Attachments[0].Label);
            Assert.False(string.IsNullOrWhiteSpace(turn.Attachments[0].Detail));

            string path = ChatSessionPath.SessionFilePath(h.FileStore!.SessionsRoot, profile, summary.Id);
            string raw = File.ReadAllText(path, Encoding.UTF8);
            string base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("screen-bytes"));
            Assert.DoesNotContain("preview", raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\"data\"", raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(base64, raw, StringComparison.Ordinal);
            Assert.DoesNotContain("screen-bytes", raw, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Error_turn_with_partial_answer_persists_error_status_and_partial_text()
    {
        using var temp = new TempDirectory();
        string profile = "poe2";
        var h = new SessionHarness(temp, llm: new PartialThrowLlm());
        await using (h)
        {
            h.Orch.MarkReady();
            await RunTypedTurnAsync(h, "question with partial failure");

            Assert.Equal(0, h.Orch.TurnCount);
            Assert.Empty(h.Sink.TurnDone);
            UiErrorInfo? error = Assert.Single(h.Sink.Errors);
            Assert.NotNull(error);
            Assert.Equal("turn_failed", error!.Code);

            await h.Orch.CloseAsync();

            ChatSessionSummary summary = Assert.Single(h.Store!.ListSessions(profile));
            Assert.Equal("question with partial failure", summary.Title);
            ChatSessionRecord record = Assert.IsType<ChatSessionRecord>(h.Store.LoadSession(profile, summary.Id));
            ChatSessionTurnRecord turn = Assert.Single(record.Turns);
            Assert.Equal("error", turn.Status);
            Assert.Equal("Partial answer", turn.Answer);
            Assert.Equal("question with partial failure", turn.Question);
            Assert.Equal("typed", turn.Mode);
        }
    }

    [Fact]
    public async Task Error_turn_with_empty_answer_persists_nothing()
    {
        using var temp = new TempDirectory();
        string profile = "poe2";
        var h = new SessionHarness(temp, llm: new FailingLlm());
        await using (h)
        {
            h.Orch.MarkReady();
            await RunTypedTurnAsync(h, "fails immediately");

            Assert.Empty(h.Sink.TurnDone);
            UiErrorInfo? error = Assert.Single(h.Sink.Errors);
            Assert.NotNull(error);
            await h.Orch.CloseAsync();

            Assert.Empty(h.Store!.ListSessions(profile));
            Assert.Null(h.Store.LoadLatestActiveSession(profile));
            string profileDir = ChatSessionPath.ProfileDirectory(h.FileStore!.SessionsRoot, profile);
            Assert.False(Directory.Exists(profileDir));
        }
    }

    [Fact]
    public async Task Cancelled_turn_emits_partial_turn_done_but_persists_nothing()
    {
        using var temp = new TempDirectory();
        string profile = "poe2";
        var llm = new PartialStallLlm();
        var h = new SessionHarness(temp, llm: llm);
        await using (h)
        {
            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("cancel this turn", false));
            await llm.Started.Task.WaitAsync(SlowCiTimeout);

            await h.Orch.CancelCurrentTurnAsync();
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Equal(0, h.Orch.TurnCount);
            (_, string partialAnswer, _, _, int turnCount, _) = Assert.Single(h.Sink.TurnDone);
            Assert.Equal("Partial", partialAnswer);
            Assert.Equal(0, turnCount);

            await h.Orch.CloseAsync();

            Assert.Empty(h.Store!.ListSessions(profile));
            Assert.Null(h.Store.LoadLatestActiveSession(profile));
            Assert.False(Directory.Exists(ChatSessionPath.ProfileDirectory(h.FileStore!.SessionsRoot, profile)));
        }
    }

    [Fact]
    public async Task Persistence_write_failure_does_not_fail_turn_or_skip_turn_done()
    {
        using var temp = new TempDirectory();
        var logger = new RecordingLogger();
        var store = new ThrowingTurnStore();
        var h = new SessionHarness(temp, store: store, logger: logger);
        await using (h)
        {
            h.Orch.MarkReady();
            await RunTypedTurnAsync(h, "turn survives failed write");

            Assert.Equal(1, h.Orch.TurnCount);
            Assert.Single(h.Sink.TurnDone);
            Assert.Empty(h.Sink.Errors);
            await h.Orch.CloseAsync();

            Assert.Contains(
                logger.Entries,
                e => e.Level == LogLevel.Warning
                    && e.Message.Contains("Failed to persist chat session data", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Compaction_done_persists_one_compaction_with_turns_since_last_compaction()
    {
        using var temp = new TempDirectory();
        var cfg = new AppConfig();
        cfg.Llm.CompactIdleSeconds = 0;
        cfg.Profiles["poe2"].HandoffFile = "profiles/poe2_handoff.md";
        var llm = new CompactingFakeLlm([])
        {
            Deltas = ["Answer."],
            Mode = "done",
            Reply = "{\"current_goal\": [\"Reach maps\"], \"recent_decisions\": [\"Bought wand\"], "
                + "\"open_questions\": [\"Which boss?\"], \"active_warnings\": [\"Low life\"]}",
        };
        var memory = new FakeMemory();
        var h = new SessionHarness(temp, cfg: cfg, llm: llm, memory: memory);
        await using (h)
        {
            h.Orch.MarkReady();
            await RunTypedTurnAsync(h, "first");
            await RunTypedTurnAsync(h, "second");
            await RunTypedTurnAsync(h, "third");
            Assert.Equal(3, h.Orch.TurnCount);

            Assert.Equal(
                "started",
                await h.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
            await h.Orch.WaitForCompactionIdleAsync();
            Assert.Equal("done", h.Sink.Compactions[^1].State.LastOutcome);

            await RunTypedTurnAsync(h, "fourth");
            await RunTypedTurnAsync(h, "fifth");
            Assert.Equal(
                "started",
                await h.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
            await h.Orch.WaitForCompactionIdleAsync();
            Assert.Equal("done", h.Sink.Compactions[^1].State.LastOutcome);

            await h.Orch.CloseAsync();

            ChatSessionSummary summary = Assert.Single(h.Store!.ListSessions("poe2"));
            ChatSessionRecord record = Assert.IsType<ChatSessionRecord>(h.Store.LoadSession("poe2", summary.Id));
            Assert.Equal(5, record.TurnCount);
            IReadOnlyList<ChatSessionCompactionRecord> compactions = record.Compactions;
            Assert.Equal(2, compactions.Count);
            Assert.Equal(3, compactions[0].TurnsCompacted);
            Assert.Equal(2, compactions[1].TurnsCompacted);
            string expectedSummary =
                "Goal: Reach maps \u00b7 Decisions: Bought wand \u00b7 Open questions: Which boss? \u00b7 Warnings: Low life";
            Assert.Equal(expectedSummary, compactions[0].Summary);
            Assert.Equal(expectedSummary, compactions[1].Summary);
            Assert.StartsWith("cmp-", compactions[0].Id, StringComparison.Ordinal);
            Assert.Equal(14, compactions[0].Id.Length);
            Assert.NotNull(ChatSessionPath.ParseTimestamp(compactions[0].CreatedAt));
            Assert.Equal(5, record.Turns.Count);
            Assert.Equal(5, record.Entries.Count(entry => entry is ChatSessionTurnEntry));
        }
    }

    [Fact]
    public async Task Compaction_skipped_failed_and_cancelled_persist_nothing()
    {
        using var temp = new TempDirectory();
        var cfg = new AppConfig();
        cfg.Llm.CompactIdleSeconds = 0;
        cfg.Profiles["poe2"].HandoffFile = "profiles/poe2_handoff.md";
        var llm = new CompactingFakeLlm([])
        {
            Deltas = ["Answer."],
            Mode = "skip",
        };
        var memory = new FakeMemory();
        var h = new SessionHarness(temp, cfg: cfg, llm: llm, memory: memory);
        await using (h)
        {
            h.Orch.MarkReady();
            await RunTypedTurnAsync(h, "first");
            await RunTypedTurnAsync(h, "second");

            Assert.Equal(
                "started",
                await h.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
            await h.Orch.WaitForCompactionIdleAsync();
            Assert.Equal("skipped", h.Sink.Compactions[^1].State.LastOutcome);

            llm.Mode = "fail";
            Assert.Equal(
                "started",
                await h.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
            await h.Orch.WaitForCompactionIdleAsync();
            Assert.Equal("failed", h.Sink.Compactions[^1].State.LastOutcome);

            llm.Mode = "hang";
            Assert.Equal(
                "started",
                await h.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
            await WaitUntilAsync(() => llm.CompactCalls.Count >= 3);
            await WaitUntilAsync(
                () => h.Store!.ListSessions("poe2").Count == 1,
                "seeded turns were not persisted before reset");
            string oldSessionId = Assert.Single(h.Store!.ListSessions("poe2")).Id;

            await h.Orch.ResetSessionAsync();
            await h.Orch.WaitForCompactionIdleAsync();
            Assert.Equal("cancelled", h.Sink.Compactions[^1].State.LastOutcome);

            ChatSessionRecord oldRecord = Assert.IsType<ChatSessionRecord>(
                h.Store.LoadSession("poe2", oldSessionId));
            Assert.True(oldRecord.Meta.Closed);
            Assert.Equal(2, oldRecord.TurnCount);
            Assert.Empty(oldRecord.Compactions);
        }
    }

    [Fact]
    public async Task ResetSessionAsync_flushes_closes_old_session_and_rotates()
    {
        using var temp = new TempDirectory();
        string profile = "poe2";
        var h = new SessionHarness(temp);
        await using (h)
        {
            h.Orch.MarkReady();
            await RunTypedTurnAsync(h, "first question");

            await h.Orch.ResetSessionAsync();

            Assert.Single(h.Sink.SessionResets);
            ChatSessionSummary oldSummary = Assert.Single(h.Store!.ListSessions(profile));
            Assert.Equal(1, oldSummary.TurnCount);
            Assert.False(oldSummary.IsActive);
            string oldId = oldSummary.Id;
            ChatSessionRecord oldRecord = Assert.IsType<ChatSessionRecord>(
                h.Store.LoadSession(profile, oldId));
            Assert.True(oldRecord.Meta.Closed);
            Assert.Equal(1, oldRecord.TurnCount);

            await RunTypedTurnAsync(h, "second question");
            await h.Orch.CloseAsync();

            IReadOnlyList<ChatSessionSummary> summaries = h.Store.ListSessions(profile);
            Assert.Equal(2, summaries.Count);
            Assert.DoesNotContain(summaries, s => s.Id == oldId && s.IsActive);
            ChatSessionSummary newSummary = Assert.Single(summaries, s => s.Id != oldId);
            Assert.True(newSummary.IsActive);
            ChatSessionRecord newRecord = Assert.IsType<ChatSessionRecord>(
                h.Store.LoadSession(profile, newSummary.Id));
            Assert.False(newRecord.Meta.Closed);
            ChatSessionTurnRecord newTurn = Assert.Single(newRecord.Turns);
            Assert.Equal("second question", newTurn.Question);
            Assert.True(
                h.Store.LoadSession(profile, oldId)!.Meta.Closed);
            Assert.Equal(1, h.Store.LoadSession(profile, oldId)!.TurnCount);
        }
    }

    [Fact]
    public async Task Reset_with_zero_turns_rotates_without_creating_file()
    {
        using var temp = new TempDirectory();
        string profile = "poe2";
        var h = new SessionHarness(temp);
        await using (h)
        {
            await h.Orch.StartAsync(CancellationToken.None);
            Assert.Empty(h.Sink.Restores);

            await h.Orch.ResetSessionAsync();

            Assert.Empty(h.Store!.ListSessions(profile));
            string profileDir = ChatSessionPath.ProfileDirectory(h.FileStore!.SessionsRoot, profile);
            Assert.False(Directory.Exists(profileDir));
            Assert.Single(h.Sink.SessionResets);

            h.Orch.MarkReady();
            await RunTypedTurnAsync(h, "after reset");
            await h.Orch.CloseAsync();

            ChatSessionSummary summary = Assert.Single(h.Store.ListSessions(profile));
            Assert.Equal(1, summary.TurnCount);
            Assert.Equal("after reset", summary.Title);
        }
    }

    [Fact]
    public async Task SwitchProfileToAsync_restores_target_session_after_profile_changed()
    {
        using var temp = new TempDirectory();
        var clock = new FixedClock();
        var store = new FileChatSessionStore(temp.Combine(".backseat-sessions"), clock);
        string poeId = "20261218-090000-aaaaaaaa";
        string generalId = "20261218-100000-bbbbbbbb";
        Assert.True(store.AppendTurn("poe2", poeId, SeedTurn("turn-poe-1", "Poe question", "Poe answer")));
        Assert.True(store.AppendTurn("general", generalId, SeedTurn("turn-gen-1", "General one", "Answer one")));
        Assert.True(store.AppendTurn("general", generalId, SeedTurn("turn-gen-2", "General two", "Answer two")));

        var h = new SessionHarness(temp, store: store, clock: clock);
        await using (h)
        {
            await h.Orch.StartAsync(CancellationToken.None);
            Assert.Equal(poeId, Assert.Single(h.Sink.Restores).SessionId);

            int orderStart = h.Sink.EventOrder.Count;
            GameProfile result = await h.Orch.SwitchProfileToAsync("general");

            Assert.Equal("general", result.Key);
            Assert.Equal("general", h.Cfg.ActiveProfileKey);
            Assert.Equal(0, h.Orch.TurnCount);
            string[] events = h.Sink.EventOrder.Skip(orderStart).ToArray();
            Assert.Equal(["profile_changed:general", "session_restored:" + generalId], events);
            (string restoredId, string title, _, IReadOnlyList<TurnRecord> turns, _) = h.Sink.Restores[^1];
            Assert.Equal(generalId, restoredId);
            Assert.Equal("General one", title);
            Assert.Equal(2, turns.Count);
            Assert.Equal("turn-gen-1", turns[0].TurnId);
            Assert.Equal("turn-gen-2", turns[1].TurnId);
            Assert.False(store.LoadSession("poe2", poeId)!.Meta.Closed);
            Assert.False(store.LoadSession("general", generalId)!.Meta.Closed);
        }
    }

    [Fact]
    public async Task SwitchProfileToAsync_flushes_pending_session_write_before_restoring_sessions()
    {
        await AssertPendingSessionWriteFlushedAsync(queueReturnSwitchWhileAwayPending: false);
    }

    [Fact]
    public async Task SwitchProfileToAsync_queued_switch_waits_for_pending_session_write_before_restoring_sessions()
    {
        await AssertPendingSessionWriteFlushedAsync(queueReturnSwitchWhileAwayPending: true);
    }

    private static async Task AssertPendingSessionWriteFlushedAsync(
        bool queueReturnSwitchWhileAwayPending)
    {
        using var temp = new TempDirectory();
        var clock = new FixedClock();
        var fileStore = new FileChatSessionStore(temp.Combine(".backseat-sessions"), clock);
        var store = new BlockingFileSessionStore(fileStore);
        var h = new SessionHarness(temp, store: store, clock: clock);
        await using (h)
        {
            await h.Orch.StartAsync(CancellationToken.None);
            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("first question", false));
            await h.Orch.WaitForTurnIdleAsync();
            await store.AppendStarted.Task.WaitAsync(SlowCiTimeout);

            // The first switch runs synchronously up to the blocked flush; a
            // queued return switch waits behind its dispatch lease.
            Task<GameProfile> away = h.Orch.SwitchProfileToAsync("general");
            Task<GameProfile>? back = null;
            try
            {
                Assert.False(away.IsCompleted);
                if (queueReturnSwitchWhileAwayPending)
                {
                    back = h.Orch.SwitchProfileToAsync("poe2");
                    Assert.False(back.IsCompleted);
                }
            }
            finally
            {
                store.Release();
            }

            if (back is not null)
            {
                await Task.WhenAll(away, back).WaitAsync(SlowCiTimeout);
                Assert.Equal("general", (await away).Key);
                Assert.Equal("poe2", (await back).Key);
            }
            else
            {
                Assert.Equal("general", (await away.WaitAsync(SlowCiTimeout)).Key);
                Assert.Equal(
                    "poe2",
                    (await h.Orch.SwitchProfileToAsync("poe2").WaitAsync(SlowCiTimeout)).Key);
            }

            h.Orch.MarkReady();
            await RunTypedTurnAsync(h, "second question");
            await h.Orch.CloseAsync();

            ChatSessionSummary summary = Assert.Single(fileStore.ListSessions("poe2"));
            ChatSessionRecord record = Assert.IsType<ChatSessionRecord>(
                fileStore.LoadSession("poe2", summary.Id));
            Assert.Equal(2, record.TurnCount);
            Assert.Equal(
                ["first question", "second question"],
                record.Turns.Select(turn => turn.Question));
            Assert.Contains(
                h.Sink.Restores,
                restore => string.Equals(restore.SessionId, summary.Id, StringComparison.Ordinal)
                    && restore.Turns.Count == 1
                    && string.Equals(restore.Turns[0].Question, "first question", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Profile_cycle_action_restores_target_session_after_profile_changed()
    {
        using var temp = new TempDirectory();
        var clock = new FixedClock();
        var store = new FileChatSessionStore(temp.Combine(".backseat-sessions"), clock);
        string generalId = "20261218-100000-bbbbbbbb";
        Assert.True(store.AppendTurn("general", generalId, SeedTurn("turn-gen-1", "General one", "Answer one")));
        Assert.True(store.AppendTurn("general", generalId, SeedTurn("turn-gen-2", "General two", "Answer two")));

        var h = new SessionHarness(temp, store: store, clock: clock);
        await using (h)
        {
            await h.Orch.StartAsync(CancellationToken.None);
            Assert.Empty(h.Sink.Restores);
            int orderStart = h.Sink.EventOrder.Count;

            await h.Orch.HandleActionAsync(new ActionEvent(HotkeyActionKind.SwitchProfile, 1.0));

            Assert.Equal("general", h.Cfg.ActiveProfileKey);
            Assert.Equal(0, h.Orch.TurnCount);
            string[] events = h.Sink.EventOrder.Skip(orderStart).ToArray();
            Assert.Equal(["profile_changed:general", "session_restored:" + generalId], events);
            (string restoredId, _, _, IReadOnlyList<TurnRecord> turns, _) = Assert.Single(h.Sink.Restores);
            Assert.Equal(generalId, restoredId);
            Assert.Equal(2, turns.Count);
            Assert.False(store.LoadSession("general", generalId)!.Meta.Closed);
        }
    }

    [Fact]
    public async Task ReloadProfilePrompt_keeps_session_and_appends_context_reload_divider()
    {
        using var temp = new TempDirectory();
        string profile = "poe2";
        var h = new SessionHarness(temp);
        await using (h)
        {
            h.Orch.MarkReady();
            await RunTypedTurnAsync(h, "first question");
            await WaitUntilAsync(
                () => h.Store!.ListSessions(profile).Count == 1,
                "first turn session was not persisted");
            string sessionId = Assert.Single(h.Store!.ListSessions(profile)).Id;
            int orderStart = h.Sink.EventOrder.Count;

            await h.Orch.ReloadProfilePromptAsync(profile, "updated prompt");
            await WaitUntilAsync(
                () => h.Store!.LoadSession(profile, sessionId)?.Compactions.Count == 1,
                "context reload divider was not persisted");

            Assert.Empty(h.Sink.SessionResets);
            Assert.Equal(0, h.Orch.TurnCount);
            (string reason, string? label, int? turnCount, int? maxTurns) =
                Assert.Single(h.Sink.ContextReloads);
            Assert.Equal(CompactionMarker.BuildGuideUpdatedReason, reason);
            Assert.Equal(CompactionMarker.DefaultContextReloadLabel, label);
            Assert.Equal(0, turnCount);
            Assert.Equal(h.Cfg.Llm.MaxTurns, maxTurns);
            Assert.Equal(
                ["context_reloaded:" + CompactionMarker.BuildGuideUpdatedReason],
                h.Sink.EventOrder.Skip(orderStart).ToArray());

            ChatSessionSummary active = Assert.Single(h.Store.ListSessions(profile));
            Assert.Equal(sessionId, active.Id);
            Assert.True(active.IsActive);
            Assert.Equal(1, active.TurnCount);
            ChatSessionRecord record = Assert.IsType<ChatSessionRecord>(
                h.Store.LoadSession(profile, sessionId));
            Assert.False(record.Meta.Closed);
            Assert.Equal(1, record.TurnCount);
            ChatSessionCompactionRecord divider = Assert.Single(record.Compactions);
            Assert.Equal(CompactionMarker.ContextReloadKind, divider.Kind);
            Assert.Equal(CompactionMarker.DefaultContextReloadLabel, divider.Label);
            Assert.Equal(CompactionMarker.DefaultContextReloadLabel, divider.Summary);
            Assert.Equal(0, divider.TurnsCompacted);
            Assert.StartsWith("cmp-", divider.Id, StringComparison.Ordinal);

            string raw = File.ReadAllText(
                ChatSessionPath.SessionFilePath(h.FileStore!.SessionsRoot, profile, sessionId),
                Encoding.UTF8);
            Assert.Contains("\"divider_kind\":\"context_reload\"", raw);
            Assert.Contains("\"label\":\"Build guide updated \u00b7 fresh model context\"", raw);

            await RunTypedTurnAsync(h, "second question");
            Assert.Equal(1, h.Orch.TurnCount);
            Assert.Equal(1, h.Sink.TurnDone[^1].TurnCount);
            await h.Orch.CloseAsync();

            Assert.Single(h.Store.ListSessions(profile));
            record = Assert.IsType<ChatSessionRecord>(h.Store.LoadSession(profile, sessionId));
            Assert.Equal(2, record.TurnCount);
            Assert.Equal(
                ["first question", "second question"],
                record.Turns.Select(turn => turn.Question));
            Assert.Equal(
                [typeof(ChatSessionTurnEntry), typeof(ChatSessionCompactionEntry), typeof(ChatSessionTurnEntry)],
                record.Entries.Select(entry => entry.GetType()));

            Assert.True(h.Store.CloseSession(profile, sessionId));
            ChatSessionRecord closed = Assert.IsType<ChatSessionRecord>(
                h.Store.LoadSession(profile, sessionId));
            Assert.True(closed.Meta.Closed);
            ChatSessionCompactionRecord closedDivider = Assert.Single(closed.Compactions);
            Assert.Equal(CompactionMarker.ContextReloadKind, closedDivider.Kind);
            Assert.Equal(CompactionMarker.DefaultContextReloadLabel, closedDivider.Label);
        }
    }

    [Fact]
    public async Task ReloadProfilePrompt_divider_and_turns_survive_restart()
    {
        using var temp = new TempDirectory();
        string profile = "poe2";
        var clock = new FixedClock();
        var store = new FileChatSessionStore(temp.Combine(".backseat-sessions"), clock);
        string firstTurnId;
        string sessionId;
        var first = new SessionHarness(temp, store: store, clock: clock);
        await using (first)
        {
            first.Orch.MarkReady();
            await RunTypedTurnAsync(first, "before guide update");
            firstTurnId = Assert.Single(first.Sink.Transcripts).TurnId;
            await WaitUntilAsync(
                () => first.Store!.ListSessions(profile).Count == 1,
                "first turn session was not persisted");
            sessionId = Assert.Single(first.Store!.ListSessions(profile)).Id;

            await first.Orch.ReloadProfilePromptAsync(profile, "updated prompt");
            await RunTypedTurnAsync(first, "after guide update");
            await first.Orch.CloseAsync();
        }

        var h = new SessionHarness(temp, store: store, clock: clock);
        await using (h)
        {
            await h.Orch.StartAsync(CancellationToken.None);

            (string restoredId, _, _, IReadOnlyList<TurnRecord> turns, IReadOnlyList<CompactionMarker> markers) =
                Assert.Single(h.Sink.Restores);
            Assert.Equal(sessionId, restoredId);
            Assert.Equal(
                ["before guide update", "after guide update"],
                turns.Select(turn => turn.Question));
            CompactionMarker marker = Assert.Single(markers);
            Assert.Equal(firstTurnId, marker.AfterTurnId);
            Assert.Equal(CompactionMarker.ContextReloadKind, marker.Kind);
            Assert.True(marker.IsContextReload);
            Assert.Equal(CompactionMarker.ContextReloadKind, marker.Reason);
            Assert.Equal(CompactionMarker.DefaultContextReloadLabel, marker.Label);
            Assert.Equal(0, h.Orch.TurnCount);
        }
    }

    [Fact]
    public async Task ReloadProfilePrompt_with_event_bus_preserves_visible_turns_and_resets_context_usage()
    {
        using var temp = new TempDirectory();
        string profile = "poe2";
        var cfg = new AppConfig();
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(cfg));
        var h = new SessionHarness(temp, cfg: cfg, eventSink: bus);
        await using (h)
        {
            h.Orch.MarkReady();
            await RunTypedTurnAsync(h, "first question");
            bus.EmitContextUsage(new ContextUsageInfo
            {
                InputTokens = 500,
                TotalTokens = 500,
                Model = cfg.Llm.Model,
            });
            UiSnapshot before = bus.GetSnapshot();
            string turnId = Assert.Single(before.Turns).TurnId;

            await h.Orch.ReloadProfilePromptAsync(profile, "updated prompt");

            UiSnapshot after = bus.GetSnapshot();
            TurnRecord kept = Assert.Single(after.Turns);
            Assert.Equal(turnId, kept.TurnId);
            Assert.Equal("first question", kept.Question);
            Assert.Equal(0, after.TurnCount);
            Assert.Equal(cfg.Llm.MaxTurns, after.MaxTurns);
            Assert.Null(after.ContextUsage);
            CompactionMarker marker = Assert.Single(after.CompactionMarkers);
            Assert.Equal(turnId, marker.AfterTurnId);
            Assert.Equal(CompactionMarker.ContextReloadKind, marker.Kind);
            Assert.Equal(CompactionMarker.DefaultContextReloadLabel, marker.Label);
            Assert.Equal(CompactionMarker.BuildGuideUpdatedReason, marker.Reason);
        }
    }

    [Fact]
    public async Task ReloadProfilePrompt_with_zero_turns_resets_silently_without_divider()
    {
        using var temp = new TempDirectory();
        string profile = "poe2";
        var h = new SessionHarness(temp);
        await using (h)
        {
            await h.Orch.StartAsync(CancellationToken.None);

            await h.Orch.ReloadProfilePromptAsync(profile, "updated prompt");

            Assert.Empty(h.Sink.ContextReloads);
            Assert.Single(h.Sink.SessionResets);
            Assert.Empty(h.Store!.ListSessions(profile));
            string profileDir = ChatSessionPath.ProfileDirectory(h.FileStore!.SessionsRoot, profile);
            Assert.False(Directory.Exists(profileDir));
        }
    }

    [Fact]
    public async Task Legacy_session_file_without_divider_fields_loads_and_restores_compaction_marker()
    {
        using var temp = new TempDirectory();
        string profile = "poe2";
        var clock = new FixedClock();
        string root = temp.Combine(".backseat-sessions");
        string sessionId = "20261218-094512-a1b2c3d4";
        string createdAt = Timestamp(BaseTime);
        string metaLine = "{\"kind\":\"meta\",\"version\":1,\"id\":\"" + sessionId
            + "\",\"profile\":\"poe2\",\"created_at\":\"" + createdAt
            + "\",\"updated_at\":\"" + createdAt
            + "\",\"title\":\"Legacy question\",\"model\":\"gemini-4-neon-low\",\"closed\":false}";
        string turnLine = "{\"kind\":\"turn\",\"turn_id\":\"turn-1\",\"question\":\"Legacy question\","
            + "\"answer\":\"Legacy answer\",\"mode\":\"vision\",\"status\":\"done\","
            + "\"model\":\"gemini-4-neon-low\",\"created_at\":\"" + createdAt + "\"}";
        string legacyCompactionLine = "{\"kind\":\"compaction\",\"id\":\"cmp-legacy\","
            + "\"summary\":\"Legacy summary\",\"created_at\":\"" + createdAt + "\","
            + "\"turns_compacted\":1}";
        string path = ChatSessionPath.SessionFilePath(root, profile, sessionId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(
            path,
            metaLine + "\n" + turnLine + "\n" + legacyCompactionLine + "\n",
            new UTF8Encoding(false));
        var store = new FileChatSessionStore(root, clock);

        ChatSessionRecord? record = store.LoadSession(profile, sessionId);

        Assert.NotNull(record);
        Assert.Equal(1, record!.TurnCount);
        ChatSessionCompactionRecord compaction = Assert.Single(record.Compactions);
        Assert.Equal("cmp-legacy", compaction.Id);
        Assert.Equal(CompactionMarker.CompactionKind, compaction.Kind);
        Assert.Equal("", compaction.Label);

        var h = new SessionHarness(temp, store: store, clock: clock);
        await using (h)
        {
            await h.Orch.StartAsync(CancellationToken.None);

            (_, _, _, IReadOnlyList<TurnRecord> turns, IReadOnlyList<CompactionMarker> markers) =
                Assert.Single(h.Sink.Restores);
            Assert.Single(turns);
            CompactionMarker marker = Assert.Single(markers);
            Assert.Equal("turn-1", marker.AfterTurnId);
            Assert.Equal(CompactionMarker.CompactionKind, marker.Kind);
            Assert.Equal("compaction", marker.Reason);
            Assert.Equal("", marker.Label);
        }
    }

    [Fact]
    public async Task ReloadProfilePrompt_failed_reset_does_not_archive_or_rotate()
    {
        using var temp = new TempDirectory();
        string profile = "poe2";
        var llm = new FakeLlm { ResetError = new InvalidOperationException("agy reset failed") };
        var h = new SessionHarness(temp, llm: llm);
        await using (h)
        {
            h.Orch.MarkReady();
            await RunTypedTurnAsync(h, "first question");

            await h.Orch.ReloadProfilePromptAsync(profile, "updated prompt");

            Assert.Empty(h.Sink.SessionResets);
            Assert.Empty(h.Sink.ContextReloads);
            await h.Orch.CloseAsync();

            ChatSessionSummary summary = Assert.Single(h.Store!.ListSessions(profile));
            Assert.True(summary.IsActive);
            ChatSessionRecord record = Assert.IsType<ChatSessionRecord>(
                h.Store.LoadSession(profile, summary.Id));
            Assert.False(record.Meta.Closed);
            Assert.Equal(1, record.TurnCount);
            Assert.Empty(record.Compactions);
        }
    }

    [Fact]
    public async Task CloseAsync_flushes_pending_writes_and_leaves_active_session_unclosed()
    {
        using var temp = new TempDirectory();
        string profile = "poe2";
        var h = new SessionHarness(temp);
        await using (h)
        {
            h.Orch.MarkReady();
            await RunTypedTurnAsync(h, "pending write question");

            await h.Orch.CloseAsync();

            ChatSessionSummary summary = Assert.Single(h.Store!.ListSessions(profile));
            Assert.True(summary.IsActive);
            Assert.Equal(1, summary.TurnCount);
            ChatSessionRecord record = Assert.IsType<ChatSessionRecord>(
                h.Store.LoadSession(profile, summary.Id));
            Assert.False(record.Meta.Closed);
            Assert.Equal("pending write question", Assert.Single(record.Turns).Question);
        }
    }

    [Fact]
    public async Task CloseAsync_bounds_flush_wait_and_logs_timeout_warning()
    {
        using var temp = new TempDirectory();
        var logger = new RecordingLogger();
        var store = new BlockingAppendStore();
        var h = new SessionHarness(temp, store: store, logger: logger);
        await using (h)
        {
            await h.Orch.StartAsync(CancellationToken.None);
            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("slow write", false));
            await h.Orch.WaitForTurnIdleAsync();
            await store.AppendStarted.Task.WaitAsync(SlowCiTimeout);

            var stopwatch = Stopwatch.StartNew();
            await h.Orch.CloseAsync().WaitAsync(SlowCiTimeout);
            stopwatch.Stop();

            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(8));
            Assert.Contains(
                logger.Entries,
                e => e.Level == LogLevel.Warning
                    && e.Message.Contains("did not flush within", StringComparison.Ordinal));

            store.Release();
            await store.AppendCompleted.Task.WaitAsync(SlowCiTimeout);
        }
    }
}
