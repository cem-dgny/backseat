using System.Text;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Guides;
using Backseat.Core.Imaging;
using Backseat.Core.Poe2;
using Backseat.Core.Profiles;
using Backseat.Core.Tests.Orchestration;
using Xunit;

namespace Backseat.Core.Tests.Contracts;

public sealed class BatchD4ContractTests
{
    private static string EquippableText(
        string itemClass,
        string rarity,
        string name,
        string baseType,
        string body = "Item Level: 20") =>
        $"Item Class: {itemClass}\nRarity: {rarity}\n{name}\n{baseType}\n--------\n{body}";

    [Fact]
    public void Staged_item_text_is_populated_only_for_parseable_equippable_clips()
    {
        string ring = EquippableText("Rings", "Rare", "Doom Loop", "Sapphire Ring", "Item Level: 21");
        string charm = EquippableText("Charms", "Magic", "Thawing Charm", "Silver Charm", "Item Level: 8");
        string flask = EquippableText("Life Flasks", "Magic", "Sacred Flask", "Ultimate Life Flask", "Item Level: 12");

        var staging = new StagingManager(new ScreenConfig { MaxStagedClips = 20 });
        staging.AddImage(new CapturedImage([1, 2, 3], "image/png", 0, 0.0, 10, 10));
        staging.AddClipboard(ring);
        staging.AddClipboard(charm);
        staging.AddClipboard(flask);
        staging.AddClipboard("hello world");
        staging.AddClipboard("Item Class:\nRarity: Rare\n");
        staging.AddClipboard("Item Class: Currency\nRarity: Currency\nChaos Orb\n");
        staging.AddClipboard("Item Class: Unknown Gizmos\nRarity: Rare\nThing\n");

        (IReadOnlyList<StagedItemInfo> images, IReadOnlyList<StagedItemInfo> clips) = staging.ListItems();

        Assert.Equal("", Assert.Single(images).ItemText);
        Assert.Equal(7, clips.Count);
        Assert.Equal(ring, clips[0].ItemText);
        Assert.Equal("Doom Loop", clips[0].Label);
        Assert.Equal("Rings", clips[0].Detail);
        Assert.Equal(charm, clips[1].ItemText);
        Assert.Equal(flask, clips[2].ItemText);
        Assert.Equal("", clips[3].ItemText);
        Assert.Equal("hello world", clips[3].Label);
        Assert.Equal("11 chars", clips[3].Detail);
        Assert.Equal("", clips[4].ItemText);
        Assert.Equal("", clips[5].ItemText);
        Assert.Equal("", clips[6].ItemText);
    }

    [Fact]
    public void Staged_item_text_is_bounded_to_16_kib_utf8_bytes()
    {
        const string prefix = "Item Class: Wands\nRarity: Rare\nBoundary Wand\nDriftwood Wand\n--------\n";
        int prefixBytes = Encoding.UTF8.GetByteCount(prefix);
        string atCap = prefix + new string('a', StagingManager.MaxItemTextBytes - prefixBytes);
        string overCap = atCap + "b";
        string multibyteOverCap = prefix + new string(
            '\u00e9',
            ((StagingManager.MaxItemTextBytes - prefixBytes) / 2) + 1);
        Assert.Equal(16 * 1024, StagingManager.MaxItemTextBytes);
        Assert.Equal(StagingManager.MaxItemTextBytes, Encoding.UTF8.GetByteCount(atCap));
        Assert.True(multibyteOverCap.Length < StagingManager.MaxItemTextBytes);
        Assert.True(Encoding.UTF8.GetByteCount(multibyteOverCap) > StagingManager.MaxItemTextBytes);

        var staging = new StagingManager(new ScreenConfig { MaxStagedClips = 10 });
        staging.AddClipboard(atCap);
        staging.AddClipboard(overCap);
        staging.AddClipboard(multibyteOverCap);

        (_, IReadOnlyList<StagedItemInfo> clips) = staging.ListItems();

        Assert.Equal(atCap, clips[0].ItemText);
        Assert.Equal("", clips[1].ItemText);
        Assert.Equal("", clips[2].ItemText);
    }

    [Fact]
    public void Staged_item_text_survives_projection_and_snapshot_cloning_without_aliasing()
    {
        string itemText = EquippableText("Rings", "Rare", "Doom Loop", "Sapphire Ring", "Item Level: 21");
        var staging = new StagingManager(new ScreenConfig());
        staging.AddClipboard(itemText);
        (IReadOnlyList<StagedItemInfo> images, IReadOnlyList<StagedItemInfo> clips) = staging.ListItems();
        StagedItemInfo sourceClip = Assert.Single(clips);
        Assert.Equal(itemText, sourceClip.ItemText);

        StagedItemInfo directClone = SnapshotBuilder.CloneStagedItem(sourceClip);
        Assert.NotSame(sourceClip, directClone);
        Assert.Equal(itemText, directClone.ItemText);
        StagedItemInfo mutated = sourceClip with { ItemText = "mutated" };
        Assert.Equal("mutated", mutated.ItemText);
        Assert.Equal(itemText, directClone.ItemText);

        var bus = new UiEventBus();
        var context = new QueuedSynchronizationContext();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, context);
        context.RunAll();
        events.Clear();

        var sourceItems = new List<StagedItemInfo> { sourceClip };
        bus.EmitStaging(new StagingState
        {
            Images = [.. images],
            Clips = sourceItems,
            TtlSeconds = 90.0,
        });
        sourceItems.Clear();
        context.RunAll();

        UiStagingEvent stagingEvent = Assert.IsType<UiStagingEvent>(Assert.Single(events));
        Assert.Equal(itemText, Assert.Single(stagingEvent.Staging.Clips).ItemText);
        UiSnapshot snapshot = bus.GetSnapshot();
        StagedItemInfo snapshotClip = Assert.Single(snapshot.Staging.Clips);
        Assert.Equal(itemText, snapshotClip.ItemText);
        Assert.NotSame(sourceClip, snapshotClip);
        Assert.NotSame(stagingEvent.Staging.Clips[0], snapshotClip);
        Assert.Equal(itemText, SnapshotBuilder.Clone(snapshot).Staging.Clips[0].ItemText);
        StagedItemInfo changedSource = snapshotClip with { ItemText = "changed" };
        Assert.Equal("changed", changedSource.ItemText);
        Assert.Equal(itemText, bus.GetSnapshot().Staging.Clips[0].ItemText);
    }

    [Fact]
    public void Emit_profiles_updated_updates_only_profiles_and_emits_one_cloned_event()
    {
        var initial = new UiSnapshot
        {
            State = UiState.Ready,
            ActiveProfile = "poe2",
            Profiles = [new ProfileSummary { Key = "poe2", DisplayName = "Path of Exile 2" }],
            TurnCount = 4,
            MaxTurns = 20,
            SessionRestored = new UiSessionRestoredInfo
            {
                SessionId = "s1",
                Title = "Session",
                UpdatedAt = "2026-12-18T00:00:00Z",
                TurnCount = 1,
            },
        };
        var bus = new UiEventBus(initial);
        bus.EmitTranscript("t1", "hello", PttMode.Voice, []);
        bus.EmitStaging(new StagingState
        {
            Clips =
            [
                new StagedItemInfo
                {
                    Id = "clip-1",
                    Kind = "clipboard",
                    Label = "clip",
                    TtlRemainingS = 60.0,
                    ItemText = "item-text",
                },
            ],
            TtlSeconds = 90.0,
        });
        bus.EmitContextUsage(new ContextUsageInfo { TotalTokens = 321, Model = "gemini-4-neon-low" });
        bus.EmitWarmup(new WarmupProgress
        {
            Steps = [new WarmupStepInfo { Id = "cuda", Label = "CUDA", State = WarmupStepState.Done }],
        });
        bus.EmitCompaction(
            new CompactionState { Status = "idle", LastOutcome = "done" },
            marker: new CompactionMarker { AfterTurnId = "t1", At = 1.0, Reason = "manual" });
        UiSnapshot before = bus.GetSnapshot();

        var context = new QueuedSynchronizationContext();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, context);
        context.RunAll();
        events.Clear();

        ProfileSummary[] profiles =
        [
            new ProfileSummary
            {
                Key = "poe2",
                DisplayName = "Path of Exile 2 (edited)",
                PromptFile = "profiles/poe2.md",
                GearFile = "profiles/poe2_gear.md",
            },
            new ProfileSummary { Key = "souls", DisplayName = "Souls / Action" },
        ];
        bus.EmitProfilesUpdated(profiles);
        profiles[0] = new ProfileSummary { Key = "mutated", DisplayName = "Mutated" };
        context.RunAll();

        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Equal(["poe2", "souls"], snapshot.Profiles.Select(profile => profile.Key).ToList());
        Assert.Equal("Path of Exile 2 (edited)", snapshot.Profiles[0].DisplayName);
        Assert.Equal(before.ActiveProfile, snapshot.ActiveProfile);
        Assert.Equal(before.TurnCount, snapshot.TurnCount);
        Assert.Equal(before.MaxTurns, snapshot.MaxTurns);
        Assert.Equal("hello", Assert.Single(snapshot.Turns).Question);
        StagedItemInfo clip = Assert.Single(snapshot.Staging.Clips);
        Assert.Equal("clip-1", clip.Id);
        Assert.Equal("item-text", clip.ItemText);
        Assert.Equal(321, snapshot.ContextUsage!.TotalTokens);
        Assert.Equal("gemini-4-neon-low", snapshot.ContextUsage.Model);
        WarmupStepInfo warmupStep = Assert.Single(snapshot.Warmup!.Steps);
        Assert.Equal("CUDA", warmupStep.Label);
        Assert.Equal("t1", Assert.Single(snapshot.CompactionMarkers).AfterTurnId);
        Assert.Equal("s1", snapshot.SessionRestored!.SessionId);
        Assert.NotEmpty(snapshot.Compaction.Status);
        Assert.Equal("done", snapshot.Compaction.LastOutcome);

        UiProfilesUpdatedEvent evt = Assert.IsType<UiProfilesUpdatedEvent>(Assert.Single(events));
        Assert.Equal(["poe2", "souls"], evt.Profiles.Select(profile => profile.Key).ToList());
        Assert.Equal("Path of Exile 2 (edited)", evt.Profiles[0].DisplayName);
        Assert.Equal("profiles/poe2.md", evt.Profiles[0].PromptFile);
        Assert.Equal("profiles/poe2_gear.md", evt.Profiles[0].GearFile);
        Assert.NotSame(snapshot.Profiles, evt.Profiles);
        Assert.NotSame(snapshot.Profiles[0], evt.Profiles[0]);
        Assert.Throws<ArgumentNullException>(() => bus.EmitProfilesUpdated(null!));
    }

    [Fact]
    public void Emit_profile_changed_and_session_reset_keep_existing_clear_semantics()
    {
        var bus = new UiEventBus(new UiSnapshot
        {
            State = UiState.Ready,
            ActiveProfile = "poe2",
            SessionRestored = new UiSessionRestoredInfo { SessionId = "s1", Title = "Session" },
        });
        bus.EmitTranscript("t1", "hello", PttMode.Voice, []);
        bus.EmitStaging(new StagingState
        {
            Clips =
            [
                new StagedItemInfo
                {
                    Id = "clip-1",
                    Kind = "clipboard",
                    TtlRemainingS = 60.0,
                    ItemText = "item",
                },
            ],
            TtlSeconds = 90.0,
        });
        bus.EmitContextUsage(new ContextUsageInfo { TotalTokens = 100 });
        bus.EmitWarmup(new WarmupProgress
        {
            Steps = [new WarmupStepInfo { Id = "cuda", Label = "CUDA", State = WarmupStepState.Done }],
        });
        bus.EmitCompaction(
            new CompactionState { Status = "idle" },
            marker: new CompactionMarker { AfterTurnId = "t1", At = 1.0, Reason = "manual" });

        bus.EmitProfileChanged("general", [new ProfileSummary { Key = "general", DisplayName = "General" }], 0, 12);
        UiSnapshot afterProfile = bus.GetSnapshot();
        Assert.Equal("general", afterProfile.ActiveProfile);
        Assert.Equal(["general"], afterProfile.Profiles.Select(profile => profile.Key).ToList());
        Assert.Empty(afterProfile.Turns);
        Assert.Empty(afterProfile.CompactionMarkers);
        Assert.Null(afterProfile.ContextUsage);
        Assert.Null(afterProfile.Warmup);
        Assert.Null(afterProfile.SessionRestored);
        Assert.Single(afterProfile.Staging.Clips);

        bus.EmitTranscript("t2", "again", PttMode.Voice, []);
        bus.EmitContextUsage(new ContextUsageInfo { TotalTokens = 200 });
        bus.EmitWarmup(new WarmupProgress
        {
            Steps = [new WarmupStepInfo { Id = "cuda", Label = "CUDA", State = WarmupStepState.Done }],
        });
        bus.EmitError(new UiErrorInfo { Code = "E", Title = "Error", Message = "Boom" });
        bus.EmitSessionReset(0, 15);
        UiSnapshot afterReset = bus.GetSnapshot();
        Assert.Empty(afterReset.Turns);
        Assert.Equal(0, afterReset.TurnCount);
        Assert.Equal(15, afterReset.MaxTurns);
        Assert.Null(afterReset.Error);
        Assert.Null(afterReset.ContextUsage);
        Assert.Null(afterReset.Warmup);
        Assert.Null(afterReset.SessionRestored);
        Assert.Empty(afterReset.Staging.Clips);
        Assert.Equal(90.0, afterReset.Staging.TtlSeconds);
    }

    [Fact]
    public async Task New_default_interface_members_keep_legacy_fakes_compiling_and_safe()
    {
        IOrchestrator orchestrator = new LegacyOrchestrator();
        GearSaveResult result = await orchestrator.SaveGearFromTextAsync("Item Class: Rings");
        Assert.False(result.Saved);
        Assert.Equal("Gear save is not supported by this orchestrator.", result.Error);
        Assert.Equal("", result.Slot);
        Assert.Equal("", result.ItemName);
        Assert.False(result.Replaced);

        GearSaveResult clipboardResult = await orchestrator.SaveGearFromClipboardAsync();
        Assert.False(clipboardResult.Saved);
        Assert.Equal("Gear save is not supported by this orchestrator.", clipboardResult.Error);

        IMemoryService memory = new FakeMemory();
        memory.RegisterProfile(new GameProfile("custom", "Custom"));
        memory.UnregisterProfile("custom");

        IGuideService guides = new LegacyGuides();
        guides.SyncManualPrompt("poe2", "# Prompt");

        IUiEventSink sink = new FakeSink();
        sink.EmitProfilesUpdated([new ProfileSummary { Key = "poe2", DisplayName = "Path of Exile 2" }]);
    }

    [Fact]
    public void Wave1_models_expose_spec_defaults_and_derived_values()
    {
        var stage = new ActiveBuildStageInfo();
        Assert.Equal("", stage.StageId);
        Assert.Equal("", stage.StageTitle);
        Assert.Equal("", stage.Bucket);
        Assert.Equal("", stage.MatchReason);
        Assert.Empty(stage.Highlights);
        Assert.Equal("", stage.NextMilestone);

        var stageWithValues = new ActiveBuildStageInfo
        {
            StageId = "act-2",
            StageTitle = "Act 2",
            Bucket = "act2",
            MatchReason = "Act 2 \u00b7 Area 21",
            Highlights = ["Goal: Detail"],
            NextMilestone = "Act 3",
        };
        Assert.Equal("act-2", stageWithValues.StageId);
        Assert.Equal("Act 2", stageWithValues.StageTitle);
        Assert.Equal("act2", stageWithValues.Bucket);
        Assert.Equal("Act 2 \u00b7 Area 21", stageWithValues.MatchReason);
        Assert.Equal(["Goal: Detail"], stageWithValues.Highlights);
        Assert.Equal("Act 3", stageWithValues.NextMilestone);

        Assert.Equal(0, (int)GearDiffDirection.Neutral);
        Assert.Equal(1, (int)GearDiffDirection.Up);
        Assert.Equal(2, (int)GearDiffDirection.Down);
        var delta = new GearStatDelta();
        Assert.Equal("", delta.Label);
        Assert.Equal(0.0, delta.EquippedValue);
        Assert.Equal(0.0, delta.CandidateValue);
        Assert.Equal("", delta.EquippedText);
        Assert.Equal("", delta.CandidateText);
        Assert.Equal("", delta.DeltaText);
        Assert.Equal(GearDiffDirection.Neutral, delta.Direction);

        var emptyComparison = new GearComparisonResult();
        Assert.Equal("", emptyComparison.Slot);
        Assert.Equal("", emptyComparison.CandidateName);
        Assert.Equal("", emptyComparison.CandidateBaseType);
        Assert.Equal("", emptyComparison.CandidateRarity);
        Assert.Null(emptyComparison.EquippedName);
        Assert.Null(emptyComparison.EquippedBaseType);
        Assert.Null(emptyComparison.EquippedRarity);
        Assert.Equal("", emptyComparison.EquippedSlot);
        Assert.Null(emptyComparison.CandidateItemLevel);
        Assert.Null(emptyComparison.EquippedItemLevel);
        Assert.Empty(emptyComparison.StatDeltas);
        Assert.Empty(emptyComparison.AddedMods);
        Assert.Empty(emptyComparison.RemovedMods);
        Assert.False(emptyComparison.HasEquipped);
        Assert.Equal(0, emptyComparison.UpgradeCount);
        Assert.Equal(0, emptyComparison.DowngradeCount);

        var mixedComparison = new GearComparisonResult
        {
            EquippedName = "Gale Crown",
            StatDeltas =
            [
                new GearStatDelta { Direction = GearDiffDirection.Up },
                new GearStatDelta { Direction = GearDiffDirection.Down },
                new GearStatDelta { Direction = GearDiffDirection.Neutral },
                new GearStatDelta { Direction = GearDiffDirection.Up },
            ],
        };
        Assert.True(mixedComparison.HasEquipped);
        Assert.Equal(2, mixedComparison.UpgradeCount);
        Assert.Equal(1, mixedComparison.DowngradeCount);

        var template = new ProfileTemplate();
        Assert.Equal("", template.Id);
        Assert.Equal("", template.Label);
        Assert.Equal("", template.Description);
        Assert.Equal("", template.DefaultDisplayName);
        Assert.Equal("", template.DefaultKey);
        Assert.Equal("generic", template.MemorySchema);
        Assert.Equal("", template.WhisperPrompt);
        Assert.Equal("", template.StarterPrompt);

        var record = new ProfileRecord();
        Assert.Equal("", record.Key);
        Assert.Equal("", record.DisplayName);
        Assert.Equal("generic", record.MemorySchema);
        Assert.Equal("", record.PromptFile);
        Assert.Equal("", record.GearFile);
        Assert.False(record.IsActive);
        Assert.Equal("Generic", record.SchemaLabel);
        Assert.Equal("PoE2", (record with { MemorySchema = "poe2" }).SchemaLabel);
        Assert.Equal("PoE2", (record with { MemorySchema = "PoE2" }).SchemaLabel);
        Assert.Equal("Generic", (record with { MemorySchema = "generic" }).SchemaLabel);

        var promptSnapshot = new ProfilePromptSnapshot();
        Assert.Equal("", promptSnapshot.Key);
        Assert.Equal("", promptSnapshot.DisplayName);
        Assert.Equal("", promptSnapshot.PromptFile);
        Assert.Equal("", promptSnapshot.Content);

        var create = new ProfileCreateRequest();
        Assert.Equal("", create.DisplayName);
        Assert.Equal("", create.Key);
        Assert.Equal("general", create.TemplateId);
        Assert.Equal("", create.MemorySchema);
        Assert.Equal("", create.PromptContent);
        Assert.False(create.Activate);

        var duplicate = new ProfileDuplicateRequest();
        Assert.Equal("", duplicate.SourceKey);
        Assert.Equal("", duplicate.Key);
        Assert.Equal("", duplicate.DisplayName);
        Assert.False(duplicate.Activate);

        var update = new ProfileUpdateRequest();
        Assert.Null(update.DisplayName);
        Assert.Null(update.PromptContent);

        var deleted = new ProfileDeleteResult();
        Assert.Equal("", deleted.DeletedKey);
        Assert.Equal("", deleted.ActiveProfileKey);
        Assert.False(deleted.PromptFileDeleted);
        Assert.Equal(0, deleted.RemainingCount);

        var validation = new ProfileValidationException("Bad key");
        Assert.Equal("Bad key", validation.Message);
        var inner = new InvalidOperationException("inner");
        var wrapped = new ProfileValidationException("Bad profile", inner);
        Assert.Equal("Bad profile", wrapped.Message);
        Assert.Same(inner, wrapped.InnerException);

        var profiles = new List<ProfileSummary> { new() { Key = "a" } };
        var updatedEvent = new UiProfilesUpdatedEvent(profiles);
        Assert.Same(profiles, updatedEvent.Profiles);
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

    private sealed class LegacyOrchestrator : IOrchestrator
    {
        public CopilotOrchestratorSnapshot Snapshot { get; } = new();

        public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

        public Task HandlePttAsync(PttEvent evt) => Task.CompletedTask;

        public Task HandleActionAsync(ActionEvent evt) => Task.CompletedTask;

        public int StageClipboardText(string text) => 0;

        public bool RemoveStagedItem(string itemId) => false;

        public void ClearStaging()
        {
        }

        public StagingState GetStagingState() => new();

        public IReadOnlyList<GearSlotInfo> GetGearSlots() => [];

        public Task<string> RequestCompactionAsync(CompactionReason reason, string when = "now") =>
            Task.FromResult(CompactOutcomes.Skipped);

        public Task<GameProfile> SwitchProfileToAsync(string key) =>
            Task.FromResult(new GameProfile(key, key));

        public Task ResetSessionAsync() => Task.CompletedTask;

        public Task StopSpeakingAsync() => Task.CompletedTask;

        public Task CancelCurrentTurnAsync() => Task.CompletedTask;

        public Task ReloadProfilePromptAsync(string key, string content) => Task.CompletedTask;

        public void HandleBackendRecycle(string reason)
        {
        }

        public Task CloseAsync() => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class LegacyGuides : IGuideService
    {
        public IReadOnlyList<GuideSummary> List(string profileKey) => [];

        public Task<GuideMutation> CreateAsync(string profileKey, GuideWritePayload payload) =>
            throw new NotSupportedException();

        public Task<GuideMutation> UpdateAsync(string profileKey, string guideId, GuideWritePayload payload) =>
            throw new NotSupportedException();

        public Task<GuideMutation> ActivateAsync(string profileKey, string guideId) =>
            throw new NotSupportedException();

        public Task<GuideMutation> DeleteAsync(string profileKey, string guideId) =>
            throw new NotSupportedException();
    }
}
