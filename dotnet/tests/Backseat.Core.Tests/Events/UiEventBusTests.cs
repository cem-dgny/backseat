using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Core.Tests.Events;

public sealed class UiEventBusTests
{
    private static AttachmentSummary ImageAttachment() => new()
    {
        Kind = "image",
        Label = "Screenshot 1",
        Detail = "1600x900",
    };

    private static MemoryView Memory(int rev = 1) => new()
    {
        Profile = "poe2",
        SchemaKey = "poe2",
        Rev = rev,
        Sections = ["gear"],
    };

    private static MemoryChangeInfo Change(
        int rev,
        MemoryOrigin origin = MemoryOrigin.Agent,
        int? undoes = null,
        string label = "Updated Weapon -> Blight Spire") => new()
    {
        Kind = ChangeKind.Gear,
        Label = label,
        Rev = rev,
        Origin = origin,
        Undoes = undoes,
    };

    private static MemoryChangeInfo SoulChange(
        int rev,
        MemoryOrigin origin = MemoryOrigin.Agent,
        int? undoes = null,
        string label = "Tone -> Dry & tactical") => new()
    {
        Kind = ChangeKind.Soul,
        Label = label,
        Rev = rev,
        Origin = origin,
        Undoes = undoes,
    };

    private static HandoffInfo Handoff(string profile = "poe2") => new()
    {
        Profile = profile,
        CreatedAt = "2026-12-16T10:00:00Z",
        TurnsSummarized = 4,
        Reason = CompactionReason.Manual,
        CurrentGoal = ["Reach level 45"],
    };

    [Fact]
    public void Initial_snapshot_is_hydrated_and_isolated()
    {
        var turns = new List<TurnRecord>
        {
            new()
            {
                TurnId = "t1",
                Question = "What is this?",
                Mode = PttMode.Vision,
                Status = "done",
            },
        };
        var hotkeys = new HotkeysConfigView { PttVision = "F8" };
        var initial = new UiSnapshot
        {
            State = UiState.Ready,
            Mode = PttMode.Vision,
            Detail = "Warm",
            TurnCount = 2,
            Turns = turns,
            Hotkeys = hotkeys,
        };
        var bus = new UiEventBus(initial);

        hotkeys.PttVision = "mutated outside";
        turns.Clear();

        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Equal(UiState.Ready, snapshot.State);
        Assert.Equal(PttMode.Vision, snapshot.Mode);
        Assert.Equal("Warm", snapshot.Detail);
        Assert.Equal(2, snapshot.TurnCount);
        Assert.Equal("What is this?", snapshot.Turns[0].Question);
        Assert.Equal("F8", snapshot.Hotkeys.PttVision);

        snapshot.Hotkeys.PttVision = "mutated copy";
        ((List<TurnRecord>)snapshot.Turns).Clear();
        UiSnapshot fresh = bus.GetSnapshot();
        Assert.Equal("Warm", fresh.Detail);
        Assert.Equal("F8", fresh.Hotkeys.PttVision);
        Assert.Single(fresh.Turns);
    }

    [Fact]
    public void Emit_state_transitions_and_mic_level_reset()
    {
        var bus = new UiEventBus();
        bus.EmitState(UiState.Listening, PttMode.Vision, "Hold vision", 12.5);
        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Equal(UiState.Listening, snapshot.State);
        Assert.Equal(PttMode.Vision, snapshot.Mode);
        Assert.Equal("Hold vision", snapshot.Detail);
        Assert.Equal(12.5, snapshot.StartedAt);

        bus.EmitMicLevel(0.42, 1.7);
        snapshot = bus.GetSnapshot();
        Assert.Equal(0.42, snapshot.MicLevel);
        Assert.Equal(1.7, snapshot.RecordingElapsedS);

        bus.EmitState(UiState.Thinking, PttMode.Vision, "Transcribing");
        snapshot = bus.GetSnapshot();
        Assert.Equal(UiState.Thinking, snapshot.State);
        Assert.Equal(0.0, snapshot.MicLevel);
        Assert.Equal(0.0, snapshot.RecordingElapsedS);
    }

    [Fact]
    public void Emit_mic_level_clamps_values()
    {
        var bus = new UiEventBus();
        bus.EmitMicLevel(2.5, -3.0);
        Assert.Equal(1.0, bus.GetSnapshot().MicLevel);
        Assert.Equal(0.0, bus.GetSnapshot().RecordingElapsedS);

        bus.EmitMicLevel(-0.5, 0.0);
        Assert.Equal(0.0, bus.GetSnapshot().MicLevel);
    }

    [Fact]
    public void Transcript_tool_steps_tokens_and_turn_done()
    {
        var bus = new UiEventBus();
        AttachmentSummary[] attachments = [ImageAttachment()];
        bus.EmitTranscript("t1", "What is this item?", PttMode.Vision, attachments);
        UiSnapshot snapshot = bus.GetSnapshot();
        TurnRecord turn = Assert.Single(snapshot.Turns);
        Assert.Equal("t1", turn.TurnId);
        Assert.Equal("What is this item?", turn.Question);
        Assert.Equal(PttMode.Vision, turn.Mode);
        Assert.Single(turn.Attachments);
        Assert.Equal("thinking", turn.Status);

        bus.EmitToolStep("t1", "Searching web", false);
        bus.EmitToolStep("t1", "Searching web", true);
        bus.EmitToolStep("t1", "Reading wiki", false);
        IReadOnlyList<ToolStep> steps = bus.GetSnapshot().Turns[0].ToolSteps;
        Assert.Equal(
            [("Searching web", true), ("Reading wiki", false)],
            steps.Select(step => (step.Label, step.Done)).ToList());

        bus.EmitToken("t1", "It is ");
        bus.EmitToken("t1", "a wand.");
        turn = bus.GetSnapshot().Turns[0];
        Assert.Equal("It is a wand.", turn.Answer);
        Assert.Equal("speaking", turn.Status);

        bus.EmitTurnDone(
            "t1",
            "It is a wand.",
            new TurnTimings { SttMs = 120, TtftMs = 240, TtsMs = 300, TotalMs = 660 },
            "gemini-4-neon-low",
            1,
            20);
        snapshot = bus.GetSnapshot();
        turn = Assert.Single(snapshot.Turns);
        Assert.Equal("It is a wand.", turn.Answer);
        Assert.Equal(120, turn.SttMs);
        Assert.Equal(240, turn.TtftMs);
        Assert.Equal(300, turn.TtsMs);
        Assert.Equal(660, turn.TotalMs);
        Assert.Equal("gemini-4-neon-low", turn.Model);
        Assert.Equal("done", turn.Status);
        Assert.Equal(1, snapshot.TurnCount);
        Assert.Equal(20, snapshot.MaxTurns);
    }

    [Fact]
    public void Transcript_updates_existing_turn_and_caps_history()
    {
        var bus = new UiEventBus(maxTurnsHistory: 2);
        foreach (string turnId in new[] { "t1", "t2", "t3" })
        {
            bus.EmitTranscript(turnId, $"question {turnId}", PttMode.Voice, []);
        }

        Assert.Equal(["t2", "t3"], bus.GetSnapshot().Turns.Select(turn => turn.TurnId).ToList());

        bus.EmitError(new UiErrorInfo { Code = "E", Title = "Error", Message = "Boom" });
        bus.EmitTranscript("t3", "updated question", PttMode.Clipboard, []);
        UiSnapshot snapshot = bus.GetSnapshot();
        TurnRecord updated = snapshot.Turns[^1];
        Assert.Equal("updated question", updated.Question);
        Assert.Equal(PttMode.Clipboard, updated.Mode);
        Assert.Equal("error", updated.Status);
        Assert.Equal("Boom", updated.ErrorMessage);
        Assert.Equal(UiState.Error, snapshot.State);
    }

    [Fact]
    public void Emit_staging_client_log_gear_and_engine()
    {
        var bus = new UiEventBus();
        var staging = new StagingState
        {
            Images =
            [
                new StagedItemInfo
                {
                    Id = "img-1",
                    Kind = "image",
                    Label = "Screenshot 1",
                    Detail = "1600x900",
                    TtlRemainingS = 80.0,
                },
            ],
            Clips = [],
            TtlSeconds = 90.0,
        };
        bus.EmitStaging(staging);
        Assert.Equal("img-1", bus.GetSnapshot().Staging.Images[0].Id);
        Assert.Equal(90.0, bus.GetSnapshot().Staging.TtlSeconds);

        var clientLog = new ClientLogState
        {
            Zone = "Clearfell",
            AreaLevel = 2,
            Character = "Exile",
            CharacterClass = "Ranger",
            Level = 5,
            Deaths = 1,
            Connected = true,
            Path = @"C:\logs\Client.txt",
        };
        bus.EmitClientLog(clientLog);
        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Equal("Clearfell", snapshot.ClientLog.Zone);
        Assert.Equal(1, snapshot.ClientLog.Deaths);
        Assert.True(snapshot.ClientLog.Connected);

        GearSlotInfo[] slots =
        [
            new GearSlotInfo
            {
                Slot = "Weapon",
                Occupied = true,
                Name = "Blight Spire",
                ItemClass = "Wands",
                Rarity = "Rare",
                RawText = "Item Class: Wands",
                SummaryLines = ["+10% increased Spell Damage"],
            },
        ];
        bus.EmitGearUpdated(slots, savedSlot: "Weapon");
        Assert.Equal("Blight Spire", bus.GetSnapshot().GearSlots[0].Name);

        bus.EmitEngine(new EngineStatus
        {
            SttReady = true,
            TtsReady = true,
            LlmReady = true,
            SttModel = "large-v3-turbo",
            TtsVoice = "af_heart",
            LlmModel = "gemini-4-neon-low",
            Device = "cuda",
        });
        Assert.True(bus.GetSnapshot().Engine.SttReady);
        Assert.Equal("gemini-4-neon-low", bus.GetSnapshot().Engine.LlmModel);
    }

    [Fact]
    public void PatchEngine_updates_only_requested_fields_and_preserves_everything_else()
    {
        var bus = new UiEventBus();
        var initial = new EngineStatus
        {
            SttReady = true,
            TtsReady = false,
            LlmReady = true,
            ClientLogReady = true,
            SttModel = "large-v3-turbo",
            TtsVoice = "alba",
            TtsEngine = TtsEngineCatalog.PocketTts,
            TtsDevice = "cpu",
            TtsWarmupError = "warmup failed",
            LlmModel = "sonnet",
            LlmEffort = "high",
            LlmProvider = "claude",
            Device = "cuda",
        };
        bus.EmitEngine(initial);

        bus.PatchEngine(engine => engine with { TtsReady = true });
        Assert.Equal(
            initial with { TtsReady = true },
            bus.GetSnapshot().Engine);

        bus.PatchEngine(engine => engine with { TtsWarmupError = "" });
        Assert.Equal(
            initial with { TtsReady = true, TtsWarmupError = "" },
            bus.GetSnapshot().Engine);

        bus.PatchEngine(engine => engine with { LlmModel = "gemini-4-neon-low", LlmProvider = "agy" });
        Assert.Equal(
            initial with
            {
                TtsReady = true,
                TtsWarmupError = "",
                LlmModel = "gemini-4-neon-low",
                LlmProvider = "agy",
            },
            bus.GetSnapshot().Engine);
    }

    [Fact]
    public void Emit_profile_changed_updates_active_and_clears_turns()
    {
        var bus = new UiEventBus();
        bus.EmitTranscript("t1", "hello", PttMode.Voice, []);
        bus.EmitCompaction(
            new CompactionState { Status = "idle", LastOutcome = "done" },
            marker: new CompactionMarker { AfterTurnId = "t1", At = 1.0, Reason = "manual" });
        ProfileSummary[] profiles =
        [
            new ProfileSummary { Key = "poe2", DisplayName = "Path of Exile 2" },
            new ProfileSummary { Key = "general", DisplayName = "General Gaming" },
        ];
        bus.EmitProfileChanged("general", profiles, 0, 12);
        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Equal("general", snapshot.ActiveProfile);
        Assert.Equal(["poe2", "general"], snapshot.Profiles.Select(profile => profile.Key).ToList());
        Assert.Empty(snapshot.Turns);
        Assert.Empty(snapshot.CompactionMarkers);
        Assert.Equal(0, snapshot.TurnCount);
        Assert.Equal(12, snapshot.MaxTurns);
    }

    [Fact]
    public void Emit_error_sets_error_state_and_clears_on_ready()
    {
        var bus = new UiEventBus();
        bus.EmitTranscript("t1", "question", PttMode.Voice, []);
        var error = new UiErrorInfo
        {
            Code = "STT_FAILED",
            Title = "Speech recognition failed",
            Message = "The microphone returned no audio.",
            Hint = "Check the input device.",
            Recoverable = true,
        };
        bus.EmitError(error);
        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Equal(UiState.Error, snapshot.State);
        Assert.NotNull(snapshot.Error);
        Assert.Equal("STT_FAILED", snapshot.Error.Code);
        Assert.Equal("error", snapshot.Turns[0].Status);
        Assert.Equal("The microphone returned no audio.", snapshot.Turns[0].ErrorMessage);

        bus.EmitState(UiState.Ready);
        snapshot = bus.GetSnapshot();
        Assert.Equal(UiState.Ready, snapshot.State);
        Assert.Null(snapshot.Error);
    }

    [Fact]
    public void Session_reset_clears_turns_staging_and_error()
    {
        var bus = new UiEventBus();
        bus.EmitTranscript("t1", "question", PttMode.Voice, []);
        bus.EmitStaging(new StagingState
        {
            Images = [new StagedItemInfo { Id = "img-1", Kind = "image", Label = "Screenshot 1" }],
            Clips = [],
            TtlSeconds = 75.0,
        });
        bus.EmitError(new UiErrorInfo { Code = "E", Title = "Error", Message = "Boom" });
        Assert.Equal(UiState.Error, bus.GetSnapshot().State);

        bus.EmitSessionReset(0, 25);
        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Empty(snapshot.Turns);
        Assert.Equal(0, snapshot.TurnCount);
        Assert.Equal(25, snapshot.MaxTurns);
        Assert.Empty(snapshot.Staging.Images);
        Assert.Empty(snapshot.Staging.Clips);
        Assert.Equal(75.0, snapshot.Staging.TtlSeconds);
        Assert.Null(snapshot.Error);
        Assert.Equal(UiState.Ready, snapshot.State);
    }

    [Fact]
    public void Session_reset_clears_failed_and_cancelled_compaction_state_and_keeps_auto_turns()
    {
        var bus = new UiEventBus();
        bus.SetCompactionAutoAtTurns(12);
        bus.EmitCompaction(
            new CompactionState
            {
                Status = "failed",
                Reason = CompactionReason.Manual,
                StartedAt = 10.0,
                LastCompletedAt = 9.0,
                LastOutcome = "failed",
                LastError = "invalid summary format",
                AutoAtTurns = 12,
            },
            marker: new CompactionMarker { AfterTurnId = "t1", At = 11.0, Reason = "manual" });

        bus.EmitSessionReset(0, 20);
        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Equal("idle", snapshot.Compaction.Status);
        Assert.Null(snapshot.Compaction.Reason);
        Assert.Null(snapshot.Compaction.StartedAt);
        Assert.Null(snapshot.Compaction.LastCompletedAt);
        Assert.Null(snapshot.Compaction.LastOutcome);
        Assert.Null(snapshot.Compaction.LastError);
        Assert.Equal(12, snapshot.Compaction.AutoAtTurns);
        Assert.Empty(snapshot.CompactionMarkers);

        bus.EmitCompaction(new CompactionState
        {
            Status = "idle",
            Reason = CompactionReason.TurnLimit,
            LastOutcome = "cancelled",
            AutoAtTurns = 12,
        });
        bus.EmitSessionReset(0, 20);
        CompactionState cancelled = bus.GetSnapshot().Compaction;
        Assert.Equal("idle", cancelled.Status);
        Assert.Null(cancelled.Reason);
        Assert.Null(cancelled.LastOutcome);
        Assert.Null(cancelled.LastError);
        Assert.Equal(12, cancelled.AutoAtTurns);
    }

    [Fact]
    public void CreateInitial_snapshot_gates_auto_at_turns_on_auto_compact()
    {
        var enabled = new AppConfig();
        enabled.Llm.AutoCompact = true;
        enabled.Llm.CompactAtTurns = 12;
        Assert.Equal(12, SnapshotBuilder.CreateInitial(enabled).Compaction.AutoAtTurns);
        Assert.Equal(12, SnapshotBuilder.EffectiveAutoAtTurns(enabled.Llm));

        var disabled = new AppConfig();
        disabled.Llm.AutoCompact = false;
        disabled.Llm.CompactAtTurns = 12;
        Assert.Equal(0, SnapshotBuilder.CreateInitial(disabled).Compaction.AutoAtTurns);
        Assert.Equal(0, SnapshotBuilder.EffectiveAutoAtTurns(disabled.Llm));
    }

    [Fact]
    public void Set_hotkeys_updates_snapshot_without_sharing_reference()
    {
        var bus = new UiEventBus();
        var view = new HotkeysConfigView
        {
            PttVision = "F8",
            StopSpeaking = "CTRL+ALT+X",
        };
        bus.SetHotkeys(view);
        Assert.Equal("F8", bus.GetSnapshot().Hotkeys.PttVision);
        Assert.Equal("CTRL+ALT+X", bus.GetSnapshot().Hotkeys.StopSpeaking);
        view.PttVision = "F7";
        Assert.Equal("F8", bus.GetSnapshot().Hotkeys.PttVision);
    }

    [Fact]
    public void Emit_conversation_updates_snapshot_and_fans_out_event()
    {
        var bus = new UiEventBus();
        var context = new QueuedSynchronizationContext();
        var received = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(received.Add, context);
        context.RunAll();
        received.Clear();

        Assert.False(bus.GetSnapshot().ConversationActive);

        bus.EmitConversation(true, "started");
        context.RunAll();

        Assert.True(bus.GetSnapshot().ConversationActive);
        UiConversationEvent started = Assert.Single(received.OfType<UiConversationEvent>());
        Assert.True(started.Active);
        Assert.Equal("started", started.Reason);

        received.Clear();
        bus.EmitConversation(false, "manual");
        context.RunAll();

        Assert.False(bus.GetSnapshot().ConversationActive);
        UiConversationEvent stopped = Assert.Single(received.OfType<UiConversationEvent>());
        Assert.False(stopped.Active);
        Assert.Equal("manual", stopped.Reason);
    }

    [Fact]
    public void Snapshot_clone_and_initial_carry_conversation_state()
    {
        UiSnapshot initial = SnapshotBuilder.CreateInitial(new AppConfig());
        Assert.False(initial.ConversationActive);
        Assert.Equal("F8", initial.Hotkeys.Conversation);

        UiSnapshot active = initial with { ConversationActive = true };
        UiSnapshot clone = SnapshotBuilder.Clone(active);
        Assert.True(clone.ConversationActive);
        Assert.Equal("F8", clone.Hotkeys.Conversation);
        Assert.NotSame(active.Hotkeys, clone.Hotkeys);
    }

    [Fact]
    public async Task Subscribe_delivers_snapshot_first_then_events_and_unsubscribes()
    {
        var bus = new UiEventBus();
        var context = new QueuedSynchronizationContext();
        var first = new List<UiEvent>();
        var second = new List<UiEvent>();
        IDisposable firstSubscription = bus.Subscribe(first.Add, context);
        _ = bus.Subscribe(second.Add, context);

        bus.EmitState(UiState.Thinking, PttMode.Clipboard, "Reading clipboard");
        context.RunAll();

        Assert.IsType<UiSnapshotEvent>(first[0]);
        Assert.IsType<UiStateEvent>(first[1]);
        var stateEvent = Assert.IsType<UiStateEvent>(first[1]);
        Assert.Equal(UiState.Thinking, stateEvent.State);
        Assert.Equal(PttMode.Clipboard, stateEvent.Mode);
        Assert.Equal("Reading clipboard", stateEvent.Detail);
        Assert.Null(stateEvent.StartedAt);
        Assert.Equal(2, second.Count);

        firstSubscription.Dispose();
        bus.EmitState(UiState.Ready);
        context.RunAll();

        Assert.Equal(2, first.Count);
        Assert.Equal(3, second.Count);
        var ready = Assert.IsType<UiStateEvent>(second[2]);
        Assert.Equal(UiState.Ready, ready.State);
    }

    [Fact]
    public void Subscriber_queue_drops_oldest_without_blocking()
    {
        var bus = new UiEventBus(subscriberQueueSize: 8);
        var context = new QueuedSynchronizationContext();
        var events = new List<UiEvent>();
        bus.Subscribe(events.Add, context);

        for (int index = 0; index < 25; index++)
        {
            bus.EmitMicLevel(0.5, index);
        }

        context.RunAll();
        Assert.Equal(8, events.Count);
        Assert.All(events, evt => Assert.IsType<UiMicLevelEvent>(evt));
        Assert.Equal(
            Enumerable.Range(17, 8).Select(index => (double)index).ToList(),
            events.Cast<UiMicLevelEvent>().Select(evt => evt.ElapsedSeconds).ToList());
    }

    [Fact]
    public async Task Broadcast_from_worker_thread_is_delivered()
    {
        var bus = new UiEventBus();
        var received = new TaskCompletionSource<UiStateEvent>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable subscription = bus.Subscribe(evt =>
        {
            if (evt is UiStateEvent state)
            {
                received.TrySetResult(state);
            }
        });

        Task thread = Task.Run(() => bus.EmitState(UiState.Ready));
        await thread.WaitAsync(TimeSpan.FromSeconds(2));
        UiStateEvent evt = await received.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(UiState.Ready, evt.State);
    }

    [Fact]
    public void Subscriber_exceptions_are_logged_and_never_thrown_into_emitters()
    {
        var logger = new ListLogger();
        var bus = new UiEventBus(logger: logger);
        var context = new QueuedSynchronizationContext();
        bus.Subscribe(_ => throw new InvalidOperationException("subscriber exploded"), context);

        bus.EmitState(UiState.Ready);
        context.RunAll();

        Assert.Contains(logger.Entries, entry =>
            entry.Level == LogLevel.Error
            && entry.Message.Contains("UI event subscriber failed", StringComparison.Ordinal));
    }

    [Fact]
    public void Memory_updated_updates_snapshot_attaches_to_turn_and_clones()
    {
        var bus = new UiEventBus();
        bus.EmitTranscript("t1", "Save this wand", PttMode.Vision, []);
        var sections = new List<string> { "gear" };
        var memory = Memory(15) with { Sections = sections };
        MemoryChangeInfo change = Change(15);

        bus.EmitMemoryUpdated(memory, [change], turnId: "t1");

        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Equal(15, snapshot.Memory!.Rev);
        Assert.Single(snapshot.Turns[0].MemoryChanges);
        sections.Add("mutated");
        Assert.Equal(["gear"], bus.GetSnapshot().Memory!.Sections);
    }

    [Fact]
    public void Memory_updated_can_refresh_preserve_or_clear_handoff()
    {
        var bus = new UiEventBus();
        HandoffInfo handoff = Handoff();
        bus.EmitMemoryUpdated(Memory(7), [], handoffProvided: true, handoff: handoff);
        HandoffInfo? stored = bus.GetSnapshot().Handoff;
        Assert.NotNull(stored);
        Assert.Equal(handoff.Profile, stored.Profile);
        Assert.Equal(handoff.CreatedAt, stored.CreatedAt);
        Assert.Equal(handoff.TurnsSummarized, stored.TurnsSummarized);
        Assert.Equal(handoff.CurrentGoal, stored.CurrentGoal);

        bus.EmitMemoryUpdated(Memory(8), []);
        Assert.NotNull(bus.GetSnapshot().Handoff);
        Assert.Equal(handoff.Profile, bus.GetSnapshot().Handoff!.Profile);

        bus.EmitMemoryUpdated(Memory(9), [], handoffProvided: true, handoff: null);
        Assert.Null(bus.GetSnapshot().Handoff);
    }

    [Fact]
    public void Memory_updated_marks_undone_revision_on_earlier_turn()
    {
        var bus = new UiEventBus();
        bus.EmitTranscript("t1", "Save this wand", PttMode.Vision, []);
        bus.EmitMemoryUpdated(Memory(15), [Change(15)], turnId: "t1");
        bus.EmitTranscript("t2", "Undo that", PttMode.Voice, []);
        MemoryChangeInfo undo = Change(
            16,
            origin: MemoryOrigin.Undo,
            undoes: 15,
            label: "Undid Weapon change");

        bus.EmitMemoryUpdated(Memory(16), [undo], turnId: "t2");

        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Equal(16, snapshot.Memory!.Rev);
        Assert.True(snapshot.Turns[0].MemoryChanges[0].Undone);
        Assert.Equal(15, snapshot.Turns[1].MemoryChanges[0].Undoes);
        Assert.False(snapshot.Turns[1].MemoryChanges[0].Undone);
    }

    [Fact]
    public void Compaction_updates_state_handoff_counts_and_caps_markers()
    {
        var bus = new UiEventBus();
        bus.EmitTranscript("t1", "Question one", PttMode.Voice, []);
        HandoffInfo handoff = Handoff();
        var state = new CompactionState
        {
            Status = "idle",
            Reason = CompactionReason.Manual,
            LastCompletedAt = 123.5,
            LastOutcome = "done",
        };
        var marker = new CompactionMarker
        {
            AfterTurnId = "t1",
            At = 123.5,
            Reason = "manual",
        };
        bus.EmitCompaction(state, handoff: handoff, turnCount: 0, maxTurns: 25, marker: marker);

        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Equal("idle", snapshot.Compaction.Status);
        Assert.Equal(CompactionReason.Manual, snapshot.Compaction.Reason);
        Assert.Equal("done", snapshot.Compaction.LastOutcome);
        Assert.NotNull(snapshot.Handoff);
        Assert.Equal(handoff.Profile, snapshot.Handoff.Profile);
        Assert.Equal(handoff.CurrentGoal, snapshot.Handoff.CurrentGoal);
        Assert.Equal(0, snapshot.TurnCount);
        Assert.Equal(25, snapshot.MaxTurns);
        Assert.Single(snapshot.CompactionMarkers);
        Assert.Single(snapshot.Turns);
        Assert.Equal("Question one", snapshot.Turns[0].Question);

        for (int index = 0; index < 12; index++)
        {
            bus.EmitCompaction(
                new CompactionState { Status = "idle", LastOutcome = "done" },
                marker: new CompactionMarker
                {
                    AfterTurnId = $"x{index}",
                    At = index,
                    Reason = "turn_limit",
                });
        }

        IReadOnlyList<CompactionMarker> markers = bus.GetSnapshot().CompactionMarkers;
        Assert.Equal(10, markers.Count);
        Assert.Equal(
            Enumerable.Range(2, 10).Select(index => $"x{index}").ToList(),
            markers.Select(item => item.AfterTurnId ?? "").ToList());
    }

    [Fact]
    public void Snapshot_builder_creates_initial_runtime_state()
    {
        var cfg = new AppConfig();
        cfg.Llm.MaxTurns = 24;
        cfg.Llm.CompactAtTurns = 12;
        cfg.Hotkeys.PttVision = "F8";
        cfg.Screen.StagingTtlSeconds = 75;
        var memory = Memory(3);
        HandoffInfo handoff = Handoff();

        UiSnapshot snapshot = SnapshotBuilder.CreateInitial(cfg, memory: memory, handoff: handoff);
        Assert.Equal(UiState.Starting, snapshot.State);
        Assert.Equal("Initializing local models", snapshot.Detail);
        Assert.Equal("poe2", snapshot.ActiveProfile);
        Assert.Equal(24, snapshot.MaxTurns);
        Assert.Equal(12, snapshot.Compaction.AutoAtTurns);
        Assert.Equal("F8", snapshot.Hotkeys.PttVision);
        Assert.Equal(75, snapshot.Staging.TtlSeconds);
        Assert.Equal("large-v3-turbo", snapshot.Engine.SttModel);
        Assert.Equal("af_heart", snapshot.Engine.TtsVoice);
        Assert.Equal("gemini-4-neon-low", snapshot.Engine.LlmModel);
        Assert.Equal("cuda", snapshot.Engine.Device);
        Assert.Equal(3, snapshot.Memory!.Rev);
        Assert.Equal("poe2", snapshot.Handoff!.Profile);
        Assert.Equal(["poe2", "general"], snapshot.Profiles.Select(profile => profile.Key).ToList());
    }

    [Fact]
    public void Snapshot_builder_initializes_ui_settings_and_context_usage()
    {
        var cfg = new AppConfig();
        cfg.Audio.RecordingMode = " TAP_SILENCE ";
        cfg.Ui.SpeakTypedReplies = true;
        cfg.Ui.MinimizeToTray = true;
        cfg.Ui.CloseToTray = true;

        UiSnapshot snapshot = SnapshotBuilder.CreateInitial(cfg);
        Assert.Null(snapshot.ContextUsage);
        Assert.Equal("tap_silence", snapshot.Ui.RecordingMode);
        Assert.True(snapshot.Ui.SpeakTypedReplies);
        Assert.True(snapshot.Ui.MinimizeToTray);
        Assert.True(snapshot.Ui.CloseToTray);

        cfg.Audio.RecordingMode = "unsupported";
        Assert.Equal("hold", SnapshotBuilder.UiSettingsView(cfg).RecordingMode);
        cfg.Audio.RecordingMode = "  Hold  ";
        Assert.Equal("hold", SnapshotBuilder.UiSettingsView(cfg).RecordingMode);
        cfg.Audio.RecordingMode = null!;
        Assert.Equal("hold", SnapshotBuilder.UiSettingsView(cfg).RecordingMode);

        var defaults = new UiSettingsView();
        Assert.Equal("hold", defaults.RecordingMode);
        Assert.False(defaults.SpeakTypedReplies);
        Assert.False(defaults.MinimizeToTray);
        Assert.False(defaults.CloseToTray);
    }

    [Fact]
    public void Snapshot_builder_clone_isolates_context_usage_and_ui_settings()
    {
        var usage = new ContextUsageInfo
        {
            InputTokens = 1400,
            OutputTokens = 120,
            CacheReadTokens = 80,
            CacheCreationTokens = 40,
            ThinkingTokens = 30,
            TotalTokens = 1640,
            ContextWindowTokens = 1_048_576,
            IsEstimatedWindow = true,
            Model = "gemini-4-neon-low",
        };
        var settings = new UiSettingsView
        {
            RecordingMode = "tap_silence",
            SpeakTypedReplies = true,
            MinimizeToTray = true,
            CloseToTray = true,
        };
        var snapshot = new UiSnapshot { ContextUsage = usage, Ui = settings };

        UiSnapshot clone = SnapshotBuilder.Clone(snapshot);
        Assert.NotSame(usage, clone.ContextUsage);
        Assert.NotSame(settings, clone.Ui);
        Assert.Equal(usage, clone.ContextUsage);
        Assert.Equal(settings, clone.Ui);

        Assert.Null(SnapshotBuilder.CloneContextUsage(null));
        UiSettingsView clonedNullUi = SnapshotBuilder.CloneUiSettings(null);
        Assert.NotNull(clonedNullUi);
        Assert.Equal("hold", clonedNullUi.RecordingMode);
        Assert.Null(SnapshotBuilder.Clone(new UiSnapshot()).ContextUsage);
    }

    [Fact]
    public void Bus_snapshot_isolates_context_usage_and_ui_settings()
    {
        var usage = new ContextUsageInfo
        {
            InputTokens = 10,
            TotalTokens = 10,
            Model = "gemini-4-neon-low",
        };
        var settings = new UiSettingsView
        {
            RecordingMode = "tap_silence",
            SpeakTypedReplies = true,
        };
        var initial = new UiSnapshot { ContextUsage = usage, Ui = settings };
        var bus = new UiEventBus(initial);

        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.NotSame(usage, snapshot.ContextUsage);
        Assert.NotSame(initial.ContextUsage, snapshot.ContextUsage);
        Assert.NotSame(settings, snapshot.Ui);
        Assert.NotSame(initial.Ui, snapshot.Ui);
        Assert.Equal(usage, snapshot.ContextUsage);
        Assert.Equal(settings, snapshot.Ui);

        var context = new QueuedSynchronizationContext();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, context);
        context.RunAll();
        UiSnapshot subscribed = Assert.IsType<UiSnapshotEvent>(events[0]).Snapshot;
        Assert.NotSame(usage, subscribed.ContextUsage);
        Assert.NotSame(settings, subscribed.Ui);
        Assert.Equal(usage, subscribed.ContextUsage);
        Assert.Equal(settings, subscribed.Ui);
    }

    [Fact]
    public void Emit_context_usage_updates_snapshot_and_broadcasts_cloned_payload()
    {
        var bus = new UiEventBus();
        var context = new QueuedSynchronizationContext();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, context);
        context.RunAll();
        events.Clear();

        var usage = new ContextUsageInfo
        {
            InputTokens = 14200,
            OutputTokens = 300,
            CacheReadTokens = 200,
            CacheCreationTokens = 100,
            ThinkingTokens = 50,
            TotalTokens = 14800,
            ContextWindowTokens = 1_048_576,
            IsEstimatedWindow = true,
            Model = "gemini-4-neon-low",
        };
        bus.EmitContextUsage(usage);
        context.RunAll();

        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.NotNull(snapshot.ContextUsage);
        Assert.NotSame(usage, snapshot.ContextUsage);
        Assert.Equal(usage, snapshot.ContextUsage);
        UiContextUsageEvent emitted = Assert.IsType<UiContextUsageEvent>(Assert.Single(events));
        Assert.NotNull(emitted.Usage);
        Assert.NotSame(usage, emitted.Usage);
        Assert.NotSame(snapshot.ContextUsage, emitted.Usage);
        Assert.Equal(usage, emitted.Usage);

        bus.EmitContextUsage(null);
        context.RunAll();
        Assert.Null(bus.GetSnapshot().ContextUsage);
        Assert.Equal(2, events.Count);
        UiContextUsageEvent cleared = Assert.IsType<UiContextUsageEvent>(events[1]);
        Assert.Null(cleared.Usage);
    }

    [Fact]
    public void Set_ui_settings_updates_snapshot_and_broadcasts_cloned_payload()
    {
        var bus = new UiEventBus();
        var context = new QueuedSynchronizationContext();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, context);
        context.RunAll();
        events.Clear();

        var settings = new UiSettingsView
        {
            RecordingMode = "tap_silence",
            SpeakTypedReplies = true,
            MinimizeToTray = true,
            CloseToTray = true,
        };
        bus.SetUiSettings(settings);
        context.RunAll();

        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.NotSame(settings, snapshot.Ui);
        Assert.Equal(settings, snapshot.Ui);
        UiSettingsEvent emitted = Assert.IsType<UiSettingsEvent>(Assert.Single(events));
        Assert.NotSame(settings, emitted.Settings);
        Assert.NotSame(snapshot.Ui, emitted.Settings);
        Assert.Equal(settings, emitted.Settings);
    }

    [Fact]
    public void Context_usage_reset_rules_match_session_profile_and_compaction_contracts()
    {
        var bus = new UiEventBus();
        ContextUsageInfo usage = new()
        {
            InputTokens = 500,
            TotalTokens = 500,
            ContextWindowTokens = 200000,
            Model = "claude-sonnet-4",
        };
        var state = new CompactionState { Status = "running" };

        bus.EmitContextUsage(usage);
        bus.EmitSessionReset(0, 20);
        Assert.Null(bus.GetSnapshot().ContextUsage);

        bus.EmitContextUsage(usage);
        bus.EmitProfileChanged(
            "general",
            [new ProfileSummary { Key = "general", DisplayName = "General" }],
            0,
            20);
        Assert.Null(bus.GetSnapshot().ContextUsage);

        bus.EmitContextUsage(usage);
        bus.EmitCompaction(state);
        Assert.Equal(usage, bus.GetSnapshot().ContextUsage);

        bus.SetCompactionAutoAtTurns(12);
        Assert.Equal(usage, bus.GetSnapshot().ContextUsage);

        bus.EmitCompaction(state, turnCount: 2);
        Assert.Equal(usage, bus.GetSnapshot().ContextUsage);

        bus.EmitCompaction(state with { LastOutcome = "done" }, turnCount: 0);
        Assert.Null(bus.GetSnapshot().ContextUsage);

        bus.EmitContextUsage(usage);
        bus.EmitCompaction(state with { Status = "idle", LastOutcome = "cancelled" }, turnCount: 0);
        Assert.Null(bus.GetSnapshot().ContextUsage);

        bus.EmitContextUsage(usage);
        bus.SetCompactionAutoAtTurns(8);
        Assert.NotNull(bus.GetSnapshot().ContextUsage);
        Assert.Equal(8, bus.GetSnapshot().Compaction.AutoAtTurns);
    }

    [Fact]
    public void EmitContextReloaded_keeps_visible_turns_and_anchors_marker_after_latest_turn()
    {
        var bus = new UiEventBus(new UiSnapshot { MaxTurns = 25 });
        bus.EmitTranscript("t1", "First question", PttMode.Voice, []);
        bus.EmitTranscript("t2", "Second question", PttMode.Typed, []);
        bus.EmitContextUsage(new ContextUsageInfo
        {
            InputTokens = 800,
            TotalTokens = 800,
            Model = "gemini-4-neon-low",
        });
        var context = new QueuedSynchronizationContext();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, context);
        context.RunAll();
        events.Clear();

        bus.EmitContextReloaded(CompactionMarker.BuildGuideUpdatedReason);
        context.RunAll();

        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Equal(2, snapshot.Turns.Count);
        Assert.Equal(["First question", "Second question"], snapshot.Turns.Select(turn => turn.Question));
        Assert.Equal(0, snapshot.TurnCount);
        Assert.Equal(25, snapshot.MaxTurns);
        Assert.Null(snapshot.ContextUsage);
        CompactionMarker marker = Assert.Single(snapshot.CompactionMarkers);
        Assert.Equal("t2", marker.AfterTurnId);
        Assert.Equal(CompactionMarker.ContextReloadKind, marker.Kind);
        Assert.True(marker.IsContextReload);
        Assert.Equal(CompactionMarker.BuildGuideUpdatedReason, marker.Reason);
        Assert.Equal(CompactionMarker.DefaultContextReloadLabel, marker.Label);
        Assert.True(marker.At > 0.0);

        UiContextReloadedEvent reloaded = Assert.IsType<UiContextReloadedEvent>(Assert.Single(events));
        Assert.Equal(CompactionMarker.BuildGuideUpdatedReason, reloaded.Reason);
        Assert.Equal(CompactionMarker.DefaultContextReloadLabel, reloaded.Label);
        Assert.Equal(0, reloaded.TurnCount);
        Assert.Equal(25, reloaded.MaxTurns);
        Assert.NotNull(reloaded.Marker);
        Assert.NotSame(marker, reloaded.Marker);
        Assert.Equal(marker, reloaded.Marker);
    }

    [Fact]
    public void EmitContextReloaded_preserves_existing_markers_and_resolves_profile_label()
    {
        var bus = new UiEventBus();
        bus.EmitTranscript("t1", "Question", PttMode.Voice, []);
        bus.EmitCompaction(
            new CompactionState { Status = "idle", LastOutcome = "done" },
            marker: new CompactionMarker
            {
                AfterTurnId = "t1",
                At = 10.0,
                Reason = "manual",
            });

        bus.EmitContextReloaded("profile_updated", label: null, turnCount: 0, maxTurns: 30);

        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Equal(2, snapshot.CompactionMarkers.Count);
        Assert.Equal(CompactionMarker.CompactionKind, snapshot.CompactionMarkers[0].Kind);
        Assert.Equal("", snapshot.CompactionMarkers[0].Label);
        CompactionMarker reload = snapshot.CompactionMarkers[1];
        Assert.Equal("t1", reload.AfterTurnId);
        Assert.Equal(CompactionMarker.ContextReloadKind, reload.Kind);
        Assert.Equal(CompactionMarker.DefaultProfileReloadLabel, reload.Label);
        Assert.Equal(30, snapshot.MaxTurns);
    }

    [Fact]
    public void EmitContextReloaded_without_turns_resets_context_but_adds_no_marker()
    {
        var bus = new UiEventBus();
        bus.EmitContextUsage(new ContextUsageInfo { TotalTokens = 42 });
        var context = new QueuedSynchronizationContext();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, context);
        context.RunAll();
        events.Clear();

        bus.EmitContextReloaded(CompactionMarker.BuildGuideUpdatedReason);
        context.RunAll();

        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Empty(snapshot.Turns);
        Assert.Empty(snapshot.CompactionMarkers);
        Assert.Null(snapshot.ContextUsage);
        Assert.Equal(0, snapshot.TurnCount);
        UiContextReloadedEvent reloaded = Assert.IsType<UiContextReloadedEvent>(Assert.Single(events));
        Assert.Null(reloaded.Marker);
        Assert.Equal(CompactionMarker.DefaultContextReloadLabel, reloaded.Label);
    }

    [Fact]
    public void EmitSessionReset_after_context_reload_still_clears_turns_and_markers()
    {
        var bus = new UiEventBus();
        bus.EmitTranscript("t1", "Question", PttMode.Voice, []);
        bus.EmitContextReloaded(CompactionMarker.BuildGuideUpdatedReason);
        Assert.Single(bus.GetSnapshot().Turns);
        Assert.Single(bus.GetSnapshot().CompactionMarkers);

        bus.EmitSessionReset(0, 20);

        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Empty(snapshot.Turns);
        Assert.Empty(snapshot.CompactionMarkers);
        Assert.Null(snapshot.ContextUsage);
        Assert.Equal(0, snapshot.TurnCount);
        Assert.Equal(20, snapshot.MaxTurns);
    }

    [Fact]
    public void EmitSessionRestored_and_snapshot_clone_preserve_context_reload_marker_fields()
    {
        var bus = new UiEventBus();
        TurnRecord[] turns =
        [
            new TurnRecord { TurnId = "t1", Question = "Before", Answer = "One", Status = "done" },
            new TurnRecord { TurnId = "t2", Question = "After", Answer = "Two", Status = "done" },
        ];
        var reloadMarker = new CompactionMarker
        {
            AfterTurnId = "t1",
            At = 20.0,
            Reason = CompactionMarker.ContextReloadKind,
            Kind = CompactionMarker.ContextReloadKind,
            Label = CompactionMarker.DefaultContextReloadLabel,
        };

        bus.EmitSessionRestored("session-1", "Restored", "", turns, [reloadMarker]);

        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Equal(2, snapshot.Turns.Count);
        CompactionMarker restored = Assert.Single(snapshot.CompactionMarkers);
        Assert.Equal(reloadMarker, restored);
        Assert.Equal(CompactionMarker.ContextReloadKind, restored.Kind);
        Assert.Equal(CompactionMarker.DefaultContextReloadLabel, restored.Label);

        UiSnapshot clone = SnapshotBuilder.Clone(snapshot);
        CompactionMarker cloned = Assert.Single(clone.CompactionMarkers);
        Assert.NotSame(restored, cloned);
        Assert.Equal(restored, cloned);
    }

    [Fact]
    public void Soul_updated_attaches_chip_broadcasts_event_and_clones()
    {
        var bus = new UiEventBus();
        var context = new QueuedSynchronizationContext();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, context);
        context.RunAll();
        events.Clear();

        bus.EmitTranscript("t1", "Be more tactical", PttMode.Voice, []);
        MemoryChangeInfo change = SoulChange(1);
        bus.EmitSoulUpdated("# Soul v2\n", change, "t1");
        context.RunAll();

        UiSoulUpdatedEvent soulEvent = Assert.Single(events.OfType<UiSoulUpdatedEvent>());
        Assert.Equal("# Soul v2\n", soulEvent.Content);
        Assert.Equal("t1", soulEvent.TurnId);
        Assert.NotSame(change, soulEvent.Change);
        Assert.Equal(ChangeKind.Soul, soulEvent.Change.Kind);
        Assert.Equal(1, soulEvent.Change.Rev);
        Assert.Equal("Tone -> Dry & tactical", soulEvent.Change.Label);

        MemoryChangeInfo chip = Assert.Single(bus.GetSnapshot().Turns[0].MemoryChanges);
        Assert.Equal(ChangeKind.Soul, chip.Kind);
        Assert.Equal(1, chip.Rev);
        Assert.Equal("Tone -> Dry & tactical", chip.Label);
        Assert.False(chip.Undone);

        bus.EmitSoulUpdated("# Soul v2\n", change, "t1");
        Assert.Single(bus.GetSnapshot().Turns[0].MemoryChanges);
    }

    [Fact]
    public void Soul_and_memory_chips_with_same_revision_do_not_collide_on_undo()
    {
        var bus = new UiEventBus();
        bus.EmitTranscript("t1", "Question", PttMode.Voice, []);
        bus.EmitMemoryUpdated(Memory(1), [Change(1)], turnId: "t1");
        bus.EmitSoulUpdated("# Soul v1\n", SoulChange(1), turnId: "t1");
        Assert.Equal(2, bus.GetSnapshot().Turns[0].MemoryChanges.Count);

        bus.EmitSoulUpdated(
            "# Soul v1\n",
            SoulChange(2, origin: MemoryOrigin.Undo, undoes: 1, label: "Undid tone"),
            turnId: "t1");
        UiSnapshot afterSoulUndo = bus.GetSnapshot();
        MemoryChangeInfo memoryChip = afterSoulUndo.Turns[0].MemoryChanges.Single(
            chip => chip.Kind == ChangeKind.Gear && chip.Rev == 1);
        Assert.False(memoryChip.Undone);
        MemoryChangeInfo soulChip = afterSoulUndo.Turns[0].MemoryChanges.Single(
            chip => chip.Kind == ChangeKind.Soul && chip.Rev == 1);
        Assert.True(soulChip.Undone);
        MemoryChangeInfo soulUndo = afterSoulUndo.Turns[0].MemoryChanges.Single(
            chip => chip.Kind == ChangeKind.Soul && chip.Rev == 2);
        Assert.Equal(1, soulUndo.Undoes);
        Assert.False(soulUndo.Undone);

        var secondBus = new UiEventBus();
        secondBus.EmitTranscript("t1", "Question", PttMode.Voice, []);
        secondBus.EmitMemoryUpdated(Memory(1), [Change(1)], turnId: "t1");
        secondBus.EmitSoulUpdated("# Soul v1\n", SoulChange(1), turnId: "t1");
        secondBus.EmitMemoryUpdated(
            Memory(2),
            [Change(2, origin: MemoryOrigin.Undo, undoes: 1, label: "Undid gear")],
            turnId: "t1");
        UiSnapshot afterMemoryUndo = secondBus.GetSnapshot();
        MemoryChangeInfo untouchedSoul = afterMemoryUndo.Turns[0].MemoryChanges.Single(
            chip => chip.Kind == ChangeKind.Soul && chip.Rev == 1);
        Assert.False(untouchedSoul.Undone);
        MemoryChangeInfo undoneMemory = afterMemoryUndo.Turns[0].MemoryChanges.Single(
            chip => chip.Kind == ChangeKind.Gear && chip.Rev == 1);
        Assert.True(undoneMemory.Undone);
    }

    private sealed class QueuedSynchronizationContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> _queue = [];

        public override void Post(SendOrPostCallback d, object? state)
        {
            lock (_queue)
            {
                _queue.Enqueue((d, state));
            }
        }

        public void RunAll()
        {
            while (true)
            {
                (SendOrPostCallback Callback, object? State) item;
                lock (_queue)
                {
                    if (_queue.Count == 0)
                    {
                        return;
                    }

                    item = _queue.Dequeue();
                }

                item.Callback(item.State);
            }
        }
    }

    [Fact]
    public void Staging_ttl_decreases_monotonically_and_expired_items_are_dropped()
    {
        var clock = new MovableClock
        {
            UtcNowValue = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero),
        };
        var bus = new UiEventBus(clock: clock);
        bus.EmitStaging(new StagingState
        {
            Images =
            [
                new StagedItemInfo
                {
                    Id = "img-1",
                    Kind = "image",
                    Label = "Screenshot 1",
                    TtlRemainingS = 10.0,
                },
            ],
            Clips =
            [
                new StagedItemInfo
                {
                    Id = "clip-1",
                    Kind = "clipboard",
                    Label = "Clipboard item",
                    TtlRemainingS = 5.0,
                },
            ],
            TtlSeconds = 90.0,
        });

        UiSnapshot initial = bus.GetSnapshot();
        Assert.Equal(10.0, initial.Staging.Images[0].TtlRemainingS, 3);
        Assert.Equal(5.0, initial.Staging.Clips[0].TtlRemainingS, 3);
        DateTimeOffset imageDeadline = Assert.IsType<DateTimeOffset>(
            initial.Staging.Images[0].ExpiresAtUtc);

        clock.Advance(3.0);
        bus.EmitClientLog(new ClientLogState { Zone = "Clearfell" });
        UiSnapshot afterLog = bus.GetSnapshot();
        Assert.Equal(7.0, afterLog.Staging.Images[0].TtlRemainingS, 3);
        Assert.Equal(2.0, afterLog.Staging.Clips[0].TtlRemainingS, 3);
        Assert.Equal(imageDeadline, afterLog.Staging.Images[0].ExpiresAtUtc);
        Assert.Equal("Clearfell", afterLog.ClientLog.Zone);

        clock.Advance(2.5);
        bus.EmitMicLevel(0.5, 1.0);
        UiSnapshot afterMic = bus.GetSnapshot();
        Assert.Equal(4.5, afterMic.Staging.Images[0].TtlRemainingS, 3);
        Assert.Empty(afterMic.Staging.Clips);

        clock.Advance(5.0);
        UiSnapshot expired = bus.GetSnapshot();
        Assert.Empty(expired.Staging.Images);
        Assert.Empty(expired.Staging.Clips);
    }

    private sealed class MovableClock : IClock
    {
        public DateTimeOffset UtcNowValue { get; set; } = DateTimeOffset.UnixEpoch;

        public double MonotonicSeconds => UtcNowValue.ToUnixTimeMilliseconds() / 1000.0;

        public double UnixSeconds => MonotonicSeconds;

        public DateTimeOffset UtcNow => UtcNowValue;

        public void Advance(double seconds)
        {
            UtcNowValue = UtcNowValue.AddSeconds(seconds);
        }
    }

    private sealed class ListLogger : ILogger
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
            Entries.Add((logLevel, formatter(state, exception)));
        }
    }
}
