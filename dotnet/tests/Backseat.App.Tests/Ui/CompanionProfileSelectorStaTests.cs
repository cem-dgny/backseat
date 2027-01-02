using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Backseat.App.Controls.Guides;
using Backseat.App.Controls.Live;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Tests.Services;
using Backseat.App.Themes;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Guides;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class CompanionProfileSelectorStaTests
{
    private const string GuideMarkdown = """
## Act 2
- **Author:** animeprincess
- **Spell**: Spark
- **Gear**: Rare wand

## Act 5
- **Spell**: Firestorm
- **Gear**: Same gear as Act 4
""";

    private const string LongGuideName =
        "Stormweaver Endgame Crit Transition With Cold Conversion, Energy Shield Stacking, and Mana Sustain Notes";

    [Fact]
    public void Profile_selector_renders_collapsed_expanded_long_chooser_and_narrow_dual_theme()
    {
        RunWithBindingTrace(() =>
        {
            string? captureDir = Environment.GetEnvironmentVariable("BACKSEAT_QA_BACK70_V2_DIR");
            string previousTheme = ThemePaletteService.CurrentThemeKey;
            try
            {
                foreach (string theme in new[] { ThemeCatalog.CarbonCobalt, ThemeCatalog.ObsidianAzure })
                {
                    ThemePaletteService.ApplyTheme(theme, Application.Current!.Resources);
                    using var harness = new SelectorWindowHarness();
                    var window = new MainWindow(harness.Shell);
                    try
                    {
                        TestWindowPlacement.PositionOnSecondaryMonitor(window);
                        window.Show();
                        window.UpdateLayout();
                        CompanionProfileSelectorViewModel selector = harness.Shell.ProfileSelector;

                        Assert.Null(window.FindName("NavCharacter"));
                        Assert.False(selector.IsExpanded);
                        Border sidebar = FindNamed<Border>(window, "SidebarBorder");
                        string[] sidebarTexts = VisibleTexts(sidebar);
                        Assert.Contains("Path of Exile 2", sidebarTexts);
                        Assert.Contains("Sorceress \u00b7 Lv 32", sidebarTexts);
                        Assert.Contains("Live", sidebarTexts);
                        Assert.Contains("Settings", sidebarTexts);
                        Assert.DoesNotContain("My Build", sidebarTexts);
                        Assert.DoesNotContain("Game connected", sidebarTexts);
                        Assert.DoesNotContain("Build Guide", VisibleTexts(window));
                        byte[] collapsed = VisualFixture.RenderPng(window, 1280, 800);
                        Assert.True(collapsed.Length > 8);
                        WritePng(captureDir, $"back70-v2-{theme}-normal-collapsed.png", collapsed);

                        selector.ToggleExpandedCommand.Execute(null);
                        window.UpdateLayout();
                        Assert.True(selector.IsDetailsVisible);
                        string[] expandedTexts = VisibleTexts(sidebar);
                        Assert.Contains("Game connected", expandedTexts);
                        Assert.Contains("Build guide", expandedTexts);
                        Assert.Contains("Spark Comet Stormweaver", expandedTexts);
                        Assert.Contains("by animeprincess", expandedTexts);
                        Assert.Contains("Switch profile", expandedTexts);
                        Assert.DoesNotContain(
                            expandedTexts,
                            text => text.Contains(".md", StringComparison.OrdinalIgnoreCase)
                                || text.Contains("http", StringComparison.OrdinalIgnoreCase));
                        Assert.DoesNotContain('\u2014', string.Join("\n", expandedTexts));
                        Assert.True(window.ActualWidth <= 1281.0);
                        Assert.True(sidebar.ActualWidth <= 225.0);
                        byte[] expanded = VisualFixture.RenderPng(window, 1280, 800);
                        WritePng(captureDir, $"back70-v2-{theme}-normal-expanded.png", expanded);

                        selector.Guide.OpenReplaceCommand.Execute(null);
                        window.UpdateLayout();
                        Assert.True(selector.Guide.IsChooserOpen);
                        string[] chooserTexts = VisibleTexts(sidebar);
                        Assert.Contains("Replace with a saved guide", chooserTexts);
                        Assert.Contains(LongGuideName, chooserTexts);
                        Assert.Contains("Import or paste a guide...", chooserTexts);
                        var details = FindNamed<Border>(window, "DetailsPanel");
                        TextBlock longTitle = FindVisualChildren<TextBlock>(details)
                            .Single(block => string.Equals(block.Text, LongGuideName, StringComparison.Ordinal));
                        Rect titleBounds = longTitle.TransformToAncestor(details)
                            .TransformBounds(new Rect(0, 0, longTitle.ActualWidth, longTitle.ActualHeight));
                        Assert.True(longTitle.ActualHeight > 18.0, "Long guide title should wrap.");
                        Assert.True(titleBounds.Right <= details.ActualWidth + 1.0);
                        byte[] chooser = VisualFixture.RenderPng(window, 1280, 800);
                        WritePng(captureDir, $"back70-v2-{theme}-normal-guide-chooser.png", chooser);

                        selector.Guide.CloseChooserCommand.Execute(null);
                        selector.Guide.ImportCommand.Execute(null);
                        window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                        window.UpdateLayout();
                        var control = FindVisualChildren<CompanionProfileSelectorControl>(window).Single();
                        var popup = Assert.IsType<Popup>(control.FindName("GuideImportPopup"));
                        Assert.True(popup.IsOpen);
                        Assert.True(harness.GuidesVm.IsReplacePanel);
                        GuideImportPanel panel = FindVisualChildren<GuideImportPanel>(popup.Child).Single();
                        Assert.Same(harness.GuidesVm, panel.DataContext);
                        TextBox input = FindVisualChildren<TextBox>(panel).First();
                        input.Focus();
                        PresentationSource popupSource = PresentationSource.FromVisual(input)
                            ?? throw new InvalidOperationException("Popup child is not connected to a presentation source.");
                        var escape = new KeyEventArgs(
                            Keyboard.PrimaryDevice,
                            popupSource,
                            Environment.TickCount,
                            Key.Escape)
                        {
                            RoutedEvent = Keyboard.PreviewKeyDownEvent,
                        };
                        input.RaiseEvent(escape);
                        window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                        window.UpdateLayout();
                        Assert.True(escape.Handled);
                        Assert.False(popup.IsOpen);
                        Assert.False(harness.GuidesVm.IsGuidePanelOpen);
                    }
                    finally
                    {
                        window.Close();
                    }

                    foreach ((int width, string sizeName) in new[] { (760, "narrow-760"), (560, "compact-560") })
                    {
                        harness.Shell.Live.IsCompanionOpen = false;
                        var narrowWindow = new MainWindow(harness.Shell);
                        try
                        {
                            TestWindowPlacement.PositionOnSecondaryMonitor(narrowWindow);
                            narrowWindow.Width = width;
                            narrowWindow.Height = 800;
                            narrowWindow.Show();
                            narrowWindow.UpdateLayout();
                            Assert.False(harness.Shell.ProfileSelector.IsDetailsVisible);
                            Assert.True(narrowWindow.ActualWidth <= width + 1.0);
                            byte[] narrow = VisualFixture.RenderPng(narrowWindow, width, 800);
                            Assert.True(narrow.Length > 8);
                            WritePng(captureDir, $"back70-v2-{theme}-{sizeName}.png", narrow);
                        }
                        finally
                        {
                            narrowWindow.Close();
                        }
                    }
                }
            }
            finally
            {
                ThemePaletteService.ApplyTheme(previousTheme, Application.Current!.Resources);
            }
        });
    }

    [Fact]
    public void Completed_answer_cites_consulted_act_not_live_context_stage_and_reveals_selector()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new SelectorWindowHarness();
            LiveViewModel live = harness.Shell.Live;
            TurnItemViewModel turn = Assert.Single(live.Turns);
            Assert.True(turn.ShowAnswerSource);
            Assert.Equal("Spark Comet Stormweaver", turn.AnswerSourceLabel);
            Assert.Equal("Act 5", turn.AnswerSourceStage);
            Assert.Equal("Show source: Spark Comet Stormweaver \u00b7 Act 5", turn.AnswerSourceAutomationName);
            Assert.DoesNotContain(".md", turn.AnswerSourceAutomationName, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("http", turn.AnswerSourceAutomationName, StringComparison.OrdinalIgnoreCase);

            var window = new MainWindow(harness.Shell);
            try
            {
                TestWindowPlacement.PositionOnSecondaryMonitor(window);
                window.Show();
                window.UpdateLayout();
                Button source = FindVisualChildren<TurnBubbleControl>(window)
                    .SelectMany(FindVisualChildren<Button>)
                    .Single(button => button.Name == "AnswerSourceLink");
                Assert.True(IsEffectivelyVisible(source));
                Assert.Same(turn.OpenAnswerSourceCommand, source.Command);
                string sourceText = string.Join(" ", FindVisualChildren<TextBlock>(source).Select(block => block.Text));
                Assert.Contains("Spark Comet Stormweaver", sourceText);
                Assert.Contains("Act 5", sourceText);
                Assert.DoesNotContain("Act 2", sourceText, StringComparison.Ordinal);
                Assert.DoesNotContain(".md", sourceText, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("http", sourceText, StringComparison.OrdinalIgnoreCase);

                Assert.False(harness.Shell.ProfileSelector.IsExpanded);
                source.Command!.Execute(null);
                window.UpdateLayout();
                Assert.True(harness.Shell.ProfileSelector.IsExpanded);
                string[] sidebar = VisibleTexts(FindNamed<Border>(window, "SidebarBorder"));
                Assert.Contains("Build guide", sidebar);
                Assert.Contains("Spark Comet Stormweaver", sidebar);
                Assert.Contains("Act 5", VisibleTexts(window));
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static void WritePng(string? directory, string fileName, byte[] bytes)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, fileName), bytes);
    }

    private static T FindNamed<T>(FrameworkElement root, string name)
        where T : DependencyObject
    {
        return FindVisualChildren<T>(root).FirstOrDefault(element =>
            element is FrameworkElement named && string.Equals(named.Name, name, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"Named element '{name}' was not found.");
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

            foreach (T descendant in FindVisualChildren<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private static string[] VisibleTexts(DependencyObject root) =>
        FindVisualChildren<TextBlock>(root)
            .Where(block => IsEffectivelyVisible(block))
            .Select(block => block.Text)
            .ToArray();

    private static bool IsEffectivelyVisible(DependencyObject element)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is UIElement { Visibility: not Visibility.Visible })
            {
                return false;
            }

            if (current is FrameworkElement { ActualWidth: <= 0 } or FrameworkElement { ActualHeight: <= 0 })
            {
                return false;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return true;
    }

    private sealed class SelectorWindowHarness : IDisposable
    {
        private readonly ImmediateUiDispatcher _dispatcher = new();

        public SelectorWindowHarness()
        {
            var toasts = new ToastService(_dispatcher, timerFactory: (_, _) => new NoopTimer());
            var config = new AppTestConfigService();
            var orchestrator = new AppTestOrchestrator();
            var profiles = new FakeProfileDocumentService();
            var guides = new SelectorTestGuideService();
            guides.Guides.Add(new GuideSummary
            {
                Id = "g1",
                Name = "Spark Comet Stormweaver",
                Source = "profiles/poe2.md",
                IsActive = true,
                SizeBytes = GuideMarkdown.Length,
            });
            guides.Guides.Add(new GuideSummary
            {
                Id = "g2",
                Name = LongGuideName,
                Source = LongGuideName + ".md",
                SizeBytes = 64,
            });
            guides.ActiveGuideId = "g1";
            guides.Content = GuideMarkdown;
            profiles.OnGet = key => Task.FromResult(new ProfileDocument
            {
                Key = key,
                DisplayName = "Path of Exile 2",
                PromptFile = $"profiles/{key}.md",
                Content = guides.Content,
            });
            var audioDevices = new AppTestAudioDeviceService();
            var clipboard = new AppTestClipboard();
            var memory = new AppTestMemoryService
            {
                ViewResult = new MemoryView { Profile = "poe2", SchemaKey = "poe2" },
                GearSlotsResult = [],
            };
            var bus = new UiEventBus(ReadySnapshot());
            ShellViewModel? shell = null;
            GuidesVm = new GuidesViewModel(_dispatcher, toasts, profiles, guides, () => []);
            var live = new LiveViewModel(
                _dispatcher,
                toasts,
                orchestrator,
                memory,
                clipboard,
                () => shell?.ShowCharacterNotes(),
                slot => shell?.ShowCharacterGearSlot(slot),
                () => true,
                guidesViewModel: GuidesVm);
            var character = new CharacterViewModel(_dispatcher, toasts, orchestrator, memory, clipboard, bus);
            var settings = new SettingsViewModel(_dispatcher, toasts, config, audioDevices);
            shell = new ShellViewModel(
                _dispatcher,
                toasts,
                orchestrator,
                config,
                profiles,
                guides,
                audioDevices,
                clipboard,
                memory,
                live,
                character,
                GuidesVm,
                settings);
            Shell = shell;
            Toasts = toasts;
            Shell.ApplySnapshot(ReadySnapshot());
            GuidesVm.EnsureLoadedAsync().GetAwaiter().GetResult();
        }

        private ToastService Toasts { get; }
        public GuidesViewModel GuidesVm { get; }
        public ShellViewModel Shell { get; }

        public void Dispose()
        {
            Shell.Dispose();
            Toasts.Dispose();
        }

        private static UiSnapshot ReadySnapshot()
        {
            return new UiSnapshot
            {
                State = UiState.Ready,
                Detail = "F8 Talk \u00b7 Hold F9 + Screenshot",
                ActiveProfile = "poe2",
                Profiles =
                [
                    new ProfileSummary { Key = "poe2", DisplayName = "Path of Exile 2" },
                    new ProfileSummary { Key = "general", DisplayName = "General Gaming" },
                ],
                TurnCount = 1,
                MaxTurns = 20,
                Turns =
                [
                    new TurnRecord
                    {
                        TurnId = "t1",
                        Question = "What changes in Act 5?",
                        Answer = "At level 41, add Firestorm. Your gear stays the same.",
                        Mode = PttMode.Clipboard,
                        Status = "done",
                        Model = "gemini-4-neon-low",
                    },
                ],
                Memory = new MemoryView { Profile = "poe2", SchemaKey = "poe2" },
                GearSlots = [],
                Engine = new EngineStatus
                {
                    SttReady = true,
                    TtsReady = true,
                    LlmReady = true,
                    ClientLogReady = true,
                    SttModel = "whisper-large-v3-turbo",
                    TtsVoice = "af_heart",
                    LlmModel = "gemini-4-neon-low",
                    Device = "cuda",
                },
                ClientLog = new ClientLogState
                {
                    Connected = true,
                    Zone = "Clearfell",
                    AreaLevel = 20,
                    Character = "Herrocem",
                    CharacterClass = "Sorceress",
                    Level = 32,
                    Path = "C:/Games/PoE2/Client.txt",
                },
                Hotkeys = new HotkeysConfigView(),
            };
        }
    }

    private sealed class NoopTimer : IDisposable
    {
        public void Dispose()
        {
        }
    }

    private static void RunWithBindingTrace(Action action)
    {
        StaTestApplication.RunOnSta(() =>
        {
            PresentationTraceSources.Refresh();
            TraceSource source = PresentationTraceSources.DataBindingSource;
            SourceLevels previous = source.Switch.Level;
            var listener = new BindingTraceListener();
            source.Listeners.Add(listener);
            source.Switch.Level = SourceLevels.Warning;
            try
            {
                action();
            }
            finally
            {
                source.Listeners.Remove(listener);
                source.Switch.Level = previous;
            }

            Assert.True(listener.Messages.Count == 0, string.Join("\n", listener.Messages));
        });
    }

    private sealed class BindingTraceListener : TraceListener
    {
        public List<string> Messages { get; } = [];

        public override void Write(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                Messages.Add(message);
            }
        }

        public override void WriteLine(string? message) => Write(message);
    }
}
