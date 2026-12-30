using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Orchestration;
using Backseat.Core.Poe2;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class OrchestratorMemoryTests
{
    private static MemoryEvent MakeEvent(
        MemoryOrigin origin = MemoryOrigin.Ui,
        ChangeKind kind = ChangeKind.Skills,
        bool fromCurrentSession = false,
        string profileKey = "poe2",
        string? turnId = null)
    {
        string label = kind switch
        {
            ChangeKind.Gear => "Updated Weapon -> Brimstone Weaver",
            ChangeKind.PlayerProfile => "Saved player profile",
            _ => "Saved 2 skills",
        };
        var change = new ChangeSummary
        {
            Kind = kind,
            Label = label,
            Rev = 2,
            Origin = origin,
        };
        return new MemoryEvent
        {
            ProfileKey = profileKey,
            Rev = 2,
            Origin = origin,
            Changes = [change],
            TurnId = turnId,
            SessionId = "s-0123456789ab",
            FromCurrentSession = fromCurrentSession,
            Kinds = new HashSet<ChangeKind> { kind },
        };
    }

    private static OrchestratorHarness Harness(
        FakeMemory? memory = null,
        FakeSink? sink = null,
        string? clipboard = null,
        AppConfig? cfg = null,
        ILlmBackend? llm = null,
        GearLocker? gearLocker = null,
        Func<string, GearLocker>? gearLockerFactory = null)
    {
        return new OrchestratorHarness(
            cfg: cfg,
            llm: llm,
            memory: memory ?? new FakeMemory(),
            eventSink: sink,
            clipboard: clipboard,
            gearLocker: gearLocker,
            gearLockerFactory: gearLockerFactory);
    }

    [Fact]
    public async Task Begin_turn_and_end_turn_with_images_and_clipboard()
    {
        var memory = new FakeMemory();
        string item = TestItems.Item("Item A");
        var h = Harness(memory, clipboard: item);
        try
        {
            await h.RunPttAsync(PttMode.Vision, 0.0, 1.0);
            await h.RunPttAsync(PttMode.Clipboard, 2.0, 3.0);

            Assert.Equal(2, memory.Turns.Count);
            TurnContext visionCtx = memory.Turns[0];
            TurnContext clipCtx = memory.Turns[1];
            Assert.Equal("poe2", visionCtx.ProfileKey);
            Assert.Equal(PttMode.Vision, visionCtx.Mode);
            Assert.Empty(visionCtx.ClipboardItems);
            Assert.Equal(1, visionCtx.ImageCount);
            Assert.True(visionCtx.StartedAt > 0);
            Assert.Equal(PttMode.Clipboard, clipCtx.Mode);
            Assert.Equal([item], clipCtx.ClipboardItems);
            Assert.Equal(0, clipCtx.ImageCount);

            Assert.Null(h.Orch.ActiveTurnId);
            Assert.Equal(
                [visionCtx.TurnId, clipCtx.TurnId],
                memory.Ended);
            Assert.Equal(["poe2", "poe2"], memory.Reconciles);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task End_turn_and_reconcile_called_on_cancelled_turn()
    {
        var memory = new FakeMemory();
        var llm = new StallingLlm();
        var h = Harness(memory, llm: llm);
        try
        {
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Press, 0.0));
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Release, 1.0));
            await llm.Stalled.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(memory.Turns[0].TurnId, h.Orch.ActiveTurnId);

            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.StopSpeaking, 2.0));

            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Null(h.Orch.ActiveTurnId);
            Assert.Equal([memory.Turns[0].TurnId], memory.Ended);
            Assert.Equal(["poe2"], memory.Reconciles);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task End_turn_and_reconcile_called_on_failed_turn()
    {
        var memory = new FakeMemory();
        var h = Harness(memory, llm: new FailingLlm());
        try
        {
            await h.RunPttAsync(PttMode.Voice);

            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Single(memory.Turns);
            Assert.Equal([memory.Turns[0].TurnId], memory.Ended);
            Assert.Equal(["poe2"], memory.Reconciles);
            Assert.Null(h.Orch.ActiveTurnId);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Agent_current_session_event_emits_ui_without_context_injection()
    {
        var memory = new FakeMemory
        {
            GearSlotData =
            [
                new GearSlotInfo
                {
                    Slot = "Weapon",
                    Group = "equipment",
                    Occupied = true,
                    Name = "Brimstone Weaver",
                    BaseType = "Withered Wand",
                },
            ],
        };
        var sink = new FakeSink();
        var h = Harness(memory, sink);
        try
        {
            memory.Emit(MakeEvent(
                origin: MemoryOrigin.Agent,
                kind: ChangeKind.Gear,
                fromCurrentSession: true,
                turnId: "turn-owner"));

            Assert.Single(sink.MemoryUpdates);
            (MemoryView view, IReadOnlyList<MemoryChangeInfo> changes, string? turnId, _, _) =
                sink.MemoryUpdates[0];
            Assert.Equal("poe2", view.Profile);
            Assert.Equal("turn-owner", turnId);
            MemoryChangeInfo change = Assert.Single(changes);
            Assert.Equal(ChangeKind.Gear, change.Kind);
            Assert.Equal(MemoryOrigin.Agent, change.Origin);

            Assert.Single(sink.GearUpdates);
            Assert.Equal("Weapon", sink.GearUpdates[0].Slots[0].Slot);
            Assert.Equal("Weapon", sink.GearUpdates[0].SavedSlot);

            Assert.Empty(memory.RenderCalls);
            await h.RunPttAsync(PttMode.Voice);
            Assert.Equal("", ((FakeLlm)h.Llm).Requests[0].ExtraContext);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Events_for_inactive_profile_are_ignored()
    {
        var memory = new FakeMemory();
        var sink = new FakeSink();
        var h = Harness(memory, sink);
        try
        {
            memory.Emit(MakeEvent(origin: MemoryOrigin.Ui, profileKey: "general"));
            Assert.Empty(sink.MemoryUpdates);
            Assert.Empty(sink.GearUpdates);
            Assert.Empty(memory.RenderCalls);
            Assert.Empty(h.Orch.Context.Snapshot());
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Theory]
    [InlineData(MemoryOrigin.Ui)]
    [InlineData(MemoryOrigin.Undo)]
    [InlineData(MemoryOrigin.Recovered)]
    [InlineData(MemoryOrigin.Cli)]
    [InlineData(MemoryOrigin.Agent)]
    public async Task Non_current_events_inject_update_context_once(MemoryOrigin origin)
    {
        var memory = new FakeMemory
        {
            UpdateText = $"[CHARACTER MEMORY UPDATED from {origin.ToWire()}]",
        };
        var h = Harness(memory);
        try
        {
            memory.Emit(MakeEvent(origin: origin, kind: ChangeKind.Skills));
            Assert.Single(memory.RenderCalls);
            Assert.Equal("poe2", memory.RenderCalls[0].ProfileKey);
            Assert.Equal(
                new HashSet<ChangeKind> { ChangeKind.Skills },
                memory.RenderCalls[0].Kinds);

            await h.RunPttAsync(PttMode.Voice);
            Assert.Equal(
                $"[CHARACTER MEMORY UPDATED from {origin.ToWire()}]",
                ((FakeLlm)h.Llm).Requests[0].ExtraContext);

            await h.RunPttAsync(PttMode.Voice, 2.0, 3.0);
            Assert.Equal("", ((FakeLlm)h.Llm).Requests[1].ExtraContext);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Player_profile_agent_current_session_event_emits_ui_without_context_or_reset()
    {
        var memory = new FakeMemory();
        var sink = new FakeSink();
        var h = Harness(memory, sink);
        try
        {
            memory.Emit(MakeEvent(
                origin: MemoryOrigin.Agent,
                kind: ChangeKind.PlayerProfile,
                fromCurrentSession: true,
                turnId: "turn-owner"));

            Assert.Single(sink.MemoryUpdates);
            (MemoryView view, IReadOnlyList<MemoryChangeInfo> changes, string? turnId, _, _) =
                sink.MemoryUpdates[0];
            Assert.Equal("poe2", view.Profile);
            Assert.Equal("turn-owner", turnId);
            MemoryChangeInfo change = Assert.Single(changes);
            Assert.Equal(ChangeKind.PlayerProfile, change.Kind);
            Assert.Equal(MemoryOrigin.Agent, change.Origin);
            Assert.Equal("Saved player profile", change.Label);
            Assert.Empty(memory.RenderCalls);
            Assert.Empty(h.Orch.Context.Snapshot());
            Assert.Empty(((FakeLlm)h.Llm).Resets);
            Assert.Empty(sink.SessionResets);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Theory]
    [InlineData(MemoryOrigin.Ui)]
    [InlineData(MemoryOrigin.Undo)]
    [InlineData(MemoryOrigin.Cli)]
    [InlineData(MemoryOrigin.Agent)]
    public async Task Player_profile_ui_undo_cli_and_other_session_events_hot_reload_context(MemoryOrigin origin)
    {
        const string profileUpdate =
            "[PLAYER PROFILE UPDATED rev 2]\n- New to PoE2, experienced with Diablo 4.\n[/PLAYER PROFILE]";
        var memory = new FakeMemory { UpdateText = profileUpdate };
        var sink = new FakeSink();
        var h = Harness(memory, sink);
        try
        {
            memory.Emit(MakeEvent(
                origin: origin,
                kind: ChangeKind.PlayerProfile,
                fromCurrentSession: false));

            Assert.Single(sink.MemoryUpdates);
            (MemoryView view, IReadOnlyList<MemoryChangeInfo> changes, string? turnId, _, _) =
                sink.MemoryUpdates[0];
            Assert.Equal("poe2", view.Profile);
            Assert.Null(turnId);
            MemoryChangeInfo change = Assert.Single(changes);
            Assert.Equal(ChangeKind.PlayerProfile, change.Kind);
            Assert.Equal(origin, change.Origin);
            Assert.Equal("Saved player profile", change.Label);

            (string profileKey, IReadOnlySet<ChangeKind> kinds) = Assert.Single(memory.RenderCalls);
            Assert.Equal("poe2", profileKey);
            Assert.Equal(new HashSet<ChangeKind> { ChangeKind.PlayerProfile }, kinds);
            Assert.Equal([profileUpdate], h.Orch.Context.Snapshot());
            Assert.Empty(((FakeLlm)h.Llm).Resets);
            Assert.Empty(sink.SessionResets);

            await h.RunPttAsync(PttMode.Voice);
            Assert.Equal(profileUpdate, ((FakeLlm)h.Llm).Requests[0].ExtraContext);
            Assert.Empty(((FakeLlm)h.Llm).Resets);
            Assert.Empty(sink.SessionResets);

            await h.RunPttAsync(PttMode.Voice, 2.0, 3.0);
            Assert.Equal("", ((FakeLlm)h.Llm).Requests[1].ExtraContext);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Pending_memory_updates_discarded_on_reset_and_profile_switch()
    {
        var memory = new FakeMemory();
        var h = Harness(memory);
        try
        {
            memory.Emit(MakeEvent(origin: MemoryOrigin.Ui));
            Assert.NotEmpty(h.Orch.Context.Snapshot());

            await h.Orch.ResetSessionAsync();
            Assert.Empty(h.Orch.Context.Snapshot());
            await h.RunPttAsync(PttMode.Voice);
            Assert.Equal("", ((FakeLlm)h.Llm).Requests[0].ExtraContext);

            memory.Emit(MakeEvent(origin: MemoryOrigin.Undo));
            Assert.NotEmpty(h.Orch.Context.Snapshot());
            await h.Orch.SwitchProfileToAsync("general");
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
    public async Task Hotkey_save_routes_through_memory_apply()
    {
        var memory = new FakeMemory
        {
            UpdateText = "[Equipped gear update] Helmet: Gale Crown",
        };
        var h = Harness(memory, clipboard: TestItems.Helmet);
        try
        {
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SaveGear, 0.0));

            (string profileKey, OpsRequest request, MemoryOrigin origin) =
                Assert.Single(memory.Applies);
            Assert.Equal("poe2", profileKey);
            Assert.Equal(MemoryOrigin.Hotkey, origin);
            JsonObject op = Assert.Single(request.Ops);
            Assert.Equal("gear.set", op["op"]?.GetValue<string>());
            Assert.Equal(TestItems.Helmet, op["item_text"]?.GetValue<string>());
            Assert.Equal("Ctrl+Shift+G hotkey", request.Reason);
            Assert.Contains("gear_saved", h.Chimes.Cues);
            Assert.Equal(
                ["[Equipped gear update] Helmet: Gale Crown"],
                h.Orch.Context.Snapshot());

            await h.RunPttAsync(PttMode.Voice);
            Assert.Equal(
                "[Equipped gear update] Helmet: Gale Crown",
                ((FakeLlm)h.Llm).Requests[0].ExtraContext);
            await h.RunPttAsync(PttMode.Voice, 2.0, 3.0);
            Assert.Equal("", ((FakeLlm)h.Llm).Requests[1].ExtraContext);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Hotkey_save_without_memory_uses_legacy_locker()
    {
        using var temp = new TempDirectory();
        var cfg = new AppConfig();
        cfg.Profiles["poe2"].GearFile = temp.Combine("poe2_gear.md");
        var h = new OrchestratorHarness(
            cfg: cfg,
            clipboard: TestItems.Helmet,
            gearLocker: new GearLocker(cfg.Profiles["poe2"].GearFile));
        try
        {
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SaveGear, 0.0));
            string update = "[EQUIPPED GEAR UPDATED - Helm: Gale Crown]\n" + TestItems.Helmet;
            Assert.Equal([update], h.Orch.Context.Snapshot());

            await h.RunPttAsync(PttMode.Voice);
            Assert.Equal(update, ((FakeLlm)h.Llm).Requests[0].ExtraContext);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Hotkey_memory_op_error_is_handled_cleanly()
    {
        var memory = new FakeMemory
        {
            ApplyError = new MemoryOpError(
                MemoryErrorCodes.ClipboardUnavailable,
                "Clipboard item is not equippable"),
        };
        var sink = new FakeSink();
        var h = Harness(memory, sink, clipboard: TestItems.Helmet);
        try
        {
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SaveGear, 0.0));

            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Contains("error", h.Chimes.Cues);
            Assert.Empty(h.Orch.Context.Snapshot());
            UiErrorInfo? error = Assert.Single(sink.Errors);
            Assert.NotNull(error);
            Assert.Equal(MemoryErrorCodes.ClipboardUnavailable, error.Code);
            Assert.Equal("Gear not saved", error.Title);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Hotkey_save_across_reset_is_not_injected()
    {
        using var gate = new ManualResetEventSlim(false);
        var memory = new FakeMemory { ApplyGate = gate };
        var h = Harness(memory, clipboard: TestItems.Helmet);
        try
        {
            Task save = h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SaveGear, 0.0));
            await Task.Run(() => memory.ApplyStarted.Wait(5000))
                .WaitAsync(TimeSpan.FromSeconds(2));
            await h.Orch.ResetSessionAsync();
            gate.Set();
            await save.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Empty(h.Orch.Context.Snapshot());
            await h.RunPttAsync(PttMode.Voice);
            Assert.Equal("", ((FakeLlm)h.Llm).Requests[0].ExtraContext);
        }
        finally
        {
            gate.Set();
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Reset_session_calls_clear_handoff_with_reset_origin()
    {
        var memory = new FakeMemory();
        var h = Harness(memory);
        try
        {
            await h.Orch.ResetSessionAsync();
            Assert.Equal(
                [("poe2", MemoryOrigin.Reset)],
                memory.ClearHandoffs);
            Assert.Equal(
                ["poe2"],
                ((FakeLlm)h.Llm).Resets.Select(profile => profile.Key).ToList());
            Assert.Equal(CopilotState.Idle, h.Orch.State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Clear_handoff_failure_does_not_break_reset()
    {
        var memory = new FakeMemory
        {
            ClearError = new IOException("history file locked"),
        };
        var sink = new FakeSink();
        var h = Harness(memory, sink);
        try
        {
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.ResetMemory, 0.0));
            Assert.Equal(
                [("poe2", MemoryOrigin.Reset)],
                memory.ClearHandoffs);
            Assert.Equal(
                ["poe2"],
                ((FakeLlm)h.Llm).Resets.Select(profile => profile.Key).ToList());
            Assert.NotEmpty(sink.SessionResets);
            Assert.Contains("memory_reset", h.Chimes.Cues);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Memory_listener_and_reconcile_errors_never_break_voice_turns()
    {
        var memory = new FakeMemory
        {
            ReconcileError = new IOException("disk unavailable"),
            ViewError = new InvalidOperationException("view failed"),
            RenderError = new InvalidOperationException("render failed"),
        };
        var sink = new FakeSink();
        var h = Harness(memory, sink);
        try
        {
            memory.Emit(MakeEvent(origin: MemoryOrigin.Ui));
            await h.RunPttAsync(PttMode.Voice);

            Assert.Equal(["Hello there.", "Next sentence."], h.Tts.Synthesized);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Null(h.Orch.ActiveTurnId);
            Assert.Equal(["poe2"], memory.Reconciles);
            Assert.Single(memory.Turns);
            Assert.Equal([memory.Turns[0].TurnId], memory.Ended);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Begin_and_end_turn_errors_never_break_voice_turns()
    {
        var memory = new FakeMemory
        {
            BeginError = new InvalidOperationException("begin failed"),
            EndError = new InvalidOperationException("end failed"),
        };
        var h = Harness(memory);
        try
        {
            await h.RunPttAsync(PttMode.Voice);
            Assert.Equal(["Hello there.", "Next sentence."], h.Tts.Synthesized);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Null(h.Orch.ActiveTurnId);
            Assert.Equal(["poe2"], memory.Reconciles);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Gear_getters_use_memory_when_present()
    {
        var memory = new FakeMemory
        {
            GearSlotData =
            [
                new GearSlotInfo
                {
                    Slot = "Weapon",
                    Occupied = true,
                    Name = "Brimstone Weaver",
                    BaseType = "Withered Wand",
                },
            ],
        };
        var h = Harness(memory);
        try
        {
            IReadOnlyList<GearSlotInfo> slots = h.Orch.GetGearSlots();
            GearSlotInfo slot = Assert.Single(slots);
            Assert.Equal("Weapon", slot.Slot);
            Assert.Equal("Brimstone Weaver", slot.Name);
            Assert.Equal("Withered Wand", slot.BaseType);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Handoff_memory_event_emits_handoff_state()
    {
        var memory = new FakeMemory();
        var sink = new FakeSink();
        var h = Harness(memory, sink);
        try
        {
            memory.HandoffValue = new HandoffInfo
            {
                Profile = "poe2",
                CreatedAt = "2026-12-16T12:00:00Z",
                TurnsSummarized = 4,
                Reason = CompactionReason.Manual,
                CurrentGoal = ["Finish Act 3"],
            };
            memory.Emit(MakeEvent(origin: MemoryOrigin.Ui, kind: ChangeKind.Handoff));
            Assert.Single(sink.MemoryUpdates);
            Assert.True(sink.MemoryUpdates[^1].HandoffProvided);
            Assert.Equal(["Finish Act 3"], sink.MemoryUpdates[^1].Handoff!.CurrentGoal);

            memory.HandoffValue = null;
            memory.Emit(MakeEvent(origin: MemoryOrigin.Undo, kind: ChangeKind.Handoff));
            Assert.Equal(2, sink.MemoryUpdates.Count);
            Assert.True(sink.MemoryUpdates[^1].HandoffProvided);
            Assert.Null(sink.MemoryUpdates[^1].Handoff);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Switch_profile_emits_new_profile_memory_and_handoff()
    {
        var memory = new FakeMemory
        {
            HandoffValue = new HandoffInfo
            {
                Profile = "general",
                CreatedAt = "2026-12-16T12:00:00Z",
                TurnsSummarized = 2,
                Reason = CompactionReason.Manual,
                CurrentGoal = ["Reach Whiterun"],
            },
        };
        var sink = new FakeSink();
        var h = Harness(memory, sink);
        try
        {
            await h.Orch.SwitchProfileToAsync("general");
            Assert.Single(sink.MemoryUpdates);
            (MemoryView view, IReadOnlyList<MemoryChangeInfo> changes, string? turnId, bool provided, HandoffInfo? handoff) =
                sink.MemoryUpdates[0];
            Assert.Equal("general", view.Profile);
            Assert.Empty(changes);
            Assert.Null(turnId);
            Assert.True(provided);
            Assert.NotNull(handoff);
            Assert.Equal("general", handoff.Profile);
            Assert.Equal(["Reach Whiterun"], handoff.CurrentGoal);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Pending_context_buffer_epoch_guard_is_thread_safe()
    {
        var buffer = new PendingContextBuffer();
        int epoch = buffer.Epoch;
        buffer.Enqueue("first");
        buffer.Enqueue("   ");
        buffer.Enqueue("second");

        (IReadOnlyList<string> taken, int takenEpoch) = buffer.Take();
        Assert.Equal(["first", "second"], taken);
        Assert.Equal(epoch, takenEpoch);
        Assert.Empty(buffer.Snapshot());

        buffer.Restore(taken, takenEpoch);
        Assert.Equal(["first", "second"], buffer.Snapshot());

        int newEpoch = buffer.Reset();
        Assert.Equal(epoch + 1, newEpoch);
        Assert.Empty(buffer.Snapshot());
        buffer.Enqueue("stale", epoch);
        buffer.Restore(["stale"], epoch);
        Assert.Empty(buffer.Snapshot());

        buffer.Enqueue("fresh", newEpoch);
        Assert.Equal(["fresh"], buffer.Snapshot());

        var staleAppends = Enumerable.Range(0, 32)
            .Select(index => Task.Run(() => buffer.Enqueue($"stale-{index}", epoch)))
            .ToArray();
        Task reset = Task.Run(() => buffer.Reset());
        await Task.WhenAll(staleAppends.Append(reset)).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.DoesNotContain(
            buffer.Snapshot(),
            item => item.StartsWith("stale-", StringComparison.Ordinal));
    }
}
