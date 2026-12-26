using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Backseat.App.Controls.Common;
using Backseat.App.Controls.Live;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Tests.Services;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Memory;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class StatelessGeneralAndQuickAddStaTests
{
    [Fact]
    public void LiveView_general_welcome_shows_stateless_quick_add_hides_personalize_and_fits_wide_and_compact()
    {
        RunWithBindingTrace(() =>
        {
            var calls = new List<string>();
            var dispatcher = new ImmediateUiDispatcher();
            using var toasts = CreateToasts(dispatcher);
            var orchestrator = new LiveFakeOrchestrator();
            var vm = new LiveViewModel(
                dispatcher,
                toasts,
                orchestrator,
                new LiveFakeMemoryService(),
                new LiveFakeClipboard(),
                createQuickGame: (name, _) =>
                {
                    calls.Add(name);
                    return Task.FromResult(new ProfileRecord
                    {
                        Key = "elden-ring",
                        DisplayName = name,
                        MemorySchema = "generic",
                    });
                });
            vm.ApplySnapshot(GeneralSnapshot());
            var view = new LiveView { DataContext = vm };

            foreach (int width in new[] { 1280, 560 })
            {
                Layout(view, width, 800);

                Assert.Equal(Visibility.Collapsed, FindNamed<Border>(view, "PlayerProfilePromptCard").Visibility);
                Border quickAddCard = FindNamed<Border>(view, "StatelessQuickAddCard");
                Assert.Equal(Visibility.Visible, quickAddCard.Visibility);

                string[] texts = VisibleTexts(view);
                Assert.Contains("Add a game", texts);
                Assert.Contains(LiveViewModel.StatelessQuickAddCopy, texts);
                Assert.Contains(QuickAddGameViewModel.PlaceholderText, texts);
                Assert.DoesNotContain(texts, text => text.Contains('\u2014'));

                Button addButton = FindNamed<Button>(view, "LiveQuickAddGameButton");
                Assert.Equal("Add game", addButton.Content);
                Assert.True(addButton.IsEnabled);

                // Header button count strictly preserved (Companion toggle only).
                Border header = FindNamed<Border>(view, "HeaderBorder");
                Button companionToggle = Assert.Single(VisibleHeaderButtons(header));
                Assert.Equal("Toggle companion panel", AutomationProperties.GetName(companionToggle));

                // Zero horizontal overflow.
                Assert.True(view.ActualWidth <= width + 0.5, $"LiveView overflowed at {width}.");
                Assert.True(view.DesiredSize.Width <= width + 0.5, $"Desired width overflowed at {width}.");
                Assert.Equal(
                    Visibility.Collapsed,
                    FindNamed<ScrollViewer>(view, "StreamScroll").ComputedHorizontalScrollBarVisibility);
                Rect cardBounds = quickAddCard.TransformToAncestor(view)
                    .TransformBounds(new Rect(0, 0, quickAddCard.ActualWidth, quickAddCard.ActualHeight));
                Assert.True(cardBounds.Right <= width + 1.0, $"Quick Add card overflowed at {width}.");
            }

            // Empty submit shows inline validation error.
            Button submitBtn = FindNamed<Button>(view, "LiveQuickAddGameButton");
            Assert.IsType<AsyncRelayCommand>(submitBtn.Command).ExecuteAsync().GetAwaiter().GetResult();
            Layout(view, 1280, 800);
            TextBlock errorBlock = FindNamed<TextBlock>(view, "LiveQuickAddGameError");
            Assert.Equal(Visibility.Visible, errorBlock.Visibility);
            Assert.Equal(QuickAddGameViewModel.EmptyNameError, errorBlock.Text);

            // Typing a game name and submitting calls quick add.
            TextBox input = FindNamed<TextBox>(view, "LiveQuickAddGameInput");
            input.Text = "Elden Ring";
            Assert.IsType<AsyncRelayCommand>(submitBtn.Command).ExecuteAsync().GetAwaiter().GetResult();
            Assert.Equal(["Elden Ring"], calls);
        });
    }

    [Fact]
    public void CompanionPanel_general_shows_stateless_memory_row_and_subview_without_browser_or_personalize()
    {
        RunWithBindingTrace(() =>
        {
            var calls = new List<string>();
            var companion = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                new FakeProfileDocumentService(),
                compactCommand: new RelayCommand(() => { }),
                memory: new FakeMemoryService(),
                createQuickGame: (name, _) =>
                {
                    calls.Add(name);
                    return Task.FromResult(new ProfileRecord
                    {
                        Key = "factorio",
                        DisplayName = name,
                        MemorySchema = "generic",
                    });
                });
            companion.ApplySnapshot(GeneralSnapshot());
            var panel = new CompanionPanelControl { ViewModel = companion };

            // Overview shows Stateless on Memory row.
            Layout(panel, 320, 680);
            string[] overviewTexts = VisibleTexts(panel);
            Assert.Contains("Stateless", overviewTexts);
            Assert.DoesNotContain("0 files", overviewTexts);
            Assert.DoesNotContain("No notes yet", overviewTexts);
            Assert.DoesNotContain(overviewTexts, text => text.Contains('\u2014'));

            // Drill into Memory sub-view: no Personalize button, no MemoryBrowser, shows StatelessMemoryCard.
            companion.NavigateTo(CompanionSubView.Memory);
            foreach (int width in new[] { 320, 260 })
            {
                Layout(panel, width, 680);
                SubViewHeaderControl header = FindNamed<SubViewHeaderControl>(panel, "CompanionSubViewHeader");
                Button personalize = FindButton(header, "Personalize");
                Assert.Equal(Visibility.Collapsed, personalize.Visibility);

                Assert.Equal(Visibility.Collapsed, FindNamed<StackPanel>(panel, "ActiveMemoryPanel").Visibility);
                Border statelessCard = FindNamed<Border>(panel, "StatelessMemoryCard");
                Assert.Equal(Visibility.Visible, statelessCard.Visibility);

                string[] texts = VisibleTexts(panel);
                Assert.Contains("Stateless mode", texts);
                Assert.Contains(CompanionViewModel.StatelessMemoryCopy, texts);
                Assert.DoesNotContain(texts, text => text.Contains('\u2014'));
                Assert.True(panel.DesiredSize.Width <= width + 0.5, $"Stateless Memory sub-view overflowed at {width}.");
            }

            // Submitting from Companion Memory stateless card creates the game and returns to Overview.
            FindNamed<TextBox>(panel, "CompanionQuickAddGameInput").Text = "Factorio";
            Button addBtn = FindNamed<Button>(panel, "CompanionQuickAddGameButton");
            Assert.IsType<AsyncRelayCommand>(addBtn.Command).ExecuteAsync().GetAwaiter().GetResult();
            Assert.Equal(["Factorio"], calls);
            Assert.Equal(CompanionSubView.Overview, companion.ActiveSubView);

            // After switching to Factorio, Companion shows active Memory browser + Personalize.
            companion.ApplySnapshot(NamedGameSnapshot("factorio", "Factorio"));
            Layout(panel, 320, 680);
            Assert.Contains("1 saved note", VisibleTexts(panel));

            companion.NavigateTo(CompanionSubView.Memory);
            Layout(panel, 320, 680);
            Assert.Equal(Visibility.Visible, FindNamed<StackPanel>(panel, "ActiveMemoryPanel").Visibility);
            Assert.Equal(Visibility.Collapsed, FindNamed<Border>(panel, "StatelessMemoryCard").Visibility);
            SubViewHeaderControl activeHeader = FindNamed<SubViewHeaderControl>(panel, "CompanionSubViewHeader");
            Assert.Equal(Visibility.Visible, FindButton(activeHeader, "Personalize").Visibility);
        });
    }

    [Fact]
    public void MainWindow_profile_popup_supports_one_step_quick_add_at_wide_and_compact_without_binding_errors()
    {
        RunWithBindingTrace(() =>
        {
            var calls = new List<string>();
            var dispatcher = new ImmediateUiDispatcher();
            using var toasts = CreateToasts(dispatcher);
            var orchestrator = new LiveFakeOrchestrator();
            var config = new AppTestConfigService();
            var profiles = new AppTestProfileDocumentService();
            var guides = new AppTestGuideService();
            var audioDevices = new AppTestAudioDeviceService();
            var clipboard = new LiveFakeClipboard();
            Func<string, CancellationToken, Task<ProfileRecord>> quickAdd = (name, _) =>
            {
                calls.Add(name);
                return Task.FromResult(new ProfileRecord
                {
                    Key = "elden-ring",
                    DisplayName = name,
                    MemorySchema = "generic",
                });
            };
            var live = new LiveViewModel(dispatcher, toasts, orchestrator, null, clipboard, createQuickGame: quickAdd);
            var character = new CharacterViewModel(
                dispatcher,
                toasts,
                orchestrator,
                null,
                clipboard,
                new UiEventBus(new UiSnapshot()));
            var guidesVm = new GuidesViewModel(dispatcher, toasts, profiles, guides);
            var settings = new SettingsViewModel(dispatcher, toasts, config, audioDevices);
            using var shell = new ShellViewModel(
                dispatcher,
                toasts,
                orchestrator,
                config,
                profiles,
                guides,
                audioDevices,
                clipboard,
                null,
                live,
                character,
                guidesVm,
                settings,
                events: null,
                createQuickGame: quickAdd);

            shell.ApplySnapshot(GeneralSnapshot());

            var window = new MainWindow(shell);
            try
            {
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.ShowInTaskbar = false;
                window.ShowActivated = false;
                window.Left = -32000;
                window.Top = -32000;
                window.Show();

                byte[] wideGeneralPng = VisualFixture.RenderPng(window, VisualFixture.WideWidth, 800);
                Assert.True(wideGeneralPng.Length > 8);
                Assert.True(window.ActualWidth <= VisualFixture.WideWidth + 1.0, "MainWindow overflowed at 1280.");

                shell.IsProfileMenuOpen = true;
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                window.UpdateLayout();

                Popup popup = Assert.IsType<Popup>(window.FindName("ProfilePopup"));
                FrameworkElement popupRoot = Assert.IsAssignableFrom<FrameworkElement>(popup.Child);
                TextBox input = FindVisualChildren<TextBox>(popupRoot)
                    .Single(tb => tb.Name == "ProfilePopupQuickAddInput");
                Button addButton = FindVisualChildren<Button>(popupRoot)
                    .Single(btn => btn.Name == "ProfilePopupQuickAddButton");
                Assert.Contains(
                    FindVisualChildren<Button>(popupRoot),
                    btn => btn.Name == "ManageProfilesButton");

                input.Text = "Elden Ring";
                Assert.IsType<AsyncRelayCommand>(addButton.Command).ExecuteAsync().GetAwaiter().GetResult();

                Assert.Equal(["Elden Ring"], calls);
                Assert.False(shell.IsProfileMenuOpen);
                Assert.Equal(AppView.Live, shell.ActiveView);

                // Render newly switched named game snapshot at compact width.
                shell.ApplySnapshot(NamedGameSnapshot("elden-ring", "Elden Ring"));
                byte[] compactNamedPng = VisualFixture.RenderPng(window, VisualFixture.CompactWidth, 800);
                Assert.True(compactNamedPng.Length > 8);
                Assert.True(window.ActualWidth <= VisualFixture.CompactWidth + 1.0, "MainWindow overflowed on Elden Ring at 560.");

                Assert.True(shell.Live.ShowPlayerProfilePrompt);
                Assert.Equal("Personalize Elden Ring", shell.Live.PlayerProfilePromptTitle);
                Assert.False(shell.ShowCharacterNav);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static UiSnapshot GeneralSnapshot() => LiveTestData.Ready() with
    {
        ActiveProfile = "general",
        Profiles =
        [
            new ProfileSummary { Key = "poe2", DisplayName = "Path of Exile 2" },
            new ProfileSummary { Key = "general", DisplayName = "General Gaming" },
        ],
        Memory = new MemoryView { Profile = "general", SchemaKey = "generic" },
    };

    private static UiSnapshot NamedGameSnapshot(string key, string displayName) => LiveTestData.Ready() with
    {
        ActiveProfile = key,
        Profiles =
        [
            new ProfileSummary { Key = "poe2", DisplayName = "Path of Exile 2" },
            new ProfileSummary { Key = "general", DisplayName = "General Gaming" },
            new ProfileSummary { Key = key, DisplayName = displayName },
        ],
        Memory = new MemoryView
        {
            Profile = key,
            SchemaKey = "generic",
            MemoryFiles =
            [
                new MemoryFileEntry { RelativePath = "MEMORY.md", DisplayName = "MEMORY.md", Kind = "index" },
            ],
        },
    };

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

        throw new InvalidOperationException($"Named element '{name}' was not found.");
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

    private static Button[] VisibleHeaderButtons(FrameworkElement header)
    {
        return FindVisualChildren<Button>(header)
            .Where(button => IsEffectivelyVisible(button, header))
            .ToArray();
    }

    private static string[] VisibleTexts(FrameworkElement root)
    {
        return FindVisualChildren<TextBlock>(root)
            .Where(block => !string.IsNullOrEmpty(block.Text) && IsEffectivelyVisible(block, root))
            .Select(block => block.Text)
            .ToArray();
    }

    private static bool IsEffectivelyVisible(UIElement element, DependencyObject stopAt)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is UIElement ui && ui.Visibility != Visibility.Visible)
            {
                return false;
            }

            if (ReferenceEquals(current, stopAt))
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return true;
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent)
        where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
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

        public override void WriteLine(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                Messages.Add(message);
            }
        }
    }

    private static ToastService CreateToasts(IUiDispatcher dispatcher) =>
        new(dispatcher, timerFactory: (_, _) => new NoopDisposable());

    private sealed class NoopDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
