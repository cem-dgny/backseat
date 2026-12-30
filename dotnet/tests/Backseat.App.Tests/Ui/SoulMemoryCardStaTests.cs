using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Backseat.App.Controls.Character;
using Backseat.App.Controls.Common;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Themes;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class SoulMemoryCardStaTests
{
    [Fact]
    public void Soul_editor_and_memory_browser_render_wide_and_compact_with_zero_overflow()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                string root = Path.Combine(Path.GetTempPath(), "backseat-soul-sta-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(root);
                try
                {
                    var soulStore = new SoulStore(Path.Combine(root, "SOUL.md"));
                    soulStore.EnsureSeeded();
                    var memory = new FakeMemoryService();
                    memory.FileContents["boss-notes.md"] = "# Boss Strategies\n\nKeep hints light and **spoiler-free**.\n\n- Watch the big slam animation\n- Save **sapphire flask** for phase 2\n";
                    memory.FileContents["journal/2026-12.md"] = "- 2026-12-01 Beat Act 1\n";
                    memory.SearchHits =
                    [
                        new MemorySearchHit
                        {
                            RelativePath = "boss-notes.md",
                            LineNumber = 2,
                            Snippet = "Keep hints light.",
                        },
                    ];
                    MemoryView memoryView = TestData.Poe2Memory() with
                    {
                        MemoryFiles =
                        [
                            Entry("MEMORY.md", "index", "MEMORY.md", 2),
                            Entry("boss-notes.md", "topic", "boss-notes", 2),
                            Entry("journal/2026-12.md", "journal", "2026-12", 1),
                        ],
                        MemoryFacts =
                        [
                            new MemoryFactLine { Date = "2026-12-19", Text = "Prefers spoiler-free hints." },
                            new MemoryFactLine { Date = "2026-12-18", Text = "New to PoE2." },
                        ],
                    };

                    var soul = new SoulMemoryViewModel(
                        memory,
                        () => "poe2",
                        soulStore,
                        onStartInterview: () => { },
                        canStartInterview: () => true);
                    soul.ApplyMemoryView(memoryView);

                    soul.OpenSoulCommand.Execute(null);
                    var soulPanel = new SoulEditorPanelControl { DataContext = soul };
                    try
                    {
                        RenderAndAssert(soulPanel, VisualFixture.WideWidth, VisualFixture.WideHeight);
                        RenderAndAssert(soulPanel, VisualFixture.CompactWidth, VisualFixture.CompactHeight);

                        // Default resting view shows split Global Personality and Game Coaching cards with zero raw filenames.
                        List<string> restingSoulTexts = CollectVisibleText(soulPanel);
                        Assert.Contains("Global personality", restingSoulTexts);
                        Assert.Contains("Applies to all games. You can edit here or ask Backseat in chat or voice.", restingSoulTexts);
                        Assert.Contains("Game coaching", restingSoulTexts);
                        Assert.Contains("Path of Exile 2", restingSoulTexts);
                        Assert.Contains("Coaching settings for Path of Exile 2", restingSoulTexts);
                        Assert.Contains("Saved", restingSoulTexts);
                        Assert.Contains("Tone", restingSoulTexts);
                        Assert.Contains("Reply length", restingSoulTexts);
                        Assert.Contains("Spoiler guard", restingSoulTexts);
                        Assert.Contains("Coaching focus", restingSoulTexts);
                        Assert.Contains("Custom instructions", restingSoulTexts);
                        Assert.DoesNotContain(restingSoulTexts, t => t.Contains("SOUL.md", StringComparison.OrdinalIgnoreCase));
                        Assert.DoesNotContain(restingSoulTexts, t => t.Contains("coaching.md", StringComparison.OrdinalIgnoreCase));
                        Assert.Equal(Visibility.Visible, FindNamed<StackPanel>(soulPanel, "VisualGlobalSoulEditorPanel").Visibility);
                        Assert.Equal(Visibility.Collapsed, FindNamed<StackPanel>(soulPanel, "RawGlobalSoulEditorPanel").Visibility);
                        Assert.Equal(Visibility.Visible, FindNamed<StackPanel>(soulPanel, "VisualGameCoachingEditorPanel").Visibility);
                        Assert.Equal(Visibility.Collapsed, FindNamed<StackPanel>(soulPanel, "RawGameCoachingEditorPanel").Visibility);
                        Assert.Equal(Visibility.Visible, FindNamed<StackPanel>(soulPanel, "CoachingFocusSection").Visibility);
                        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(
                            FindNamed<TextBlock>(soulPanel, "GlobalSoulErrorText")));
                        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(
                            FindNamed<TextBlock>(soulPanel, "GameCoachingErrorText")));

                        // Global personality chips update GlobalSoulDraftText without touching Game Coaching.
                        FindNamed<Button>(soulPanel, "GlobalToneDryTacticalChip").Command.Execute(
                            FindNamed<Button>(soulPanel, "GlobalToneDryTacticalChip").CommandParameter);
                        FindNamed<Button>(soulPanel, "GlobalReplyLengthBalancedChip").Command.Execute(
                            FindNamed<Button>(soulPanel, "GlobalReplyLengthBalancedChip").CommandParameter);
                        Assert.Contains("- Tone: Dry & tactical", soul.GlobalSoulDraftText, StringComparison.Ordinal);
                        Assert.Contains("- Reply length: Balanced", soul.GlobalSoulDraftText, StringComparison.Ordinal);
                        Assert.True(soul.IsGlobalSoulDirty);
                        Assert.False(soul.IsGameCoachingDirty);

                        // Game coaching controls update GameCoachingDraftText independently.
                        var customInstructions = FindNamed<TextBox>(soulPanel, "CoachingCustomInstructionsTextBox");
                        customInstructions.Text = "Remind me to cap resistances before maps.";
                        RenderAndAssert(soulPanel, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                        Assert.Contains("Remind me to cap resistances before maps.", soul.GameCoachingDraftText, StringComparison.Ordinal);
                        Assert.True(soul.IsGameCoachingDirty);
                        Assert.DoesNotContain("Remind me to cap resistances", soul.GlobalSoulDraftText, StringComparison.Ordinal);

                        // Toggle Global raw text editor exposes monospace editor and re-parses cleanly on toggle back.
                        Button toggleRawGlobal = FindNamed<Button>(soulPanel, "ToggleRawGlobalSoulButton");
                        Assert.Equal("Edit raw text", toggleRawGlobal.Content);
                        toggleRawGlobal.Command.Execute(null);
                        RenderAndAssert(soulPanel, VisualFixture.WideWidth, VisualFixture.WideHeight);
                        RenderAndAssert(soulPanel, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                        Assert.Equal("Back to visual editor", toggleRawGlobal.Content);
                        Assert.Equal(Visibility.Collapsed, FindNamed<StackPanel>(soulPanel, "VisualGlobalSoulEditorPanel").Visibility);
                        Assert.Equal(Visibility.Visible, FindNamed<StackPanel>(soulPanel, "RawGlobalSoulEditorPanel").Visibility);

                        var globalEditor = FindNamed<TextBox>(soulPanel, "GlobalSoulEditorTextBox");
                        Assert.Equal("Cascadia Mono, Consolas", globalEditor.FontFamily.Source);
                        Assert.True(globalEditor.AcceptsReturn);
                        Assert.Equal(TextWrapping.Wrap, globalEditor.TextWrapping);

                        Button saveGlobal = FindNamed<Button>(soulPanel, "SaveGlobalSoulButton");
                        Assert.Same(soul.SaveGlobalSoulCommand, saveGlobal.Command);
                        Assert.Equal("Save", saveGlobal.Content);

                        soul.GlobalSoulDraftText = "Custom soul \u2014 bad";
                        saveGlobal.Command.Execute(null);
                        RenderAndAssert(soulPanel, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                        var globalError = FindNamed<TextBlock>(soulPanel, "GlobalSoulErrorText");
                        Assert.Equal(Visibility.Visible, globalError.Visibility);
                        Assert.Contains("em dashes", globalError.Text, StringComparison.OrdinalIgnoreCase);

                        // Toggle back to visual editor re-parses cleanly.
                        soul.GlobalSoulDraftText = "# Backseat Soul\n\n"
                            + "## Voice & Pacing\n"
                            + "- Tone: Calm & direct\n"
                            + "- Reply length: Detailed\n";
                        toggleRawGlobal.Command.Execute(null);
                        RenderAndAssert(soulPanel, VisualFixture.WideWidth, VisualFixture.WideHeight);
                        Assert.Equal(Visibility.Visible, FindNamed<StackPanel>(soulPanel, "VisualGlobalSoulEditorPanel").Visibility);
                        Assert.Equal(SoulReplyLength.Detailed, soul.SelectedGlobalSoulReplyLength);

                        // Toggle Game Coaching raw text editor independently.
                        Button toggleRawCoaching = FindNamed<Button>(soulPanel, "ToggleRawGameCoachingButton");
                        Assert.Equal("Edit raw text", toggleRawCoaching.Content);
                        toggleRawCoaching.Command.Execute(null);
                        RenderAndAssert(soulPanel, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                        Assert.Equal(Visibility.Visible, FindNamed<StackPanel>(soulPanel, "RawGameCoachingEditorPanel").Visibility);
                        Assert.Equal(Visibility.Collapsed, FindNamed<StackPanel>(soulPanel, "VisualGameCoachingEditorPanel").Visibility);
                        var coachingEditor = FindNamed<TextBox>(soulPanel, "GameCoachingEditorTextBox");
                        Assert.Equal("Cascadia Mono, Consolas", coachingEditor.FontFamily.Source);
                        soul.GameCoachingDraftText = "# Coaching Settings\n\n## Spoilers & Coaching Style\n- Spoiler guard: No spoilers\n";
                        toggleRawCoaching.Command.Execute(null);
                        RenderAndAssert(soulPanel, VisualFixture.WideWidth, VisualFixture.WideHeight);
                        Assert.Equal(SoulSpoilerGuard.NoSpoilers, soul.SelectedCoachingSpoilerGuard);

                        Button resetGlobal = FindNamed<Button>(soulPanel, "ResetGlobalSoulButton");
                        resetGlobal.Command.Execute(null);
                        RenderAndAssert(soulPanel, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                        Assert.Equal(Visibility.Collapsed, resetGlobal.Visibility);
                        Assert.Contains("Reset Soul to defaults?", CollectVisibleText(soulPanel));
                        Assert.DoesNotContain(CollectVisibleText(soulPanel), t => t.Contains("SOUL.md", StringComparison.OrdinalIgnoreCase));
                        FindNamed<Button>(soulPanel, "CancelResetGlobalSoulButton").Command.Execute(null);
                        Assert.Equal(Visibility.Visible, resetGlobal.Visibility);

                        Button resetCoaching = FindNamed<Button>(soulPanel, "ResetGameCoachingButton");
                        resetCoaching.Command.Execute(null);
                        RenderAndAssert(soulPanel, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                        Assert.Equal(Visibility.Collapsed, resetCoaching.Visibility);
                        Assert.Contains("Reset coaching for this game?", CollectVisibleText(soulPanel));
                        Assert.DoesNotContain(CollectVisibleText(soulPanel), t => t.Contains("coaching.md", StringComparison.OrdinalIgnoreCase));
                        FindNamed<Button>(soulPanel, "CancelResetGameCoachingButton").Command.Execute(null);
                        Assert.Equal(Visibility.Visible, resetCoaching.Visibility);
                    }
                    finally
                    {
                        soulPanel.DataContext = null;
                    }

                    soul.OpenMemoryCommand.Execute(null);
                    var browser = new MemoryBrowserPanelControl { DataContext = soul };
                    try
                    {
                        RenderAndAssert(browser, VisualFixture.WideWidth, VisualFixture.WideHeight);
                        Assert.False(browser.IsCompactLayout);
                        Assert.Equal(Visibility.Visible, FindNamed<ListBox>(browser, "FileList").Visibility);
                        Assert.Equal(Visibility.Collapsed, FindNamed<ComboBox>(browser, "CompactPicker").Visibility);

                        Button personalize = FindNamed<Button>(browser, "PersonalizeMemoryButton");
                        Assert.Equal("Personalize coach", personalize.Content);
                        Assert.Same(soul.StartInterviewCommand, personalize.Command);
                        List<string> memoryTexts = CollectVisibleText(browser);
                        Assert.Contains("Saved Notes", memoryTexts);
                        Assert.Contains("3 saved notes", memoryTexts);
                        Assert.Contains("Key Facts", memoryTexts);
                        Assert.Contains("Boss Notes", memoryTexts);
                        Assert.Contains("Session Log (Dec 2026)", memoryTexts);
                        Assert.Contains("Key facts", memoryTexts);
                        Assert.Contains("Prefers spoiler-free hints.", memoryTexts);
                        Assert.DoesNotContain(memoryTexts, t => t.Contains(".md", StringComparison.OrdinalIgnoreCase));
                        Assert.DoesNotContain(memoryTexts, t => t.Contains("6144 B", StringComparison.Ordinal));

                        RenderAndAssert(browser, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                        Assert.True(browser.IsCompactLayout);
                        Assert.Equal(Visibility.Collapsed, FindNamed<ListBox>(browser, "FileList").Visibility);
                        Assert.Equal(Visibility.Visible, FindNamed<ComboBox>(browser, "CompactPicker").Visibility);

                        soul.NewFactText = "Uses Spark";
                        soul.AddFactCommand.Execute(null);
                        RenderAndAssert(browser, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                        Assert.Contains("Uses Spark", CollectVisibleText(browser));

                        soul.SelectedFile = soul.Files.Single(file => file.RelativePath == "boss-notes.md");
                        RenderAndAssert(browser, VisualFixture.WideWidth, VisualFixture.WideHeight);
                        RenderAndAssert(browser, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                        Assert.Equal(Visibility.Visible, FindNamed<Border>(browser, "TopicReadSurface").Visibility);
                        Assert.Equal(Visibility.Collapsed, FindNamed<TextBox>(browser, "TopicEditor").Visibility);
                        Assert.Equal(Visibility.Collapsed, FindNamed<TextBox>(browser, "TopicRawEditor").Visibility);

                        List<string> readTexts = CollectVisibleText(browser);
                        Assert.Contains("Boss Strategies", readTexts);
                        Assert.DoesNotContain(readTexts, t => t.StartsWith("# ", StringComparison.Ordinal));
                        Assert.DoesNotContain(readTexts, t => t.Contains("**", StringComparison.Ordinal));

                        Button editBtn = FindNamed<Button>(browser, "EditTopicButton");
                        editBtn.Command.Execute(null);
                        RenderAndAssert(browser, VisualFixture.WideWidth, VisualFixture.WideHeight);
                        RenderAndAssert(browser, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                        var topicEditor = FindNamed<TextBox>(browser, "TopicEditor");
                        Assert.Equal(Visibility.Visible, topicEditor.Visibility);
                        Assert.Equal("Segoe UI Variable Text, Segoe UI", topicEditor.FontFamily.Source);
                        Assert.True(topicEditor.AcceptsReturn);

                        Button toggleRaw = FindNamed<Button>(browser, "ToggleRawTopicButton");
                        toggleRaw.Command.Execute(null);
                        RenderAndAssert(browser, VisualFixture.WideWidth, VisualFixture.WideHeight);
                        var topicRawEditor = FindNamed<TextBox>(browser, "TopicRawEditor");
                        Assert.Equal(Visibility.Visible, topicRawEditor.Visibility);
                        Assert.Equal("Cascadia Mono, Consolas", topicRawEditor.FontFamily.Source);
                        Assert.True(topicRawEditor.AcceptsReturn);

                        soul.SearchQuery = "light";
                        RenderAndAssert(browser, VisualFixture.WideWidth, VisualFixture.WideHeight);
                        Assert.Single(soul.SearchResults);
                        Assert.Contains("Keep hints light.", CollectVisibleText(browser));
                        Assert.DoesNotContain(CollectVisibleText(browser), t => t.Contains("boss-notes.md", StringComparison.OrdinalIgnoreCase));
                        soul.SearchResults[0].OpenCommand.Execute(null);
                        Assert.Equal("boss-notes.md", soul.SelectedFile!.RelativePath);
                    }
                    finally
                    {
                        browser.DataContext = null;
                    }
                }
                finally
                {
                    if (Directory.Exists(root))
                    {
                        Directory.Delete(root, recursive: true);
                    }
                }
            });
        });
    }

    [Fact]
    public void Living_memory_brief_card_and_cleanup_undo_banner_render_both_dark_themes_wide_and_narrow_on_secondary_monitor()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                string root = Path.Combine(Path.GetTempPath(), "backseat-back27-qa-data-" + Guid.NewGuid().ToString("N"));
                string? captureOverride = Environment.GetEnvironmentVariable("BACKSEAT_QA_CAPTURE_DIR");
                bool ownsCaptureDir = string.IsNullOrWhiteSpace(captureOverride);
                string captureDir = ownsCaptureDir
                    ? Path.Combine(Path.GetTempPath(), "backseat-back27-qa-" + Guid.NewGuid().ToString("N"))
                    : captureOverride!;
                Directory.CreateDirectory(root);
                Directory.CreateDirectory(captureDir);
                try
                {
                    string profiles = Path.Combine(root, "profiles");
                    Directory.CreateDirectory(profiles);
                    var cfg = new AppConfig
                    {
                        ActiveProfileKey = "poe2",
                        Profiles = new Dictionary<string, GameProfile>(StringComparer.Ordinal)
                        {
                            ["poe2"] = new("poe2", "Path of Exile 2")
                            {
                                CharacterFile = Path.Combine(profiles, "poe2_character.json"),
                                GearFile = Path.Combine(profiles, "poe2_gear.md"),
                                HandoffFile = Path.Combine(profiles, "poe2_handoff.md"),
                                MemorySchema = "poe2",
                            },
                        },
                    };
                    using var memory = new MemoryService(cfg, acquireLock: false, profilesDirectory: profiles);
                    memory.AddMemoryFact("poe2", "Level 18 Witch", "2026-12-15");
                    memory.AddMemoryFact("poe2", "Level 46 Witch in Act 3", "2026-12-20");
                    memory.AddMemoryFact("poe2", "[PIN] **Chaos DoT** with __Essence Drain__", "2026-12-20");
                    memory.AddMemoryFact("poe2", "Goal: cap fire and cold resistance before maps", "2026-12-20");
                    memory.AddMemoryFact("poe2", "Prefers short spoiler-free hints", "2026-12-19");
                    string memoryPath = Path.Combine(profiles, "memory", "poe2", "MEMORY.md");
                    File.AppendAllText(memoryPath, "- 2026-12-20 Prefers short spoiler-free hints.\n");

                    var wpfDispatcher = new WpfUiDispatcher(Dispatcher.CurrentDispatcher);
                    using var soul = new SoulMemoryViewModel(memory, () => "poe2", dispatcher: wpfDispatcher);
                    soul.ApplyMemoryView(memory.View("poe2"));
                    soul.OpenMemoryCommand.Execute(null);

                    var hostPanel = new ScrollViewer
                    {
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                        Background = (Brush)Application.Current.FindResource("BgCanvasBrush"),
                        Content = new Border
                        {
                            Padding = new Thickness(24),
                            Child = new MemoryBrowserPanelControl { DataContext = soul },
                        },
                    };
                    var window = new Window
                    {
                        Title = "BACK-27 Soul & Memory QA",
                        Background = (Brush)Application.Current.FindResource("BgCanvasBrush"),
                        Content = hostPanel,
                    };
                    TestWindowPlacement.PositionOnSecondaryMonitor(window);
                    try
                    {
                        (string ThemeKey, string FileTag)[] themes =
                        [
                            (ThemeCatalog.DefaultTheme, "carbon-cobalt"),
                            (ThemeCatalog.ObsidianAzure, "obsidian-azure"),
                        ];
                        (int Width, int Height, string SizeTag)[] sizes =
                        [
                            (1280, 820, "wide"),
                            (760, 800, "narrow"),
                        ];

                        window.Show();
                        Task cleanupTask = soul.CleanupMemoryAsync();
                        var frame = new DispatcherFrame();
                        _ = cleanupTask.ContinueWith(
                            _ => wpfDispatcher.BeginInvoke(() => frame.Continue = false),
                            CancellationToken.None,
                            TaskContinuationOptions.ExecuteSynchronously,
                            TaskScheduler.Default);
                        Dispatcher.PushFrame(frame);
                        cleanupTask.GetAwaiter().GetResult();
                        wpfDispatcher.InvokeAsync(() => { }).GetAwaiter().GetResult();
                        Assert.True(soul.ShowCleanupUndoBanner);

                        foreach ((string themeKey, string fileTag) in themes)
                        {
                            ThemePaletteService.ApplyTheme(themeKey);
                            window.Background = (Brush)Application.Current.FindResource("BgCanvasBrush");
                            hostPanel.Background = (Brush)Application.Current.FindResource("BgCanvasBrush");
                            foreach ((int width, int height, string sizeTag) in sizes)
                            {
                                window.Width = width;
                                window.Height = height;
                                window.UpdateLayout();
                                hostPanel.UpdateLayout();

                                var inner = (MemoryBrowserPanelControl)((Border)hostPanel.Content).Child;
                                List<string> texts = CollectVisibleText(inner);
                                Assert.Contains("Playthrough Brief", texts);
                                Assert.Contains("Clean up", texts);
                                Assert.Contains("Undo", texts);
                                Assert.DoesNotContain(texts, t => t.Contains("brief.md", StringComparison.OrdinalIgnoreCase));
                                Assert.DoesNotContain(texts, t => t.Contains("MEMORY.md", StringComparison.OrdinalIgnoreCase));
                                Assert.DoesNotContain(texts, t => t.Contains("SOUL.md", StringComparison.OrdinalIgnoreCase));
                                Assert.DoesNotContain(texts, t => t.Contains("\u2014", StringComparison.Ordinal));
                                Assert.DoesNotContain(texts, t => t.StartsWith("## ", StringComparison.Ordinal));

                                var briefCard = FindNamed<Border>(inner, "PlaythroughBriefCard");
                                List<string> briefTexts = CollectVisibleText(briefCard);
                                Assert.Contains(briefTexts, t => t.Contains("Chaos DoT with Essence Drain", StringComparison.Ordinal));
                                Assert.DoesNotContain(briefTexts, t => t.Contains("[PIN]", StringComparison.OrdinalIgnoreCase));
                                Assert.DoesNotContain(briefTexts, t => t.Contains("**", StringComparison.Ordinal));
                                Assert.DoesNotContain(briefTexts, t => t.Contains("__", StringComparison.Ordinal));
                                Assert.NotEqual(Visibility.Visible, hostPanel.ComputedHorizontalScrollBarVisibility);

                                string pngPath = Path.Combine(captureDir, $"soul-memory-{fileTag}-{sizeTag}.png");
                                SaveWindowPng(hostPanel, width, height, pngPath);
                                Assert.True(new FileInfo(pngPath).Length > 1000);
                            }
                        }
                    }
                    finally
                    {
                        window.Close();
                        ThemePaletteService.ApplyTheme(ThemeCatalog.DefaultTheme);
                    }
                }
                finally
                {
                    if (ownsCaptureDir && Directory.Exists(captureDir))
                    {
                        Directory.Delete(captureDir, recursive: true);
                    }

                    if (Directory.Exists(root))
                    {
                        Directory.Delete(root, recursive: true);
                    }
                }
            });
        });
    }

    [Fact]
    public void Memory_search_filters_and_custom_dates_render_both_dark_themes_wide_and_narrow_on_secondary_monitor()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                string root = Path.Combine(Path.GetTempPath(), "backseat-back28-qa-data-" + Guid.NewGuid().ToString("N"));
                string? captureOverride = Environment.GetEnvironmentVariable("BACKSEAT_QA_CAPTURE_DIR");
                bool ownsCaptureDir = string.IsNullOrWhiteSpace(captureOverride);
                string captureDir = ownsCaptureDir
                    ? Path.Combine(Path.GetTempPath(), "backseat-back28-qa-" + Guid.NewGuid().ToString("N"))
                    : captureOverride!;
                Directory.CreateDirectory(root);
                Directory.CreateDirectory(captureDir);
                try
                {
                    string profiles = Path.Combine(root, "profiles");
                    Directory.CreateDirectory(profiles);
                    var cfg = new AppConfig
                    {
                        ActiveProfileKey = "poe2",
                        Profiles = new Dictionary<string, GameProfile>(StringComparer.Ordinal)
                        {
                            ["poe2"] = new("poe2", "Path of Exile 2")
                            {
                                CharacterFile = Path.Combine(profiles, "poe2_character.json"),
                                GearFile = Path.Combine(profiles, "poe2_gear.md"),
                                HandoffFile = Path.Combine(profiles, "poe2_handoff.md"),
                                MemorySchema = "poe2",
                            },
                        },
                    };
                    var fixedNow = new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);
                    using var memory = new MemoryService(cfg, acquireLock: false, profilesDirectory: profiles, utcNow: () => fixedNow);
                    memory.AddMemoryFact("poe2", "Boss slam hits hard, save sapphire flask", "2026-12-27");
                    memory.AppendJournalEntry("poe2", "Cleared Act 3 boss using sapphire flask timing", "2026-12-28");
                    memory.AppendJournalEntry("poe2", "Practiced Act 1 boss dodge before maps", "2026-11-10");
                    memory.WriteMemoryTopic("poe2", "boss-notes", "# Boss Notes\n\nKeep sapphire flask ready for the phase 2 boss slam.\n");

                    var wpfDispatcher = new WpfUiDispatcher(Dispatcher.CurrentDispatcher);
                    using var soul = new SoulMemoryViewModel(
                        memory,
                        () => "poe2",
                        utcNow: () => fixedNow,
                        dispatcher: wpfDispatcher);
                    soul.ApplyMemoryView(memory.View("poe2"));
                    soul.OpenMemoryCommand.Execute(null);

                    var browser = new MemoryBrowserPanelControl { DataContext = soul };
                    var hostPanel = new ScrollViewer
                    {
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                        Background = (Brush)Application.Current.FindResource("BgCanvasBrush"),
                        Content = new Border
                        {
                            Padding = new Thickness(24),
                            Child = browser,
                        },
                    };
                    var window = new Window
                    {
                        Title = "BACK-28 FTS5 Search UI QA",
                        Background = (Brush)Application.Current.FindResource("BgCanvasBrush"),
                        Content = hostPanel,
                    };
                    TestWindowPlacement.PositionOnSecondaryMonitor(window);
                    try
                    {
                        (string ThemeKey, string FileTag)[] themes =
                        [
                            (ThemeCatalog.DefaultTheme, "carbon-cobalt"),
                            (ThemeCatalog.ObsidianAzure, "obsidian-azure"),
                        ];
                        (int Width, int Height, string SizeTag)[] sizes =
                        [
                            (1280, 820, "wide"),
                            (760, 800, "narrow"),
                        ];

                        window.Show();

                        foreach ((string themeKey, string fileTag) in themes)
                        {
                            ThemePaletteService.ApplyTheme(themeKey);
                            window.Background = (Brush)Application.Current.FindResource("BgCanvasBrush");
                            hostPanel.Background = (Brush)Application.Current.FindResource("BgCanvasBrush");

                            // State 1: Active search with 7d preset showing ranked results, source pills, and dates.
                            soul.SearchDatePreset = MemorySearchDatePreset.Last7Days;
                            soul.SearchScopeOption = MemorySearchScopeOption.All;
                            soul.SearchQuery = "boss";
                            Assert.True(soul.HasSearchResults);
                            Assert.True(soul.SearchResults.Count >= 2);
                            Assert.All(soul.SearchResults, r =>
                            {
                                Assert.DoesNotContain(".md", r.SourceLabel, StringComparison.OrdinalIgnoreCase);
                                Assert.DoesNotContain("\u2014", r.Snippet, StringComparison.Ordinal);
                            });

                            foreach ((int width, int height, string sizeTag) in sizes)
                            {
                                window.Width = width;
                                window.Height = height;
                                window.UpdateLayout();
                                hostPanel.UpdateLayout();

                                List<string> texts = CollectVisibleText(browser);
                                Assert.Contains("All time", texts);
                                Assert.Contains("7d", texts);
                                Assert.Contains("30d", texts);
                                Assert.Contains("Custom", texts);
                                Assert.Contains("Journals", texts);
                                Assert.Contains("Saved notes", texts);
                                Assert.Contains("Topics", texts);
                                Assert.Contains("Journal", texts);
                                Assert.DoesNotContain(texts, t => t.Contains("MEMORY.md", StringComparison.OrdinalIgnoreCase));
                                Assert.DoesNotContain(texts, t => t.Contains("SOUL.md", StringComparison.OrdinalIgnoreCase));
                                Assert.DoesNotContain(texts, t => t.Contains("\u2014", StringComparison.Ordinal));
                                Assert.NotEqual(Visibility.Visible, hostPanel.ComputedHorizontalScrollBarVisibility);

                                string pngPath = Path.Combine(captureDir, $"memory-search-7d-{fileTag}-{sizeTag}.png");
                                SaveWindowPng(hostPanel, width, height, pngPath);
                                Assert.True(new FileInfo(pngPath).Length > 1000);
                            }

                            // State 2: Custom date range inputs expanded.
                            soul.SearchDatePreset = MemorySearchDatePreset.Custom;
                            soul.CustomFromDateText = "2026-12-01";
                            soul.CustomToDateText = "2026-12-29";
                            Assert.True(soul.IsCustomDateRangeVisible);
                            Assert.False(soul.HasSearchValidationMessage);
                            Assert.True(soul.HasSearchResults);

                            foreach ((int width, int height, string sizeTag) in sizes)
                            {
                                window.Width = width;
                                window.Height = height;
                                window.UpdateLayout();
                                hostPanel.UpdateLayout();

                                Assert.Equal(Visibility.Visible, FindNamed<StackPanel>(browser, "CustomDateRangePanel").Visibility);
                                Assert.NotEqual(Visibility.Visible, hostPanel.ComputedHorizontalScrollBarVisibility);

                                string pngPath = Path.Combine(captureDir, $"memory-search-custom-{fileTag}-{sizeTag}.png");
                                SaveWindowPng(hostPanel, width, height, pngPath);
                                Assert.True(new FileInfo(pngPath).Length > 1000);
                            }
                        }
                    }
                    finally
                    {
                        window.Close();
                        ThemePaletteService.ApplyTheme(ThemeCatalog.DefaultTheme);
                    }
                }
                finally
                {
                    if (ownsCaptureDir && Directory.Exists(captureDir))
                    {
                        Directory.Delete(captureDir, recursive: true);
                    }

                    if (Directory.Exists(root))
                    {
                        Directory.Delete(root, recursive: true);
                    }
                }
            });
        });
    }

    private static void SaveWindowPng(FrameworkElement element, int width, int height, string path)
    {
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using FileStream fs = File.Create(path);
        encoder.Save(fs);
    }

    private static MemoryFileEntry Entry(string relativePath, string kind, string displayName, int lines)
    {
        return new MemoryFileEntry
        {
            RelativePath = relativePath,
            Kind = kind,
            DisplayName = displayName,
            LineCount = lines,
            SizeBytes = 64,
            UpdatedAt = "2026-12-19T09:00:00Z",
        };
    }

    private static void RenderAndAssert(FrameworkElement view, int width, int height)
    {
        byte[] png = VisualFixture.RenderPng(view, width, height);
        Assert.True(png.Length > 8);
        view.UpdateLayout();
        Assert.InRange(view.ActualWidth, width - 0.5, width + 0.5);
        Assert.InRange(view.ActualHeight, height - 0.5, height + 0.5);

        foreach (ScrollViewer scrollViewer in FindVisualChildren<ScrollViewer>(view))
        {
            Assert.NotEqual(Visibility.Visible, scrollViewer.ComputedHorizontalScrollBarVisibility);
        }

        foreach (FrameworkElement element in FindVisualChildren<FrameworkElement>(view))
        {
            if (element is ScrollViewer || !IsEffectivelyVisible(element))
            {
                continue;
            }

            Assert.True(
                element.ActualWidth <= width + 1,
                $"{element.GetType().Name}#{element.Name} exceeded width {width}: {element.ActualWidth}");

            Rect bounds;
            try
            {
                bounds = element.TransformToAncestor(view).TransformBounds(
                    new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            Assert.True(
                bounds.Right <= width + 1.0,
                $"{element.GetType().Name}#{element.Name} overflowed at width {width}: right {bounds.Right}.");
            Assert.True(
                bounds.Left >= -1.0,
                $"{element.GetType().Name}#{element.Name} underflowed at width {width}: left {bounds.Left}.");
        }
    }

    private static bool IsEffectivelyVisible(DependencyObject element)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is UIElement { Visibility: not Visibility.Visible })
            {
                return false;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return true;
    }

    private static List<string> CollectVisibleText(DependencyObject root)
    {
        var texts = new List<string>();
        foreach (FrameworkElement element in FindVisualChildren<FrameworkElement>(root))
        {
            if (!IsEffectivelyVisible(element))
            {
                continue;
            }

            if (element is TextBlock textBlock && !string.IsNullOrEmpty(textBlock.Text))
            {
                texts.Add(textBlock.Text);
            }
            else if (element is TextBox textBox && !string.IsNullOrEmpty(textBox.Text))
            {
                texts.Add(textBox.Text);
            }
        }

        return texts;
    }

    private static T FindNamed<T>(FrameworkElement root, string name)
        where T : DependencyObject
    {
        return Assert.IsType<T>(root.FindName(name));
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root)
        where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T typed)
            {
                yield return typed;
            }

            foreach (T nested in FindVisualChildren<T>(child))
            {
                yield return nested;
            }
        }
    }
}
