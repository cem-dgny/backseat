using System.IO;
using System.Windows;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Services;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Memory;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class ShellViewModelTests
{
    [Fact]
    public void NavigateCommand_switches_views_and_marks_active_tags()
    {
        using var harness = new ShellHarness();

        Assert.Equal(AppView.Live, harness.Shell.ActiveView);
        Assert.True(harness.Shell.IsLiveView);
        Assert.Equal("Active", harness.Shell.LiveNavTag);

        harness.Shell.NavigateCommand.Execute("Character");
        Assert.Equal(AppView.Character, harness.Shell.ActiveView);
        Assert.True(harness.Shell.IsCharacterView);

        harness.Shell.NavigateCommand.Execute(AppView.Guides);
        Assert.Equal(AppView.Live, harness.Shell.ActiveView);
        Assert.True(harness.Shell.ProfileSelector.IsExpanded);

        harness.Shell.NavigateCommand.Execute("Build Guide");
        Assert.Equal(AppView.Live, harness.Shell.ActiveView);
        Assert.True(harness.Shell.ProfileSelector.IsExpanded);

        harness.Shell.NavigateCommand.Execute("Settings");
        Assert.Equal(AppView.Settings, harness.Shell.ActiveView);
        Assert.True(harness.Shell.IsSettingsView);
        Assert.Equal("Active", harness.Shell.SettingsNavTag);

        harness.Shell.NavigateCommand.Execute("not-a-view");
        Assert.Equal(AppView.Settings, harness.Shell.ActiveView);
    }

    [Fact]
    public void Snapshot_is_forwarded_to_live_character_settings_and_guides()
    {
        using var harness = new ShellHarness();

        UiSnapshot snapshot = ShellHarness.Snapshot(
            state: UiState.Speaking,
            activeProfile: "general",
            engine: new EngineStatus
            {
                SttReady = true,
                TtsReady = true,
                LlmReady = true,
                SttModel = "whisper",
                TtsVoice = "af_heart",
                LlmModel = "gemini-4-neon-low",
                Device = "cpu",
            },
            clientLog: new ClientLogState { Connected = true, Zone = "Lioneye's Watch", Character = "Herrocem" },
            turnCount: 3,
            memory: new MemoryView
            {
                Profile = "general",
                SchemaKey = "generic",
                Character = new CharacterInfoView { Summary = "Level 30 stealth archer" },
            });

        harness.Shell.ApplySnapshot(snapshot);

        Assert.Equal(snapshot, harness.Shell.Snapshot);
        Assert.Equal(UiState.Speaking, harness.Live.State);
        Assert.Equal(3, harness.Live.TurnCount);
        Assert.Equal("general", harness.Shell.ActiveProfileKey);
        Assert.Equal("General Gaming", harness.Shell.ActiveProfileDisplayName);
        Assert.Equal("Level 30 stealth archer", harness.Shell.ActiveProfileSubLabel);
        Assert.Equal("general", harness.GuidesVm.ActiveProfileKey);
        Assert.Equal("general", harness.Character.ProfileKey);
        Assert.Equal("whisper", harness.Settings.Engine?.SttModel);
        Assert.True(harness.Settings.ClientLog?.Connected);
        Assert.Equal(2, harness.Shell.ProfileMenuItems.Count);
        Assert.Contains(harness.Shell.ProfileMenuItems, item => item.Key == "general" && item.IsActive);
        Assert.Contains(harness.Shell.ProfileMenuItems, item => item.Key == "poe2" && !item.IsActive);
    }

    [Theory]
    [InlineData(1280, AdaptiveState.Wide, 224, true, false)]
    [InlineData(1100, AdaptiveState.Wide, 224, true, false)]
    [InlineData(1099, AdaptiveState.Medium, 200, true, false)]
    [InlineData(960, AdaptiveState.Medium, 200, true, false)]
    [InlineData(880, AdaptiveState.Medium, 200, true, false)]
    [InlineData(879, AdaptiveState.Narrow, 64, false, true)]
    [InlineData(780, AdaptiveState.Narrow, 64, false, true)]
    [InlineData(700, AdaptiveState.Narrow, 64, false, true)]
    [InlineData(699, AdaptiveState.Compact, 56, false, true)]
    [InlineData(560, AdaptiveState.Compact, 56, false, true)]
    public void UpdateWidth_maps_adaptive_thresholds(
        double width,
        AdaptiveState expected,
        double sidebarWidth,
        bool showLabels,
        bool dockBottom)
    {
        using var harness = new ShellHarness();

        harness.Shell.UpdateWidth(width);

        Assert.Equal(expected, harness.Shell.Adaptive);
        Assert.Equal(expected, harness.Shell.AdaptiveState);
        Assert.Equal(expected, harness.Live.Adaptive);
        Assert.Equal(sidebarWidth, harness.Shell.SidebarWidth);
        Assert.Equal(new GridLength(sidebarWidth), harness.Shell.SidebarWidthGridLength);
        Assert.Equal(showLabels, harness.Shell.ShowSidebarLabels);
        Assert.False(harness.Shell.ShowShortcutHints);
        Assert.Equal(dockBottom, harness.Shell.IsDockInBottomBar);
        Assert.Equal(!dockBottom, harness.Shell.IsDockInSidebar);
        Assert.Equal(expected == AdaptiveState.Compact, harness.Shell.IsCompact);
    }

    [Fact]
    public void Character_interview_request_navigates_to_live()
    {
        using var harness = new ShellHarness();
        harness.Shell.Navigate(AppView.Character);
        Assert.Equal(AppView.Character, harness.Shell.ActiveView);

        harness.Character.StartInterviewCommand.Execute(null);

        Assert.Equal(AppView.Live, harness.Shell.ActiveView);
        Assert.True(harness.Shell.IsLiveView);
    }

    [Fact]
    public async Task Profile_manager_personalize_switches_profile_navigates_live_and_skip_calls_dismiss_callback()
    {
        var dismissed = new List<string>();
        var manager = new AppTestProfileManager();
        using var harness = new ShellHarness(
            profileManager: manager,
            onDismissPlayerProfilePrompt: dismissed.Add);

        harness.Shell.Navigate(AppView.Settings);
        harness.Settings.Profiles.ToggleNewProfileCommand.Execute(null);
        harness.Settings.Profiles.NewDisplayName = "Souls Run";
        harness.Settings.Profiles.CreateProfileCommand.Execute(null);
        await harness.Settings.Profiles.PendingOperation;
        harness.Settings.Profiles.PersonalizeNewProfileCommand.Execute(null);

        Assert.Equal(["souls-run"], harness.Profiles.Activations);
        Assert.Equal(AppView.Live, harness.Shell.ActiveView);
        Assert.False(harness.Settings.Profiles.HasPostCreatePrompt);

        harness.Shell.Navigate(AppView.Settings);
        harness.Settings.Profiles.ToggleNewProfileCommand.Execute(null);
        harness.Settings.Profiles.NewDisplayName = "Souls Run 2";
        harness.Settings.Profiles.CreateProfileCommand.Execute(null);
        await harness.Settings.Profiles.PendingOperation;
        harness.Settings.Profiles.SkipNewProfilePersonalizationCommand.Execute(null);

        Assert.Equal(["souls-run-2"], dismissed);
        Assert.False(harness.Settings.Profiles.HasPostCreatePrompt);
    }

    [Fact]
    public void Generic_profile_hides_character_nav_and_returns_to_live_when_switching_from_character()
    {
        using var harness = new ShellHarness();
        Assert.True(harness.Shell.ShowCharacterNav);

        harness.Shell.Navigate(AppView.Character);
        Assert.Equal(AppView.Character, harness.Shell.ActiveView);

        UiSnapshot genericSnapshot = ShellHarness.Snapshot(
            activeProfile: "general",
            memory: new MemoryView
            {
                Profile = "general",
                SchemaKey = "generic",
                Character = new CharacterInfoView { Summary = "Level 30 stealth archer" },
            });
        harness.Shell.ApplySnapshot(genericSnapshot);

        Assert.False(harness.Shell.ShowCharacterNav);
        Assert.Equal(AppView.Live, harness.Shell.ActiveView);
        Assert.True(harness.Shell.IsLiveView);

        int profilesRequested = 0;
        harness.Settings.ProfilesSectionRequested += (_, _) => profilesRequested++;
        harness.Shell.ShowGuides();
        Assert.Equal(AppView.Live, harness.Shell.ActiveView);
        Assert.True(harness.Shell.ProfileSelector.IsExpanded);
        Assert.Equal(0, profilesRequested);
    }

    [Fact]
    public void Live_view_handoff_opens_companion_handoff_subview()
    {
        using var harness = new ShellHarness();

        harness.Live.ViewHandoffCommand.Execute(null);

        Assert.Equal(AppView.Live, harness.Shell.ActiveView);
        Assert.True(harness.Live.IsCompanionOpen);
        Assert.Equal(CompanionSubView.Handoff, harness.Live.Companion.ActiveSubView);
    }

    [Fact]
    public void Companion_gear_slot_deep_links_to_character_gear_detail()
    {
        using var harness = new ShellHarness();

        harness.Live.Companion.OpenGearSlot("Helmet");

        Assert.Equal(AppView.Character, harness.Shell.ActiveView);
        Assert.Equal("Helmet", harness.Shell.SelectedGearSlot);
        Assert.Equal("gear", harness.Shell.CharacterRequestedTab);
        Assert.Equal("gear", harness.Character.ActiveTabId);
        Assert.Equal("Helmet", harness.Character.Gear.SelectedSlot);
    }

    [Fact]
    public async Task Companion_character_live_and_notes_links_navigate()
    {
        using var harness = new ShellHarness();

        harness.Character.Gear.SelectSlot("Weapon");
        await harness.Character.Gear.AskAboutItemAsync();
        Assert.Equal(AppView.Live, harness.Shell.ActiveView);

        harness.Shell.ShowGuides();
        Assert.Equal(AppView.Live, harness.Shell.ActiveView);
        Assert.True(harness.Shell.ProfileSelector.IsExpanded);

        harness.Shell.ShowCharacterNotes();
        Assert.Equal(AppView.Live, harness.Shell.ActiveView);
        Assert.True(harness.Live.IsCompanionOpen);
        Assert.Equal(CompanionSubView.Handoff, harness.Live.Companion.ActiveSubView);
    }

    [Fact]
    public void Legacy_skills_and_passives_routes_land_on_my_build()
    {
        using var harness = new ShellHarness();

        foreach (string route in new[] { "My Build", "Skills", "Skills & gems", "Passives" })
        {
            harness.Character.SelectTab("gear");
            harness.Shell.NavigateCommand.Execute(route);
            Assert.Equal(AppView.Character, harness.Shell.ActiveView);
            Assert.Equal("mybuild", harness.Character.ActiveTabId);
            Assert.True(harness.Character.IsMyBuildTabActive);
            Assert.True(harness.Character.IsSkillsTabActive);
            Assert.True(harness.Character.IsPassivesTabActive);
        }

        harness.Character.SelectTab("gear");
        harness.Shell.ShowCharacterTab("passives");
        Assert.Equal("mybuild", harness.Character.ActiveTabId);
        harness.Character.SelectTab("gear");
        harness.Shell.ShowMyBuild();
        Assert.Equal("mybuild", harness.Character.ActiveTabId);
    }

    [Fact]
    public async Task Escape_priority_cancels_recording_before_history_then_companion_then_menu()
    {
        using var harness = new ShellHarness();
        harness.Shell.Navigate(AppView.Settings);
        await harness.Settings.EnsureLoadedAsync();
        Assert.True(harness.Settings.Recorder.BeginCapture("ptt_vision"));
        await harness.Character.History.OpenAsync();
        Assert.True(harness.Settings.Recorder.IsRecording);
        Assert.True(harness.Character.History.IsOpen);

        Assert.True(harness.Shell.HandleEscape());
        Assert.False(harness.Settings.Recorder.IsRecording);
        Assert.True(harness.Character.History.IsOpen);

        // Escape is scoped to the active view, so the hidden Character drawer stays open until Character is active.
        Assert.False(harness.Shell.HandleEscape());
        Assert.True(harness.Character.History.IsOpen);
        harness.Shell.Navigate(AppView.Character);
        Assert.True(harness.Shell.HandleEscape());
        Assert.False(harness.Character.History.IsOpen);

        harness.Shell.Navigate(AppView.Live);
        harness.Live.IsCompanionOpen = true;
        harness.Live.Companion.NavigateTo(CompanionSubView.Handoff);
        Assert.True(harness.Shell.HandleEscape());
        Assert.Equal(CompanionSubView.Overview, harness.Live.Companion.ActiveSubView);

        harness.Shell.IsProfileMenuOpen = true;
        Assert.True(harness.Shell.HandleEscape());
        Assert.False(harness.Shell.IsProfileMenuOpen);

        Assert.False(harness.Shell.HandleEscape());
    }

    [Fact]
    public async Task Escape_closes_selector_submenus_before_companion_subview_then_selector()
    {
        using var harness = new ShellHarness();
        harness.Guides.Guides =
        [
            new GuideSummary
            {
                Id = "g1",
                Name = "Spark Comet Stormweaver",
                Source = "profiles/poe2.md",
                IsActive = true,
            },
        ];
        await harness.GuidesVm.ReloadAsync();
        harness.Shell.ShowGuides();
        harness.Live.Companion.NavigateTo(CompanionSubView.Handoff);
        Assert.True(harness.Shell.ProfileSelector.IsExpanded);
        Assert.True(harness.Shell.ProfileSelector.Guide.HasGuide);

        harness.Shell.ProfileSelector.Guide.ToggleMenuCommand.Execute(null);
        Assert.True(harness.Shell.ProfileSelector.Guide.IsMenuOpen);

        Assert.True(harness.Shell.HandleEscape());
        Assert.False(harness.Shell.ProfileSelector.Guide.IsMenuOpen);
        Assert.Equal(CompanionSubView.Handoff, harness.Live.Companion.ActiveSubView);
        Assert.True(harness.Shell.ProfileSelector.IsExpanded);

        harness.Shell.IsProfileMenuOpen = true;
        Assert.True(harness.Shell.HandleEscape());
        Assert.False(harness.Shell.IsProfileMenuOpen);
        Assert.Equal(CompanionSubView.Handoff, harness.Live.Companion.ActiveSubView);
        Assert.True(harness.Shell.ProfileSelector.IsExpanded);

        Assert.True(harness.Shell.HandleEscape());
        Assert.Equal(CompanionSubView.Overview, harness.Live.Companion.ActiveSubView);
        Assert.True(harness.Shell.ProfileSelector.IsExpanded);

        Assert.True(harness.Shell.HandleEscape());
        Assert.False(harness.Shell.ProfileSelector.IsExpanded);
    }

    [Fact]
    public void ShowGuides_clears_stale_pending_character_tab()
    {
        using var harness = new ShellHarness();
        harness.Shell.ApplySnapshot(ShellHarness.Snapshot(
            activeProfile: "general",
            memory: new MemoryView
            {
                Profile = "general",
                SchemaKey = "generic",
                Sections = ["loadout"],
            }));
        harness.Shell.ShowCharacterTab("mybuild");
        Assert.Equal("loadout", harness.Character.ActiveTabId);
        Assert.Equal("mybuild", harness.Shell.CharacterRequestedTab);

        harness.Shell.ShowGuides();
        Assert.Null(harness.Shell.CharacterRequestedTab);

        harness.Shell.ApplySnapshot(ShellHarness.Snapshot(activeProfile: "poe2", memory: ShellHarness.Poe2Memory()));
        Assert.Equal("gear", harness.Character.ActiveTabId);
    }

    [Fact]
    public void Session_restore_reset_and_turn_done_events_refresh_snapshot()
    {
        using var harness = new ShellHarness();

        var restored = new UiSessionRestoredInfo
        {
            SessionId = "20261217-090000-aaaaaaaa",
            Title = "Old chat",
            UpdatedAt = "2026-12-17T10:00:00.0000000+00:00",
            TurnCount = 2,
        };
        harness.Events.Snapshot = ShellHarness.Snapshot() with { SessionRestored = restored };
        harness.Events.Emit(new UiSessionRestoredEvent(restored));
        Assert.Same(restored, harness.Shell.Snapshot.SessionRestored);

        harness.Events.Snapshot = ShellHarness.Snapshot();
        harness.Events.Emit(new UiSessionResetEvent(0, 20));
        Assert.Null(harness.Shell.Snapshot.SessionRestored);

        harness.Events.Snapshot = ShellHarness.Snapshot(turnCount: 1);
        harness.Events.Emit(new UiTurnDoneEvent("turn-1", "answer", new TurnTimings(), "gemini-4-neon-low", 1, 20));
        Assert.Equal(1, harness.Shell.Snapshot.TurnCount);
    }

    [Fact]
    public async Task ActivateProfile_switches_through_profile_service_and_closes_menu()
    {
        using var harness = new ShellHarness();
        harness.Shell.IsProfileMenuOpen = true;

        await harness.Shell.ActivateProfileAsync("general");

        Assert.Equal(["general"], harness.Profiles.Activations);
        Assert.False(harness.Shell.IsProfileMenuOpen);

        await harness.Shell.ActivateProfileAsync("poe2");
        Assert.Single(harness.Profiles.Activations);
    }

    [Fact]
    public async Task ActivateProfile_reports_failure_via_toast()
    {
        using var harness = new ShellHarness();
        harness.Profiles.OnActivate = _ => Task.FromException(new InvalidOperationException("nope"));

        await harness.Shell.ActivateProfileAsync("general");

        Assert.Contains(harness.Toasts.Toasts, toast => toast.Message.Contains("Could not switch profile", StringComparison.Ordinal));
    }

    [Fact]
    public void Mic_level_burst_updates_live_without_rebuilding_gear_or_resetting_transient_state()
    {
        using var harness = new ShellHarness();
        GearViewModel gear = harness.Character.Gear;
        Assert.True(gear.HasSlot("Weapon"));
        Assert.True(gear.SelectSlot("Weapon", scrollIntoView: false));
        gear.ToggleRawCommand.Execute(null);
        gear.ClearAllCommand.Execute(null);
        Assert.True(gear.IsRawExpanded);
        Assert.True(gear.IsConfirmingClearAll);

        GearSlotItemViewModel[] bindings = gear.Slots.ToArray();
        int collectionChanges = 0;
        gear.Slots.CollectionChanged += (_, _) => collectionChanges++;

        for (int index = 0; index < 50; index++)
        {
            harness.Events.Emit(new UiMicLevelEvent(index / 49.0, index / 10.0));
        }

        Assert.Equal(1.0, harness.Live.MicLevel, 3);
        Assert.Equal(4.9, harness.Live.RecordingElapsedS, 3);
        Assert.True(gear.IsRawExpanded);
        Assert.True(gear.IsConfirmingClearAll);
        Assert.Equal("Weapon", gear.SelectedSlot);
        Assert.Equal(bindings.Length, gear.Slots.Count);
        for (int index = 0; index < bindings.Length; index++)
        {
            Assert.Same(bindings[index], gear.Slots[index]);
        }

        Assert.Equal(0, collectionChanges);
    }

    [Fact]
    public void Token_and_client_log_events_update_only_their_targets()
    {
        using var harness = new ShellHarness();
        UiSnapshot withTurn = ShellHarness.Snapshot(turnCount: 1) with
        {
            State = UiState.Thinking,
            Turns =
            [
                new TurnRecord
                {
                    TurnId = "t1",
                    Question = "What next?",
                    Answer = string.Empty,
                    Mode = PttMode.Vision,
                    Status = "thinking",
                },
            ],
        };
        harness.Shell.ApplySnapshot(withTurn);
        GearViewModel gear = harness.Character.Gear;
        Assert.True(gear.SelectSlot("Weapon", scrollIntoView: false));
        gear.ToggleRawCommand.Execute(null);
        Assert.True(gear.IsRawExpanded);

        harness.Events.Emit(new UiTokenEvent("t1", "Hello "));
        harness.Events.Emit(new UiTokenEvent("t1", "world"));

        TurnItemViewModel turn = Assert.Single(harness.Live.Turns);
        Assert.Equal("Hello world", turn.Answer);
        Assert.True(turn.IsSpeaking);
        Assert.True(turn.IsStreaming);
        Assert.True(gear.IsRawExpanded);
        Assert.Equal("Weapon", gear.SelectedSlot);

        harness.Events.Emit(new UiClientLogEvent(new ClientLogState
        {
            Connected = true,
            Zone = "Clearfell",
            AreaLevel = 4,
            Character = "Mirelle",
            Level = 12,
        }));

        Assert.Contains("Clearfell", harness.Live.Companion.ClientSummaryText, StringComparison.Ordinal);
        Assert.Equal("Clearfell", harness.Settings.ClientLog?.Zone);
        Assert.True(gear.IsRawExpanded);
    }

    [Fact]
    public void Tray_properties_follow_snapshot_ui_flags_and_state_tooltip()
    {
        using var harness = new ShellHarness();
        UiSnapshot baseSnapshot = ShellHarness.Snapshot(state: UiState.Ready);

        harness.Shell.ApplySnapshot(baseSnapshot);
        Assert.False(harness.Shell.MinimizeToTray);
        Assert.False(harness.Shell.CloseToTray);
        Assert.False(harness.Shell.TrayEnabled);
        Assert.False(harness.Shell.CanStopSpeaking);
        Assert.Equal("Backseat - Ready (Path of Exile 2)", harness.Shell.TrayToolTip);

        harness.Shell.ApplySnapshot(baseSnapshot with
        {
            Ui = new UiSettingsView { MinimizeToTray = true },
        });
        Assert.True(harness.Shell.MinimizeToTray);
        Assert.False(harness.Shell.CloseToTray);
        Assert.True(harness.Shell.TrayEnabled);

        harness.Shell.ApplySnapshot(baseSnapshot with
        {
            State = UiState.Speaking,
            Ui = new UiSettingsView { CloseToTray = true },
        });
        Assert.False(harness.Shell.MinimizeToTray);
        Assert.True(harness.Shell.CloseToTray);
        Assert.True(harness.Shell.TrayEnabled);
        Assert.True(harness.Shell.CanStopSpeaking);
        Assert.Equal("Backseat - Speaking (Path of Exile 2)", harness.Shell.TrayToolTip);
    }

    [Fact]
    public void Ui_settings_event_refreshes_snapshot_ui_and_tray_properties()
    {
        using var harness = new ShellHarness();
        var changed = new UiSettingsView
        {
            SpeakTypedReplies = true,
            MinimizeToTray = true,
            CloseToTray = true,
        };
        harness.Events.Snapshot = ShellHarness.Snapshot() with { Ui = changed };

        List<string> notified = [];
        harness.Shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not null)
            {
                notified.Add(e.PropertyName);
            }
        };

        harness.Events.Emit(new UiSettingsEvent(changed));

        Assert.Same(changed, harness.Shell.Snapshot.Ui);
        Assert.True(harness.Shell.MinimizeToTray);
        Assert.True(harness.Shell.CloseToTray);
        Assert.True(harness.Shell.TrayEnabled);
        Assert.True(harness.Live.SpeakTypedReplies);
        Assert.Contains(nameof(ShellViewModel.MinimizeToTray), notified);
        Assert.Contains(nameof(ShellViewModel.CloseToTray), notified);
        Assert.Contains(nameof(ShellViewModel.TrayEnabled), notified);
        Assert.Contains(nameof(ShellViewModel.TrayToolTip), notified);
    }

    [Fact]
    public void Ui_context_usage_event_refreshes_snapshot_and_usage_properties()
    {
        using var harness = new ShellHarness();
        var usage = new ContextUsageInfo
        {
            InputTokens = 1200,
            OutputTokens = 300,
            TotalTokens = 1500,
            ContextWindowTokens = 1000000,
            Model = "gemini-4-neon-low",
        };
        harness.Events.Snapshot = ShellHarness.Snapshot(
            state: UiState.Ready,
            engine: new EngineStatus
            {
                LlmReady = true,
                LlmModel = "gemini-4-neon-low",
            }) with { ContextUsage = usage };

        harness.Events.Emit(new UiContextUsageEvent(usage));

        Assert.Same(usage, harness.Shell.Snapshot.ContextUsage);
        Assert.Same(usage, harness.Live.ContextUsage);
        Assert.Same(usage, harness.Live.Companion.ContextUsage);
        Assert.False(harness.Live.ShowHeaderContextWarningPill);
        Assert.False(harness.Live.ShowHeaderContextUsage);
        Assert.NotEmpty(harness.Live.HeaderContextText);
        Assert.NotEmpty(harness.Live.Companion.ContextUsageText);
    }

    [Fact]
    public void Ui_llm_config_event_refreshes_snapshot_header_effort_and_context_window()
    {
        using var harness = new ShellHarness();
        var usage = new ContextUsageInfo
        {
            InputTokens = 500,
            OutputTokens = 100,
            TotalTokens = 600,
            ContextWindowTokens = 2000000,
            IsEstimatedWindow = true,
            Model = "claude-opus-5-5-high",
        };
        harness.Events.Snapshot = ShellHarness.Snapshot(
            state: UiState.Ready,
            engine: new EngineStatus
            {
                LlmReady = true,
                LlmModel = "claude-opus-5-5-high",
                LlmEffort = "high",
            }) with { ContextUsage = usage, TurnCount = 0, MaxTurns = 20 };

        harness.Events.Emit(new UiLlmConfigEvent(
            "claude-opus-5-5-high",
            "high",
            usage,
            0,
            20));

        Assert.Equal("claude-opus-5-5-high", harness.Shell.Snapshot.Engine.LlmModel);
        Assert.Equal("high", harness.Shell.Snapshot.Engine.LlmEffort);
        Assert.Equal("Path of Exile 2 \u00b7 claude-opus-5-5-high", harness.Live.HeaderSubtitle);
        Assert.Equal("claude-opus-5-5-high", harness.Live.Companion.ActiveModel);
        Assert.Equal("high", harness.Live.Companion.ActiveEffort);
        Assert.Same(usage, harness.Shell.Snapshot.ContextUsage);
        Assert.Same(usage, harness.Live.Companion.ContextUsage);
    }

    [Fact]
    public void Ui_warmup_event_refreshes_snapshot_and_starting_rows()
    {
        using var harness = new ShellHarness();
        var warmup = new WarmupProgress
        {
            Steps =
            [
                new WarmupStepInfo
                {
                    Id = WarmupStepIds.Cuda,
                    Label = "Checking CUDA runtime & cuDNN",
                    Detail = "Checking CUDA 13 and cuDNN 9",
                    State = WarmupStepState.Running,
                    ProgressPercent = 42.0,
                },
                new WarmupStepInfo
                {
                    Id = WarmupStepIds.ClientLog,
                    Label = "Watching Client.txt",
                    Detail = "Watching Client.txt",
                    State = WarmupStepState.Done,
                },
                new WarmupStepInfo
                {
                    Id = WarmupStepIds.Whisper,
                    Label = "Loading Whisper STT",
                    Detail = "Whisper model cache",
                    State = WarmupStepState.Waiting,
                },
                new WarmupStepInfo
                {
                    Id = WarmupStepIds.Kokoro,
                    Label = "Loading Kokoro TTS",
                    Detail = "Kokoro voice cache",
                    State = WarmupStepState.Waiting,
                },
                new WarmupStepInfo
                {
                    Id = WarmupStepIds.Agy,
                    Label = "Warming agy session",
                    Detail = "agy subscription session",
                    State = WarmupStepState.Waiting,
                },
            ],
        };
        harness.Events.Snapshot = ShellHarness.Snapshot(state: UiState.Starting) with { Warmup = warmup };

        harness.Events.Emit(new UiWarmupEvent(warmup));

        Assert.Equal(UiState.Starting, harness.Shell.Snapshot.State);
        Assert.NotNull(harness.Shell.Snapshot.Warmup);
        Assert.Equal(5, harness.Live.WarmupRows.Count);
        Assert.Equal(WarmupStepIds.Cuda, harness.Live.WarmupRows[0].Id);
        Assert.Equal("42%", harness.Live.WarmupRows[0].StatusText);
        Assert.Equal("Ready", harness.Live.WarmupRows[1].StatusText);
        Assert.Equal("Waiting", harness.Live.WarmupRows[2].StatusText);
        Assert.True(harness.Live.ShowStarting);
    }

    [Fact]
    public async Task Ui_state_listening_event_stops_settings_mic_test()
    {
        var audioTest = new FakeAudioTestService();
        using var harness = new ShellHarness(audioTest: audioTest);
        await harness.Settings.EnsureLoadedAsync();
        harness.Settings.ToggleMicTestCommand.Execute(null);
        Assert.True(harness.Settings.IsMicTesting);
        Assert.Equal(1, audioTest.StartCalls);

        harness.Events.Emit(new UiStateEvent(UiState.Listening, PttMode.Vision, "Listening", null));

        Assert.False(harness.Settings.IsMicTesting);
        Assert.Equal(1, audioTest.StopCalls);
        Assert.Equal("--", harness.Settings.MicTestLevelText);
        Assert.Equal(UiState.Listening, harness.Live.State);
    }

    [Fact]
    public async Task Ui_state_listening_event_stops_voice_preview()
    {
        var audioTest = new FakeAudioTestService();
        var preview = new FakeVoicePreviewService();
        using var harness = new ShellHarness(audioTest: audioTest, voicePreview: preview);
        await harness.Settings.EnsureLoadedAsync();

        harness.Events.Emit(new UiStateEvent(UiState.Listening, PttMode.Vision, "Listening", null));

        Assert.True(preview.StopCalls >= 1);
        Assert.Equal(1, audioTest.StopCalls);
    }

    [Fact]
    public void Dispose_stops_mic_test_before_unsubscribing()
    {
        var audioTest = new FakeAudioTestService();
        var harness = new ShellHarness(audioTest: audioTest);

        harness.Shell.Dispose();

        Assert.True(audioTest.StopCalls >= 1);
        harness.Toasts.Dispose();
        harness.Character.Dispose();
    }

    [Fact]
    public void ToggleCompanion_and_profile_menu_commands_update_state()
    {
        using var harness = new ShellHarness();

        bool initial = harness.Shell.CompanionOpen;
        harness.Shell.ToggleCompanionCommand.Execute(null);
        Assert.Equal(!initial, harness.Shell.CompanionOpen);
        Assert.Equal(!initial, harness.Live.IsCompanionOpen);

        harness.Shell.OpenProfileMenuCommand.Execute(null);
        Assert.True(harness.Shell.IsProfileMenuOpen);
        harness.Shell.CloseProfileMenuCommand.Execute(null);
        Assert.False(harness.Shell.IsProfileMenuOpen);
        harness.Shell.ToggleProfileMenuCommand.Execute(null);
        Assert.True(harness.Shell.IsProfileMenuOpen);
        harness.Shell.CloseOverlaysCommand.Execute(null);
        Assert.False(harness.Shell.IsProfileMenuOpen);
    }

    [Fact]
    public void OpenProfilesSettingsCommand_closes_profile_menu_navigates_settings_and_requests_section()
    {
        using var harness = new ShellHarness();
        int requests = 0;
        harness.Settings.ProfilesSectionRequested += (_, _) => requests++;

        harness.Shell.IsProfileMenuOpen = true;
        harness.Shell.OpenProfilesSettingsCommand.Execute(null);

        Assert.False(harness.Shell.IsProfileMenuOpen);
        Assert.Equal(AppView.Settings, harness.Shell.ActiveView);
        Assert.True(harness.Shell.IsSettingsView);
        Assert.Equal("Active", harness.Shell.SettingsNavTag);
        Assert.Equal(1, requests);
    }

    [Fact]
    public void UiProfilesUpdatedEvent_refreshes_profiles_menu_and_settings_active_badge()
    {
        var manager = new AppTestProfileManager();
        using var harness = new ShellHarness(profileManager: manager);
        Assert.True(harness.Settings.Profiles.IsAvailable);
        Assert.True(harness.Settings.Profiles.Profiles.Single(row => row.Key == "poe2").IsActive);

        IReadOnlyList<ProfileSummary> profiles =
        [
            new ProfileSummary { Key = "poe2", DisplayName = "Path of Exile 2" },
            new ProfileSummary { Key = "general", DisplayName = "General Gaming" },
            new ProfileSummary { Key = "souls", DisplayName = "Souls / Action" },
        ];
        manager.Records =
        [
            new ProfileRecord
            {
                Key = "poe2",
                DisplayName = "Path of Exile 2",
                MemorySchema = "poe2",
                PromptFile = "profiles/poe2.md",
                IsActive = false,
            },
            new ProfileRecord
            {
                Key = "general",
                DisplayName = "General Gaming",
                MemorySchema = "generic",
                PromptFile = "profiles/general.md",
                IsActive = true,
            },
            new ProfileRecord
            {
                Key = "souls",
                DisplayName = "Souls / Action",
                MemorySchema = "generic",
                PromptFile = "profiles/souls.md",
                IsActive = false,
            },
        ];
        harness.Events.Snapshot = ShellHarness.Snapshot(activeProfile: "general") with { Profiles = profiles };

        harness.Events.Emit(new UiProfilesUpdatedEvent(profiles));

        Assert.Equal(3, harness.Shell.Profiles.Count);
        Assert.Equal("general", harness.Shell.ActiveProfileKey);
        Assert.Equal("General Gaming", harness.Shell.ActiveProfileDisplayName);
        Assert.Equal(3, harness.Shell.ProfileMenuItems.Count);
        Assert.Contains(harness.Shell.ProfileMenuItems, item => item.Key == "general" && item.IsActive);
        Assert.Contains(harness.Shell.ProfileMenuItems, item => item.Key == "souls" && !item.IsActive);
        Assert.Equal(3, harness.Settings.Profiles.Profiles.Count);
        Assert.True(harness.Settings.Profiles.Profiles.Single(row => row.Key == "general").IsActive);
        Assert.False(harness.Settings.Profiles.Profiles.Single(row => row.Key == "poe2").IsActive);
    }

    [Fact]
    public void UiSoulUpdatedEvent_syncs_settings_character_and_live_chip_together()
    {
        string root = Path.Combine(Path.GetTempPath(), "backseat-shell-soul-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var soulStore = new SoulStore(Path.Combine(root, "SOUL.md"));
            soulStore.EnsureSeeded();
            using var harness = new ShellHarness(soulStore: soulStore);

            TurnRecord turn = new()
            {
                TurnId = "t-soul",
                Question = "Be more tactical",
                Answer = "Switched to Dry & tactical.",
                Mode = PttMode.Typed,
                Status = "done",
            };
            harness.Shell.ApplySnapshot(ShellHarness.Snapshot(turnCount: 1) with { Turns = [turn] });

            SoulUpdateResult applied = soulStore.ApplyStructuredUpdate(
                new SoulUpdateRequest { Tone = "dry_tactical", AddFocusAreas = ["Boss Mechanics"] },
                MemoryOrigin.Agent,
                "t-soul");
            var change = new MemoryChangeInfo
            {
                Kind = ChangeKind.Soul,
                Label = applied.Summary,
                Rev = applied.SoulRev,
                Origin = MemoryOrigin.Agent,
                Undoable = true,
                Undone = false,
            };

            // Wire SoulStore.SoulUpdated -> Events so Undo propagates back through ShellViewModel.
            soulStore.SoulUpdated += evt =>
            {
                harness.Events.Emit(new UiSoulUpdatedEvent(
                    evt.Document.Content,
                    new MemoryChangeInfo
                    {
                        Kind = evt.Change.Kind,
                        Label = evt.Change.Label,
                        Rev = evt.Change.Rev,
                        Origin = evt.Change.Origin,
                        Undoable = evt.Change.Undoable,
                        Undone = false,
                        Undoes = evt.Change.Undoes,
                    },
                    evt.TurnId));
            };

            harness.Events.Emit(new UiSoulUpdatedEvent(applied.Document.Content, change, "t-soul"));

            Assert.Equal(SoulTone.DryTactical, harness.Settings.Soul.SelectedSoulTone);
            Assert.Equal(SoulTone.DryTactical, harness.Character.SoulMemory.SelectedSoulTone);
            Assert.True(harness.Settings.Soul.SoulFocusOptions.Single(o => o.Label == "Boss Mechanics").IsSelected);
            Assert.True(harness.Character.SoulMemory.SoulFocusOptions.Single(o => o.Label == "Boss Mechanics").IsSelected);
            Assert.False(harness.Settings.Soul.IsSoulDirty);
            Assert.False(harness.Character.SoulMemory.IsSoulDirty);

            MemoryChipViewModel chip = Assert.Single(harness.Live.Turns.Single().MemoryChanges);
            Assert.Equal(ChangeKind.Soul, chip.Kind);
            Assert.Equal(applied.SoulRev, chip.Rev);
            Assert.True(chip.CanUndo);
            Assert.Equal("IconSpark", HistoryEntryViewModel.KindIconFor([ChangeKind.Soul]));

            chip.UndoCommand.Execute(null);

            Assert.True(chip.Undone);
            Assert.Equal(SoulTone.CalmDirect, harness.Settings.Soul.SelectedSoulTone);
            Assert.Equal(SoulTone.CalmDirect, harness.Character.SoulMemory.SelectedSoulTone);
            Assert.False(harness.Settings.Soul.SoulFocusOptions.Single(o => o.Label == "Boss Mechanics").IsSelected);
            Assert.False(harness.Character.SoulMemory.SoulFocusOptions.Single(o => o.Label == "Boss Mechanics").IsSelected);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void HandleEscape_is_scoped_to_the_active_view()
    {
        using var harness = new ShellHarness();
        harness.Shell.ApplySnapshot(ShellHarness.Snapshot());

        // Leave Live Companion on Handoff and switch to Character with History closed.
        harness.Shell.Navigate(AppView.Live);
        harness.Live.Companion.NavigateTo(CompanionSubView.Handoff);
        harness.Shell.Navigate(AppView.Character);
        Assert.False(harness.Character.IsHistoryOpen);

        Assert.False(harness.Shell.HandleEscape());
        Assert.Equal(CompanionSubView.Handoff, harness.Live.Companion.ActiveSubView);

        // Open Character History, switch back to Live with Companion on Memory.
        harness.Character.ToggleHistoryCommand.Execute(null);
        Assert.True(harness.Character.IsHistoryOpen);
        harness.Shell.Navigate(AppView.Live);
        harness.Live.Companion.NavigateTo(CompanionSubView.Memory);

        Assert.True(harness.Shell.HandleEscape());
        Assert.True(harness.Character.IsHistoryOpen);
        Assert.Equal(CompanionSubView.Overview, harness.Live.Companion.ActiveSubView);
    }

    private sealed class ShellHarness : IDisposable
    {
        private readonly ImmediateUiDispatcher _dispatcher = new();

        public ShellHarness(
            FakeAudioTestService? audioTest = null,
            FakeVoicePreviewService? voicePreview = null,
            IChatSessionStore? chatSessionStore = null,
            IProfileManager? profileManager = null,
            Action<string>? onDismissPlayerProfilePrompt = null,
            SoulStore? soulStore = null)
        {
            Toasts = new ToastService(_dispatcher, timerFactory: (_, _) => new NoopTimer());
            Config = new AppTestConfigService();
            Orchestrator = new AppTestOrchestrator();
            Profiles = new AppTestProfileDocumentService();
            Guides = new AppTestGuideService();
            AudioDevices = new AppTestAudioDeviceService();
            Clipboard = new AppTestClipboard();
            Memory = new AppTestMemoryService
            {
                ViewResult = Poe2Memory(),
                GearSlotsResult = GearSlots(),
            };
            Events = new FakeEventSource { Snapshot = Snapshot() };

            ShellViewModel? shell = null;
            GuidesVm = new GuidesViewModel(
                _dispatcher,
                Toasts,
                Profiles,
                Guides,
                () => []);
            Live = new LiveViewModel(
                _dispatcher,
                Toasts,
                Orchestrator,
                Memory,
                Clipboard,
                () => shell?.ShowCharacterNotes(),
                slot => shell?.ShowCharacterGearSlot(slot),
                () => true,
                chatSessions: chatSessionStore,
                soulStore: soulStore,
                guidesViewModel: GuidesVm);
            Character = new CharacterViewModel(
                _dispatcher,
                Toasts,
                Orchestrator,
                Memory,
                Clipboard,
                Events,
                soulStore: soulStore);
            Settings = new SettingsViewModel(
                _dispatcher,
                Toasts,
                Config,
                AudioDevices,
                audioTest: audioTest,
                voicePreview: voicePreview,
                profileManager: profileManager,
                soulStore: soulStore);
            shell = new ShellViewModel(
                _dispatcher,
                Toasts,
                Orchestrator,
                Config,
                Profiles,
                Guides,
                AudioDevices,
                Clipboard,
                Memory,
                Live,
                Character,
                GuidesVm,
                Settings,
                events: Events,
                onDismissPlayerProfilePrompt: onDismissPlayerProfilePrompt);
            Shell = shell;
            Shell.ApplySnapshot(Snapshot());
        }

        public FakeEventSource Events { get; }

        public ToastService Toasts { get; }

        public AppTestConfigService Config { get; }

        public AppTestOrchestrator Orchestrator { get; }

        public AppTestProfileDocumentService Profiles { get; }

        public AppTestGuideService Guides { get; }

        public AppTestAudioDeviceService AudioDevices { get; }

        public AppTestClipboard Clipboard { get; }

        public AppTestMemoryService Memory { get; }

        public LiveViewModel Live { get; }

        public CharacterViewModel Character { get; }

        public GuidesViewModel GuidesVm { get; }

        public SettingsViewModel Settings { get; }

        public ShellViewModel Shell { get; }

        public static UiSnapshot Snapshot(
            UiState state = UiState.Ready,
            string activeProfile = "poe2",
            EngineStatus? engine = null,
            ClientLogState? clientLog = null,
            int turnCount = 0,
            MemoryView? memory = null)
        {
            return new UiSnapshot
            {
                State = state,
                Detail = "Hold F9 or F10",
                ActiveProfile = activeProfile,
                Profiles =
                [
                    new ProfileSummary { Key = "poe2", DisplayName = "Path of Exile 2" },
                    new ProfileSummary { Key = "general", DisplayName = "General Gaming" },
                ],
                TurnCount = turnCount,
                MaxTurns = 20,
                Memory = memory ?? Poe2Memory(),
                GearSlots = GearSlots(),
                Engine = engine ?? new EngineStatus(),
                ClientLog = clientLog ?? new ClientLogState(),
                Hotkeys = new HotkeysConfigView(),
            };
        }

        public static MemoryView Poe2Memory() => new()
        {
            Profile = "poe2",
            SchemaKey = "poe2",
            Rev = 4,
            Sections = ["gear", "skills", "passives", "character", "goals", "notes"],
            Character = new CharacterInfoView
            {
                Name = "Herrocem",
                CharClass = "Witch",
                Ascendancy = "Lich",
                Level = 42,
                League = "Standard",
            },
            Passives = new PassivesView(),
        };

        public static IReadOnlyList<GearSlotInfo> GearSlots() =>
        [
            new GearSlotInfo
            {
                Slot = "Helmet",
                Occupied = true,
                Name = "Crown of the Inward Eye",
                BaseType = "Prophet Crown",
                ItemClass = "Helmet",
                Rarity = "rare",
                RawText = "Crown of the Inward Eye",
            },
            new GearSlotInfo
            {
                Slot = "Weapon",
                Occupied = true,
                Name = "Brimstone Weaver",
                BaseType = "Wand",
                ItemClass = "Wand",
                Rarity = "rare",
                RawText = "Brimstone Weaver",
            },
        ];

        public void Dispose()
        {
            Shell.Dispose();
            Character.Dispose();
            Toasts.Dispose();
        }

        private sealed class NoopTimer : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}
