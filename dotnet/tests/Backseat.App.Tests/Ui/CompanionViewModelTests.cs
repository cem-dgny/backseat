using System.IO;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Memory;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class CompanionViewModelTests
{
    private static FakeProviderDetector AllProvidersInstalled()
    {
        var detector = new FakeProviderDetector();
        foreach (string key in new[]
                 {
                     LlmProviderCatalog.Agy,
                     LlmProviderCatalog.Claude,
                     LlmProviderCatalog.Codex,
                     LlmProviderCatalog.Pi,
                 })
        {
            detector.Map[key] = new ProviderAvailability(key, key, true, "path", "Installed");
        }

        return detector;
    }

    private static (CompanionViewModel Vm, FakeProfileDocumentService Profiles, List<string> GearCalls, List<int> GuideCalls) CreateHarness(
        Func<string, Task<ProfileDocument>>? onGet = null,
        ICliProviderDetector? providerDetector = null,
        Action? onNavigateCharacterHandoff = null)
    {
        var profiles = new FakeProfileDocumentService { OnGet = onGet };
        var gearCalls = new List<string>();
        var guideCalls = new List<int>();
        var vm = new CompanionViewModel(
            new ImmediateUiDispatcher(),
            profiles,
            () => guideCalls.Add(1),
            slot => gearCalls.Add(slot),
            providerDetector: providerDetector ?? AllProvidersInstalled(),
            onNavigateCharacterHandoff: onNavigateCharacterHandoff);
        return (vm, profiles, gearCalls, guideCalls);
    }

    [Fact]
    public async Task Build_notes_show_loading_loaded_highlights_and_subtitle()
    {
        var gate = new TaskCompletionSource<ProfileDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
        (CompanionViewModel vm, FakeProfileDocumentService profiles, _, _) = CreateHarness(_ => gate.Task);

        Assert.True(vm.ShowNoSnapshotText);
        Assert.Equal("No build notes loaded yet.", vm.BuildNoSnapshotText);

        UiSnapshot snapshot = LiveTestData.Ready();
        vm.ApplySnapshot(snapshot);

        Assert.Equal(["poe2"], profiles.RequestedKeys);
        Assert.True(vm.IsBuildLoading);
        Assert.Equal("Loading build notes...", vm.BuildLoadingText);
        Assert.False(vm.ShowNoSnapshotText);
        Assert.Equal("Path of Exile 2", vm.BuildNotesSubtitle);
        Assert.DoesNotContain("profiles/", vm.BuildNotesSubtitle, StringComparison.Ordinal);
        Assert.Equal("Path of Exile 2", vm.ActiveProfileDisplayName);
        Assert.Equal("poe2", vm.ActiveProfileKey);
        Assert.False(vm.HasBuildHighlights);

        gate.SetResult(new ProfileDocument
        {
            Key = "poe2",
            DisplayName = "Path of Exile 2",
            PromptFile = "C:/repo/profiles/poe2.md",
            Content = "## Act 1\n- **Spell**: Fireball\n- **Gear**: Rare wand",
        });
        await vm.BuildNotesLoadTask;

        Assert.False(vm.IsBuildLoading);
        Assert.False(vm.HasBuildError);
        Assert.True(vm.HasBuildHighlights);
        Assert.False(vm.ShowNoBuildHighlights);
        BuildHighlightViewModel highlight = Assert.Single(vm.BuildHighlights);
        Assert.Equal("Act 1", highlight.Heading);
        Assert.Equal(["Spell: Fireball", "Gear: Rare wand"], highlight.Bullets);
    }

    [Fact]
    public async Task Build_notes_empty_content_shows_empty_message()
    {
        (CompanionViewModel vm, _, _, _) = CreateHarness(_ =>
            Task.FromResult(new ProfileDocument { Key = "poe2", Content = string.Empty }));

        vm.ApplySnapshot(LiveTestData.Ready());
        await vm.BuildNotesLoadTask;

        Assert.False(vm.IsBuildLoading);
        Assert.False(vm.HasBuildError);
        Assert.False(vm.HasBuildHighlights);
        Assert.True(vm.ShowNoBuildHighlights);
        Assert.Equal("No build notes in this profile. Open Build Guide to add notes.", vm.BuildEmptyText);
    }

    [Fact]
    public async Task Build_notes_error_shows_message_and_retry_reloads()
    {
        int calls = 0;
        (CompanionViewModel vm, FakeProfileDocumentService profiles, _, _) = CreateHarness(_ =>
        {
            calls++;
            if (calls == 1)
            {
                return Task.FromException<ProfileDocument>(new InvalidOperationException("disk full"));
            }

            return Task.FromResult(new ProfileDocument
            {
                Key = "poe2",
                Content = "## Act 1\n- **Spell**: Fireball",
            });
        });

        vm.ApplySnapshot(LiveTestData.Ready());
        await vm.BuildNotesLoadTask;

        Assert.True(vm.HasBuildError);
        Assert.Equal("Could not load build notes. disk full", vm.BuildErrorText);
        Assert.False(vm.IsBuildLoading);
        Assert.False(vm.HasBuildHighlights);
        Assert.False(vm.ShowNoBuildHighlights);
        Assert.Equal(1, calls);

        vm.RetryBuildNotesCommand.Execute(null);
        await vm.BuildNotesLoadTask;

        Assert.Equal(2, calls);
        Assert.Equal(2, profiles.RequestedKeys.Count);
        Assert.False(vm.HasBuildError);
        Assert.True(vm.HasBuildHighlights);
    }

    [Fact]
    public void Build_guide_and_trusted_site_copy_switch_live_between_poe2_and_chess()
    {
        (CompanionViewModel vm, _, _, _) = CreateHarness(_ =>
            Task.FromResult(new ProfileDocument { Key = "poe2", Content = string.Empty }));
        var changed = new List<string?>();
        var trustedChanged = new List<string?>();
        vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
        vm.TrustedLinks.PropertyChanged += (_, args) => trustedChanged.Add(args.PropertyName);

        UiSnapshot poe2 = LiveTestData.Ready() with
        {
            ActiveProfile = "poe2",
            Profiles = [new ProfileSummary { Key = "poe2", DisplayName = "Path of Exile 2" }],
            Memory = new MemoryView { Profile = "poe2", SchemaKey = "poe2" },
        };
        vm.ApplySnapshot(poe2);
        Assert.True(vm.IsPoe2Profile);
        Assert.Equal(
            "Your active leveling or endgame guide. Backseat checks this before answering gem, passive, or gear questions.",
            vm.BuildGuideIntroText);
        Assert.Equal(
            "Your active leveling or endgame guide that Backseat checks before giving build advice.",
            vm.BuildGuideRowTooltip);
        Assert.Equal("Open full guide", vm.BuildGuideActionLabel);
        Assert.Equal("Open Build Guide", vm.BuildGuideActionToolTip);
        Assert.Equal("No build notes in this profile. Open Build Guide to add notes.", vm.BuildEmptyText);
        Assert.Equal("e.g. poe2db.tw", vm.TrustedLinks.NewSiteUrlPlaceholder);

        changed.Clear();
        UiSnapshot chess = poe2 with
        {
            ActiveProfile = "chess",
            Profiles = [new ProfileSummary { Key = "chess", DisplayName = "Chess" }],
            Memory = new MemoryView { Profile = "chess", SchemaKey = "generic" },
        };
        vm.ApplySnapshot(chess);
        Assert.False(vm.IsPoe2Profile);
        Assert.Contains("Strategy notes", vm.BuildGuideIntroText, StringComparison.Ordinal);
        Assert.Contains("Strategy notes", vm.BuildGuideRowTooltip, StringComparison.Ordinal);
        Assert.Equal("Open profile notes", vm.BuildGuideActionLabel);
        Assert.Equal("Open profile notes", vm.BuildGuideActionToolTip);
        Assert.Equal(
            "Strategy notes are not saved in this profile yet. Open profile notes to add notes.",
            vm.BuildEmptyText);
        Assert.Equal("e.g. wiki.example.com", vm.TrustedLinks.NewSiteUrlPlaceholder);
        Assert.Contains(nameof(CompanionViewModel.IsPoe2Profile), changed);
        Assert.Contains(nameof(CompanionViewModel.BuildGuideIntroText), changed);
        Assert.Contains(nameof(CompanionViewModel.BuildGuideRowTooltip), changed);
        Assert.Contains(nameof(CompanionViewModel.BuildGuideActionLabel), changed);
        Assert.Contains(nameof(CompanionViewModel.BuildGuideActionToolTip), changed);
        Assert.Contains(nameof(CompanionViewModel.BuildEmptyText), changed);
        Assert.Contains(nameof(TrustedResourceLinksViewModel.NewSiteUrlPlaceholder), trustedChanged);
        foreach (string text in new[]
                 {
                     vm.BuildGuideIntroText,
                     vm.BuildGuideRowTooltip,
                     vm.BuildGuideActionLabel,
                     vm.BuildGuideActionToolTip,
                     vm.BuildEmptyText,
                     vm.TrustedLinks.NewSiteUrlPlaceholder,
                 })
        {
            Assert.DoesNotContain("gem", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("passive", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("gear", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("poe2db.tw", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain('\u2014', text);
        }

        changed.Clear();
        vm.ApplySnapshot(poe2);
        Assert.True(vm.IsPoe2Profile);
        Assert.Equal(
            "Your active leveling or endgame guide. Backseat checks this before answering gem, passive, or gear questions.",
            vm.BuildGuideIntroText);
        Assert.Equal("e.g. poe2db.tw", vm.TrustedLinks.NewSiteUrlPlaceholder);
        Assert.Contains(nameof(CompanionViewModel.BuildGuideIntroText), changed);
    }

    [Fact]
    public async Task Profile_change_reloads_and_ignores_stale_response()
    {
        var first = new TaskCompletionSource<ProfileDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<ProfileDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
        (CompanionViewModel vm, FakeProfileDocumentService profiles, _, _) = CreateHarness(key =>
            key == "poe2" ? first.Task : second.Task);

        UiSnapshot poe = LiveTestData.Ready() with
        {
            Profiles =
            [
                new ProfileSummary { Key = "poe2", DisplayName = "Path of Exile 2", PromptFile = "C:/repo/profiles/poe2.md" },
                new ProfileSummary { Key = "general", DisplayName = "General Gaming", PromptFile = "C:/repo/profiles/general.md" },
            ],
        };
        vm.ApplySnapshot(poe);
        Assert.Equal(["poe2"], profiles.RequestedKeys);

        vm.ApplySnapshot(poe with { ActiveProfile = "general" });
        Assert.Equal(["poe2", "general"], profiles.RequestedKeys);
        Assert.Equal("General Gaming", vm.BuildNotesSubtitle);
        Assert.DoesNotContain("profiles/", vm.BuildNotesSubtitle, StringComparison.Ordinal);

        second.SetResult(new ProfileDocument
        {
            Key = "general",
            Content = "## Act 1\n- **General**: Keep moving",
        });
        await vm.BuildNotesLoadTask;
        Assert.True(vm.HasBuildHighlights);
        Assert.Equal("Act 1", vm.BuildHighlights[0].Heading);

        first.SetResult(new ProfileDocument
        {
            Key = "poe2",
            Content = "## Act 1\n- **Stale**: Should be ignored",
        });
        await Task.Yield();

        Assert.Equal("General Gaming", vm.ActiveProfileDisplayName);
        Assert.Equal("General: Keep moving", Assert.Single(vm.BuildHighlights[0].Bullets));
    }

    [Fact]
    public void Gear_summary_empty_hint_and_occupied_rows_update_from_snapshot()
    {
        (CompanionViewModel vm, _, List<string> gearCalls, _) = CreateHarness();

        vm.ApplySnapshot(LiveTestData.Ready());
        Assert.True(vm.IsGearEmpty);
        Assert.Equal("0 of 17 saved", vm.GearSummaryText);
        Assert.Empty(vm.OccupiedGear);
        vm.OpenCharacterGearCommand.Execute(null);
        Assert.Equal([string.Empty], gearCalls);
        gearCalls.Clear();

        UiSnapshot populated = LiveTestData.Ready() with
        {
            GearSlots =
            [
                new GearSlotInfo { Slot = "Helmet", Occupied = true, Name = "Brimstone Crown", Rarity = "rare" },
                new GearSlotInfo { Slot = "Amulet", Occupied = true, Name = "Eye of Chayula", Rarity = "Unique" },
                new GearSlotInfo { Slot = "Ring 1", Occupied = false },
            ],
        };
        vm.ApplySnapshot(populated);

        Assert.False(vm.IsGearEmpty);
        Assert.True(vm.HasGear);
        Assert.Equal("2 of 3 saved", vm.GearSummaryText);
        Assert.Equal(2, vm.OccupiedGear.Count);
        Assert.Equal("Helmet", vm.OccupiedGear[0].Slot);
        Assert.Equal("Brimstone Crown", vm.OccupiedGear[0].Name);
        Assert.Equal("rare", vm.OccupiedGear[0].Rarity);
        Assert.Equal("Open Helmet in Gear Locker", vm.OccupiedGear[0].AutomationName);
        Assert.Equal("Open Amulet in Gear Locker", vm.OccupiedGear[1].AutomationName);

        vm.OccupiedGear[0].OpenCommand!.Execute(null);
        vm.OpenGearSlotCommand.Execute("Amulet");
        Assert.Equal(["Helmet", "Amulet"], gearCalls);
    }

    [Fact]
    public void Client_log_status_exposes_zone_area_character_and_level_for_poe2()
    {
        (CompanionViewModel vm, _, _, _) = CreateHarness();

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            ClientLog = new ClientLogState
            {
                Connected = true,
                Zone = "Clearfell",
                AreaLevel = 4,
                Character = "Mirelle",
                CharacterClass = "Witch",
                Level = 12,
                Path = "C:/Games/Path of Exile 2/Client.txt",
            },
        });

        Assert.True(vm.ShowClientLog);
        Assert.True(vm.IsClientConnected);
        Assert.Equal("Connected", vm.ClientStatusText);
        Assert.Equal("Clearfell", vm.Zone);
        Assert.Equal(4, vm.AreaLevel);
        Assert.Equal("Mirelle", vm.Character);
        Assert.Equal(12, vm.Level);
        Assert.Equal("Clearfell · Area 4 · Mirelle Lv 12", vm.ClientSummaryText);
        Assert.True(vm.HasClientSummary);
        Assert.Equal(string.Empty, vm.ClientDetailText);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            ActiveProfile = "general",
            Profiles =
            [
                new ProfileSummary { Key = "general", DisplayName = "General Gaming", PromptFile = "C:/repo/profiles/general.md" },
            ],
            ClientLog = new ClientLogState { Connected = false, Path = "C:/Client.txt" },
        });
        Assert.False(vm.ShowClientLog);
        Assert.False(vm.IsClientConnected);
        Assert.Equal("Not connected", vm.ClientStatusText);
        Assert.Equal(string.Empty, vm.ClientSummaryText);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            ClientLog = new ClientLogState { Connected = true, Path = "" },
        });
        Assert.Equal("Auto-detect pending", vm.ClientDetailText);
        Assert.True(vm.HasClientDetail);
    }

    [Fact]
    public void Handoff_summary_maps_reason_turns_goal_and_stale()
    {
        (CompanionViewModel vm, _, _, _) = CreateHarness();

        Assert.False(vm.HasHandoff);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Handoff = new HandoffInfo
            {
                Profile = "poe2",
                CreatedAt = "2026-12-17T10:05:00Z",
                TurnsSummarized = 2,
                Reason = CompactionReason.Manual,
                CurrentGoal = ["Upgrade the wand", "Reach maps"],
                Stale = false,
            },
        });

        Assert.True(vm.HasHandoff);
        Assert.False(vm.HandoffStale);
        Assert.False(vm.ShowStaleHandoffLink);
        Assert.Contains("Created 2026-12-17 10:05 UTC", vm.HandoffMetaText);
        Assert.Contains("after 2 turns", vm.HandoffMetaText);
        Assert.Contains("from the Compact button", vm.HandoffMetaText);
        Assert.Equal("Upgrade the wand", vm.HandoffGoalText);
        Assert.True(vm.HasHandoffGoal);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Handoff = new HandoffInfo
            {
                CreatedAt = "2026-12-17T10:05:00Z",
                TurnsSummarized = 1,
                Reason = CompactionReason.Voice,
                CurrentGoal = [],
                Stale = true,
            },
        });
        Assert.True(vm.HandoffStale);
        Assert.True(vm.ShowStaleHandoffLink);
        Assert.Contains("after 1 turn", vm.HandoffMetaText);
        Assert.Contains("by voice", vm.HandoffMetaText);
        Assert.Equal(string.Empty, vm.HandoffGoalText);
        Assert.False(vm.HasHandoffGoal);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Handoff = new HandoffInfo { Reason = CompactionReason.TurnLimit },
        });
        Assert.Equal("automatic", vm.HandoffReasonLabel);
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Handoff = new HandoffInfo { Reason = CompactionReason.Idle },
        });
        Assert.Equal("after idle time", vm.HandoffReasonLabel);

        vm.ApplySnapshot(LiveTestData.Ready());
        Assert.False(vm.HasHandoff);
        Assert.False(vm.ShowStaleHandoffLink);
        Assert.Equal(string.Empty, vm.HandoffMetaText);
    }

    [Fact]
    public void Provider_switcher_hidden_when_only_one_provider_installed_and_stale_handoff_link_tracks_state()
    {
        var single = new FakeProviderDetector();
        single.Map[LlmProviderCatalog.Agy] = new ProviderAvailability(
            LlmProviderCatalog.Agy,
            "Antigravity (agy)",
            true,
            "agy.exe",
            "Installed");
        int handoffCalls = 0;
        (CompanionViewModel vm, _, _, _) = CreateHarness(
            providerDetector: single,
            onNavigateCharacterHandoff: () => handoffCalls++);

        vm.ApplySnapshot(LiveTestData.Ready());
        Assert.Equal(1, vm.InstalledProviderCount);
        Assert.False(vm.ShowProviderSwitcher);
        Assert.False(vm.ShowStaleHandoffLink);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Engine = LiveTestData.ReadyEngine("sonnet", "") with { LlmProvider = "claude" },
        });
        Assert.True(vm.ShowProviderSwitcher);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Handoff = new HandoffInfo
            {
                Profile = "poe2",
                TurnsSummarized = 1,
                Reason = CompactionReason.Manual,
                CurrentGoal = ["Upgrade the wand"],
                Stale = false,
            },
        });
        Assert.False(vm.ShowStaleHandoffLink);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Handoff = new HandoffInfo
            {
                Profile = "poe2",
                TurnsSummarized = 1,
                Reason = CompactionReason.Manual,
                Stale = true,
            },
        });
        Assert.True(vm.ShowStaleHandoffLink);
        vm.OpenCharacterHandoffCommand.Execute(null);
        Assert.Equal(1, handoffCalls);

        var multi = AllProvidersInstalled();
        var other = new CompanionViewModel(
            new ImmediateUiDispatcher(),
            new FakeProfileDocumentService(),
            providerDetector: multi);
        other.ApplySnapshot(LiveTestData.Ready());
        Assert.Equal(4, other.InstalledProviderCount);
        Assert.True(other.ShowProviderSwitcher);
    }

    [Fact]
    public async Task Fallback_build_highlights_are_capped_to_four_bullets_total()
    {
        const string content = """
            ### Act 1
            - **Spell**: Fireball
            - **Gear**: Rare wand
            - **Aura**: Clarity

            #### Gear
            - **Helm**: Cap
            - **Ring**: Sapphire
            """;
        (CompanionViewModel vm, _, _, _) = CreateHarness(_ =>
            Task.FromResult(new ProfileDocument { Key = "poe2", Content = content }));

        vm.ApplySnapshot(LiveTestData.Ready());
        await vm.BuildNotesLoadTask;

        Assert.True(vm.ShowFallbackHighlights);
        Assert.Equal(CompanionViewModel.MaxFallbackBullets, vm.BuildHighlights.Sum(section => section.Bullets.Count));
        Assert.Equal(["Act 1", "Act 1 \u00b7 Gear"], vm.BuildHighlights.Select(section => section.Heading));
        Assert.Equal(
            ["Spell: Fireball", "Gear: Rare wand", "Aura: Clarity"],
            vm.BuildHighlights[0].Bullets);
        Assert.Equal(["Helm: Cap"], vm.BuildHighlights[1].Bullets);
    }

    [Fact]
    public void OpenGuidesCommand_invokes_navigation_callback()
    {
        (CompanionViewModel vm, _, _, List<int> guideCalls) = CreateHarness();
        vm.ApplySnapshot(LiveTestData.Ready());
        vm.OpenGuidesCommand.Execute(null);
        Assert.Single(guideCalls);
    }

    [Fact]
    public void Session_turns_and_context_usage_derive_copy_bands_and_clear()
    {
        (CompanionViewModel vm, _, _, _) = CreateHarness();
        var changed = new List<string>();
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
            {
                changed.Add(args.PropertyName);
            }
        };

        vm.ApplySnapshot(LiveTestData.Ready() with { TurnCount = 3, MaxTurns = 20 });
        Assert.Equal(3, vm.TurnCount);
        Assert.Equal(20, vm.MaxTurns);
        Assert.Equal("3 / 20 turns", vm.SessionTurnsText);
        Assert.False(vm.HasContextUsage);
        Assert.Null(vm.ContextUsage);
        Assert.Equal("No usage yet", vm.ContextUsageText);
        Assert.Equal("No token usage yet", vm.ContextUsageTooltip);
        Assert.Equal(0, vm.ContextUsagePercent);
        Assert.False(vm.ShowContextUsageBar);
        Assert.Equal(ContextUsageBand.Normal, vm.ContextUsageBand);

        changed.Clear();
        ContextUsageInfo normal = new()
        {
            InputTokens = 70_000,
            OutputTokens = 4_000,
            CacheReadTokens = 1_000,
            TotalTokens = 74_000,
            ContextWindowTokens = 100_000,
        };
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            TurnCount = 3,
            MaxTurns = 20,
            ContextUsage = normal,
        });
        Assert.True(vm.HasContextUsage);
        Assert.Equal("74k / 100k (74%)", vm.ContextUsageText);
        Assert.Equal(74, vm.ContextUsagePercent);
        Assert.True(vm.ShowContextUsageBar);
        Assert.Equal(ContextUsageBand.Normal, vm.ContextUsageBand);
        Assert.Equal(
            "Input: 70k\nOutput: 4k\nCache read: 1k\nWindow: 100k".Replace("\n", Environment.NewLine),
            vm.ContextUsageTooltip);
        Assert.Contains(nameof(CompanionViewModel.ContextUsage), changed);
        Assert.Contains(nameof(CompanionViewModel.ContextUsageText), changed);
        Assert.Contains(nameof(CompanionViewModel.ShowContextUsageBar), changed);
        Assert.Contains(nameof(CompanionViewModel.ContextUsageBand), changed);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            TurnCount = 3,
            MaxTurns = 20,
            ContextUsage = normal with { TotalTokens = 75_000 },
        });
        Assert.Equal(ContextUsageBand.Warning, vm.ContextUsageBand);
        Assert.Equal(75, vm.ContextUsagePercent);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            TurnCount = 3,
            MaxTurns = 20,
            ContextUsage = normal with { TotalTokens = 90_000 },
        });
        Assert.Equal(ContextUsageBand.Critical, vm.ContextUsageBand);
        Assert.Equal(90, vm.ContextUsagePercent);
        Assert.Equal("90k / 100k (90%)", vm.ContextUsageText);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            TurnCount = 3,
            MaxTurns = 20,
            ContextUsage = normal with { TotalTokens = 14_200, ContextWindowTokens = null },
        });
        Assert.Equal("14.2k tokens", vm.ContextUsageText);
        Assert.Equal("Window: Unknown", vm.ContextUsageTooltip.Split(Environment.NewLine)[^1]);
        Assert.Equal(0, vm.ContextUsagePercent);
        Assert.False(vm.ShowContextUsageBar);
        Assert.Equal(ContextUsageBand.Normal, vm.ContextUsageBand);

        vm.ApplySnapshot(LiveTestData.Ready() with { TurnCount = 4, MaxTurns = 0, ContextUsage = null });
        Assert.Equal("4 turns", vm.SessionTurnsText);
        Assert.False(vm.HasContextUsage);
        Assert.False(vm.ShowContextUsageBar);
        Assert.Equal("No usage yet", vm.ContextUsageText);
    }

    [Fact]
    public void Session_intro_tracks_auto_compact_threshold_and_off_state()
    {
        (CompanionViewModel vm, _, _, _) = CreateHarness();

        vm.ApplySnapshot(LiveTestData.Ready() with { MaxTurns = 20 });
        Assert.Equal(16, vm.AutoAtTurns);
        Assert.Equal(
            "Your active chat with Backseat. After 16 turns (or when you click Compact), Backseat summarizes older messages so replies stay fast.",
            vm.SessionIntroText);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            MaxTurns = 20,
            Compaction = LiveTestData.Compaction() with { AutoAtTurns = 24 },
        });
        Assert.Equal(24, vm.AutoAtTurns);
        Assert.Equal(
            "Your active chat with Backseat. After 24 turns (or when you click Compact), Backseat summarizes older messages so replies stay fast.",
            vm.SessionIntroText);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            MaxTurns = 20,
            Compaction = LiveTestData.Compaction() with { AutoAtTurns = 0 },
        });
        Assert.Equal(0, vm.AutoAtTurns);
        Assert.Equal(
            "Your active chat with Backseat. After 20 turns, Backseat starts a fresh chat. You can also click Compact to summarize manually.",
            vm.SessionIntroText);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            MaxTurns = 0,
            Compaction = LiveTestData.Compaction() with { AutoAtTurns = 0 },
        });
        Assert.Equal(0, vm.AutoAtTurns);
        Assert.Equal(
            "Your active chat with Backseat. Start a fresh chat anytime, or click Compact to summarize older messages.",
            vm.SessionIntroText);
    }

    [Fact]
    public void Model_options_include_curated_presets_and_synthetic_custom_value()
    {
        (CompanionViewModel vm, _, _, _) = CreateHarness();
        vm.ApplySnapshot(LiveTestData.Ready());

        Assert.Equal(LlmModelCatalog.ModelIds, vm.ModelOptions.Select(option => option.Value));
        Assert.Equal("gemini-4-neon-low", vm.ActiveModel);
        Assert.Equal("", vm.ActiveEffort);
        Assert.Equal("gemini-4-neon-low", vm.SelectedModel);
        Assert.Equal("Gemini Neon (Low) \u00b7 effort: Model default", vm.ModelSwitcherTooltip);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Engine = LiveTestData.ReadyEngine() with
            {
                LlmModel = "custom-future-model",
                LlmEffort = "high",
            },
        });

        Assert.Equal("custom-future-model", vm.ActiveModel);
        Assert.Equal("high", vm.ActiveEffort);
        Assert.Equal("custom-future-model", vm.SelectedModel);
        Assert.Equal("custom-future-model \u00b7 effort: High", vm.ModelSwitcherTooltip);
        SettingOption synthetic = vm.ModelOptions[^1];
        Assert.Equal("custom-future-model", synthetic.Value);
        Assert.Equal("custom-future-model", synthetic.Label);
        Assert.Equal(LlmModelCatalog.ModelOptions.Count + 1, vm.ModelOptions.Count);
    }

    [Fact]
    public async Task Selecting_model_preset_patches_only_model_and_selects_returned_model()
    {
        ConfigView updated = SettingsHarness.CreateConfig(view => view.Llm.Model = "gemini-4-neon-high");
        var profiles = new FakeProfileDocumentService();
        var config = new FakeConfigService(SettingsHarness.CreateConfig())
        {
            PatchHandler = patch =>
            {
                Assert.NotNull(patch.Llm);
                Assert.Null(patch.Llm!.Effort);
                Assert.Null(patch.Hotkeys);
                Assert.Null(patch.Audio);
                return Task.FromResult(new ConfigPatchResult { Config = updated, RestartRequired = [] });
            },
        };
        ToastService toasts = SettingsHarness.CreateToasts();
        try
        {
            var vm = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                profiles,
                config: config,
                toasts: toasts);
            vm.ApplySnapshot(LiveTestData.Ready());

            vm.SelectedModel = "gemini-4-neon-high";
            await vm.ModelSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));

            ConfigPatch sent = Assert.Single(config.Patches);
            Assert.Equal("gemini-4-neon-high", sent.Llm!.Model);
            Assert.Equal("gemini-4-neon-high", vm.SelectedModel);
            Assert.Equal("gemini-4-neon-high", vm.ActiveModel);
            Assert.Equal("Gemini Neon (High) \u00b7 effort: Model default", vm.ModelSwitcherTooltip);
            Assert.Empty(toasts.Toasts);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public async Task Model_switch_failure_reverts_selection_and_toasts_error()
    {
        var profiles = new FakeProfileDocumentService();
        var config = new FakeConfigService(SettingsHarness.CreateConfig())
        {
            PatchHandler = _ => Task.FromException<ConfigPatchResult>(new InvalidOperationException("agy missing")),
        };
        ToastService toasts = SettingsHarness.CreateToasts();
        try
        {
            var vm = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                profiles,
                config: config,
                toasts: toasts);
            vm.ApplySnapshot(LiveTestData.Ready());

            vm.SelectedModel = "gemini-4-neon-high";
            await vm.ModelSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Equal("gemini-4-neon-low", vm.SelectedModel);
            Assert.Equal("gemini-4-neon-low", vm.ActiveModel);
            Assert.Contains(
                toasts.Toasts,
                toast => toast.Message == "Could not switch model: agy missing" && toast.Kind == ToastKind.Error);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public async Task In_flight_model_switch_is_not_clobbered_by_snapshot_updates()
    {
        var pending = new TaskCompletionSource<ConfigPatchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var profiles = new FakeProfileDocumentService();
        var config = new FakeConfigService(SettingsHarness.CreateConfig())
        {
            PatchHandler = _ => pending.Task,
        };
        ToastService toasts = SettingsHarness.CreateToasts();
        try
        {
            var vm = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                profiles,
                config: config,
                toasts: toasts);
            vm.ApplySnapshot(LiveTestData.Ready());

            vm.SelectedModel = "gemini-4-neon-high";
            Assert.Equal("gemini-4-neon-high", vm.SelectedModel);
            await WaitUntilAsync(() => config.Patches.Count == 1);

            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                Engine = LiveTestData.ReadyEngine() with
                {
                    LlmModel = "gemini-4-neon-low",
                    LlmEffort = "high",
                },
            });

            Assert.Equal("gemini-4-neon-high", vm.SelectedModel);
            Assert.Equal("gemini-4-neon-low", vm.ActiveModel);
            Assert.Equal("high", vm.ActiveEffort);
            Assert.Contains(vm.ModelOptions, option => option.Value == "gemini-4-neon-high");

            pending.SetResult(new ConfigPatchResult
            {
                Config = SettingsHarness.CreateConfig(view =>
                {
                    view.Llm.Model = "gemini-4-neon-high";
                    view.Llm.Effort = "high";
                }),
                RestartRequired = [],
            });
            await vm.ModelSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Equal("gemini-4-neon-high", vm.ActiveModel);
            Assert.Equal("gemini-4-neon-high", vm.SelectedModel);
            Assert.Equal("Gemini Neon (High) \u00b7 effort: High", vm.ModelSwitcherTooltip);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public void Model_switch_without_config_service_reverts_to_active_model()
    {
        (CompanionViewModel vm, _, _, _) = CreateHarness();
        vm.ApplySnapshot(LiveTestData.Ready());

        vm.SelectedModel = "gemini-4-neon-high";

        Assert.Equal("gemini-4-neon-low", vm.SelectedModel);
        Assert.Equal("gemini-4-neon-low", vm.ActiveModel);
    }

    [Fact]
    public void Model_options_are_stable_across_snapshots_and_only_sync_synthetic_entry()
    {
        (CompanionViewModel vm, _, _, _) = CreateHarness();
        vm.ApplySnapshot(LiveTestData.Ready());
        SettingOption[] initial = vm.ModelOptions.ToArray();
        Assert.Equal(LlmModelCatalog.ModelOptions.Count, initial.Length);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            ContextUsage = new ContextUsageInfo { TotalTokens = 1000, ContextWindowTokens = 100_000 },
            Engine = LiveTestData.ReadyEngine("gemini-4-neon-low", "high"),
        });
        Assert.Equal(initial.Length, vm.ModelOptions.Count);
        for (int index = 0; index < initial.Length; index++)
        {
            Assert.Same(initial[index], vm.ModelOptions[index]);
        }

        UiSnapshot custom = LiveTestData.Ready() with
        {
            Engine = LiveTestData.ReadyEngine("custom-future-model", "low"),
        };
        vm.ApplySnapshot(custom);
        SettingOption synthetic = vm.ModelOptions[^1];
        Assert.Equal("custom-future-model", synthetic.Value);
        Assert.Equal(LlmModelCatalog.ModelOptions.Count + 1, vm.ModelOptions.Count);
        Assert.Same(initial[0], vm.ModelOptions[0]);

        vm.ApplySnapshot(custom with
        {
            Engine = LiveTestData.ReadyEngine("custom-future-model", "high"),
        });
        Assert.Same(synthetic, vm.ModelOptions[^1]);
        Assert.Equal(LlmModelCatalog.ModelOptions.Count + 1, vm.ModelOptions.Count);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Engine = LiveTestData.ReadyEngine("gemini-4-neon-low", "high"),
        });
        Assert.Equal(LlmModelCatalog.ModelOptions.Count, vm.ModelOptions.Count);
        Assert.DoesNotContain(vm.ModelOptions, option => option.Value == "custom-future-model");
        for (int index = 0; index < initial.Length; index++)
        {
            Assert.Same(initial[index], vm.ModelOptions[index]);
        }
    }

    [Fact]
    public async Task In_flight_switch_ignores_selector_reset_and_reselecting_active_restores()
    {
        var first = new TaskCompletionSource<ConfigPatchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<ConfigPatchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var profiles = new FakeProfileDocumentService();
        var config = new FakeConfigService(SettingsHarness.CreateConfig());
        int calls = 0;
        config.PatchHandler = _ =>
        {
            calls++;
            return calls == 1 ? first.Task : second.Task;
        };
        ToastService toasts = SettingsHarness.CreateToasts();
        try
        {
            var vm = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                profiles,
                config: config,
                toasts: toasts);
            vm.ApplySnapshot(LiveTestData.Ready());
            int activeModelNotifications = 0;
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(CompanionViewModel.ActiveModel))
                {
                    Interlocked.Increment(ref activeModelNotifications);
                }
            };

            vm.SelectedModel = "gemini-4-neon-high";
            Assert.Equal("gemini-4-neon-high", vm.SelectedModel);
            await WaitUntilAsync(() => config.Patches.Count == 1);
            vm.SelectedModel = null;
            Assert.Equal("gemini-4-neon-high", vm.SelectedModel);
            vm.SelectedModel = "";
            Assert.Equal("gemini-4-neon-high", vm.SelectedModel);

            vm.SelectedModel = "gemini-4-neon-low";
            Assert.Equal("gemini-4-neon-low", vm.SelectedModel);
            await WaitUntilAsync(() => config.Patches.Count == 2);
            Assert.Equal(2, config.Patches.Count);
            Assert.Equal("gemini-4-neon-high", config.Patches[0].Llm!.Model);
            Assert.Equal("gemini-4-neon-low", config.Patches[1].Llm!.Model);

            first.SetResult(new ConfigPatchResult
            {
                Config = SettingsHarness.CreateConfig(view => view.Llm.Model = "gemini-4-neon-high"),
                RestartRequired = [],
            });
            Assert.Equal("gemini-4-neon-low", vm.SelectedModel);
            Assert.Equal("gemini-4-neon-low", vm.ActiveModel);

            second.SetResult(new ConfigPatchResult
            {
                Config = SettingsHarness.CreateConfig(view => view.Llm.Model = "gemini-4-neon-low"),
                RestartRequired = [],
            });
            await vm.ModelSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.True(Volatile.Read(ref activeModelNotifications) > 0);
            Assert.Equal("gemini-4-neon-low", vm.SelectedModel);
            Assert.Equal("gemini-4-neon-low", vm.ActiveModel);
            Assert.Equal("Gemini Neon (Low) \u00b7 effort: Model default", vm.ModelSwitcherTooltip);
            Assert.Empty(toasts.Toasts);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public void Provider_options_and_tooltip_reflect_catalog_and_active_provider()
    {
        (CompanionViewModel vm, _, _, _) = CreateHarness();
        vm.ApplySnapshot(LiveTestData.Ready());

        Assert.Equal(
            LlmModelCatalog.ProviderOptions.Select(option => option.Value),
            vm.ProviderOptions.Select(option => option.Value));
        Assert.Equal(
            ["agy", "claude", "codex", "pi", "gemini", "openai", "openrouter", "local"],
            vm.ProviderOptions.Select(option => option.Value));
        Assert.Equal("agy", vm.ActiveProvider);
        Assert.Equal("agy", vm.SelectedProvider);
        Assert.Equal(
            "Switch Backseat provider live (active: Antigravity (agy))",
            vm.ProviderSwitcherTooltip);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Engine = LiveTestData.ReadyEngine("sonnet", "high") with { LlmProvider = "claude" },
        });

        Assert.Equal("claude", vm.ActiveProvider);
        Assert.Equal("claude", vm.SelectedProvider);
        Assert.Equal(
            "Switch Backseat provider live (active: Claude Code (claude))",
            vm.ProviderSwitcherTooltip);
        Assert.Equal(["sonnet", "opus", "fable"], vm.ModelOptions.Select(option => option.Value));
        Assert.Equal("Sonnet (latest) \u00b7 effort: High", vm.ModelSwitcherTooltip);
        Assert.EndsWith("\u00b7 Sonnet (latest)", vm.SessionRowValueText, StringComparison.Ordinal);
    }

    [Fact]
    public void Provider_aware_model_labels_use_each_provider_catalog()
    {
        var discovery = new FakeLlmModelDiscoveryService();
        discovery.SetCached(SettingsHarness.CreateDiscoverySnapshot(
            LlmProviderCatalog.Local,
            ("llama3.2:latest", "Llama 3.2")));
        var vm = new CompanionViewModel(
            new ImmediateUiDispatcher(),
            new FakeProfileDocumentService(),
            modelDiscovery: discovery);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Engine = LiveTestData.ReadyEngine("opencode-go/deepseek-v4.1-flash", "") with
            {
                LlmProvider = LlmProviderCatalog.Pi,
            },
        });
        Assert.Equal("DeepSeek V4.1 Flash \u00b7 effort: Model default", vm.ModelSwitcherTooltip);
        Assert.EndsWith("\u00b7 DeepSeek V4.1 Flash", vm.SessionRowValueText, StringComparison.Ordinal);
        Assert.False(vm.HasLocalModelHint);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Engine = LiveTestData.ReadyEngine("llama3.2:latest", "") with
            {
                LlmProvider = LlmProviderCatalog.Local,
            },
        });
        Assert.Equal("Llama 3.2 \u00b7 effort: Model default", vm.ModelSwitcherTooltip);
        Assert.EndsWith("\u00b7 Llama 3.2", vm.SessionRowValueText, StringComparison.Ordinal);
        Assert.False(vm.HasLocalModelHint);
        vm.Dispose();
    }

    [Fact]
    public void Companion_local_provider_with_missing_empty_or_errored_discovery_shows_settings_hint()
    {
        var discovery = new FakeLlmModelDiscoveryService();
        var companion = new CompanionViewModel(
            new ImmediateUiDispatcher(),
            new FakeProfileDocumentService(),
            modelDiscovery: discovery);
        UiSnapshot localSnapshot = LiveTestData.Ready() with
        {
            Engine = LiveTestData.ReadyEngine("", "") with
            {
                LlmProvider = LlmProviderCatalog.Local,
            },
        };

        // Already on Local with no discovery snapshot cached at all.
        companion.ApplySnapshot(localSnapshot);
        Assert.True(companion.HasLocalModelHint);
        Assert.Contains("Settings -> AI & Model", companion.LocalModelHint, StringComparison.Ordinal);
        Assert.Contains("Ollama or LM Studio", companion.LocalModelHint, StringComparison.Ordinal);

        // Live discovery results clear the hint.
        discovery.RaiseModelsChanged(SettingsHarness.CreateDiscoverySnapshot(
            LlmProviderCatalog.Local,
            ("llama3.2:latest", "Llama 3.2")));
        Assert.False(companion.HasLocalModelHint);
        Assert.Equal(["llama3.2:latest"], companion.ModelOptions.Select(option => option.Value));

        // Empty discovery results restore the hint.
        discovery.RaiseModelsChanged(new LlmModelDiscoverySnapshot(
            LlmProviderCatalog.Local,
            [],
            DateTimeOffset.UtcNow,
            FromCache: false,
            Stale: false,
            Error: null));
        Assert.True(companion.HasLocalModelHint);

        // Errored discovery results restore the hint too.
        discovery.RaiseModelsChanged(new LlmModelDiscoverySnapshot(
            LlmProviderCatalog.Local,
            [],
            DateTimeOffset.UtcNow,
            FromCache: false,
            Stale: false,
            Error: "Couldn't reach Local LLM at http://localhost:11434/v1."));
        Assert.True(companion.HasLocalModelHint);

        // Switching away from Local clears the hint.
        companion.ApplySnapshot(LiveTestData.Ready());
        Assert.False(companion.HasLocalModelHint);

        // A cached empty/errored local snapshot also surfaces the hint on apply.
        var cachedDiscovery = new FakeLlmModelDiscoveryService();
        cachedDiscovery.SetCached(new LlmModelDiscoverySnapshot(
            LlmProviderCatalog.Local,
            [],
            DateTimeOffset.UtcNow,
            FromCache: false,
            Stale: false,
            Error: "Local server not reachable."));
        var cachedCompanion = new CompanionViewModel(
            new ImmediateUiDispatcher(),
            new FakeProfileDocumentService(),
            modelDiscovery: cachedDiscovery);
        cachedCompanion.ApplySnapshot(localSnapshot);
        Assert.True(cachedCompanion.HasLocalModelHint);

        // An empty cached snapshot without an error is also treated as unavailable.
        var emptyDiscovery = new FakeLlmModelDiscoveryService();
        emptyDiscovery.SetCached(new LlmModelDiscoverySnapshot(
            LlmProviderCatalog.Local,
            [],
            DateTimeOffset.UtcNow,
            FromCache: false,
            Stale: false,
            Error: null));
        var emptyCompanion = new CompanionViewModel(
            new ImmediateUiDispatcher(),
            new FakeProfileDocumentService(),
            modelDiscovery: emptyDiscovery);
        emptyCompanion.ApplySnapshot(localSnapshot);
        Assert.True(emptyCompanion.HasLocalModelHint);
    }

    [Fact]
    public async Task Selecting_provider_patches_provider_model_and_effort_and_updates_state()
    {
        ConfigView updated = SettingsHarness.CreateConfig(view =>
        {
            view.Llm.Provider = "claude";
            view.Llm.Model = "sonnet";
            view.Llm.Effort = "high";
        });
        var profiles = new FakeProfileDocumentService();
        var config = new FakeConfigService(SettingsHarness.CreateConfig(view =>
        {
            view.Llm.Provider = "agy";
            view.Llm.Model = "gemini-4-neon-low";
            view.Llm.Effort = "high";
        }))
        {
            PatchHandler = patch =>
            {
                LlmConfigPatch llm = Assert.IsType<LlmConfigPatch>(patch.Llm);
                Assert.Equal("claude", llm.Provider);
                Assert.Equal("sonnet", llm.Model);
                Assert.Equal("high", llm.Effort);
                Assert.Null(patch.Hotkeys);
                Assert.Null(patch.Audio);
                return Task.FromResult(new ConfigPatchResult { Config = updated, RestartRequired = [] });
            },
        };
        ToastService toasts = SettingsHarness.CreateToasts();
        try
        {
            var vm = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                profiles,
                config: config,
                toasts: toasts);
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                Engine = LiveTestData.ReadyEngine("gemini-4-neon-low", "high"),
            });

            vm.SelectedProvider = "claude";
            await vm.ProviderSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Single(config.Patches);
            Assert.Equal("claude", vm.ActiveProvider);
            Assert.Equal("claude", vm.SelectedProvider);
            Assert.Equal("sonnet", vm.ActiveModel);
            Assert.Equal("sonnet", vm.SelectedModel);
            Assert.Equal("high", vm.ActiveEffort);
            Assert.Equal(["sonnet", "opus", "fable"], vm.ModelOptions.Select(option => option.Value));
            Assert.Equal("Sonnet (latest) \u00b7 effort: High", vm.ModelSwitcherTooltip);
            Assert.Equal(
                "Switch Backseat provider live (active: Claude Code (claude))",
                vm.ProviderSwitcherTooltip);
            Assert.Empty(toasts.Toasts);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public async Task Selecting_provider_keeps_model_that_is_compatible_with_target_provider()
    {
        ConfigView updated = SettingsHarness.CreateConfig(view =>
        {
            view.Llm.Provider = "claude";
            view.Llm.Model = "sonnet";
            view.Llm.Effort = "";
        });
        var profiles = new FakeProfileDocumentService();
        var config = new FakeConfigService(SettingsHarness.CreateConfig(view =>
        {
            view.Llm.Provider = "agy";
            view.Llm.Model = "sonnet";
        }))
        {
            PatchHandler = patch =>
            {
                LlmConfigPatch llm = Assert.IsType<LlmConfigPatch>(patch.Llm);
                Assert.Equal("claude", llm.Provider);
                Assert.Equal("sonnet", llm.Model);
                Assert.Equal("", llm.Effort);
                return Task.FromResult(new ConfigPatchResult { Config = updated, RestartRequired = [] });
            },
        };
        ToastService toasts = SettingsHarness.CreateToasts();
        try
        {
            var vm = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                profiles,
                config: config,
                toasts: toasts);
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                Engine = LiveTestData.ReadyEngine("sonnet", ""),
            });

            vm.SelectedProvider = "claude";
            await vm.ProviderSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Single(config.Patches);
            Assert.Equal("claude", vm.ActiveProvider);
            Assert.Equal("sonnet", vm.ActiveModel);
            Assert.Empty(toasts.Toasts);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public async Task Provider_switch_failure_reverts_selection_and_toasts_error()
    {
        var profiles = new FakeProfileDocumentService();
        var config = new FakeConfigService(SettingsHarness.CreateConfig())
        {
            PatchHandler = _ => Task.FromException<ConfigPatchResult>(new InvalidOperationException("claude not found")),
        };
        ToastService toasts = SettingsHarness.CreateToasts();
        try
        {
            var vm = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                profiles,
                config: config,
                toasts: toasts);
            vm.ApplySnapshot(LiveTestData.Ready());

            vm.SelectedProvider = "claude";
            await vm.ProviderSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Single(config.Patches);
            Assert.Equal("agy", vm.ActiveProvider);
            Assert.Equal("agy", vm.SelectedProvider);
            Assert.Equal("gemini-4-neon-low", vm.ActiveModel);
            Assert.Equal(LlmModelCatalog.ModelIds, vm.ModelOptions.Select(option => option.Value));
            Assert.Contains(
                toasts.Toasts,
                toast => toast.Message == "Could not switch provider: claude not found" && toast.Kind == ToastKind.Error);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public void Provider_switch_without_config_service_reverts_to_active_provider()
    {
        (CompanionViewModel vm, _, _, _) = CreateHarness();
        vm.ApplySnapshot(LiveTestData.Ready());

        vm.SelectedProvider = "claude";

        Assert.Equal("agy", vm.ActiveProvider);
        Assert.Equal("agy", vm.SelectedProvider);
    }

    [Fact]
    public async Task Companion_switching_to_local_sets_loopback_url_discovers_and_selects_first_model()
    {
        ConfigView initial = SettingsHarness.CreateConfig(view =>
        {
            view.Llm.Provider = LlmProviderCatalog.OpenAi;
            view.Llm.Model = LlmProviderCatalog.OpenAiDefaultModel;
            view.Llm.ApiBaseUrl = "https://proxy.example.com/v1";
        });
        var config = new FakeConfigService(initial);
        var discovery = new FakeLlmModelDiscoveryService
        {
            Handler = (provider, _, _) => Task.FromResult(SettingsHarness.CreateDiscoverySnapshot(
                provider,
                ("llama3.2:latest", "Llama 3.2"),
                ("qwen2.5vl:7b", "Qwen 2.5 VL 7B"))),
        };
        ToastService toasts = SettingsHarness.CreateToasts();
        try
        {
            var companion = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                new FakeProfileDocumentService(),
                config: config,
                toasts: toasts,
                modelDiscovery: discovery);
            companion.ApplySnapshot(LiveTestData.Ready() with
            {
                Engine = LiveTestData.ReadyEngine(LlmProviderCatalog.OpenAiDefaultModel, "") with
                {
                    LlmProvider = LlmProviderCatalog.OpenAi,
                },
            });

            companion.SelectedProvider = LlmProviderCatalog.Local;
            await companion.ProviderSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Equal(LlmProviderCatalog.Local, config.Patches[0].Llm!.Provider);
            Assert.Equal(LlmProviderCatalog.LocalDefaultBaseEndpoint, config.Patches[0].Llm!.ApiBaseUrl);
            Assert.Equal(string.Empty, config.Patches[0].Llm!.Model);
            Assert.Equal("llama3.2:latest", config.Patches[1].Llm!.Model);
            Assert.Null(config.Patches[1].Llm!.Provider);
            Assert.Contains((LlmProviderCatalog.Local, true), discovery.RefreshCalls);
            Assert.Equal(LlmProviderCatalog.Local, companion.ActiveProvider);
            Assert.Equal(LlmProviderCatalog.Local, companion.SelectedProvider);
            Assert.Equal("llama3.2:latest", companion.ActiveModel);
            Assert.Equal("llama3.2:latest", companion.SelectedModel);
            Assert.Equal(
                ["llama3.2:latest", "qwen2.5vl:7b"],
                companion.ModelOptions.Select(option => option.Value));
            Assert.False(companion.HasLocalModelHint);
            Assert.Empty(toasts.Toasts);
            Assert.Equal(LlmProviderCatalog.LocalDefaultBaseEndpoint, config.View.Llm.ApiBaseUrl);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public async Task Companion_switching_to_local_keeps_confirmed_current_local_model_without_second_patch()
    {
        ConfigView initial = SettingsHarness.CreateConfig(view =>
        {
            view.Llm.Provider = LlmProviderCatalog.OpenAi;
            view.Llm.Model = LlmProviderCatalog.OpenAiDefaultModel;
        });
        var discovery = new FakeLlmModelDiscoveryService
        {
            Handler = (provider, _, _) => Task.FromResult(SettingsHarness.CreateDiscoverySnapshot(
                provider,
                ("llama3.2:latest", "Llama 3.2"),
                ("qwen2.5vl:7b", "Qwen 2.5 VL 7B"))),
        };
        var config = new FakeConfigService(initial)
        {
            PatchHandler = _ => Task.FromResult(new ConfigPatchResult
            {
                Config = SettingsHarness.CreateConfig(view =>
                {
                    view.Llm.Provider = LlmProviderCatalog.Local;
                    view.Llm.Model = "llama3.2:latest";
                    view.Llm.ApiBaseUrl = LlmProviderCatalog.LocalDefaultBaseEndpoint;
                }),
                RestartRequired = [],
            }),
        };
        ToastService toasts = SettingsHarness.CreateToasts();
        try
        {
            var companion = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                new FakeProfileDocumentService(),
                config: config,
                toasts: toasts,
                modelDiscovery: discovery);
            companion.ApplySnapshot(LiveTestData.Ready());

            companion.SelectedProvider = LlmProviderCatalog.Local;
            await companion.ProviderSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Single(config.Patches);
            Assert.Equal("llama3.2:latest", companion.ActiveModel);
            Assert.Equal("llama3.2:latest", companion.SelectedModel);
            Assert.False(companion.HasLocalModelHint);
            Assert.Equal(
                ["llama3.2:latest", "qwen2.5vl:7b"],
                companion.ModelOptions.Select(option => option.Value));
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public async Task Companion_local_switch_without_models_rolls_back_and_shows_settings_hint()
    {
        const string remoteBase = "https://proxy.example.com/v1";
        ConfigView initial = SettingsHarness.CreateConfig(view =>
        {
            view.Llm.Provider = LlmProviderCatalog.OpenAi;
            view.Llm.Model = LlmProviderCatalog.OpenAiDefaultModel;
            view.Llm.ApiBaseUrl = remoteBase;
        });
        var config = new FakeConfigService(initial);
        var discovery = new FakeLlmModelDiscoveryService
        {
            Handler = (provider, _, _) => Task.FromResult(new LlmModelDiscoverySnapshot(
                provider,
                [],
                DateTimeOffset.UtcNow,
                FromCache: false,
                Stale: false,
                Error: "Couldn't reach Local LLM at http://localhost:11434/v1: No connection could be made.")),
        };
        ToastService toasts = SettingsHarness.CreateToasts();
        try
        {
            var companion = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                new FakeProfileDocumentService(),
                config: config,
                toasts: toasts,
                modelDiscovery: discovery);
            companion.ApplySnapshot(LiveTestData.Ready() with
            {
                Engine = LiveTestData.ReadyEngine(LlmProviderCatalog.OpenAiDefaultModel, "") with
                {
                    LlmProvider = LlmProviderCatalog.OpenAi,
                },
            });

            companion.SelectedProvider = LlmProviderCatalog.Local;
            await companion.ProviderSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Equal(2, config.Patches.Count);
            Assert.Equal(LlmProviderCatalog.Local, config.Patches[0].Llm!.Provider);
            Assert.Equal(LlmProviderCatalog.LocalDefaultBaseEndpoint, config.Patches[0].Llm!.ApiBaseUrl);
            Assert.Equal(LlmProviderCatalog.OpenAi, config.Patches[1].Llm!.Provider);
            Assert.Equal(LlmProviderCatalog.OpenAiDefaultModel, config.Patches[1].Llm!.Model);
            Assert.Equal(remoteBase, config.Patches[1].Llm!.ApiBaseUrl);
            Assert.Equal(LlmProviderCatalog.OpenAi, companion.ActiveProvider);
            Assert.Equal(LlmProviderCatalog.OpenAi, companion.SelectedProvider);
            Assert.Equal(LlmProviderCatalog.OpenAiDefaultModel, companion.ActiveModel);
            Assert.Equal(LlmProviderCatalog.OpenAiDefaultModel, companion.SelectedModel);
            Assert.Equal(remoteBase, config.View.Llm.ApiBaseUrl);
            Assert.Contains("Settings -> AI & Model", companion.LocalModelHint, StringComparison.Ordinal);
            Assert.Contains("Ollama or LM Studio", companion.LocalModelHint, StringComparison.Ordinal);
            Assert.Contains((LlmProviderCatalog.Local, true), discovery.RefreshCalls);
            Assert.Empty(toasts.Toasts);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public async Task Provider_switch_completion_includes_local_discovery_refresh_and_hint_resolution()
    {
        var localGate = new TaskCompletionSource<LlmModelDiscoverySnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var localDiscoveryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var discovery = new FakeLlmModelDiscoveryService
        {
            Handler = (provider, _, _) =>
            {
                if (provider == LlmProviderCatalog.Local)
                {
                    localDiscoveryStarted.TrySetResult();
                    return localGate.Task;
                }

                return Task.FromResult(SettingsHarness.CreateDiscoverySnapshot(
                    provider,
                    ("unused-model", "Unused")));
            },
        };
        ConfigView initial = SettingsHarness.CreateConfig(view =>
        {
            view.Llm.Provider = LlmProviderCatalog.OpenAi;
            view.Llm.Model = LlmProviderCatalog.OpenAiDefaultModel;
        });
        var config = new FakeConfigService(initial)
        {
            PatchHandler = _ => Task.FromResult(new ConfigPatchResult
            {
                Config = SettingsHarness.CreateConfig(view =>
                {
                    view.Llm.Provider = LlmProviderCatalog.Local;
                    view.Llm.Model = "llama3.2:latest";
                    view.Llm.ApiBaseUrl = LlmProviderCatalog.LocalDefaultBaseEndpoint;
                }),
                RestartRequired = [],
            }),
        };
        ToastService toasts = SettingsHarness.CreateToasts();
        try
        {
            var companion = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                new FakeProfileDocumentService(),
                config: config,
                toasts: toasts,
                modelDiscovery: discovery);
            companion.ApplySnapshot(LiveTestData.Ready());

            companion.SelectedProvider = LlmProviderCatalog.Local;
            await localDiscoveryStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(LlmProviderCatalog.Local, companion.ActiveProvider);
            Assert.Equal("llama3.2:latest", companion.ActiveModel);
            Assert.False(companion.ProviderSwitchCompletion.IsCompleted);
            Assert.True(companion.HasLocalModelHint);

            localGate.SetResult(SettingsHarness.CreateDiscoverySnapshot(
                LlmProviderCatalog.Local,
                ("llama3.2:latest", "Llama 3.2"),
                ("qwen2.5vl:7b", "Qwen 2.5 VL 7B")));
            await companion.ProviderSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.False(companion.HasLocalModelHint);
            Assert.Equal(
                ["llama3.2:latest", "qwen2.5vl:7b"],
                companion.ModelOptions.Select(option => option.Value));
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public async Task Companion_switching_from_local_to_remote_clears_loopback_url_and_local_model()
    {
        ConfigView initial = SettingsHarness.CreateConfig(view =>
        {
            view.Llm.Provider = LlmProviderCatalog.Local;
            view.Llm.Model = "my-custom-local-model";
            view.Llm.ApiBaseUrl = LlmProviderCatalog.LocalStudioBaseEndpoint;
        });
        var config = new FakeConfigService(initial);
        ToastService toasts = SettingsHarness.CreateToasts();
        try
        {
            var companion = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                new FakeProfileDocumentService(),
                config: config,
                toasts: toasts);
            companion.ApplySnapshot(LiveTestData.Ready() with
            {
                Engine = LiveTestData.ReadyEngine("my-custom-local-model", "") with
                {
                    LlmProvider = LlmProviderCatalog.Local,
                },
            });

            companion.SelectedProvider = LlmProviderCatalog.OpenAi;
            await companion.ProviderSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));

            ConfigPatch patch = Assert.Single(config.Patches);
            Assert.Equal(LlmProviderCatalog.OpenAi, patch.Llm!.Provider);
            Assert.Equal(LlmProviderCatalog.OpenAiDefaultModel, patch.Llm!.Model);
            Assert.Equal(string.Empty, patch.Llm!.ApiBaseUrl);
            Assert.Equal(string.Empty, config.View.Llm.ApiBaseUrl);
            Assert.Equal(LlmProviderCatalog.OpenAiDefaultModel, companion.ActiveModel);
            Assert.Equal(LlmProviderCatalog.OpenAiDefaultModel, companion.SelectedModel);
            Assert.False(companion.HasLocalModelHint);
            Assert.Empty(toasts.Toasts);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public async Task Companion_switching_away_during_local_discovery_discards_stale_result_and_unblocks()
    {
        var localDiscoveryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var localDiscoveryGate = new TaskCompletionSource<LlmModelDiscoverySnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var discovery = new FakeLlmModelDiscoveryService
        {
            Handler = (provider, _, _) =>
            {
                if (provider == LlmProviderCatalog.Local)
                {
                    localDiscoveryStarted.TrySetResult();
                    return localDiscoveryGate.Task;
                }

                return Task.FromResult(SettingsHarness.CreateDiscoverySnapshot(
                    provider,
                    ("unused-model", "Unused")));
            },
        };
        var config = new FakeConfigService(SettingsHarness.CreateConfig());
        ToastService toasts = SettingsHarness.CreateToasts();
        try
        {
            var companion = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                new FakeProfileDocumentService(),
                config: config,
                toasts: toasts,
                modelDiscovery: discovery);
            companion.ApplySnapshot(LiveTestData.Ready());

            companion.SelectedProvider = LlmProviderCatalog.Local;
            await localDiscoveryStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Task localSwitchCompletion = companion.ProviderSwitchCompletion;
            Assert.Equal(LlmProviderCatalog.Local, companion.ActiveProvider);
            Assert.Single(config.Patches);

            // The first patch applied Local; discovery is still in flight. Switch away now.
            companion.SelectedProvider = LlmProviderCatalog.Claude;
            await companion.ProviderSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(LlmProviderCatalog.Claude, companion.ActiveProvider);
            Assert.Equal("sonnet", companion.ActiveModel);
            Assert.Equal(LlmProviderCatalog.Claude, companion.SelectedProvider);
            Assert.True(config.Patches.Count >= 2);

            localDiscoveryGate.SetResult(SettingsHarness.CreateDiscoverySnapshot(
                LlmProviderCatalog.Local,
                ("stale-local-model", "Stale Local Model")));
            await localSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Equal(LlmProviderCatalog.Claude, companion.ActiveProvider);
            Assert.Equal(LlmProviderCatalog.Claude, companion.SelectedProvider);
            Assert.Equal("sonnet", companion.ActiveModel);
            Assert.Equal("sonnet", companion.SelectedModel);
            Assert.DoesNotContain(
                "stale-local-model",
                companion.ModelOptions.Select(option => option.Value));
            Assert.False(companion.HasLocalModelHint);

            // The in-flight local switch did not leave the provider selector stuck.
            companion.SelectedProvider = LlmProviderCatalog.Agy;
            await companion.ProviderSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(LlmProviderCatalog.Agy, companion.ActiveProvider);
            Assert.Equal(LlmProviderCatalog.Agy, companion.SelectedProvider);
            Assert.Equal(LlmProviderCatalog.AgyDefaultModel, companion.ActiveModel);
            Assert.Empty(toasts.Toasts);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public void Model_options_follow_discovered_models_and_preserve_custom_selection()
    {
        var profiles = new FakeProfileDocumentService();
        var discovery = new FakeLlmModelDiscoveryService();
        discovery.SetCached(SettingsHarness.CreateDiscoverySnapshot(
            LlmProviderCatalog.Agy,
            ("gemini-6-live", "Gemini 6 Live")));
        var vm = new CompanionViewModel(
            new ImmediateUiDispatcher(),
            profiles,
            modelDiscovery: discovery);
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Engine = LiveTestData.ReadyEngine("custom-future-model", "high"),
        });

        Assert.Equal(["gemini-6-live", "custom-future-model"], vm.ModelOptions.Select(option => option.Value));
        Assert.Equal("Gemini 6 Live", vm.ModelOptions[0].Label);
        Assert.Equal("custom-future-model", vm.ModelOptions[^1].Value);
        Assert.Equal("custom-future-model", vm.SelectedModel);
        Assert.Equal("custom-future-model \u00b7 effort: High", vm.ModelSwitcherTooltip);

        discovery.RaiseModelsChanged(SettingsHarness.CreateDiscoverySnapshot(
            LlmProviderCatalog.Agy,
            ("gemini-6-live", "Gemini 6 Live"),
            ("gemini-6-max", "Gemini 6 Max")));

        Assert.Equal(
            ["gemini-6-live", "gemini-6-max", "custom-future-model"],
            vm.ModelOptions.Select(option => option.Value));
        Assert.Equal("custom-future-model", vm.ActiveModel);
        Assert.Equal("custom-future-model", vm.SelectedModel);

        vm.Dispose();
        discovery.RaiseModelsChanged(SettingsHarness.CreateDiscoverySnapshot(
            LlmProviderCatalog.Agy,
            ("gemini-7-after-dispose", "Gemini 7 After Dispose")));
        Assert.Equal(
            ["gemini-6-live", "gemini-6-max", "custom-future-model"],
            vm.ModelOptions.Select(option => option.Value));
    }

    [Fact]
    public async Task Models_changed_during_model_switch_preserves_in_flight_selection()
    {
        var profiles = new FakeProfileDocumentService();
        var discovery = new FakeLlmModelDiscoveryService();
        discovery.SetCached(SettingsHarness.CreateDiscoverySnapshot(
            LlmProviderCatalog.Agy,
            ("gemini-6-live", "Gemini 6 Live")));
        var pending = new TaskCompletionSource<ConfigPatchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var config = new FakeConfigService(SettingsHarness.CreateConfig())
        {
            PatchHandler = _ => pending.Task,
        };
        ToastService toasts = SettingsHarness.CreateToasts();
        try
        {
            var vm = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                profiles,
                config: config,
                toasts: toasts,
                modelDiscovery: discovery);
            vm.ApplySnapshot(LiveTestData.Ready());

            vm.SelectedModel = "gemini-4-neon-high";
            Assert.Equal("gemini-4-neon-high", vm.SelectedModel);

            discovery.RaiseModelsChanged(SettingsHarness.CreateDiscoverySnapshot(
                LlmProviderCatalog.Agy,
                ("gemini-6-live", "Gemini 6 Live"),
                ("gemini-6-max", "Gemini 6 Max")));

            Assert.Equal("gemini-4-neon-high", vm.SelectedModel);
            Assert.Equal("gemini-4-neon-low", vm.ActiveModel);
            Assert.Equal(
                ["gemini-6-live", "gemini-6-max", "gemini-4-neon-low"],
                vm.ModelOptions.Select(option => option.Value));

            pending.SetResult(new ConfigPatchResult
            {
                Config = SettingsHarness.CreateConfig(view => view.Llm.Model = "gemini-4-neon-high"),
                RestartRequired = [],
            });
            await vm.ModelSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal("gemini-4-neon-high", vm.SelectedModel);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public async Task Model_switch_clears_effort_suffix_conflict_only_for_agy_provider()
    {
        var profiles = new FakeProfileDocumentService();
        ConfigView updated = SettingsHarness.CreateConfig(view =>
        {
            view.Llm.Provider = "claude";
            view.Llm.Model = "claude-opus-5-5-high";
            view.Llm.Effort = "high";
        });
        var config = new FakeConfigService(SettingsHarness.CreateConfig(view =>
        {
            view.Llm.Provider = "claude";
            view.Llm.Model = "sonnet";
            view.Llm.Effort = "high";
        }))
        {
            PatchHandler = patch =>
            {
                LlmConfigPatch llm = Assert.IsType<LlmConfigPatch>(patch.Llm);
                Assert.Equal("claude-opus-5-5-high", llm.Model);
                Assert.Null(llm.Effort);
                return Task.FromResult(new ConfigPatchResult { Config = updated, RestartRequired = [] });
            },
        };
        ToastService toasts = SettingsHarness.CreateToasts();
        try
        {
            var vm = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                profiles,
                config: config,
                toasts: toasts);
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                Engine = LiveTestData.ReadyEngine("sonnet", "high") with { LlmProvider = "claude" },
            });
            Assert.Equal("claude", vm.ActiveProvider);

            vm.SelectedModel = "claude-opus-5-5-high";
            await vm.ModelSwitchCompletion.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Equal("high", vm.ActiveEffort);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(2);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), "Timed out waiting for expected ViewModel state.");
    }

    [Fact]
    public void Update_session_updates_turns_immediately()
    {
        (CompanionViewModel vm, _, _, _) = CreateHarness();
        vm.ApplySnapshot(LiveTestData.Ready() with { TurnCount = 1, MaxTurns = 20 });
        Assert.Equal("1 / 20 turns", vm.SessionTurnsText);

        var changed = new List<string?>();
        vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
        vm.UpdateSession(2, 20);
        Assert.Equal(2, vm.TurnCount);
        Assert.Equal(20, vm.MaxTurns);
        Assert.Equal("2 / 20 turns", vm.SessionTurnsText);
        Assert.Contains(nameof(CompanionViewModel.SessionTurnsText), changed);

        vm.UpdateSession(3, 0);
        Assert.Equal("3 turns", vm.SessionTurnsText);
    }

    [Fact]
    public void SubView_navigation_and_escape_step_back_work_for_all_sections()
    {
        (CompanionViewModel vm, _, _, _) = CreateHarness();
        vm.ApplySnapshot(LiveTestData.Ready());

        Assert.Equal(CompanionSubView.Overview, vm.ActiveSubView);
        Assert.True(vm.IsOverview);
        Assert.False(vm.NavigateBackCommand.CanExecute(null));
        Assert.False(vm.HandleEscape());

        (CompanionSubView View, string Title)[] cases =
        [
            (CompanionSubView.Session, "Session"),
            (CompanionSubView.GameStatus, "Path of Exile 2"),
            (CompanionSubView.BuildGuide, "Build Guide"),
            (CompanionSubView.EquippedGear, "Equipped Gear"),
            (CompanionSubView.Memory, "Memory"),
            (CompanionSubView.Handoff, "Session Handoff"),
            (CompanionSubView.TrustedLinks, "Trusted Sites"),
        ];

        foreach ((CompanionSubView view, string title) in cases)
        {
            vm.NavigateSubViewCommand.Execute(view);
            Assert.Equal(view, vm.ActiveSubView);
            Assert.False(vm.IsOverview);
            Assert.Equal(title, vm.SubViewTitle);
            Assert.True(vm.NavigateBackCommand.CanExecute(null));

            Assert.True(vm.HandleEscape());
            Assert.Equal(CompanionSubView.Overview, vm.ActiveSubView);
            Assert.True(vm.IsOverview);
        }

        vm.NavigateSubViewCommand.Execute("Memory");
        Assert.True(vm.IsMemorySubView);
        vm.NavigateBackCommand.Execute(null);
        Assert.True(vm.IsOverview);
    }

    [Fact]
    public void Overview_row_summaries_reflect_session_memory_handoff_and_gear()
    {
        (CompanionViewModel vm, _, _, _) = CreateHarness();
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            TurnCount = 3,
            MaxTurns = 20,
            GearSlots =
            [
                new GearSlotInfo { Slot = "Helmet", Occupied = true, Name = "Crown", Rarity = "rare" },
                new GearSlotInfo { Slot = "Ring 1", Occupied = false },
            ],
            ClientLog = new ClientLogState
            {
                Connected = true,
                Zone = "Clearfell",
                AreaLevel = 15,
                Character = "Mirelle",
                Level = 14,
                Path = "C:/Games/PoE2/Client.txt",
            },
            Memory = new MemoryView
            {
                Profile = "poe2",
                MemoryFiles =
                [
                    new MemoryFileEntry { RelativePath = "MEMORY.md", DisplayName = "MEMORY.md", Kind = "index" },
                    new MemoryFileEntry { RelativePath = "topics/atlas.md", DisplayName = "Atlas", Kind = "topic" },
                ],
                MemoryFacts =
                [
                    new MemoryFactLine { Date = "2026-12-19", Text = "Prefers cold spells" },
                ],
            },
            Handoff = new HandoffInfo
            {
                CreatedAt = "2026-12-17T10:05:00Z",
                TurnsSummarized = 13,
                Reason = CompactionReason.Manual,
                CurrentGoal = ["Reach maps"],
                RecentDecisions = ["Swapped wand"],
                OpenQuestions = ["Check resistance cap"],
                ActiveWarnings = ["Low fire resistance"],
                Stale = false,
            },
        });

        Assert.Equal("3/20 \u00b7 Gemini Neon (Low)", vm.SessionRowValueText);
        Assert.Equal("Clearfell \u00b7 Area 15 \u00b7 Mirelle Lv 14", vm.ClientRowSubtitle);
        Assert.Equal("C:/Games/PoE2/Client.txt", vm.ClientPathText);
        Assert.Equal("Clearfell", vm.ZoneDisplayText);
        Assert.Equal("15", vm.AreaLevelDisplayText);
        Assert.Equal("Mirelle Lv 14", vm.CharacterDisplayText);
        Assert.Equal("1 of 2 saved", vm.GearRowValueText);
        Assert.Equal(2, vm.MemoryFileCount);
        Assert.Equal("2 saved notes", vm.MemoryRowValueText);
        Assert.Equal("1 key fact", vm.MemorySummaryText);
        Assert.Single(vm.MemoryFacts);
        Assert.Equal("Fresh \u00b7 13 turns", vm.HandoffRowValueText);
        Assert.Equal(["Reach maps"], vm.HandoffCurrentGoals);
        Assert.Equal(["Swapped wand"], vm.HandoffRecentDecisions);
        Assert.Equal(["Check resistance cap"], vm.HandoffOpenQuestions);
        Assert.Equal(["Low fire resistance"], vm.HandoffActiveWarnings);

        vm.ApplySnapshot(LiveTestData.Ready());
        Assert.Equal("No gear saved", vm.GearRowValueText);
        Assert.Equal("No notes yet", vm.MemoryRowValueText);
        Assert.Equal("No saved notes yet.", vm.MemorySummaryText);
        Assert.Equal("Empty", vm.HandoffRowValueText);
        Assert.Equal("Not connected", vm.ClientRowSubtitle);
        Assert.Equal("Unknown", vm.ZoneDisplayText);
        Assert.Equal("Unknown", vm.AreaLevelDisplayText);
        Assert.Equal("Unknown", vm.CharacterDisplayText);
        Assert.Equal("Not configured", vm.ClientPathText);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Handoff = new HandoffInfo { TurnsSummarized = 4, Stale = true },
        });
        Assert.Equal("Stale", vm.HandoffRowValueText);
    }

    [Fact]
    public void Trusted_sites_row_value_formats_zero_one_and_multiple_sites()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"backseat-trusted-sites-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var store = new TrustedResourceLinksStore(tempRoot);
            using var vm = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                new FakeProfileDocumentService(),
                resourceLinksStore: store);

            vm.ApplySnapshot(LiveTestData.Ready());
            Assert.Equal("6 sites", vm.TrustedLinksRowValueText);

            vm.TrustedLinks.Content = "- https://www.poe2wiki.net/\n";
            Assert.Equal("1 site", vm.TrustedLinksRowValueText);

            vm.TrustedLinks.Content = "# Empty\n";
            Assert.Equal("No sites", vm.TrustedLinksRowValueText);

            vm.ApplySnapshot(LiveTestData.Ready() with { ActiveProfile = "general" });
            Assert.Equal("Stateless", vm.TrustedLinksRowValueText);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Fallback_build_highlights_strip_raw_urls()
    {
        const string content = """
            ### Leveling
            - **Guide**: See https://www.maxroll.gg/poe2/build-guides/spark-stormweaver/very/long/path
            """;
        (CompanionViewModel vm, _, _, _) = CreateHarness(_ =>
            Task.FromResult(new ProfileDocument { Key = "poe2", Content = content }));

        vm.ApplySnapshot(LiveTestData.Ready());
        await vm.BuildNotesLoadTask;

        string bullet = Assert.Single(vm.BuildHighlights[0].Bullets);
        Assert.DoesNotContain("https://", bullet, StringComparison.Ordinal);
        Assert.Contains("maxroll.gg", bullet, StringComparison.Ordinal);
    }

    [Fact]
    public void Memory_undo_last_and_file_count_stay_synced_with_soul_memory()
    {
        var memory = new FakeMemoryService
        {
            HistoryEntries =
            [
                new MemoryHistoryEntry { Rev = 10, Summary = "Saved gear", Kinds = [ChangeKind.Gear], Undoable = true },
                new MemoryHistoryEntry { Rev = 9, Summary = "Already undone", Kinds = [ChangeKind.Memory], Undoable = true, Undone = true },
                new MemoryHistoryEntry { Rev = 8, Summary = "Added fact", Kinds = [ChangeKind.Memory], Undoable = true },
            ],
        };
        int interviews = 0;
        ToastService toasts = SettingsHarness.CreateToasts();
        try
        {
            var vm = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                new FakeProfileDocumentService(),
                toasts: toasts,
                memory: memory,
                onStartInterview: () => interviews++);
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                Memory = new MemoryView
                {
                    Profile = "poe2",
                    MemoryFiles =
                    [
                        new MemoryFileEntry { RelativePath = "MEMORY.md", DisplayName = "MEMORY.md", Kind = "index", LineCount = 1 },
                    ],
                    MemoryFacts =
                    [
                        new MemoryFactLine { Date = "2026-12-19", Text = "Solo self-found" },
                    ],
                },
            });

            Assert.Equal(1, vm.MemoryFileCount);
            Assert.Equal("1 saved note", vm.MemoryRowValueText);
            Assert.True(vm.CanUndoLastMemory);
            Assert.Equal(8, vm.UndoLastMemoryRev);
            Assert.Equal("Undo: Added fact", vm.UndoLastMemoryTooltip);

            vm.SoulMemory.StartInterviewCommand.Execute(null);
            Assert.Equal(1, interviews);

            vm.SoulMemory.BeginCreateTopicCommand.Execute(null);
            vm.SoulMemory.NewTopicSlug = "boss-notes";
            vm.SoulMemory.CreateTopicCommand.Execute(null);
            Assert.Equal(2, vm.MemoryFileCount);
            Assert.Equal("2 saved notes", vm.MemoryRowValueText);

            memory.HistoryEntries = [];
            vm.UndoLastMemoryCommand.Execute(null);
            Assert.Equal(new UndoCall("poe2", 8, MemoryOrigin.Undo), Assert.Single(memory.UndoCalls));
            Assert.False(vm.CanUndoLastMemory);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public void Handoff_inline_two_step_clear_confirms_cancels_and_handles_escape()
    {
        var memory = new FakeMemoryService();
        ToastService toasts = SettingsHarness.CreateToasts();
        try
        {
            var vm = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                new FakeProfileDocumentService(),
                toasts: toasts,
                memory: memory);
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                Handoff = new HandoffInfo
                {
                    CreatedAt = "2026-12-17T10:05:00Z",
                    TurnsSummarized = 4,
                    Reason = CompactionReason.Manual,
                    CurrentGoal = ["Kill boss"],
                },
            });

            vm.NavigateTo(CompanionSubView.Handoff);
            Assert.True(vm.CanClearHandoff);
            Assert.True(vm.ShowClearHandoffButton);
            Assert.False(vm.IsConfirmingClearHandoff);

            vm.RequestClearHandoffCommand.Execute(null);
            Assert.True(vm.IsConfirmingClearHandoff);
            Assert.False(vm.ShowClearHandoffButton);

            // First Escape cancels inline confirmation without leaving Handoff.
            Assert.True(vm.HandleEscape());
            Assert.False(vm.IsConfirmingClearHandoff);
            Assert.Equal(CompanionSubView.Handoff, vm.ActiveSubView);
            Assert.Empty(memory.ClearHandoffCalls);

            // Cancel button also aborts confirmation.
            vm.RequestClearHandoffCommand.Execute(null);
            vm.CancelClearHandoffCommand.Execute(null);
            Assert.False(vm.IsConfirmingClearHandoff);
            Assert.Empty(memory.ClearHandoffCalls);

            // Confirm clears handoff locally and calls IMemoryService.ClearHandoff.
            vm.RequestClearHandoffCommand.Execute(null);
            vm.ConfirmClearHandoffCommand.Execute(null);
            Assert.Equal(("poe2", MemoryOrigin.Ui), Assert.Single(memory.ClearHandoffCalls));
            Assert.False(vm.HasHandoff);
            Assert.True(vm.IsHandoffEmpty);
            Assert.False(vm.CanClearHandoff);
            Assert.False(vm.IsConfirmingClearHandoff);
            Assert.Equal("Empty", vm.HandoffRowValueText);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public void Memory_escape_cancels_inline_topic_creation_before_leaving_subview()
    {
        var memory = new FakeMemoryService();
        ToastService toasts = SettingsHarness.CreateToasts();
        try
        {
            var vm = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                new FakeProfileDocumentService(),
                toasts: toasts,
                memory: memory);
            vm.ApplySnapshot(LiveTestData.Ready());

            vm.NavigateTo(CompanionSubView.Memory);
            vm.SoulMemory.BeginCreateTopicCommand.Execute(null);
            Assert.True(vm.SoulMemory.IsCreatingTopic);

            // First Escape cancels inline topic creation without leaving Memory.
            Assert.True(vm.HandleEscape());
            Assert.False(vm.SoulMemory.IsCreatingTopic);
            Assert.Equal(CompanionSubView.Memory, vm.ActiveSubView);

            // Second Escape returns to Overview.
            Assert.True(vm.HandleEscape());
            Assert.Equal(CompanionSubView.Overview, vm.ActiveSubView);
        }
        finally
        {
            toasts.Dispose();
        }
    }
}
