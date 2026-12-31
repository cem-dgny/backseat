using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Backseat.App.Controls.Common;
using Backseat.App.Controls.Live;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class LiveViewStaTests
{
    [Fact]
    public void LiveView_renders_all_states_at_wide_and_compact_without_binding_errors_or_overflow()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            harness.Profiles.OnGet = key => Task.FromResult(new ProfileDocument
            {
                Key = key,
                DisplayName = "Path of Exile 2",
                PromptFile = "C:/repo/profiles/poe2.md",
                Content = "## Act 1\n- **Spell**: Fireball\n- **Gear**: Rare wand",
            });
            LiveViewModel vm = harness.ViewModel;
            var view = new LiveView { DataContext = vm };

            UiSnapshot[] snapshots =
            [
                LiveTestData.Ready(),
                LiveTestData.Ready() with
                {
                    State = UiState.Listening,
                    Mode = PttMode.Clipboard,
                    MicLevel = 0.6,
                    RecordingElapsedS = 12,
                },
                LiveTestData.Ready() with { State = UiState.Thinking, Detail = "Searching" },
                LiveTestData.Ready() with { State = UiState.Speaking, Detail = "Answer playing" },
                LiveTestData.Ready() with
                {
                    State = UiState.Starting,
                    Detail = "Loading models",
                    Engine = new EngineStatus
                    {
                        ClientLogReady = true,
                        SttReady = true,
                        TtsReady = false,
                        LlmReady = false,
                        SttModel = "whisper-large-v3-turbo",
                    },
                },
                LiveTestData.Ready() with
                {
                    TurnCount = 2,
                    Turns =
                    [
                        LiveTestData.Turn("t1") with
                        {
                            MemoryChanges =
                            [
                                LiveTestData.Change(5, "Updated Weapon -> Brimstone Weaver"),
                                LiveTestData.Change(6, "Saved 4 skills", undoable: false),
                            ],
                        },
                        LiveTestData.Turn("t2", status: "done"),
                    ],
                    CompactionMarkers = [new CompactionMarker { AfterTurnId = "t1", Reason = "manual" }],
                    Compaction = LiveTestData.Compaction(
                        status: "failed",
                        lastOutcome: "failed",
                        lastError: "invalid summary format"),
                    GearSlots =
                    [
                        new GearSlotInfo { Slot = "Helmet", Occupied = true, Name = "Crown", Rarity = "rare" },
                    ],
                },
                LiveTestData.Ready() with
                {
                    State = UiState.Error,
                    Error = new UiErrorInfo
                    {
                        Code = "agy_signed_out",
                        Title = "agy signed out",
                        Message = "Sign in again",
                        Hint = "Run agy login",
                    },
                },
            ];

            foreach (UiSnapshot snapshot in snapshots)
            {
                vm.ApplySnapshot(snapshot);
                foreach ((int width, bool expectInline, bool expectDrawer, double companionWidth) in new[]
                         {
                             (1280, true, false, 320.0),
                             (960, true, false, 320.0),
                             (760, false, true, 320.0),
                             (560, false, true, 260.0),
                         })
                {
                    Layout(view, width, 800);

                    Assert.Equal(52, FindNamed<Border>(view, "HeaderBorder").ActualHeight);
                    Assert.True(view.ActualWidth <= width + 0.5, $"View overflowed at {width}.");
                    Assert.True(view.DesiredSize.Width <= width + 0.5, $"Desired width overflowed at {width}.");
                    Assert.Equal(
                        Visibility.Collapsed,
                        FindNamed<ScrollViewer>(view, "StreamScroll").ComputedHorizontalScrollBarVisibility);

                    var companionHost = FindNamed<Border>(view, "CompanionHost");
                    var splitter = FindNamed<GridSplitter>(view, "CompanionSplitter");
                    var drawerHost = FindNamed<Border>(view, "CompanionDrawerHost");
                    Assert.Equal(
                        expectInline ? Visibility.Visible : Visibility.Collapsed,
                        companionHost.Visibility);
                    Assert.Equal(
                        expectInline ? Visibility.Visible : Visibility.Collapsed,
                        splitter.Visibility);
                    Assert.Equal(
                        expectDrawer ? Visibility.Visible : Visibility.Collapsed,
                        drawerHost.Visibility);
                    Assert.Equal(companionWidth, vm.CompanionWidth);
                    if (expectInline)
                    {
                        Assert.Equal(companionWidth, companionHost.ActualWidth, 1.0);
                    }
                    if (expectDrawer)
                    {
                        Assert.Equal(Math.Min(340, width - 36), drawerHost.ActualWidth, 1.0);
                    }
                }
            }
        });
    }

    [Fact]
    public void LiveView_conversation_pill_is_collapsed_idle_visible_and_clickable_active_without_overflow()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness(providerDetector: new FakeProviderDetector());
            LiveViewModel vm = harness.ViewModel;
            UiSnapshot ready = LiveTestData.Ready();
            vm.ApplySnapshot(ready);
            var view = new LiveView { DataContext = vm };

            Layout(view, 1280, 800);
            Button pill = FindNamed<Button>(view, "ConversationPill");
            Assert.Equal(Visibility.Collapsed, pill.Visibility);
            Assert.Equal("End conversation mode", AutomationProperties.GetName(pill));
            // Includes the Trusted links row under Memory & continuity.
            // Starter prompt chips stay hidden until Personalize is skipped or completed.
            Assert.Equal(16, CountVisibleInteractiveControls(view));

            vm.ApplySnapshot(ready with
            {
                ConversationActive = true,
                State = UiState.Listening,
                RecordingElapsedS = 4,
            });
            Layout(view, 1280, 800);

            Assert.Equal(Visibility.Visible, pill.Visibility);
            Assert.True(pill.IsEnabled);
            Assert.Same(vm.ToggleConversationCommand, pill.Command);
            Assert.Equal("Hands-free conversation active. Click or press F8 to end.", pill.ToolTip);
            Assert.Equal("Mic live \u00b7 F8", vm.ConversationPillText);
            Assert.Equal("0:04 \u00b7 Press F8 to end", vm.StatusDetail);
            Assert.Equal("Live \u00b7 Listening", vm.StatusHeadline);
            Assert.Contains(
                FindVisualChildren<TextBlock>(pill),
                block => block.Text == "Mic live \u00b7 F8");
            Assert.Equal(15, CountVisibleInteractiveControls(view));

            Assert.IsType<AsyncRelayCommand>(pill.Command).ExecuteAsync().GetAwaiter().GetResult();
            Assert.Equal(1, harness.Orchestrator.ToggleConversationCalls);

            foreach (int width in new[] { 1280, 560 })
            {
                Layout(view, width, 800);
                Assert.True(view.ActualWidth <= width + 0.5, $"View overflowed at {width}.");
                Assert.True(view.DesiredSize.Width <= width + 0.5, $"Desired width overflowed at {width}.");
                Assert.Equal(
                    Visibility.Collapsed,
                    FindNamed<ScrollViewer>(view, "StreamScroll").ComputedHorizontalScrollBarVisibility);
                Rect bounds = pill.TransformToAncestor(view)
                    .TransformBounds(new Rect(0, 0, pill.ActualWidth, pill.ActualHeight));
                Assert.True(bounds.Right <= width + 0.5, $"Conversation pill overflowed at {width}.");
                Assert.True(bounds.Height > 0 && bounds.Width > 0);
            }

            Assert.True(vm.IsCompact);
            Assert.Equal("Mic live", vm.ConversationPillText);
            Assert.Contains(FindVisualChildren<TextBlock>(pill), block => block.Text == "Mic live");
            Assert.DoesNotContain(FindVisualChildren<TextBlock>(pill), block => block.Text == "Mic live \u00b7 F8");
        });
    }

    [Fact]
    public void LiveView_open_mic_welcome_copy_keeps_16_idle_and_15_active_control_counts()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness(providerDetector: new FakeProviderDetector());
            LiveViewModel vm = harness.ViewModel;
            UiSnapshot openMic = LiveTestData.Ready() with
            {
                Ui = new UiSettingsView { RecordingMode = "open_mic" },
                IsMicMuted = false,
                IsOpenMicActive = true,
            };
            vm.ApplySnapshot(openMic);
            var view = new LiveView { DataContext = vm };

            Layout(view, 1280, 800);

            Assert.Equal(16, CountVisibleInteractiveControls(view));
            Assert.Equal(Visibility.Collapsed, FindNamed<Button>(view, "ConversationPill").Visibility);
            Assert.Equal("Hands-free ready", vm.StatusHeadline);
            string[] texts = FindVisualChildren<TextBlock>(view).Select(block => block.Text).ToArray();
            Assert.Contains(
                "Press once to start or end Conversation mode. Open Mic listens automatically when you speak.",
                texts);
            Assert.Contains(
                "Hold to ask with a screenshot of what is on screen. Hands-free listening resumes after.",
                texts);
            Assert.DoesNotContain(texts, text => text.Contains("Hold a key in game", StringComparison.Ordinal));
            Assert.DoesNotContain(texts, text => text.Contains("Tap a key in game", StringComparison.Ordinal));

            Layout(view, 560, 800);
            Assert.Equal(16, CountVisibleInteractiveControls(view));
            Assert.True(view.ActualWidth <= 560.5);

            vm.ApplySnapshot(openMic with
            {
                ConversationActive = true,
                State = UiState.Listening,
                RecordingElapsedS = 4,
            });
            Layout(view, 1280, 800);

            Button pill = FindNamed<Button>(view, "ConversationPill");
            Assert.Equal(Visibility.Visible, pill.Visibility);
            Assert.Equal("Mic live \u00b7 F8", vm.ConversationPillText);
            Assert.Equal("Live \u00b7 Listening", vm.StatusHeadline);
            Assert.Equal(15, CountVisibleInteractiveControls(view));
            Assert.True(view.ActualWidth <= 1280.5);
        });
    }

    [Fact]
    public void LiveView_defaults_companion_collapsed_below_1200_and_preserves_user_toggle()
    {
        RunWithBindingTrace(() =>
        {
            using var collapsed = new LiveHarness();
            LiveViewModel collapsedVm = collapsed.ViewModel;
            collapsedVm.ApplySnapshot(LiveTestData.Ready());
            var collapsedView = new LiveView { DataContext = collapsedVm };
            Layout(collapsedView, 1199, 800);

            Assert.False(collapsedVm.IsCompanionOpen);
            Assert.Equal(
                Visibility.Collapsed,
                FindNamed<Border>(collapsedView, "CompanionHost").Visibility);

            Button toggle = FindButton(collapsedView, "Toggle companion panel");
            toggle.Command!.Execute(null);
            Layout(collapsedView, 1199, 800);
            Assert.True(collapsedVm.IsCompanionOpen);
            Assert.Equal(
                Visibility.Visible,
                FindNamed<Border>(collapsedView, "CompanionHost").Visibility);

            using var open = new LiveHarness();
            LiveViewModel openVm = open.ViewModel;
            openVm.ApplySnapshot(LiveTestData.Ready());
            var openView = new LiveView { DataContext = openVm };
            Layout(openView, 1200, 800);
            Assert.True(openVm.IsCompanionOpen);
            Assert.Equal(
                Visibility.Visible,
                FindNamed<Border>(openView, "CompanionHost").Visibility);
        });
    }

    [Fact]
    public void LiveView_welcome_shows_two_core_keys_and_no_header_chat_buttons()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            vm.ApplySnapshot(LiveTestData.Ready());
            var view = new LiveView { DataContext = vm };
            Layout(view, 1280, 800);

            string[] keycaps = FindVisualChildren<KeycapBadge>(view)
                .Select(badge => badge.Text)
                .ToArray();
            Assert.Equal(["F8", "F9"], keycaps);
            Assert.DoesNotContain("F10", keycaps);
            Assert.DoesNotContain("CTRL+F9", keycaps);
            Assert.DoesNotContain("CTRL+F10", keycaps);
            Assert.DoesNotContain("CTRL+SHIFT+G", keycaps);
            Assert.Equal(
                Visibility.Collapsed,
                FindNamed<StackPanel>(view, "ClipboardShortcut").Visibility);

            string[] texts = FindVisualChildren<TextBlock>(view).Select(block => block.Text).ToArray();
            Assert.Contains("Ask Backseat while you play", texts);
            Assert.Contains("Talk", texts);
            Assert.Contains("Talk + Screenshot", texts);
            Assert.Contains(vm.TalkHintText, texts);
            Assert.Contains(vm.VisionHintText, texts);
            Assert.Contains(vm.WelcomeFooterHint, texts);
            Assert.DoesNotContain("F10", texts);
            Assert.DoesNotContain("Ask about copied text or images", texts);
            Assert.DoesNotContain("Or just type / paste below.", texts);
            Assert.DoesNotContain("Voice + Screen", texts);
            Assert.DoesNotContain("Voice only", texts);
            Assert.DoesNotContain("Stage multiple items", texts);
            Assert.DoesNotContain("Save gear", texts);

            Assert.DoesNotContain(
                FindVisualChildren<Button>(view),
                button => AutomationProperties.GetName(button) == "Compact chat");
            Assert.DoesNotContain(
                FindVisualChildren<Button>(view),
                button => AutomationProperties.GetName(button) is "New chat" or "Past sessions");
        });
    }

    [Fact]
    public void LiveView_welcome_player_profile_prompt_renders_at_wide_and_compact_with_zero_overflow()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            vm.ApplySnapshot(LiveTestData.Ready());
            var view = new LiveView { DataContext = vm };

            foreach (int width in new[] { 1280, 560 })
            {
                Layout(view, width, 800);
                var card = FindNamed<Border>(view, "PlayerProfilePromptCard");
                Assert.Equal(Visibility.Visible, card.Visibility);
                string[] texts = FindVisualChildren<TextBlock>(view).Select(block => block.Text).ToArray();
                Assert.Contains("Personalize Path of Exile 2", texts);
                Assert.Contains("Recommended", texts);
                Assert.Contains(LiveViewModel.PlayerProfilePromptCopy, texts);
                Assert.Equal(Visibility.Collapsed, FindNamed<StackPanel>(view, "StarterPromptsSection").Visibility);

                Button personalize = FindNamed<Button>(view, "PersonalizePlayerProfileButton");
                Assert.Equal("Personalize", personalize.Content);
                Assert.Equal("Personalize player profile", AutomationProperties.GetName(personalize));
                Assert.Same(vm.StartPlayerProfileInterviewCommand, personalize.Command);
                Assert.True(personalize.IsEnabled);

                Button skip = FindNamed<Button>(view, "SkipPlayerProfilePromptButton");
                Assert.Equal("Skip", skip.Content);
                Assert.Equal("Skip player profile setup", AutomationProperties.GetName(skip));
                Assert.Same(vm.SkipPlayerProfilePromptCommand, skip.Command);

                Assert.True(view.ActualWidth <= width + 0.5, $"View overflowed at {width}.");
                Assert.True(view.DesiredSize.Width <= width + 0.5, $"Desired width overflowed at {width}.");
                Assert.Equal(
                    Visibility.Collapsed,
                    FindNamed<ScrollViewer>(view, "StreamScroll").ComputedHorizontalScrollBarVisibility);
                Rect bounds = card.TransformToAncestor(view)
                    .TransformBounds(new Rect(0, 0, card.ActualWidth, card.ActualHeight));
                Assert.True(bounds.Right <= width + 1.0, $"Welcome prompt card overflowed at {width}.");
            }

            Button primary = FindNamed<Button>(view, "PersonalizePlayerProfileButton");
            Assert.IsType<AsyncRelayCommand>(primary.Command).ExecuteAsync().GetAwaiter().GetResult();
            Assert.Single(harness.Orchestrator.PlayerProfileInterviewCalls);

            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                Memory = new MemoryView
                {
                    Profile = "poe2",
                    PlayerProfile = ["Prefers short combat callouts"],
                },
            });
            Layout(view, 560, 800);
            Assert.Equal(
                Visibility.Visible,
                FindNamed<Border>(view, "PlayerProfilePromptCard").Visibility);

            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                Memory = new MemoryView
                {
                    Profile = "poe2",
                    MemoryFacts =
                    [
                        new MemoryFactLine { Date = "2026-12-19", Text = "Prefers short combat callouts" },
                    ],
                },
            });
            Layout(view, 560, 800);
            Assert.Equal(
                Visibility.Collapsed,
                FindNamed<Border>(view, "PlayerProfilePromptCard").Visibility);

            vm.ApplySnapshot(LiveTestData.Ready());
            Layout(view, 1280, 800);
            Button skipButton = FindNamed<Button>(view, "SkipPlayerProfilePromptButton");
            Assert.Same(vm.SkipPlayerProfilePromptCommand, skipButton.Command);
            skipButton.Command.Execute(null);
            Layout(view, 1280, 800);
            Assert.Equal(
                Visibility.Collapsed,
                FindNamed<Border>(view, "PlayerProfilePromptCard").Visibility);

            Border header = FindNamed<Border>(view, "HeaderBorder");
            Button companion = Assert.Single(VisibleHeaderButtons(header));
            Assert.Equal("Toggle companion panel", AutomationProperties.GetName(companion));
        });
    }

    [Fact]
    public void LiveView_welcome_explicit_key_instructions_follow_mode_custom_keybinds_and_keep_control_counts()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness(providerDetector: new FakeProviderDetector());
            LiveViewModel vm = harness.ViewModel;
            UiSnapshot hold = LiveTestData.Ready();
            vm.ApplySnapshot(hold);
            var view = new LiveView { DataContext = vm };

            Layout(view, 1280, 800);
            int controlCount = CountVisibleInteractiveControls(view);
            Assert.Equal(16, controlCount);
            Assert.Equal(
                ["F8", "F9"],
                FindVisualChildren<KeycapBadge>(view).Select(badge => badge.Text).ToArray());
            string[] texts = FindVisualChildren<TextBlock>(view).Select(block => block.Text).ToArray();
            Assert.Contains(
                "Hold to talk. Ask out loud; staged clipboard items attach automatically.",
                texts);
            Assert.Contains(
                "Hold to talk with a screenshot of what is on screen. Staged clipboard items attach too.",
                texts);
            Assert.DoesNotContain(texts, text => text.Contains("Hold a key in game", StringComparison.Ordinal));

            // Tap-to-toggle refreshes the visible instructions without rebuilding the view.
            vm.ApplySnapshot(hold with { Ui = new UiSettingsView { RecordingMode = "tap_silence" } });
            Layout(view, 1280, 800);
            texts = FindVisualChildren<TextBlock>(view).Select(block => block.Text).ToArray();
            Assert.Contains(
                "Press once to start, again to stop. Ask out loud; staged clipboard items attach automatically.",
                texts);
            Assert.Contains(
                "Press once to start, again to stop, with a screenshot of what is on screen. Staged clipboard items attach too.",
                texts);
            Assert.DoesNotContain(texts, text => text.Contains("Hold a key in game", StringComparison.Ordinal));
            Assert.DoesNotContain(texts, text => text.Contains("Tap a key in game", StringComparison.Ordinal));
            controlCount = CountVisibleInteractiveControls(view);
            Assert.Equal(16, controlCount);

            // Hot reload: rebound keys replace default keycaps and keep explicit instructions.
            vm.ApplySnapshot(hold with
            {
                Hotkeys = LiveTestData.Hotkeys() with { Conversation = "F6", PttVision = "Insert" },
            });
            Layout(view, 1280, 800);
            Assert.Equal(
                ["F6", "Insert"],
                FindVisualChildren<KeycapBadge>(view).Select(badge => badge.Text).ToArray());
            Assert.Equal("F6", vm.ConversationKey);
            Assert.Equal("Insert", vm.VisionKey);
            texts = FindVisualChildren<TextBlock>(view).Select(block => block.Text).ToArray();
            Assert.Contains(
                "Hold to talk. Ask out loud; staged clipboard items attach automatically.",
                texts);
            Assert.Contains(
                "Hold to talk with a screenshot of what is on screen. Staged clipboard items attach too.",
                texts);
            controlCount = CountVisibleInteractiveControls(view);
            Assert.Equal(16, controlCount);

            vm.ApplySnapshot(hold with
            {
                Hotkeys = LiveTestData.Hotkeys() with { Conversation = "F6", PttVision = "Insert" },
                Ui = new UiSettingsView { RecordingMode = "tap_silence" },
            });
            Layout(view, 1280, 800);
            texts = FindVisualChildren<TextBlock>(view).Select(block => block.Text).ToArray();
            Assert.Contains(
                "Press once to start, again to stop. Ask out loud; staged clipboard items attach automatically.",
                texts);
            Assert.Contains(
                "Press once to start, again to stop, with a screenshot of what is on screen. Staged clipboard items attach too.",
                texts);

            // The conversation-active interactive control invariant remains unchanged.
            vm.ApplySnapshot(hold with
            {
                ConversationActive = true,
                State = UiState.Listening,
                RecordingElapsedS = 4,
            });
            Layout(view, 1280, 800);
            controlCount = CountVisibleInteractiveControls(view);
            Assert.Equal(15, controlCount);
        });
    }

    [Fact]
    public void LiveView_welcome_copy_renders_cleanly_across_themes_and_widths_without_overflow_or_clipping()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            var view = new LiveView { DataContext = vm };
            string? captureDir = Environment.GetEnvironmentVariable("BACKSEAT_QA_LIVE_COPY_DIR");
            string previousTheme = Backseat.App.Themes.ThemePaletteService.CurrentThemeKey;
            try
            {
                foreach ((string mode, string expectedTalk, string expectedVision) in new[]
                         {
                             (
                                 "hold",
                                 "Hold to talk. Ask out loud; staged clipboard items attach automatically.",
                                 "Hold to talk with a screenshot of what is on screen. Staged clipboard items attach too."
                             ),
                             (
                                 "tap_silence",
                                 "Press once to start, again to stop. Ask out loud; staged clipboard items attach automatically.",
                                 "Press once to start, again to stop, with a screenshot of what is on screen. Staged clipboard items attach too."
                             ),
                         })
                {
                    vm.ApplySnapshot(LiveTestData.Ready() with
                    {
                        Ui = new UiSettingsView { RecordingMode = mode },
                        Hotkeys = LiveTestData.Hotkeys() with { Conversation = "F6", PttVision = "Insert" },
                    });

                    foreach (string theme in new[]
                             {
                                 Backseat.Core.Contracts.ThemeCatalog.CarbonCobalt,
                                 Backseat.Core.Contracts.ThemeCatalog.ObsidianAzure,
                             })
                    {
                        Backseat.App.Themes.ThemePaletteService.ApplyTheme(theme);
                        foreach (int width in new[] { 1280, 760, 560 })
                        {
                            Layout(view, width, 800);
                            byte[] png = VisualFixture.RenderPng(view, width, 800);
                            Assert.NotEmpty(png);
                            if (!string.IsNullOrWhiteSpace(captureDir))
                            {
                                Directory.CreateDirectory(captureDir);
                                File.WriteAllBytes(
                                    Path.Combine(captureDir, $"live-welcome-{mode}-{theme}-{width}.png"),
                                    png);
                            }

                            Assert.True(view.ActualWidth <= width + 0.5, $"View overflowed at {width} ({theme}/{mode}).");
                            Assert.True(view.DesiredSize.Width <= width + 0.5, $"Desired width overflowed at {width} ({theme}/{mode}).");
                            Assert.Equal(
                                Visibility.Collapsed,
                                FindNamed<ScrollViewer>(view, "StreamScroll").ComputedHorizontalScrollBarVisibility);

                            Border card = FindNamed<Border>(view, "WelcomeKeyCard");
                            Assert.Equal(Visibility.Visible, card.Visibility);
                            Rect cardBounds = card.TransformToAncestor(view)
                                .TransformBounds(new Rect(0, 0, card.ActualWidth, card.ActualHeight));
                            Assert.True(cardBounds.Left >= -0.5, $"Welcome card clipped left at {width} ({theme}/{mode}).");
                            Assert.True(cardBounds.Right <= width + 0.5, $"Welcome card overflowed at {width} ({theme}/{mode}).");
                            Assert.True(cardBounds.Height > 0, $"Welcome card collapsed at {width} ({theme}/{mode}).");

                            Assert.Equal(Visibility.Visible, FindNamed<Grid>(view, "WelcomeTalkRow").Visibility);
                            Assert.Equal(Visibility.Visible, FindNamed<Grid>(view, "WelcomeVisionRow").Visibility);
                            foreach (FrameworkElement element in FindVisualChildren<FrameworkElement>(card)
                                         .Where(candidate => IsEffectivelyVisible(candidate, card))
                                         .Where(candidate => candidate is TextBlock or KeycapBadge))
                            {
                                Assert.True(
                                    element.ActualWidth > 0 && element.ActualHeight > 0,
                                    $"{element.GetType().Name} collapsed at {width} ({theme}/{mode}).");
                                Rect bounds = element.TransformToAncestor(card)
                                    .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                                Assert.True(
                                    bounds.Left >= -0.5
                                        && bounds.Right <= card.ActualWidth + 0.5
                                        && bounds.Top >= -0.5
                                        && bounds.Bottom <= card.ActualHeight + 0.5,
                                    $"{element.GetType().Name} clipped at {width} ({theme}/{mode}): {bounds} card={card.ActualWidth:0.##}x{card.ActualHeight:0.##}.");
                            }

                            string[] texts = FindVisualChildren<TextBlock>(view)
                                .Where(block => IsEffectivelyVisible(block, view))
                                .Select(block => block.Text)
                                .ToArray();
                            Assert.Contains(expectedTalk, texts);
                            Assert.Contains(expectedVision, texts);
                            Assert.DoesNotContain(texts, text => text.Contains("Hold a key in game", StringComparison.Ordinal));
                            Assert.DoesNotContain(texts, text => text.Contains('\u2014'));
                        }
                    }
                }
            }
            finally
            {
                Backseat.App.Themes.ThemePaletteService.ApplyTheme(previousTheme);
            }
        });
    }

    [Fact]
    public void LiveView_header_has_only_companion_button_wide_and_zero_buttons_compact()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            vm.ApplySnapshot(LiveTestData.Ready());
            var view = new LiveView { DataContext = vm };

            Layout(view, 1280, 800);
            Border header = FindNamed<Border>(view, "HeaderBorder");
            Assert.Equal(52, header.ActualHeight);
            Button companion = Assert.Single(VisibleHeaderButtons(header));
            Assert.Equal("Toggle companion panel", AutomationProperties.GetName(companion));
            Assert.DoesNotContain(
                FindVisualChildren<Button>(header),
                button => AutomationProperties.GetName(button) is "New chat" or "Past sessions");

            Layout(view, 560, 800);
            Button compactToggle = Assert.Single(VisibleHeaderButtons(header));
            Assert.Equal("Toggle companion panel", AutomationProperties.GetName(compactToggle));
            Assert.Equal(52, header.ActualHeight);
            Assert.True(view.ActualWidth <= 560 + 0.5, "View overflowed at 560.");
            Assert.True(view.DesiredSize.Width <= 560 + 0.5, "Desired width overflowed at 560.");
            Assert.Equal(
                Visibility.Collapsed,
                FindNamed<ScrollViewer>(view, "StreamScroll").ComputedHorizontalScrollBarVisibility);
        });
    }

    [Fact]
    public void LiveView_restored_transcript_shows_earlier_in_this_chat_divider()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            const string updatedAt = "2026-12-10T10:00:00.0000000+00:00";
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                TurnCount = 0,
                SessionRestored = new UiSessionRestoredInfo
                {
                    SessionId = "20261217-100000-eeeeeeee",
                    Title = "Previous chat",
                    UpdatedAt = updatedAt,
                    TurnCount = 1,
                },
                Turns = [LiveTestData.Turn("t1", answer: "Restored answer text")],
            });
            var view = new LiveView { DataContext = vm };
            Layout(view, 1280, 800);

            var dividerItem = Assert.IsType<SessionRestoreDividerItem>(vm.StreamItems[0]);
            Assert.Equal("Earlier in this chat", dividerItem.Title);
            Assert.Equal(
                RelativeTimeFormatter.FormatRelative(updatedAt, useYesterday: true),
                dividerItem.RelativeTime);
            SessionRestoreDividerControl divider = Assert.Single(
                FindVisualChildren<SessionRestoreDividerControl>(view));
            Assert.Equal("Earlier in this chat", divider.Title);
            Assert.Equal(dividerItem.RelativeTime, divider.TimestampText);
            Assert.True(divider.HasTimestamp);
            Assert.Contains(
                FindVisualChildren<TextBlock>(view),
                block => block.Text == "Earlier in this chat" && IsEffectivelyVisible(block, view));
        });
    }

    [Fact]
    public void LiveView_starting_disables_ptt_buttons_and_shows_warmup_checklist()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                State = UiState.Starting,
                Detail = "Loading Whisper",
                Engine = new EngineStatus
                {
                    ClientLogReady = true,
                    SttReady = false,
                    TtsReady = false,
                    LlmReady = false,
                },
            });
            var view = new LiveView { DataContext = vm };
            Layout(view, 1280, 800);

            string[] texts = FindVisualChildren<TextBlock>(view).Select(block => block.Text).ToArray();
            Assert.Contains("Getting Backseat ready", texts);
            Assert.Contains("Loading Whisper", texts);
            Assert.Contains("Client.txt", texts);
            Assert.Contains("Speech to text", texts);
            Assert.Contains("Text to speech", texts);
            Assert.Contains("Backseat model", texts);
            Assert.Contains("Ready", texts);
            Assert.Contains("Loading", texts);
            Assert.Contains("Waiting", texts);
            Assert.Contains("Whisper on GPU", texts);
            Assert.Contains("Kokoro on GPU", texts);
            Assert.Contains("Warming up agy session", texts);

            foreach (string name in new[] { "VisionButton", "ClipboardButton" })
            {
                var button = FindNamed<Button>(view, name);
                Assert.False(button.IsEnabled);
                Assert.Equal(Visibility.Visible, button.Visibility);
            }

            Assert.Null(view.FindName("VoiceButton"));
        });
    }

    [Fact]
    public void LiveView_stream_renders_turns_chips_compaction_and_error_banner()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            UiSnapshot populated = LiveTestData.Ready() with
            {
                TurnCount = 1,
                Turns =
                [
                    LiveTestData.Turn("t1", answer: "Yes, swap it in.") with
                    {
                        MemoryChanges =
                        [
                            LiveTestData.Change(5, "Updated Weapon -> Brimstone Weaver"),
                            LiveTestData.Change(6, "Saved 4 skills", undoable: false),
                            LiveTestData.Change(7, "Saved 2 passives"),
                            LiveTestData.Change(8, "Added goal: Reach maps"),
                        ],
                    },
                ],
                CompactionMarkers = [new CompactionMarker { AfterTurnId = "t1", Reason = "manual" }],
                Compaction = LiveTestData.Compaction(
                    status: "failed",
                    lastOutcome: "failed",
                    lastError: "invalid summary format"),
            };
            vm.ApplySnapshot(populated);
            var view = new LiveView { DataContext = vm };
            Layout(view, 1280, 800);

            Assert.NotEmpty(FindVisualChildren<TurnBubbleControl>(view));
            Assert.NotEmpty(FindVisualChildren<MemoryChipBar>(view));
            Assert.NotEmpty(FindVisualChildren<CompactionDividerControl>(view));

            TextBlock answer = FindVisualChildren<TextBlock>(view)
                .Single(block => block.Text == "Yes, swap it in.");
            Assert.Equal(15, answer.FontSize);

            string[] texts = FindVisualChildren<TextBlock>(view).Select(block => block.Text).ToArray();
            Assert.Contains("Chat compacted. Handoff saved.", texts);
            Assert.Contains("Compaction failed: invalid summary format", texts);
            Assert.Contains("Updated Weapon -> Brimstone Weaver", texts);
            List<Button> buttons = FindVisualChildren<Button>(view).ToList();
            Assert.Contains(buttons, button => Equals(button.Content, "+1 more"));
            Assert.Contains(buttons, button => Equals(button.Content, "Retry"));
            Assert.Contains(buttons, button => Equals(button.Content, "Reset instead"));
            Assert.Contains(buttons, button => AutomationProperties.GetName(button) == "View handoff");

            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                State = UiState.Error,
                Error = new UiErrorInfo
                {
                    Title = "agy signed out",
                    Message = "Sign in again",
                    Hint = "Run agy login",
                },
            });
            Layout(view, 1280, 800);
            Assert.NotEmpty(FindVisualChildren<ErrorBanner>(view));
            string[] errorTexts = FindVisualChildren<TextBlock>(view).Select(block => block.Text).ToArray();
            Assert.Contains("agy signed out", errorTexts);
            Assert.Contains("Sign in again", errorTexts);
            Assert.Contains("Run agy login", errorTexts);
        });
    }

    [Fact]
    public void LiveView_companion_panel_renders_build_gear_client_and_handoff()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            harness.Profiles.OnGet = key => Task.FromResult(new ProfileDocument
            {
                Key = key,
                DisplayName = "Path of Exile 2",
                PromptFile = "C:/repo/profiles/poe2.md",
                Content = "## Act 1\n- **Spell**: Fireball\n- **Gear**: Rare wand",
            });
            LiveViewModel vm = harness.ViewModel;
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                GearSlots =
                [
                    new GearSlotInfo { Slot = "Helmet", Occupied = true, Name = "Brimstone Crown", Rarity = "rare" },
                    new GearSlotInfo { Slot = "Ring 1", Occupied = false },
                ],
                ClientLog = new ClientLogState
                {
                    Connected = true,
                    Zone = "Clearfell",
                    AreaLevel = 4,
                    Character = "Mirelle",
                    Level = 12,
                    Path = "C:/Client.txt",
                },
                Handoff = new HandoffInfo
                {
                    CreatedAt = "2026-12-17T10:05:00Z",
                    TurnsSummarized = 2,
                    Reason = CompactionReason.Manual,
                    CurrentGoal = ["Upgrade the wand"],
                    Stale = false,
                },
            });
            var view = new LiveView { DataContext = vm };
            Layout(view, 1280, 800);

            string[] overviewTexts = FindVisualChildren<TextBlock>(view).Select(block => block.Text).ToArray();
            Assert.Contains("Live context", overviewTexts);
            Assert.Contains("Notes & continuity", overviewTexts);
            Assert.Contains("Session", overviewTexts);
            Assert.Contains("Path of Exile 2", overviewTexts);
            Assert.Contains("Clearfell · Area 4 · Mirelle Lv 12", overviewTexts);
            Assert.Contains("Build Guide", overviewTexts);
            Assert.Contains("Act 1", overviewTexts);
            Assert.Contains("Equipped Gear", overviewTexts);
            Assert.Contains("1 of 2 saved", overviewTexts);
            Assert.Contains("Memory", overviewTexts);
            Assert.Contains("Session Handoff", overviewTexts);

            vm.Companion.NavigateTo(CompanionSubView.GameStatus);
            Layout(view, 1280, 800);
            string[] gameTexts = FindVisualChildren<TextBlock>(view).Select(block => block.Text).ToArray();
            Assert.Contains("Connected", gameTexts);
            Assert.Contains("Clearfell", gameTexts);
            Assert.Contains("C:/Client.txt", gameTexts);

            vm.Companion.NavigateTo(CompanionSubView.BuildGuide);
            Layout(view, 1280, 800);
            string[] guideTexts = FindVisualChildren<TextBlock>(view).Select(block => block.Text).ToArray();
            Assert.Contains("Open full guide", guideTexts);
            Assert.Contains("Spell: Fireball", guideTexts);

            vm.Companion.NavigateTo(CompanionSubView.EquippedGear);
            Layout(view, 1280, 800);
            string[] gearTexts = FindVisualChildren<TextBlock>(view).Select(block => block.Text).ToArray();
            Assert.Contains("Helmet", gearTexts);
            Assert.Contains("Brimstone Crown", gearTexts);

            vm.Companion.NavigateTo(CompanionSubView.Handoff);
            Layout(view, 1280, 800);
            Border companionHost = FindNamed<Border>(view, "CompanionHost");
            Assert.Null(FindVisualChildren<Button>(companionHost)
                .FirstOrDefault(button => AutomationProperties.GetName(button) == "Open stale handoff in Character"));

            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                Handoff = new HandoffInfo
                {
                    CreatedAt = "2026-12-17T10:05:00Z",
                    TurnsSummarized = 2,
                    Reason = CompactionReason.Manual,
                    CurrentGoal = ["Upgrade the wand"],
                    Stale = true,
                },
            });
            Layout(view, 1280, 800);

            string[] staleTexts = FindVisualChildren<TextBlock>(companionHost)
                .Where(block => IsEffectivelyVisible(block, companionHost))
                .Select(block => block.Text)
                .ToArray();
            Assert.Contains("Stale", staleTexts);
            Assert.Contains("Upgrade the wand", staleTexts);
            Assert.DoesNotContain(staleTexts, text => text.Contains("View in Character", StringComparison.Ordinal));
            Assert.Equal(0, harness.NavigateNotesCalls);
        });
    }

    [Fact]
    public void StatusDockControl_shows_state_level_bar_stop_and_thinking_stop()
    {
        RunWithBindingTrace(() =>
        {
            int resetCalls = 0;
            var dock = new StatusDockControl
            {
                State = UiState.Listening,
                Detail = "Release to send",
                MicLevel = 0.5,
                StopSpeakingCommand = new RelayCommand(() => { }),
                ResetSessionCommand = new RelayCommand(() => resetCalls++),
                StopSpeakingTooltip = "Stop speaking (CTRL+SHIFT+X)",
                NewChatTooltip = "New chat (CTRL+SHIFT+R)",
            };
            Layout(dock, 224, 120);

            Assert.Equal("Listening", dock.EffectiveLabel);
            Assert.NotEmpty(FindVisualChildren<StateDot>(dock));
            ProgressBar bar = Assert.Single(FindVisualChildren<ProgressBar>(dock));
            Assert.Equal(0.5, bar.Value);
            Border indicator = Assert.IsType<Border>(bar.Template.FindName("PART_Indicator", bar));
            Border track = Assert.IsType<Border>(bar.Template.FindName("PART_Track", bar));
            Assert.True(track.ActualWidth > 0);
            Assert.True(indicator.ActualWidth > 0);
            Assert.InRange(indicator.ActualWidth, track.ActualWidth * 0.4, track.ActualWidth * 0.6);
            Button stop = FindButton(dock, "Stop speaking");
            Assert.False(stop.IsEnabled);
            Assert.DoesNotContain(
                FindVisualChildren<Button>(dock),
                button => AutomationProperties.GetName(button) == "New chat");
            Assert.Equal("Stop speaking (CTRL+SHIFT+X)", stop.ToolTip);
            Assert.Equal(0, resetCalls);
            Assert.Contains(FindVisualChildren<TextBlock>(dock), block => block.Text == "Listening");
            Assert.Contains(FindVisualChildren<TextBlock>(dock), block => block.Text == "Release to send");

            dock.State = UiState.Speaking;
            Layout(dock, 224, 120);
            Assert.Equal("Speaking", dock.EffectiveLabel);
            Assert.True(stop.IsEnabled);

            dock.State = UiState.Thinking;
            Layout(dock, 224, 120);
            Assert.True(stop.IsEnabled);

            dock.State = UiState.Ready;
            dock.MicLevel = 3;
            Layout(dock, 224, 120);
            Assert.Equal("Ready", dock.EffectiveLabel);
            Assert.False(stop.IsEnabled);
            Assert.Equal(1, dock.MicLevel);

            dock.MicLevel = double.NaN;
            Assert.Equal(0, dock.MicLevel);
        });
    }

    [Fact]
    public void StagingTrayControl_renders_items_and_empty_hint_without_binding_errors()
    {
        RunWithBindingTrace(() =>
        {
            double now = 10;
            var staging = new StagingViewModel(() => now);
            staging.ApplyStaging(new StagingState
            {
                Images =
                [
                    new StagedItemInfo
                    {
                        Id = "img1",
                        Kind = "image",
                        Label = "Screenshot 1",
                        Detail = "1920x1080",
                        TtlRemainingS = 30,
                    },
                ],
                Clips =
                [
                    new StagedItemInfo
                    {
                        Id = "clip1",
                        Kind = "clipboard",
                        Label = "Brimstone Weaver",
                        Detail = "Rare Wand",
                        TtlRemainingS = 60,
                    },
                ],
            });
            var removed = new List<string>();
            var tray = new StagingTrayControl
            {
                Staging = staging,
                RemoveCommand = new RelayCommand<string>(id => removed.Add(id!)),
                ClearCommand = new RelayCommand(() => { }),
            };
            Layout(tray, 480, 44);

            Assert.Empty(FindVisualChildren<KeycapBadge>(tray));
            string[] texts = FindVisualChildren<TextBlock>(tray).Select(block => block.Text).ToArray();
            Assert.Contains("Screenshot 1", texts);
            Assert.Contains("Brimstone Weaver", texts);
            Assert.Contains("Clear", texts);
            Button clear = FindButton(tray, "Clear staged items");
            Assert.NotNull(clear.Command);

            List<Button> removeButtons = FindVisualChildren<Button>(tray)
                .Where(button => AutomationProperties.GetName(button).StartsWith("Remove ", StringComparison.Ordinal))
                .ToList();
            Assert.NotEmpty(removeButtons);
            removeButtons[0].Command!.Execute(removeButtons[0].CommandParameter);
            Assert.Single(removed);

            staging.ClearLocal();
            Layout(tray, 480, 44);
            string[] emptyTexts = FindVisualChildren<TextBlock>(tray).Select(block => block.Text).ToArray();
            Assert.DoesNotContain(emptyTexts, text => text.Contains("Stage screenshots", StringComparison.Ordinal));
            Assert.DoesNotContain(FindVisualChildren<KeycapBadge>(tray), _ => true);
        });
    }

    [Fact]
    public void CompanionPanelControl_renders_at_panel_width_without_binding_errors_or_overflow()
    {
        RunWithBindingTrace(() =>
        {
            var profiles = new FakeProfileDocumentService
            {
                OnGet = key => Task.FromResult(new ProfileDocument
                {
                    Key = key,
                    DisplayName = "Path of Exile 2",
                    PromptFile = "C:/repo/profiles/poe2.md",
                    Content = "## Act 1\n- **Spell**: Fireball\n- **Gear**: Rare wand",
                }),
            };
            var gearCalls = new List<string>();
            var companion = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                profiles,
                () => { },
                slot => gearCalls.Add(slot));
            companion.ApplySnapshot(LiveTestData.Ready() with
            {
                GearSlots =
                [
                    new GearSlotInfo { Slot = "Helmet", Occupied = true, Name = "Crown", Rarity = "rare" },
                ],
            });

            var panel = new CompanionPanelControl { ViewModel = companion };
            Layout(panel, 320, 700);

            Assert.Equal(320, panel.ActualWidth);
            Assert.True(panel.DesiredSize.Width <= 320.5);
            string[] overviewTexts = FindVisualChildren<TextBlock>(panel).Select(block => block.Text).ToArray();
            Assert.Contains("Live context", overviewTexts);
            Assert.Contains("Build Guide", overviewTexts);
            Assert.Contains("Equipped Gear", overviewTexts);

            companion.NavigateTo(CompanionSubView.EquippedGear);
            Layout(panel, 320, 700);
            string[] gearTexts = FindVisualChildren<TextBlock>(panel).Select(block => block.Text).ToArray();
            Assert.Contains("Crown", gearTexts);

            Button gearButton = FindVisualChildren<Button>(panel)
                .Single(button => AutomationProperties.GetName(button) == "Open Helmet in Gear Locker");
            Assert.NotNull(gearButton.Command);
            gearButton.Command.Execute(null);
            Assert.Equal(["Helmet"], gearCalls);

            companion.NavigateTo(CompanionSubView.BuildGuide);
            Layout(panel, 320, 700);
            Assert.Contains(
                FindVisualChildren<TextBlock>(panel),
                block => block.Text == "Spell: Fireball");
        });
    }

    [Fact]
    public void LiveView_welcome_and_footer_render_two_key_model_and_optional_clipboard_binding()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            vm.ApplySnapshot(LiveTestData.Ready());
            var view = new LiveView { DataContext = vm };

            foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
            {
                byte[] png = VisualFixture.RenderPng(view, width, height);
                Assert.NotEmpty(png);
                Layout(view, width, height);
                Assert.True(view.ActualWidth <= width + 0.5, $"View overflowed at {width}.");
                Assert.True(view.DesiredSize.Width <= width + 0.5, $"Desired width overflowed at {width}.");
                Assert.Equal(
                    Visibility.Collapsed,
                    FindNamed<ScrollViewer>(view, "StreamScroll").ComputedHorizontalScrollBarVisibility);
            }

            string[] texts = FindVisualChildren<TextBlock>(view).Select(block => block.Text).ToArray();
            Assert.Contains("Talk", texts);
            Assert.Contains("Talk + Screenshot", texts);
            Assert.Contains(vm.TalkHintText, texts);
            Assert.Contains(vm.VisionHintText, texts);
            Assert.Contains(vm.WelcomeFooterHint, texts);
            Assert.DoesNotContain("F10", texts);
            Assert.Equal(
                Visibility.Collapsed,
                FindNamed<StackPanel>(view, "ClipboardShortcut").Visibility);

            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                Hotkeys = LiveTestData.Hotkeys() with { PttClipboard = "F10" },
            });
            Layout(view, 1280, 800);
            Assert.Equal(
                Visibility.Visible,
                FindNamed<StackPanel>(view, "ClipboardShortcut").Visibility);
            Button clipboard = FindNamed<Button>(view, "ClipboardButton");
            Assert.Equal("Hold F10 Clipboard", AutomationProperties.GetName(clipboard));
            string[] legacyTexts = FindVisualChildren<TextBlock>(view).Select(block => block.Text).ToArray();
            Assert.Contains("F10", legacyTexts);
            Assert.Contains("Talk + Screenshot", legacyTexts);
        });
    }

    private static void RunWithBindingTrace(Action action)
    {
        StaTestApplication.RunOnSta(() =>
        {
            PresentationTraceSources.Refresh();
            TraceSource dataBinding = PresentationTraceSources.DataBindingSource;
            SourceLevels previousLevel = dataBinding.Switch.Level;
            var listener = new BindingTraceListener();
            dataBinding.Listeners.Add(listener);
            dataBinding.Switch.Level = SourceLevels.Warning;
            try
            {
                action();
            }
            finally
            {
                dataBinding.Listeners.Remove(listener);
                dataBinding.Switch.Level = previousLevel;
            }

            Assert.True(
                listener.Messages.Count == 0,
                "WPF binding trace messages:\n" + string.Join("\n", listener.Messages));
        });
    }

    private static void Layout(FrameworkElement element, double width, double height)
    {
        element.Width = width;
        element.Height = height;
        element.ApplyTemplate();
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
    }

    private static T FindNamed<T>(FrameworkElement root, string name)
        where T : DependencyObject
    {
        object? found = root.FindName(name);
        if (found is T typed)
        {
            return typed;
        }

        T? visual = FindVisualChildren<T>(root).FirstOrDefault();
        return visual ?? throw new InvalidOperationException($"Named element '{name}' was not found.");
    }

    private static Button FindButton(FrameworkElement root, string automationName)
    {
        return FindVisualChildren<Button>(root)
            .FirstOrDefault(button => string.Equals(
                AutomationProperties.GetName(button),
                automationName,
                StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"Button '{automationName}' was not found.");
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root)
        where T : DependencyObject
    {
        if (root is T typed)
        {
            yield return typed;
        }

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            foreach (T nested in FindVisualChildren<T>(child))
            {
                yield return nested;
            }
        }
    }

    private sealed class BindingTraceListener : TraceListener
    {
        private readonly StringBuilder _buffer = new();

        public List<string> Messages { get; } = [];

        public override void Write(string? message)
        {
            if (!string.IsNullOrEmpty(message))
            {
                _buffer.Append(message);
            }
        }

        public override void WriteLine(string? message)
        {
            Write(message);
            string line = _buffer.ToString();
            _buffer.Clear();
            if (!string.IsNullOrWhiteSpace(line))
            {
                Messages.Add(line);
            }
        }

        public override void Fail(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                Messages.Add(message);
            }
        }
    }

    private static int CountVisibleInteractiveControls(FrameworkElement root)
    {
        return FindVisualChildren<Control>(root).Count(control =>
            control is Button or TextBox or ComboBox
            && IsEffectivelyVisible(control, root));
    }

    private static List<Button> VisibleHeaderButtons(Border header)
    {
        return FindVisualChildren<Button>(header)
            .Where(button => IsEffectivelyVisible(button, header))
            .ToList();
    }

    private static bool IsEffectivelyVisible(DependencyObject element, FrameworkElement root)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is UIElement { Visibility: not Visibility.Visible })
            {
                return false;
            }

            if (ReferenceEquals(current, root))
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }
}

public sealed class LiveViewBatchCStaTests
{
    private static ContextUsageInfo Usage(long total, long? window) => new()
    {
        InputTokens = total,
        OutputTokens = 0,
        CacheReadTokens = 0,
        CacheCreationTokens = 0,
        ThinkingTokens = 0,
        TotalTokens = total,
        ContextWindowTokens = window,
        IsEstimatedWindow = window is not null,
        Model = "gemini-4-neon-low",
    };

    private static UiSnapshot BaseSnapshot(ContextUsageInfo? usage) => LiveTestData.Ready() with
    {
        TurnCount = 2,
        MaxTurns = 20,
        ContextUsage = usage,
        Engine = LiveTestData.ReadyEngine() with
        {
            LlmModel = "gemini-4-neon-low-with-a-very-long-model-identifier-for-ellipsis",
        },
        Profiles =
        [
            new ProfileSummary
            {
                Key = "poe2",
                DisplayName = "Path of Exile 2 Endgame League Profile With A Long Display Name",
                PromptFile = "C:/repo/profiles/poe2.md",
                GearFile = "C:/repo/profiles/poe2_gear.md",
            },
        ],
        Ui = new UiSettingsView { RecordingMode = "hold" },
    };

    [Fact]
    public void LiveView_composer_context_session_and_560_header_ellipsis_across_all_states()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            harness.Profiles.OnGet = key => Task.FromResult(new ProfileDocument
            {
                Key = key,
                DisplayName = "Path of Exile 2",
                PromptFile = "C:/repo/profiles/poe2.md",
                Content = "## Act 1\n- **Spell**: Fireball",
            });
            LiveViewModel vm = harness.ViewModel;
            var view = new LiveView { DataContext = vm };
            Application app = Application.Current ?? throw new InvalidOperationException("Application not initialised.");
            Color trackColor = ((SolidColorBrush)app.FindResource("FillTrackBrush")).Color;
            Color accentColor = ((SolidColorBrush)app.FindResource("AccentBrush")).Color;
            Color warningColor = ((SolidColorBrush)app.FindResource("StateThinkingBrush")).Color;
            Color criticalColor = ((SolidColorBrush)app.FindResource("StateErrorBrush")).Color;

            UiSnapshot baseSnap = BaseSnapshot(Usage(80_000, 100_000));

            vm.ApplySnapshot(baseSnap);
            vm.Companion.NavigateTo(CompanionSubView.Session);
            Layout(view, 1280, 800);
            CompanionPanelControl panel = Assert.Single(
                FindVisualChildren<CompanionPanelControl>(view),
                p => p.Name == "InlineCompanionPanel");
            string[] panelTexts = FindVisualChildren<TextBlock>(panel).Select(block => block.Text).ToArray();
            Assert.Contains("Session", panelTexts);
            Assert.Contains("Turns", panelTexts);
            Assert.Contains("Context", panelTexts);
            Assert.Contains("2 / 20 turns", panelTexts);
            Assert.Contains("80k / 100k (80%)", panelTexts);
            ProgressBar bar = Assert.Single(FindVisualChildren<ProgressBar>(panel));
            Assert.Equal("Context window usage", AutomationProperties.GetName(bar));
            Assert.Equal(Visibility.Visible, bar.Visibility);
            Assert.Equal(3.0, bar.Height);
            Assert.Equal(3.0, bar.ActualHeight, 0.5);
            Assert.Equal(80.0, bar.Value, 0.5);
            bar.ApplyTemplate();
            Border track = Assert.IsType<Border>(bar.Template.FindName("PART_Track", bar));
            Border indicator = Assert.IsType<Border>(bar.Template.FindName("PART_Indicator", bar));
            Assert.Equal(trackColor, ((SolidColorBrush)track.Background).Color);
            Assert.Equal(warningColor, ((SolidColorBrush)indicator.Background).Color);
            Assert.True(indicator.ActualWidth > 0);
            Assert.True(indicator.ActualWidth < track.ActualWidth);

            vm.ApplySnapshot(BaseSnapshot(Usage(95_000, 100_000)));
            Layout(view, 1280, 800);
            Assert.Equal(criticalColor, ((SolidColorBrush)indicator.Background).Color);
            Assert.Equal(95.0, bar.Value, 0.5);

            vm.ApplySnapshot(BaseSnapshot(Usage(50_000, 100_000)));
            Layout(view, 1280, 800);
            Assert.Equal(accentColor, ((SolidColorBrush)indicator.Background).Color);
            Assert.Equal(50.0, bar.Value, 0.5);

            vm.ApplySnapshot(BaseSnapshot(Usage(14_200, null)));
            Layout(view, 1280, 800);
            Assert.Equal(Visibility.Collapsed, bar.Visibility);
            panelTexts = FindVisualChildren<TextBlock>(panel).Select(block => block.Text).ToArray();
            Assert.Contains("14.2k tokens", panelTexts);
            TextBlock headerContext = FindNamed<TextBlock>(view, "HeaderContextUsage");
            Assert.Equal(Visibility.Collapsed, headerContext.Visibility);
            Assert.Equal("14.2k ctx", headerContext.Text);
            Assert.Contains("Window: Unknown", headerContext.ToolTip?.ToString() ?? string.Empty);

            vm.ApplySnapshot(BaseSnapshot(null));
            Layout(view, 1280, 800);
            Assert.Equal(Visibility.Collapsed, headerContext.Visibility);
            Assert.Equal(string.Empty, headerContext.Text);
            Assert.Equal("Context usage", AutomationProperties.GetName(headerContext));
            Assert.Equal(Visibility.Collapsed, bar.Visibility);
            panelTexts = FindVisualChildren<TextBlock>(panel).Select(block => block.Text).ToArray();
            Assert.Contains("No usage yet", panelTexts);

            UiSnapshot populated = baseSnap with
            {
                TurnCount = 2,
                Turns = [LiveTestData.Turn("t1", answer: "Yes, swap it in.")],
            };
            UiSnapshot[] states =
            [
                baseSnap,
                baseSnap with
                {
                    State = UiState.Listening,
                    Mode = PttMode.Clipboard,
                    MicLevel = 0.6,
                    RecordingElapsedS = 12,
                },
                baseSnap with { State = UiState.Thinking, Detail = "Searching" },
                baseSnap with { State = UiState.Speaking, Detail = "Answer playing" },
                baseSnap with
                {
                    State = UiState.Starting,
                    Detail = "Loading models",
                    Engine = new EngineStatus
                    {
                        ClientLogReady = true,
                        SttReady = true,
                        TtsReady = false,
                        LlmReady = false,
                        SttModel = "whisper-large-v3-turbo",
                    },
                },
                populated,
                baseSnap with
                {
                    State = UiState.Error,
                    Error = new UiErrorInfo
                    {
                        Code = "agy_signed_out",
                        Title = "agy signed out",
                        Message = "Sign in again",
                        Hint = "Run agy login",
                    },
                },
            ];

            foreach (int width in new[] { 1280, 560 })
            {
                bool compact = width == 560;
                (double Header, double Dock, double ComposerY, double ComposerH, double VisionY, double VisionW)? baseline = null;
                foreach (UiSnapshot snapshot in states)
                {
                    vm.ApplySnapshot(snapshot);
                    Layout(view, width, 800);

                    Assert.Equal(52, FindNamed<Border>(view, "HeaderBorder").ActualHeight);
                    Assert.True(view.ActualWidth <= width + 0.5, $"View overflowed at {width}.");
                    Assert.True(view.DesiredSize.Width <= width + 0.5, $"Desired width overflowed at {width}.");
                    Assert.Equal(
                        Visibility.Collapsed,
                        FindNamed<ScrollViewer>(view, "StreamScroll").ComputedHorizontalScrollBarVisibility);

                    ChatComposerControl composer = Assert.Single(FindVisualChildren<ChatComposerControl>(view));
                    TextBox composerBox = FindNamed<TextBox>(composer, "ComposerBox");
                    Assert.Equal(44.0, composerBox.ActualHeight, 0.5);

                    TextBlock contextText = FindNamed<TextBlock>(view, "HeaderContextUsage");
                    Assert.Equal(Visibility.Visible, contextText.Visibility);
                    Assert.Equal("80%", contextText.Text);

                    Assert.DoesNotContain(
                        FindVisualChildren<TextBlock>(FindNamed<Border>(view, "HeaderBorder")),
                        block => block.Text == vm.TurnCounterText);
                    Assert.Equal(compact ? Visibility.Collapsed : Visibility.Visible,
                        FindVisualChildren<Border>(view).Single(border => border.Name == "CompanionHost").Visibility);
                    Assert.Equal(compact ? Visibility.Collapsed : Visibility.Visible,
                        FindVisualChildren<GridSplitter>(view).Single(s => s.Name == "CompanionSplitter").Visibility);

                    Border dock = FindNamed<Border>(view, "DockBorder");
                    Button vision = FindNamed<Button>(view, "VisionButton");
                    Point composerOrigin = composer.TransformToAncestor(view).Transform(new Point(0, 0));
                    Point visionOrigin = vision.TransformToAncestor(view).Transform(new Point(0, 0));
                    var metric = (
                        Header: FindNamed<Border>(view, "HeaderBorder").ActualHeight,
                        Dock: dock.ActualHeight,
                        ComposerY: composerOrigin.Y,
                        ComposerH: composer.ActualHeight,
                        VisionY: visionOrigin.Y,
                        VisionW: vision.ActualWidth);
                    if (baseline is null)
                    {
                        baseline = metric;
                    }
                    else
                    {
                        Assert.Equal(baseline.Value.Header, metric.Header, 0.5);
                        Assert.Equal(baseline.Value.Dock, metric.Dock, 0.5);
                        Assert.Equal(baseline.Value.ComposerY, metric.ComposerY, 0.5);
                        Assert.Equal(baseline.Value.ComposerH, metric.ComposerH, 0.5);
                        Assert.Equal(baseline.Value.VisionY, metric.VisionY, 0.5);
                        Assert.Equal(baseline.Value.VisionW, metric.VisionW, 0.5);
                    }
                }
            }

            vm.ApplySnapshot(baseSnap);
            Layout(view, 560, 800);
            TextBlock subtitle = FindNamed<TextBlock>(view, "HeaderSubtitleText");
            Assert.Equal(TextTrimming.CharacterEllipsis, subtitle.TextTrimming);
            Assert.Equal(TextWrapping.NoWrap, subtitle.TextWrapping);
            Assert.Equal(subtitle.Text, subtitle.ToolTip);
            Assert.NotNull(subtitle.ToolTip);
            Assert.IsType<Grid>(VisualTreeHelper.GetParent(subtitle));
            Assert.True(subtitle.ActualWidth > 0);
            var formatted = new FormattedText(
                subtitle.Text,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface(subtitle.FontFamily, subtitle.FontStyle, subtitle.FontWeight, subtitle.FontStretch),
                subtitle.FontSize,
                Brushes.Black,
                VisualTreeHelper.GetDpi(subtitle).PixelsPerDip);
            Assert.True(
                subtitle.ActualWidth < formatted.WidthIncludingTrailingWhitespace - 1,
                $"Subtitle was not constrained/ellipsized: actual {subtitle.ActualWidth}, full {formatted.WidthIncludingTrailingWhitespace}.");
            TextBlock compactContext = FindNamed<TextBlock>(view, "HeaderContextUsage");
            Assert.Equal(Visibility.Visible, compactContext.Visibility);
            Assert.Equal("80%", compactContext.Text);
            Assert.False(vm.IsCompanionInlineVisible);
            Assert.True(vm.IsCompanionDrawerVisible);

            foreach (int width in new[] { 1280, 560 })
            {
                vm.ApplySnapshot(baseSnap with { ContextUsage = Usage(1_200, 1_000_000) });
                Layout(view, width, 800);
                TextBlock headerTitle = FindNamed<TextBlock>(view, "HeaderTitle");
                double beforeTitleX = headerTitle.TransformToAncestor(view).Transform(new Point(0, 0)).X;
                Button? companion = width == 1280 ? FindButton(view, "Toggle companion panel") : null;
                double beforeCompanionX = companion?.TransformToAncestor(view).Transform(new Point(0, 0)).X ?? 0;
                vm.ApplySnapshot(baseSnap with { ContextUsage = Usage(950_000, 1_000_000) });
                Layout(view, width, 800);
                double afterTitleX = headerTitle.TransformToAncestor(view).Transform(new Point(0, 0)).X;
                Assert.InRange(Math.Abs(afterTitleX - beforeTitleX), 0, 0.5);
                if (companion is not null)
                {
                    double afterCompanionX = companion.TransformToAncestor(view).Transform(new Point(0, 0)).X;
                    Assert.InRange(Math.Abs(afterCompanionX - beforeCompanionX), 0, 0.5);
                }

                TextBlock contextText = FindNamed<TextBlock>(view, "HeaderContextUsage");
                Assert.Equal(Visibility.Visible, contextText.Visibility);
                Assert.Equal("95%", contextText.Text);

                vm.ApplySnapshot(baseSnap with { ContextUsage = null });
                Layout(view, width, 800);
                Assert.Equal(Visibility.Collapsed, contextText.Visibility);
                Assert.Equal(string.Empty, contextText.Text);
            }
        });
    }

    [Fact]
    public void LiveView_tap_ptt_button_toggles_without_mouse_up_release()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            UiSnapshot tap = LiveTestData.Ready() with
            {
                Ui = new UiSettingsView { RecordingMode = "tap_silence" },
            };
            var view = new LiveView { DataContext = vm };
            vm.ApplySnapshot(tap);
            Layout(view, 1280, 800);
            Button vision = FindNamed<Button>(view, "VisionButton");
            Button clipboard = FindNamed<Button>(view, "ClipboardButton");

            view.PressPttButton(vision, PttMode.Vision);
            Assert.Single(harness.Orchestrator.PttEvents);
            Assert.Equal(PttAction.Press, harness.Orchestrator.PttEvents[0].Action);
            Assert.True(vm.IsVisionPressed);
            Assert.Equal("Tap to finish", AutomationProperties.GetName(vision));
            Layout(view, 1280, 800);
            Application app = Application.Current ?? throw new InvalidOperationException("Application not initialised.");
            Color tint = ((SolidColorBrush)app.FindResource("AccentTintBrush")).Color;
            Border pressedBorder = Assert.IsType<Border>(vision.Template.FindName("Bd", vision));
            Assert.Equal(tint, ((SolidColorBrush)pressedBorder.Background).Color);
            view.EndPttPointer(vision);
            Assert.Single(harness.Orchestrator.PttEvents);
            Assert.True(vm.IsVisionPressed);

            vm.ApplySnapshot(tap with { State = UiState.Listening, Mode = PttMode.Vision });
            Layout(view, 1280, 800);
            Assert.Equal("Tap to finish", AutomationProperties.GetName(vision));
            view.EndPttPointer(vision);
            Assert.Single(harness.Orchestrator.PttEvents);

            view.PressPttButton(clipboard, PttMode.Clipboard);
            Assert.Equal(2, harness.Orchestrator.PttEvents.Count);
            Assert.Equal(PttAction.Press, harness.Orchestrator.PttEvents[1].Action);
            Assert.Equal(PttMode.Clipboard, harness.Orchestrator.PttEvents[1].Mode);
            Assert.True(vm.IsVisionPressed);

            vm.ApplyStateEvent(UiState.Thinking, PttMode.Clipboard, string.Empty, null);
            Layout(view, 1280, 800);
            Assert.False(vm.IsVisionPressed);
            Assert.Equal("Tap F9 Talk + Screenshot", AutomationProperties.GetName(vision));

            harness.Orchestrator.PttEvents.Clear();
            UiSnapshot hold = LiveTestData.Ready();
            vm.ApplySnapshot(hold);
            Layout(view, 1280, 800);
            view.PressPttButton(vision, PttMode.Vision);
            Assert.True(vm.IsVisionPressed);
            Assert.Equal("Release to send", AutomationProperties.GetName(vision));
            view.EndPttPointer(vision);
            Assert.False(vm.IsVisionPressed);
            Assert.Equal(2, harness.Orchestrator.PttEvents.Count);
            Assert.Equal(PttAction.Press, harness.Orchestrator.PttEvents[0].Action);
            Assert.Equal(PttAction.Release, harness.Orchestrator.PttEvents[1].Action);
        });
    }

    [Fact]
    public void LiveView_tap_mode_copy_ptt_labels_and_status_dock_detail()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            UiSnapshot hold = LiveTestData.Ready() with
            {
                Hotkeys = LiveTestData.Hotkeys() with { PttClipboard = "F10" },
            };
            UiSnapshot tap = hold with { Ui = new UiSettingsView { RecordingMode = "tap_silence" } };
            var view = new LiveView { DataContext = vm };

            vm.ApplySnapshot(hold);
            Layout(view, 1280, 800);
            string[] texts = FindVisualChildren<TextBlock>(view).Select(block => block.Text).ToArray();
            Assert.Contains(vm.TalkHintText, texts);
            Assert.Contains(vm.VisionHintText, texts);
            Assert.Contains(vm.WelcomeFooterHint, texts);
            Assert.Contains(
                "Hold to talk. Ask out loud; staged clipboard items attach automatically.",
                texts);
            Assert.Contains(
                "Hold to talk with a screenshot of what is on screen. Staged clipboard items attach too.",
                texts);
            Assert.DoesNotContain(texts, text => text.Contains("Hold a key in game", StringComparison.Ordinal));
            Button vision = FindNamed<Button>(view, "VisionButton");
            Button clipboard = FindNamed<Button>(view, "ClipboardButton");
            Assert.Null(view.FindName("VoiceButton"));
            Assert.Equal("Hold F9 Talk + Screenshot", AutomationProperties.GetName(vision));
            Assert.Equal("Hold F10 Clipboard", AutomationProperties.GetName(clipboard));

            vm.PressPtt(PttMode.Vision).GetAwaiter().GetResult();
            Layout(view, 1280, 800);
            Assert.Equal("Release to send", AutomationProperties.GetName(vision));
            Assert.Equal(
                Visibility.Visible,
                FindVisualChildren<TextBlock>(vision).Single(block => block.Text == "Release to send").Visibility);
            vm.ReleasePtt(PttMode.Vision).GetAwaiter().GetResult();
            Layout(view, 1280, 800);
            Assert.Equal("Hold F9 Talk + Screenshot", AutomationProperties.GetName(vision));

            vm.ApplySnapshot(tap);
            Layout(view, 1280, 800);
            texts = FindVisualChildren<TextBlock>(view).Select(block => block.Text).ToArray();
            Assert.Contains(vm.TalkHintText, texts);
            Assert.Contains(vm.VisionHintText, texts);
            Assert.Contains(vm.WelcomeFooterHint, texts);
            Assert.Contains(
                "Press once to start, again to stop. Ask out loud; staged clipboard items attach automatically.",
                texts);
            Assert.Contains(
                "Press once to start, again to stop, with a screenshot of what is on screen. Staged clipboard items attach too.",
                texts);
            Assert.DoesNotContain(texts, text => text.Contains("Hold a key in game", StringComparison.Ordinal));
            Assert.DoesNotContain(texts, text => text.Contains("Tap a key in game", StringComparison.Ordinal));
            Assert.Equal("Tap F9 Talk + Screenshot", AutomationProperties.GetName(vision));
            Assert.Equal("Tap F10 Clipboard", AutomationProperties.GetName(clipboard));

            vm.PressPtt(PttMode.Vision).GetAwaiter().GetResult();
            Layout(view, 1280, 800);
            Assert.Equal("Tap to finish", AutomationProperties.GetName(vision));
            Assert.Equal("Tap to finish", vm.VisionButtonTooltip);
            Assert.Equal(
                Visibility.Visible,
                FindVisualChildren<TextBlock>(vision).Single(block => block.Text == "Tap to finish").Visibility);
            vm.ReleasePtt(PttMode.Vision).GetAwaiter().GetResult();
            Layout(view, 1280, 800);
            Assert.Equal("Tap to finish", AutomationProperties.GetName(vision));

            vm.ApplyStateEvent(UiState.Thinking, PttMode.Vision, string.Empty, null);
            Layout(view, 1280, 800);
            Assert.Equal("Tap F9 Talk + Screenshot", AutomationProperties.GetName(vision));

            vm.ApplySnapshot(tap);
            var dock = new StatusDockControl
            {
                State = vm.State,
                Detail = vm.StatusDetail,
                MicLevel = 0.5,
            };
            Layout(dock, 224, 140);
            Assert.Contains(
                FindVisualChildren<TextBlock>(dock),
                block => block.Text == "F8 Talk \u00B7 Tap F9 + Screenshot");

            vm.ApplySnapshot(tap with { State = UiState.Listening, Mode = PttMode.Vision });
            dock.State = vm.State;
            dock.Detail = vm.StatusDetail;
            Layout(dock, 224, 140);
            Assert.Contains(FindVisualChildren<TextBlock>(dock), block => block.Text == "Pause to send or tap to finish");

            vm.ApplySnapshot(hold with { State = UiState.Listening });
            dock.State = vm.State;
            dock.Detail = vm.StatusDetail;
            Layout(dock, 224, 140);
            Assert.Contains(FindVisualChildren<TextBlock>(dock), block => block.Text == "Release to send");

            vm.ApplySnapshot(hold);
            dock.State = vm.State;
            dock.Detail = vm.StatusDetail;
            Layout(dock, 224, 140);
            Assert.Contains(
                FindVisualChildren<TextBlock>(dock),
                block => block.Text == "F8 Talk \u00B7 Hold F9 + Screenshot");
        });
    }

    [Fact]
    public void LiveView_ptt_buttons_grow_for_long_custom_hotkeys_without_clipping_or_overflow()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                Hotkeys = LiveTestData.Hotkeys() with
                {
                    PttVision = "CTRL+SHIFT+V",
                    PttClipboard = "CTRL+SHIFT+V",
                    PttVoiceOnly = "CTRL+SHIFT+V",
                },
            });
            var view = new LiveView { DataContext = vm };

            foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
            {
                Layout(view, width, height);
                Assert.True(view.ActualWidth <= width + 0.5, $"View overflowed at {width}.");
                Assert.True(view.DesiredSize.Width <= width + 0.5, $"Desired width overflowed at {width}.");
                Assert.Equal(
                    Visibility.Collapsed,
                    FindNamed<ScrollViewer>(view, "StreamScroll").ComputedHorizontalScrollBarVisibility);

                Button vision = FindNamed<Button>(view, "VisionButton");
                Button clipboard = FindNamed<Button>(view, "ClipboardButton");
                Assert.Null(view.FindName("VoiceButton"));
                foreach (Button button in new[] { vision, clipboard })
                {
                    Assert.True(
                        button.ActualHeight >= 18.0 - 0.5,
                        $"{button.Name} was shorter than the slim footer strip at {width}.");
                    FrameworkElement content = Assert.IsAssignableFrom<FrameworkElement>(button.Content);
                    Rect contentBounds = content.TransformToAncestor(button)
                        .TransformBounds(new Rect(0, 0, content.ActualWidth, content.ActualHeight));
                    Assert.True(
                        contentBounds.Left >= -0.5 && contentBounds.Right <= button.ActualWidth + 0.5,
                        $"{button.Name} content clipped at {width}: {contentBounds.Right} > {button.ActualWidth}.");
                    Rect buttonBounds = button.TransformToAncestor(view)
                        .TransformBounds(new Rect(0, 0, button.ActualWidth, button.ActualHeight));
                    Assert.True(
                        buttonBounds.Right <= width + 1.0,
                        $"{button.Name} overflowed at {width}: {buttonBounds.Right}.");
                    Assert.Contains(
                        FindVisualChildren<TextBlock>(button).Select(block => block.Text),
                        text => text == "CTRL+SHIFT+V");
                }

                Assert.Equal("Hold CTRL+SHIFT+V Talk + Screenshot", AutomationProperties.GetName(vision));
                Assert.Equal("Hold CTRL+SHIFT+V Clipboard", AutomationProperties.GetName(clipboard));
            }
        });
    }

    [Fact]
    public void LiveView_drag_overlay_valid_invalid_leave_and_drop_stage_files()
    {
        RunWithBindingTrace(() =>
        {
            string directory = Path.Combine(Path.GetTempPath(), "backseat-live-drop-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                string imagePath = Path.Combine(directory, "image.png");
                string textPath = Path.Combine(directory, "notes.txt");
                byte[] png = Convert.FromBase64String(
                    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAFgwJ/lv5cWQAAAABJRU5ErkJggg==");
                File.WriteAllBytes(imagePath, png);
                File.WriteAllText(textPath, "not an image");

                using var harness = new LiveHarness();
                LiveViewModel vm = harness.ViewModel;
                vm.ApplySnapshot(LiveTestData.Ready());
                var view = new LiveView { DataContext = vm };
                Layout(view, 1280, 800);

                Grid rootGrid = FindNamed<Grid>(view, "RootGrid");
                Assert.True(rootGrid.AllowDrop);
                var overlay = FindNamed<Border>(view, "DropOverlay");
                Assert.Equal(Visibility.Collapsed, overlay.Visibility);
                Assert.False(overlay.IsHitTestVisible);
                Assert.Equal(5, Panel.GetZIndex(overlay));
                Assert.Same(Application.Current!.FindResource("AccentTintBrush"), overlay.Background);
                Assert.Same(Application.Current.FindResource("AccentBrush"), overlay.BorderBrush);
                Assert.Equal(new Thickness(1), overlay.BorderThickness);
                Assert.Equal((CornerRadius)Application.Current.FindResource("RXl"), overlay.CornerRadius);
                Assert.Contains(
                    FindVisualChildren<TextBlock>(overlay),
                    block => block.Text == "Drop image to stage for next turn");

                var validData = new DataObject(DataFormats.FileDrop, new[] { imagePath });
                Assert.Equal(DragDropEffects.Copy, view.ProcessDragOver(validData));
                Assert.Equal(Visibility.Visible, overlay.Visibility);
                Layout(view, 1280, 800);
                Assert.Equal(rootGrid.RowDefinitions.Count, Grid.GetRowSpan(overlay));
                Assert.True(
                    overlay.ActualHeight > 52,
                    $"DropOverlay height {overlay.ActualHeight} did not cover the 52px header row.");
                Assert.Equal(rootGrid.ActualHeight, overlay.ActualHeight, 0.5);

                var invalidData = new DataObject(DataFormats.FileDrop, new[] { textPath });
                Assert.Equal(DragDropEffects.None, view.ProcessDragOver(invalidData));
                Assert.Equal(Visibility.Collapsed, overlay.Visibility);

                Assert.Equal(DragDropEffects.None, view.ProcessDragOver(new DataObject()));
                Assert.Equal(Visibility.Collapsed, overlay.Visibility);

                Assert.Equal(DragDropEffects.Copy, view.ProcessDragOver(validData));
                view.ProcessDragLeave(new Point(-1, 5));
                Assert.Equal(Visibility.Collapsed, overlay.Visibility);

                Assert.Equal(DragDropEffects.Copy, view.ProcessDragOver(validData));
                view.ProcessDragLeave(new Point(10, 10));
                Assert.Equal(Visibility.Visible, overlay.Visibility);

                Assert.Equal(DragDropEffects.Copy, view.ProcessDrop(validData));
                Assert.Equal(Visibility.Collapsed, overlay.Visibility);
                Assert.NotNull(view.PendingDropTask);
                WaitWithDispatcher(view.PendingDropTask!);
                (byte[] bytes, string mime, string? label) call = Assert.Single(harness.Orchestrator.StageImageBytesCalls);
                Assert.Equal(png, call.bytes);
                Assert.Equal("image/png", call.mime);
                Assert.Equal("image.png", call.label);
                ToastItem staged = Assert.Single(harness.Toasts.Toasts);
                Assert.Equal("Staged 1 image", staged.Message);
                Assert.Equal(ToastKind.Success, staged.Kind);

                harness.Toasts.Clear();
                Assert.Equal(DragDropEffects.None, view.ProcessDrop(invalidData));
                Assert.Equal(Visibility.Collapsed, overlay.Visibility);
                Assert.NotNull(view.PendingDropTask);
                WaitWithDispatcher(view.PendingDropTask!);
                Assert.Single(harness.Orchestrator.StageImageBytesCalls);
                ToastItem rejected = Assert.Single(harness.Toasts.Toasts);
                Assert.Equal("Only PNG, JPG, and BMP images up to 25 MB can be staged", rejected.Message);

                Assert.Equal(DragDropEffects.None, view.ProcessDrop(new DataObject()));
                Assert.Null(view.PendingDropTask);
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        });
    }

    [Fact]
    public void LiveView_markdown_turn_renders_without_overflow_or_binding_errors_at_1280_and_560()
    {
        RunWithBindingTrace(() =>
        {
            const string markdown = """
                ## Answer

                Use **bold**, *italic*, and `code`.

                - first step
                - second step

                ```
                var x = 1;
                ```

                | A | B | C |
                | --- | --- | --- |
                | 1 | 2 | 3 |
                """;
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                TurnCount = 1,
                Turns = [LiveTestData.Turn("t1", answer: markdown)],
            });
            var view = new LiveView { DataContext = vm };
            foreach (double width in new[] { 1280.0, 560.0 })
            {
                Layout(view, width, 800);
                Assert.True(view.ActualWidth <= width + 0.5, $"View overflowed at {width}.");
                Assert.True(view.DesiredSize.Width <= width + 0.5, $"Desired width overflowed at {width}.");
                Assert.Equal(
                    Visibility.Collapsed,
                    FindNamed<ScrollViewer>(view, "StreamScroll").ComputedHorizontalScrollBarVisibility);
                TurnBubbleControl turnBubble = Assert.Single(FindVisualChildren<TurnBubbleControl>(view));
                MarkdownContentView markdownView = Assert.Single(
                    FindVisualChildren<MarkdownContentView>(turnBubble));
                Assert.Equal(markdown, markdownView.Text);
            }
        });
    }

    [Fact]
    public void LiveView_hovering_turn_keeps_stream_extent_and_turn_positions_stable()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                TurnCount = 4,
                Turns =
                [
                    LiveTestData.Turn("t1"),
                    LiveTestData.Turn("t2"),
                    LiveTestData.Turn("t3"),
                    LiveTestData.Turn("t4"),
                ],
            });
            var view = new LiveView { DataContext = vm };
            Layout(view, 1280, 800);

            ScrollViewer scroll = FindNamed<ScrollViewer>(view, "StreamScroll");
            TurnBubbleControl[] turns = FindVisualChildren<TurnBubbleControl>(view).ToArray();
            Assert.Equal(4, turns.Length);

            ScrollMetrics before = CaptureScrollMetrics(view, scroll, turns);
            Assert.True(before.ExtentHeight > before.ViewportHeight);
            Assert.Equal(Visibility.Visible, before.VerticalScrollBarVisibility);

            StackPanel actions = FindNamed<StackPanel>(turns[0], "AssistantActionsPanel");
            Assert.Equal(0, actions.Opacity);

            for (int iteration = 0; iteration < 5; iteration++)
            {
                SetIsMouseOver(turns[0], true);
                Layout(view, 1280, 800);
                Assert.Equal(1, actions.Opacity);
                AssertScrollMetricsEqual(before, CaptureScrollMetrics(view, scroll, turns));

                SetIsMouseOver(turns[0], false);
                Layout(view, 1280, 800);
                Assert.Equal(0, actions.Opacity);
                AssertScrollMetricsEqual(before, CaptureScrollMetrics(view, scroll, turns));
            }
        });
    }

    [Fact]
    public void LiveView_dock_deduplicates_buttons_stays_within_height_budget_and_opens_handoff_in_place()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                TurnCount = 1,
                Turns = [LiveTestData.Turn("t1")],
                CompactionMarkers = [new CompactionMarker { AfterTurnId = "t1", Reason = "manual" }],
                Handoff = new HandoffInfo
                {
                    CreatedAt = "2026-12-17T10:05:00Z",
                    TurnsSummarized = 1,
                    Reason = CompactionReason.Manual,
                    CurrentGoal = ["Reach Act 2"],
                },
            });
            var view = new LiveView { DataContext = vm };

            foreach ((int width, double maxDockHeight) in new[] { (1280, 132.0), (560, 136.0) })
            {
                Layout(view, width, 800);
                Border dock = FindNamed<Border>(view, "DockBorder");
                Assert.True(
                    dock.ActualHeight <= maxDockHeight + 0.5,
                    $"Idle dock height {dock.ActualHeight:F1}px exceeded budget {maxDockHeight:F1}px at {width}px.");
                Assert.True(view.ActualWidth <= width + 0.5, $"View overflowed at {width}.");
                Assert.True(view.DesiredSize.Width <= width + 0.5, $"Desired width overflowed at {width}.");

                // Toolbar uses "+ Screen" / "+ Clipboard" while the slim footer uses "[F8] Talk" and "[F9] Talk + Screenshot".
                string[] dockTexts = FindVisualChildren<TextBlock>(dock)
                    .Where(block => IsEffectivelyVisible(block, dock))
                    .Select(block => block.Text)
                    .ToArray();
                Assert.Equal(1, dockTexts.Count(t => t == "+ Screen"));
                Assert.Equal(1, dockTexts.Count(t => t == "+ Clipboard"));
                Assert.DoesNotContain("Screen", dockTexts);
                Assert.DoesNotContain("Clipboard", dockTexts);
                Assert.Equal(1, dockTexts.Count(t => t == "Talk"));
                Assert.Equal(1, dockTexts.Count(t => t == "Talk + Screenshot"));
                Assert.Contains("F8", dockTexts);
                Assert.Contains("F9", dockTexts);
                Assert.DoesNotContain("F10", dockTexts);
            }

            // Clicking View handoff opens Companion directly to Session Handoff without navigating to Character.
            vm.IsCompanionOpen = false;
            vm.Companion.NavigateTo(CompanionSubView.Overview);
            Layout(view, 1280, 800);
            Button viewHandoff = FindButton(view, "View handoff");
            viewHandoff.Command!.Execute(null);
            Layout(view, 1280, 800);
            Assert.True(vm.IsCompanionOpen);
            Assert.Equal(CompanionSubView.Handoff, vm.Companion.ActiveSubView);
            Assert.Equal(0, harness.NavigateNotesCalls);
        });
    }

    [Fact]
    public void LiveView_chat_composer_is_constrained_to_chat_column_across_widths()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                TurnCount = 6,
                Turns =
                [
                    LiveTestData.Turn("t1", question: "What should I upgrade first?", answer: "Upgrade your wand and boots for faster cast speed and movement speed through Act 1."),
                    LiveTestData.Turn("t2", question: "Which resistance is low?", answer: "Check cold resistance before the Act 1 boss and craft it on your belt or gloves."),
                    LiveTestData.Turn("t3", question: "Should I swap this ring?", answer: "Keep the rare sapphire ring until you replace the lost cold resistance elsewhere."),
                    LiveTestData.Turn("t4", question: "Where do I farm next?", answer: "Run Clearfell for a quick level or two, then push into the Hunting Grounds."),
                    LiveTestData.Turn("t5", question: "Is this flask better?", answer: "Yes, roll instant recovery on low life so you have a panic button during boss slams."),
                    LiveTestData.Turn("t6", question: "Any gem swap tips?", answer: "Link Arcane Tempo to your main spell for smoother casting while repositioning."),
                ],
            });
            var view = new LiveView { DataContext = vm };

            string? captureDir = Environment.GetEnvironmentVariable("BACKSEAT_VISUAL_QA_DIR");
            if (!string.IsNullOrWhiteSpace(captureDir))
            {
                Directory.CreateDirectory(captureDir);
            }

            (int Width, int Height, bool CompanionOpen, bool ExpectInline)[] cases =
            [
                (560, 800, false, false),
                (1280, 800, true, true),
                (1280, 800, false, false),
                (1600, 900, true, true),
                (1600, 900, false, false),
                (2560, 1440, true, true),
                (2560, 1440, false, false),
            ];

            foreach ((int width, int height, bool companionOpen, bool expectInline) in cases)
            {
                vm.IsCompanionOpen = companionOpen;
                Layout(view, width, height);

                Grid workspaceGrid = FindNamed<Grid>(view, "WorkspaceGrid");
                ScrollViewer streamScroll = FindNamed<ScrollViewer>(view, "StreamScroll");
                Border dockBorder = FindNamed<Border>(view, "DockBorder");
                ChatComposerControl composer = Assert.Single(FindVisualChildren<ChatComposerControl>(view));
                GridSplitter splitter = FindNamed<GridSplitter>(view, "CompanionSplitter");
                Border companionHost = FindNamed<Border>(view, "CompanionHost");
                Button sendButton = FindNamed<Button>(composer, "SendButton");

                Rect workspaceBounds = workspaceGrid.TransformToAncestor(view)
                    .TransformBounds(new Rect(0, 0, workspaceGrid.ActualWidth, workspaceGrid.ActualHeight));
                Rect streamBounds = streamScroll.TransformToAncestor(view)
                    .TransformBounds(new Rect(0, 0, streamScroll.ActualWidth, streamScroll.ActualHeight));
                Rect dockBounds = dockBorder.TransformToAncestor(view)
                    .TransformBounds(new Rect(0, 0, dockBorder.ActualWidth, dockBorder.ActualHeight));
                Rect composerBounds = composer.TransformToAncestor(view)
                    .TransformBounds(new Rect(0, 0, composer.ActualWidth, composer.ActualHeight));
                Rect sendBounds = sendButton.TransformToAncestor(view)
                    .TransformBounds(new Rect(0, 0, sendButton.ActualWidth, sendButton.ActualHeight));

                Assert.Equal(expectInline ? Visibility.Visible : Visibility.Collapsed, companionHost.Visibility);
                Assert.Equal(expectInline ? Visibility.Visible : Visibility.Collapsed, splitter.Visibility);

                // Dock and composer must stay strictly inside the chat column ScrollViewer bounds.
                Assert.True(
                    dockBounds.Left >= streamBounds.Left - 0.5,
                    $"DockBorder left ({dockBounds.Left:F1}) extended left of StreamScroll ({streamBounds.Left:F1}) at {width}x{height} (companionOpen={companionOpen}).");
                Assert.True(
                    dockBounds.Right <= streamBounds.Right + 0.5,
                    $"DockBorder right ({dockBounds.Right:F1}) extended past StreamScroll right ({streamBounds.Right:F1}) at {width}x{height} (companionOpen={companionOpen}).");
                Assert.True(
                    composerBounds.Right <= streamBounds.Right + 0.5,
                    $"ChatComposerControl right ({composerBounds.Right:F1}) extended past StreamScroll right ({streamBounds.Right:F1}) at {width}x{height} (companionOpen={companionOpen}).");
                Assert.True(
                    composerBounds.Right <= dockBounds.Right + 0.5,
                    $"ChatComposerControl right ({composerBounds.Right:F1}) extended past DockBorder right ({dockBounds.Right:F1}) at {width}x{height} (companionOpen={companionOpen}).");
                Assert.True(
                    sendBounds.Right <= dockBounds.Right + 0.5,
                    $"SendButton right ({sendBounds.Right:F1}) clipped past DockBorder right ({dockBounds.Right:F1}) at {width}x{height} (companionOpen={companionOpen}).");

                // Centered reading lane: fills width minus 16px margins when narrow, capped at LaneMaxWidth and centered when wide.
                double laneMaxWidth = (double)Application.Current!.FindResource("LaneMaxWidth");
                double availableLaneWidth = streamBounds.Width - 32.0;
                double expectedLaneWidth = Math.Min(availableLaneWidth, laneMaxWidth);
                Assert.Equal(expectedLaneWidth, dockBounds.Width, 1.0);
                Assert.True(
                    dockBounds.Width <= laneMaxWidth + 2.0,
                    $"DockBorder width ({dockBounds.Width:F1}) exceeded LaneMaxWidth ({laneMaxWidth:F1}) at {width}x{height} (companionOpen={companionOpen}).");
                Assert.True(
                    composerBounds.Width <= laneMaxWidth + 2.0,
                    $"ChatComposerControl width ({composerBounds.Width:F1}) exceeded LaneMaxWidth ({laneMaxWidth:F1}) at {width}x{height} (companionOpen={companionOpen}).");

                double leftGap = dockBounds.Left - streamBounds.Left;
                double rightGap = streamBounds.Right - dockBounds.Right;
                Assert.Equal(leftGap, rightGap, 1.5);

                ItemsControl streamItems = FindNamed<ItemsControl>(view, "StreamItemsControl");
                Rect streamItemsBounds = streamItems.TransformToAncestor(view)
                    .TransformBounds(new Rect(0, 0, streamItems.ActualWidth, streamItems.ActualHeight));
                Assert.True(
                    streamItemsBounds.Width <= laneMaxWidth + 2.0,
                    $"StreamItemsControl width ({streamItemsBounds.Width:F1}) exceeded LaneMaxWidth ({laneMaxWidth:F1}) at {width}x{height} (companionOpen={companionOpen}).");
                Assert.True(
                    streamItemsBounds.Left >= streamBounds.Left + 15.0,
                    $"StreamItemsControl left ({streamItemsBounds.Left:F1}) clipped at {width}x{height}.");
                Assert.True(
                    streamItemsBounds.Right <= streamBounds.Right - 15.0,
                    $"StreamItemsControl right ({streamItemsBounds.Right:F1}) clipped at {width}x{height}.");

                if (availableLaneWidth > laneMaxWidth + 40.0)
                {
                    Assert.True(
                        leftGap > 24.0 && rightGap > 24.0,
                        $"DockBorder was not centered with wide side gutters at {width}x{height} (left={leftGap:F1}, right={rightGap:F1}).");
                }

                if (expectInline)
                {
                    Rect splitterBounds = splitter.TransformToAncestor(view)
                        .TransformBounds(new Rect(0, 0, splitter.ActualWidth, splitter.ActualHeight));
                    Rect companionBounds = companionHost.TransformToAncestor(view)
                        .TransformBounds(new Rect(0, 0, companionHost.ActualWidth, companionHost.ActualHeight));

                    double seamX = splitterBounds.Left + (splitterBounds.Width / 2.0);
                    Assert.True(
                        dockBounds.Right < seamX - 10,
                        $"DockBorder right ({dockBounds.Right:F1}) must stop before Companion seam ({seamX:F1}) at {width}x{height}.");
                    Assert.True(
                        composerBounds.Right < companionBounds.Left,
                        $"ChatComposerControl right ({composerBounds.Right:F1}) overlapped CompanionHost left ({companionBounds.Left:F1}) at {width}x{height}.");
                    Assert.True(
                        dockBounds.Right < companionBounds.Left,
                        $"DockBorder right ({dockBounds.Right:F1}) overlapped CompanionHost left ({companionBounds.Left:F1}) at {width}x{height}.");
                    Assert.Equal(workspaceBounds.Bottom, splitterBounds.Bottom, 0.5);
                    Assert.Equal(workspaceBounds.Bottom, companionBounds.Bottom, 0.5);
                }

                // Offscreen visual QA capture (never opens an OS window).
                if (!string.IsNullOrWhiteSpace(captureDir)
                    && ((width == 1280 && height == 800)
                        || (width == 560 && height == 800 && !companionOpen)
                        || (width == 1600 && height == 900)))
                {
                    var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(view);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    string state = companionOpen ? "companion-open" : "companion-closed";
                    using FileStream stream = File.Create(Path.Combine(captureDir, $"wave2-{width}x{height}-{state}.png"));
                    encoder.Save(stream);
                }
            }
        });
    }

    [Fact]
    public void LiveView_centered_reading_lane_and_compact_right_aligned_user_bubble_hold_across_wide_and_compact_screens()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                State = UiState.Thinking,
                TurnCount = 3,
                Turns =
                [
                    LiveTestData.Turn("t1", question: "Oh no spoilers.", answer: "Got it. I will keep all Path of Exile 2 callouts spoiler-free and stick to mechanics you have already seen.") with
                    {
                        Mode = PttMode.Voice,
                        Model = "gemini-4-neon-low",
                        TotalMs = 1850,
                    },
                    LiveTestData.Turn(
                        "t2",
                        question: "Is this rare wand worth swapping into right now for Act 3?",
                        answer: "**Equip it.** Tempest Spire gives +2 to Lightning Spell Skills and +19% Cast Speed, beating your old wand for Spark clear.") with
                    {
                        Mode = PttMode.Clipboard,
                        Model = "gemini-4-neon-low",
                        TotalMs = 3400,
                        Attachments =
                        [
                            new AttachmentSummary
                            {
                                Kind = "clipboard",
                                Label = "Tempest Spire",
                                Detail = "Rare Attuned Wand",
                            },
                        ],
                        MemoryChanges =
                        [
                            LiveTestData.Change(7, "Updated Weapon -> Tempest Spire"),
                        ],
                    },
                    LiveTestData.Turn("t3", status: "thinking", question: "Which support gems should I swap before this boss?", answer: string.Empty) with
                    {
                        Mode = PttMode.Vision,
                        ToolSteps =
                        [
                            new ToolStep { Label = "Inspected skill gem panel from screenshot", Done = true },
                            new ToolStep { Label = "Drafting single-target gem swap recommendation...", Done = false },
                        ],
                    },
                ],
                GearSlots =
                [
                    new GearSlotInfo { Slot = "Weapon", Occupied = true, Name = "Tempest Spire", Rarity = "rare" },
                    new GearSlotInfo { Slot = "Body", Occupied = true, Name = "Ghostwrithe", Rarity = "unique" },
                ],
                ClientLog = new ClientLogState
                {
                    Connected = true,
                    Zone = "Sandswept Marsh",
                    AreaLevel = 42,
                    Character = "Mirelle",
                    Level = 42,
                    Path = "C:/Games/PoE2/Client.txt",
                },
            });

            var view = new LiveView { DataContext = vm };
            double laneMaxWidth = (double)Application.Current!.FindResource("LaneMaxWidth");
            string? captureDir = Environment.GetEnvironmentVariable("BACKSEAT_VISUAL_QA_DIR");
            if (!string.IsNullOrWhiteSpace(captureDir))
            {
                Directory.CreateDirectory(captureDir);
            }

            (int Width, int Height, bool CompanionOpen)[] viewports =
            [
                (1600, 900, false),
                (1600, 900, true),
                (2560, 1440, false),
                (2560, 1440, true),
                (1280, 800, true),
                (560, 800, false),
            ];

            foreach ((int width, int height, bool companionOpen) in viewports)
            {
                vm.IsCompanionOpen = companionOpen;
                Layout(view, width, height);

                ScrollViewer streamScroll = FindNamed<ScrollViewer>(view, "StreamScroll");
                ItemsControl streamItems = FindNamed<ItemsControl>(view, "StreamItemsControl");
                Border dockBorder = FindNamed<Border>(view, "DockBorder");
                ChatComposerControl composer = Assert.Single(FindVisualChildren<ChatComposerControl>(view));

                Rect streamBounds = streamScroll.TransformToAncestor(view)
                    .TransformBounds(new Rect(0, 0, streamScroll.ActualWidth, streamScroll.ActualHeight));
                Rect itemsBounds = streamItems.TransformToAncestor(view)
                    .TransformBounds(new Rect(0, 0, streamItems.ActualWidth, streamItems.ActualHeight));
                Rect dockBounds = dockBorder.TransformToAncestor(view)
                    .TransformBounds(new Rect(0, 0, dockBorder.ActualWidth, dockBorder.ActualHeight));
                Rect composerBounds = composer.TransformToAncestor(view)
                    .TransformBounds(new Rect(0, 0, composer.ActualWidth, composer.ActualHeight));

                Assert.True(view.ActualWidth <= width + 0.5, $"View overflowed at {width}x{height}.");
                Assert.True(view.DesiredSize.Width <= width + 0.5, $"Desired width overflowed at {width}x{height}.");
                Assert.Equal(Visibility.Collapsed, streamScroll.ComputedHorizontalScrollBarVisibility);

                // Both transcript lane and composer card stay capped at LaneMaxWidth and never stretch full-width on wide screens.
                Assert.True(
                    itemsBounds.Width <= laneMaxWidth + 2.0,
                    $"Transcript lane width {itemsBounds.Width:F1} exceeded {laneMaxWidth:F1} at {width}x{height} (companionOpen={companionOpen}).");
                Assert.True(
                    dockBounds.Width <= laneMaxWidth + 2.0,
                    $"DockBorder width {dockBounds.Width:F1} exceeded {laneMaxWidth:F1} at {width}x{height} (companionOpen={companionOpen}).");
                Assert.True(
                    composerBounds.Width <= laneMaxWidth + 2.0,
                    $"Composer width {composerBounds.Width:F1} exceeded {laneMaxWidth:F1} at {width}x{height} (companionOpen={companionOpen}).");

                // Centered symmetrically inside the chat column.
                double dockCenter = dockBounds.Left + (dockBounds.Width / 2.0);
                double streamCenter = streamBounds.Left + (streamBounds.Width / 2.0);
                Assert.InRange(Math.Abs(dockCenter - streamCenter), 0, 2.0);

                // Short user prompt ("Oh no spoilers.") renders as a compact right-aligned bubble, NOT stretched full lane.
                TurnBubbleControl firstTurn = FindVisualChildren<TurnBubbleControl>(view).First();
                Border shortUserBubble = FindNamed<Border>(firstTurn, "UserMessageBubble");
                Rect bubbleBounds = shortUserBubble.TransformToAncestor(view)
                    .TransformBounds(new Rect(0, 0, shortUserBubble.ActualWidth, shortUserBubble.ActualHeight));
                double laneWidth = itemsBounds.Width;

                Assert.True(
                    bubbleBounds.Width > 80.0 && bubbleBounds.Width < laneWidth * 0.75,
                    $"Short user bubble width ({bubbleBounds.Width:F1}) should be compact (< 75% of lane {laneWidth:F1}) at {width}x{height}.");
                Assert.True(
                    Math.Abs(bubbleBounds.Right - itemsBounds.Right) <= 1.5,
                    $"User bubble right ({bubbleBounds.Right:F1}) should align with lane right ({itemsBounds.Right:F1}) at {width}x{height}.");
                Assert.True(
                    bubbleBounds.Left > itemsBounds.Left + (laneWidth * 0.25),
                    $"Short user bubble should be right-aligned (left={bubbleBounds.Left:F1}, laneLeft={itemsBounds.Left:F1}) at {width}x{height}.");

                if (!string.IsNullOrWhiteSpace(captureDir)
                    && (width == 1600 || width == 1280 || width == 560))
                {
                    var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(view);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    string state = companionOpen ? "companion-open" : "companion-closed";
                    using FileStream stream = File.Create(Path.Combine(captureDir, $"qa-poe2-{width}x{height}-{state}.png"));
                    encoder.Save(stream);
                }
            }
        });
    }

    [Fact]
    public void LiveView_starter_prompt_chips_render_without_overflow_and_click_submits_and_hides()
    {
        RunWithBindingTrace(() =>
        {
            int dismissedCount = 0;
            using var harness = new LiveHarness(
                firstRunHintsDismissed: false,
                onFirstRunHintsDismissed: () => dismissedCount++);
            LiveViewModel vm = harness.ViewModel;
            vm.ApplySnapshot(LiveTestData.Ready());
            var view = new LiveView { DataContext = vm };

            // Verify Personalize shows alone before skipping, never stacking with starter prompt chips.
            foreach (int width in new[] { 1280, 560 })
            {
                Layout(view, width, 800);
                Assert.Equal(Visibility.Visible, FindNamed<Border>(view, "PlayerProfilePromptCard").Visibility);
                Assert.Equal(Visibility.Collapsed, FindNamed<StackPanel>(view, "StarterPromptsSection").Visibility);
            }

            string? captureDir = Environment.GetEnvironmentVariable("BACKSEAT_STARTER_QA_DIR");
            if (!string.IsNullOrWhiteSpace(captureDir))
            {
                Directory.CreateDirectory(captureDir);
                string previousTheme = Backseat.App.Themes.ThemePaletteService.CurrentThemeKey;
                try
                {
                    foreach (string theme in new[] { Backseat.Core.Contracts.ThemeCatalog.CarbonCobalt, Backseat.Core.Contracts.ThemeCatalog.ObsidianAzure })
                    {
                        Backseat.App.Themes.ThemePaletteService.ApplyTheme(theme);
                        foreach (int width in new[] { 1280, 560 })
                        {
                            vm.IsCompanionOpen = width >= 1200;
                            Layout(view, width, 800);
                            var bitmap = new RenderTargetBitmap(width, 800, 96, 96, PixelFormats.Pbgra32);
                            bitmap.Render(view);
                            var encoder = new PngBitmapEncoder();
                            encoder.Frames.Add(BitmapFrame.Create(bitmap));
                            using FileStream stream = File.Create(Path.Combine(captureDir, $"personalize-{theme}-{width}x800.png"));
                            encoder.Save(stream);
                        }
                    }

                    vm.SkipPlayerProfilePromptCommand.Execute(null);
                    foreach (string theme in new[] { Backseat.Core.Contracts.ThemeCatalog.CarbonCobalt, Backseat.Core.Contracts.ThemeCatalog.ObsidianAzure })
                    {
                        Backseat.App.Themes.ThemePaletteService.ApplyTheme(theme);
                        foreach (int width in new[] { 1280, 560 })
                        {
                            vm.IsCompanionOpen = width >= 1200;
                            Layout(view, width, 800);
                            var bitmap = new RenderTargetBitmap(width, 800, 96, 96, PixelFormats.Pbgra32);
                            bitmap.Render(view);
                            var encoder = new PngBitmapEncoder();
                            encoder.Frames.Add(BitmapFrame.Create(bitmap));
                            using FileStream stream = File.Create(Path.Combine(captureDir, $"starter-{theme}-{width}x800.png"));
                            encoder.Save(stream);
                        }
                    }
                    vm.IsCompanionOpen = true;
                }
                finally
                {
                    Backseat.App.Themes.ThemePaletteService.ApplyTheme(previousTheme);
                }
            }
            else
            {
                vm.SkipPlayerProfilePromptCommand.Execute(null);
            }

            foreach (int width in new[] { 1280, 560 })
            {
                Layout(view, width, 800);
                StackPanel section = FindNamed<StackPanel>(view, "StarterPromptsSection");
                Assert.Equal(Visibility.Visible, section.Visibility);
                Assert.True(view.ActualWidth <= width + 0.5, $"View overflowed at {width}.");
                Assert.True(view.DesiredSize.Width <= width + 0.5, $"Desired width overflowed at {width}.");
                Assert.Equal(
                    Visibility.Collapsed,
                    FindNamed<ScrollViewer>(view, "StreamScroll").ComputedHorizontalScrollBarVisibility);

                string[] sectionTexts = FindVisualChildren<TextBlock>(section)
                    .Where(block => IsEffectivelyVisible(block, section))
                    .Select(block => block.Text)
                    .ToArray();
                Assert.Contains("Try asking", sectionTexts);
                Assert.DoesNotContain(sectionTexts, text => text.Contains('\u2014'));

                List<Button> chips = FindVisualChildren<Button>(section)
                    .Where(button => IsEffectivelyVisible(button, section))
                    .ToList();
                Assert.Equal(3, chips.Count);
                foreach (Button chip in chips)
                {
                    Rect bounds = chip.TransformToAncestor(view)
                        .TransformBounds(new Rect(0, 0, chip.ActualWidth, chip.ActualHeight));
                    Assert.True(bounds.Left >= -0.5, $"Starter chip clipped left at {width}: {bounds.Left}.");
                    Assert.True(bounds.Right <= width + 0.5, $"Starter chip overflowed right at {width}: {bounds.Right}.");
                }
            }

            // Long custom game name wraps cleanly inside compact 560x800 width without overflow.
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                ActiveProfile = "shadow-of-mordor",
                Profiles =
                [
                    new ProfileSummary
                    {
                        Key = "shadow-of-mordor",
                        DisplayName = "Middle-earth: Shadow of Mordor GOTY Edition",
                    },
                ],
            });
            Layout(view, 560, 800);
            Assert.True(view.ActualWidth <= 560 + 0.5, "Long custom game prompt overflowed at 560.");
            Assert.True(view.DesiredSize.Width <= 560 + 0.5, "Long custom game desired width overflowed at 560.");
            Assert.Equal(
                Visibility.Collapsed,
                FindNamed<ScrollViewer>(view, "StreamScroll").ComputedHorizontalScrollBarVisibility);

            // Clicking a chip submits the prompt and immediately hides the starter section.
            vm.ApplySnapshot(LiveTestData.Ready());
            Layout(view, 1280, 800);
            StackPanel starterSection = FindNamed<StackPanel>(view, "StarterPromptsSection");
            Button firstChip = FindVisualChildren<Button>(starterSection).First();
            string expectedPrompt = Assert.IsType<string>(firstChip.CommandParameter);
            Assert.Equal("Review my current build goals", expectedPrompt);
            WaitWithDispatcher(Assert.IsType<AsyncRelayCommand<string>>(firstChip.Command).ExecuteAsync(expectedPrompt));
            Layout(view, 1280, 800);

            Assert.Equal((expectedPrompt, false), Assert.Single(harness.Orchestrator.SubmitTextCalls));
            Assert.True(vm.IsFirstRunHintsDismissed);
            Assert.Equal(1, dismissedCount);
            Assert.Equal(Visibility.Collapsed, starterSection.Visibility);
        });
    }

    private static ScrollMetrics CaptureScrollMetrics(
        FrameworkElement view,
        ScrollViewer scroll,
        TurnBubbleControl[] turns)
    {
        return new ScrollMetrics(
            scroll.ExtentHeight,
            scroll.ViewportHeight,
            scroll.ScrollableHeight,
            scroll.VerticalOffset,
            scroll.ComputedVerticalScrollBarVisibility,
            turns.Select(turn => turn.ActualHeight).ToArray(),
            turns.Select(turn => turn.TranslatePoint(new Point(0, 0), view).Y).ToArray());
    }

    private static void AssertScrollMetricsEqual(ScrollMetrics expected, ScrollMetrics actual)
    {
        Assert.Equal(expected.ExtentHeight, actual.ExtentHeight, 0.01);
        Assert.Equal(expected.ViewportHeight, actual.ViewportHeight, 0.01);
        Assert.Equal(expected.ScrollableHeight, actual.ScrollableHeight, 0.01);
        Assert.Equal(expected.VerticalOffset, actual.VerticalOffset, 0.01);
        Assert.Equal(expected.VerticalScrollBarVisibility, actual.VerticalScrollBarVisibility);
        Assert.Equal(expected.TurnHeights.Length, actual.TurnHeights.Length);
        for (int index = 0; index < expected.TurnHeights.Length; index++)
        {
            Assert.Equal(expected.TurnHeights[index], actual.TurnHeights[index], 0.01);
            Assert.Equal(expected.TurnTops[index], actual.TurnTops[index], 0.01);
        }
    }

    private static void SetIsMouseOver(UIElement element, bool isMouseOver)
    {
        DependencyPropertyKey key = (DependencyPropertyKey)typeof(UIElement)
            .GetField("IsMouseOverPropertyKey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .GetValue(null)!;
        element.SetValue(key, isMouseOver);
    }

    private sealed record ScrollMetrics(
        double ExtentHeight,
        double ViewportHeight,
        double ScrollableHeight,
        double VerticalOffset,
        Visibility VerticalScrollBarVisibility,
        double[] TurnHeights,
        double[] TurnTops);

    private static void WaitWithDispatcher(Task task)
    {
        if (!task.IsCompleted)
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            var frame = new DispatcherFrame();
            task.ContinueWith(
                _ => dispatcher.BeginInvoke(
                    DispatcherPriority.Send,
                    new Action(() => frame.Continue = false)),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
        }

        task.GetAwaiter().GetResult();
    }

    private static void RunWithBindingTrace(Action action)
    {
        StaTestApplication.RunOnSta(() =>
        {
            PresentationTraceSources.Refresh();
            TraceSource dataBinding = PresentationTraceSources.DataBindingSource;
            SourceLevels previousLevel = dataBinding.Switch.Level;
            var listener = new BindingTraceListener();
            dataBinding.Listeners.Add(listener);
            dataBinding.Switch.Level = SourceLevels.Warning;
            try
            {
                action();
            }
            finally
            {
                dataBinding.Listeners.Remove(listener);
                dataBinding.Switch.Level = previousLevel;
            }

            Assert.True(
                listener.Messages.Count == 0,
                "WPF binding trace messages:\n" + string.Join("\n", listener.Messages));
        });
    }

    private static void Layout(FrameworkElement element, double width, double height)
    {
        element.Width = width;
        element.Height = height;
        element.ApplyTemplate();
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
    }

    private static T FindNamed<T>(FrameworkElement root, string name)
        where T : DependencyObject
    {
        object? found = root.FindName(name);
        if (found is T typed)
        {
            return typed;
        }

        T? visual = FindVisualChildren<T>(root).FirstOrDefault();
        return visual ?? throw new InvalidOperationException($"Named element '{name}' was not found.");
    }

    private static Button FindButton(FrameworkElement root, string automationName)
    {
        return FindVisualChildren<Button>(root)
            .FirstOrDefault(button => string.Equals(
                AutomationProperties.GetName(button),
                automationName,
                StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"Button '{automationName}' was not found.");
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root)
        where T : DependencyObject
    {
        if (root is T typed)
        {
            yield return typed;
        }

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            foreach (T nested in FindVisualChildren<T>(child))
            {
                yield return nested;
            }
        }
    }

    private static bool IsEffectivelyVisible(DependencyObject element, FrameworkElement root)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is UIElement { Visibility: not Visibility.Visible })
            {
                return false;
            }

            if (ReferenceEquals(current, root))
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private sealed class BindingTraceListener : TraceListener
    {
        private readonly StringBuilder _buffer = new();

        public List<string> Messages { get; } = [];

        public override void Write(string? message)
        {
            if (!string.IsNullOrEmpty(message))
            {
                _buffer.Append(message);
            }
        }

        public override void WriteLine(string? message)
        {
            Write(message);
            string line = _buffer.ToString();
            _buffer.Clear();
            if (!string.IsNullOrWhiteSpace(line))
            {
                Messages.Add(line);
            }
        }

        public override void Fail(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                Messages.Add(message);
            }
        }
    }
}
