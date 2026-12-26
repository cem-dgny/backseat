using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Backseat.App.Controls.Common;
using Backseat.App.Controls.Live;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Tests.Services;
using Backseat.App.Themes;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class BuildGuideSwapDividerUiTests
{
    [Fact]
    public void CompactionDividerItem_configures_context_reload_and_compaction_modes()
    {
        var command = new Backseat.App.Infrastructure.RelayCommand(() => { });

        var reload = new CompactionDividerItem(
            new CompactionMarker
            {
                AfterTurnId = "t1",
                Kind = CompactionMarker.ContextReloadKind,
                Reason = CompactionMarker.BuildGuideUpdatedReason,
                Label = CompactionMarker.DefaultContextReloadLabel,
            },
            command);
        Assert.True(reload.IsContextReload);
        Assert.False(reload.ShowViewHandoff);
        Assert.Equal("IconRefresh", reload.IconKey);
        Assert.Equal(CompactionMarker.DefaultContextReloadLabel, reload.Message);
        Assert.Null(reload.ViewHandoffCommand);

        var blankLabelReload = new CompactionDividerItem(
            new CompactionMarker
            {
                AfterTurnId = "t1",
                Kind = CompactionMarker.ContextReloadKind,
                Reason = CompactionMarker.BuildGuideUpdatedReason,
                Label = "   ",
            },
            command);
        Assert.Equal(CompactionMarker.DefaultContextReloadLabel, blankLabelReload.Message);
        Assert.False(blankLabelReload.ShowViewHandoff);
        Assert.Null(blankLabelReload.ViewHandoffCommand);

        var profileReload = new CompactionDividerItem(
            new CompactionMarker
            {
                AfterTurnId = "t1",
                Kind = CompactionMarker.ContextReloadKind,
                Reason = "profile_updated",
                Label = CompactionMarker.DefaultProfileReloadLabel,
            },
            command);
        Assert.Equal(CompactionMarker.DefaultProfileReloadLabel, profileReload.Message);
        Assert.False(profileReload.ShowViewHandoff);

        var compaction = new CompactionDividerItem(
            new CompactionMarker
            {
                AfterTurnId = "t1",
                Kind = CompactionMarker.CompactionKind,
                Reason = "manual",
            },
            command);
        Assert.False(compaction.IsContextReload);
        Assert.True(compaction.ShowViewHandoff);
        Assert.Equal("IconCompact", compaction.IconKey);
        Assert.Equal("Chat compacted. Handoff saved.", compaction.Message);
        Assert.Same(command, compaction.ViewHandoffCommand);
    }

    [Fact]
    public void Live_context_reloaded_event_keeps_turns_appends_divider_and_resets_counters()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            TurnCount = 7,
            MaxTurns = 20,
            ContextUsage = new ContextUsageInfo
            {
                InputTokens = 140_000,
                OutputTokens = 5_000,
                TotalTokens = 145_000,
                ContextWindowTokens = 200_000,
                Model = "gemini-4-neon-low",
            },
            Turns =
            [
                LiveTestData.Turn("t1", question: "What weapon base should I craft?", answer: "Start with a high physical mace."),
                LiveTestData.Turn("t2", question: "How much fire res do I need?", answer: "Cap it at 75% before Act 3."),
            ],
        });

        Assert.Equal(7, vm.TurnCount);
        Assert.Equal("7 / 20 turns", vm.TurnCounterText);
        Assert.True(vm.ShowHeaderContextWarningPill);
        Assert.NotNull(vm.ContextUsage);

        var marker = new CompactionMarker
        {
            AfterTurnId = "t2",
            At = 1234.5,
            Reason = CompactionMarker.BuildGuideUpdatedReason,
            Kind = CompactionMarker.ContextReloadKind,
            Label = CompactionMarker.DefaultContextReloadLabel,
        };
        var evt = new UiContextReloadedEvent(
            CompactionMarker.BuildGuideUpdatedReason,
            CompactionMarker.DefaultContextReloadLabel,
            0,
            20,
            marker);

        vm.ApplyContextReloaded(evt);

        Assert.Equal(2, vm.Turns.Count);
        Assert.Equal(0, vm.TurnCount);
        Assert.Equal("0 / 20 turns", vm.TurnCounterText);
        Assert.Null(vm.ContextUsage);
        Assert.False(vm.ShowHeaderContextWarningPill);
        Assert.Null(vm.Companion.ContextUsage);
        Assert.Equal(0, vm.Companion.TurnCount);

        Assert.Collection(
            vm.StreamItems,
            item => Assert.Equal("t1", Assert.IsType<TurnItemViewModel>(item).TurnId),
            item => Assert.Equal("t2", Assert.IsType<TurnItemViewModel>(item).TurnId),
            item =>
            {
                CompactionDividerItem divider = Assert.IsType<CompactionDividerItem>(item);
                Assert.True(divider.IsContextReload);
                Assert.False(divider.ShowViewHandoff);
                Assert.Equal(CompactionMarker.DefaultContextReloadLabel, divider.Message);
                Assert.Null(divider.ViewHandoffCommand);
            });

        // Re-applying the exact same marker deduplicates cleanly.
        vm.ApplyContextReloaded(evt);
        Assert.Single(vm.StreamItems.OfType<CompactionDividerItem>());
        Assert.Single(vm.Markers);
    }

    [Fact]
    public void ShellViewModel_routes_UiContextReloadedEvent_without_wiping_visible_turns()
    {
        var bus = new UiEventBus(
            LiveTestData.Ready() with
            {
                TurnCount = 3,
                MaxTurns = 20,
                Turns =
                [
                    LiveTestData.Turn("t1", question: "Old question 1", answer: "Old answer 1"),
                    LiveTestData.Turn("t2", question: "Old question 2", answer: "Old answer 2"),
                ],
                ContextUsage = new ContextUsageInfo
                {
                    TotalTokens = 120_000,
                    ContextWindowTokens = 200_000,
                    Model = "gemini-4-neon-low",
                },
            });

        var dispatcher = new ImmediateUiDispatcher();
        using var toasts = new ToastService(dispatcher, timerFactory: (_, _) => new NoopTimer());
        var config = new AppTestConfigService();
        var orchestrator = new AppTestOrchestrator();
        var profiles = new AppTestProfileDocumentService();
        var guides = new AppTestGuideService();
        var audioDevices = new AppTestAudioDeviceService();
        var clipboard = new AppTestClipboard();
        var live = new LiveViewModel(dispatcher, toasts, orchestrator, null, clipboard, profileDocuments: profiles);
        var character = new CharacterViewModel(dispatcher, toasts, orchestrator, null, clipboard, bus);
        var guidesVm = new GuidesViewModel(dispatcher, toasts, profiles, guides, () => []);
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
            events: bus);

        Assert.Equal(2, live.Turns.Count);
        Assert.Equal(3, live.TurnCount);
        Assert.True(live.ShowHeaderContextWarningPill);

        bus.EmitContextReloaded(
            CompactionMarker.BuildGuideUpdatedReason,
            CompactionMarker.DefaultContextReloadLabel,
            0,
            20);

        Assert.True(SpinWait.SpinUntil(() => live.Markers.Count == 1, TimeSpan.FromSeconds(5)));
        Assert.Equal(2, live.Turns.Count);
        Assert.Equal(0, live.TurnCount);
        Assert.Equal("0 / 20 turns", live.TurnCounterText);
        Assert.Null(live.ContextUsage);
        Assert.False(live.ShowHeaderContextWarningPill);
        CompactionDividerItem divider = Assert.Single(live.StreamItems.OfType<CompactionDividerItem>());
        Assert.True(divider.IsContextReload);
        Assert.False(divider.ShowViewHandoff);
        Assert.Equal(CompactionMarker.DefaultContextReloadLabel, divider.Message);
        Assert.Equal("t2", divider.AfterTurnId);

        // Explicit session reset still wipes visible turns and dividers.
        bus.EmitSessionReset(0, 20);
        Assert.True(SpinWait.SpinUntil(() => live.Turns.Count == 0, TimeSpan.FromSeconds(5)));
        Assert.Empty(live.Turns);
        Assert.Empty(live.StreamItems.OfType<CompactionDividerItem>());
        Assert.Empty(live.Markers);
        Assert.True(live.ShowWelcome);
    }

    [Fact]
    public void Live_context_reloaded_clears_error_state_while_preserving_turns()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Error,
            Error = new UiErrorInfo
            {
                Code = "llm_error",
                Title = "Model error",
                Message = "Context overflow",
            },
            Turns = [LiveTestData.Turn("t1")],
            TurnCount = 5,
        });

        Assert.Equal(UiState.Error, vm.State);
        Assert.True(vm.HasError);

        vm.ApplyContextReloaded(new UiContextReloadedEvent(
            CompactionMarker.BuildGuideUpdatedReason,
            CompactionMarker.DefaultContextReloadLabel,
            0,
            20,
            new CompactionMarker
            {
                AfterTurnId = "t1",
                Kind = CompactionMarker.ContextReloadKind,
                Reason = CompactionMarker.BuildGuideUpdatedReason,
                Label = CompactionMarker.DefaultContextReloadLabel,
            }));

        Assert.Equal(UiState.Ready, vm.State);
        Assert.False(vm.HasError);
        Assert.Single(vm.Turns);
        Assert.Single(vm.StreamItems.OfType<CompactionDividerItem>());
        Assert.Equal(0, vm.TurnCount);
    }

    [Theory]
    [InlineData(1280, 800, "carbon_cobalt")]
    [InlineData(560, 800, "carbon_cobalt")]
    [InlineData(1280, 800, "obsidian_azure")]
    public void Restored_session_renders_compaction_and_context_reload_dividers_in_order(
        int width,
        int height,
        string themeKey)
    {
        RunOnStaWithBindingTrace(() =>
        {
            ResourceDictionary resources = Application.Current.Resources;
            ThemePaletteService.ApplyTheme(themeKey, resources);
            try
            {
                using var harness = new LiveHarness();
                LiveViewModel vm = harness.ViewModel;
                vm.ApplySnapshot(LiveTestData.Ready() with
                {
                    TurnCount = 1,
                    MaxTurns = 20,
                    Turns =
                    [
                        LiveTestData.Turn(
                            "t1",
                            question: "Should I take Resonant Shield on my old Spark build?",
                            answer: "Yes, grab Resonant Shield after you cap lightning resistance for safer mapping."),
                        LiveTestData.Turn(
                            "t2",
                            question: "What aura should I run next?",
                            answer: "Run Clarity early until your mana regen covers casting."),
                        LiveTestData.Turn(
                            "t3",
                            question: "Following my new Lightning Spear guide now, what weapon base matters?",
                            answer: "Look for high attack speed and flat lightning damage on a Seaglass Spear."),
                    ],
                    CompactionMarkers =
                    [
                        new CompactionMarker
                        {
                            AfterTurnId = "t1",
                            At = 100,
                            Reason = "manual",
                            Kind = CompactionMarker.CompactionKind,
                        },
                        new CompactionMarker
                        {
                            AfterTurnId = "t2",
                            At = 200,
                            Reason = CompactionMarker.BuildGuideUpdatedReason,
                            Kind = CompactionMarker.ContextReloadKind,
                            Label = CompactionMarker.DefaultContextReloadLabel,
                        },
                    ],
                    SessionRestored = new UiSessionRestoredInfo
                    {
                        SessionId = "s-restore-1",
                        Title = "Act 3 progression",
                        UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(-20).ToString("O"),
                        TurnCount = 3,
                    },
                });

                Assert.Collection(
                    vm.StreamItems,
                    item => Assert.IsType<SessionRestoreDividerItem>(item),
                    item => Assert.Equal("t1", Assert.IsType<TurnItemViewModel>(item).TurnId),
                    item =>
                    {
                        CompactionDividerItem div = Assert.IsType<CompactionDividerItem>(item);
                        Assert.False(div.IsContextReload);
                        Assert.True(div.ShowViewHandoff);
                    },
                    item => Assert.Equal("t2", Assert.IsType<TurnItemViewModel>(item).TurnId),
                    item =>
                    {
                        CompactionDividerItem div = Assert.IsType<CompactionDividerItem>(item);
                        Assert.True(div.IsContextReload);
                        Assert.False(div.ShowViewHandoff);
                        Assert.Equal(CompactionMarker.DefaultContextReloadLabel, div.Message);
                    },
                    item => Assert.Equal("t3", Assert.IsType<TurnItemViewModel>(item).TurnId));

                var view = new LiveView { DataContext = vm };
                byte[] png = VisualFixture.RenderPng(view, width, height);
                Assert.NotEmpty(png);

                string? outDir = Environment.GetEnvironmentVariable("BACKSEAT_QA_PNG_DIR");
                if (!string.IsNullOrWhiteSpace(outDir))
                {
                    Directory.CreateDirectory(outDir);
                    ScrollViewer scroller = FindNamed<ScrollViewer>(view, "StreamScroll");
                    scroller.ScrollToEnd();
                    view.UpdateLayout();
                    byte[] scrolledPng = VisualFixture.RenderPng(view, width, height);
                    File.WriteAllBytes(
                        Path.Combine(outDir, $"live_guide_swap_{themeKey}_{width}x{height}.png"),
                        scrolledPng);
                }

                List<CompactionDividerControl> dividers = FindVisualChildren<CompactionDividerControl>(view).ToList();
                Assert.Equal(2, dividers.Count);

                CompactionDividerControl compactionDivider = dividers[0];
                Assert.Equal("Chat compacted. Handoff saved.", compactionDivider.Message);
                Assert.True(compactionDivider.ShowViewHandoff);
                Assert.Equal("IconCompact", compactionDivider.IconKey);
                Button compactionBtn = FindVisualChildren<Button>(compactionDivider)
                    .Single(b => AutomationProperties.GetName(b) == "View handoff");
                Assert.Equal(Visibility.Visible, compactionBtn.Visibility);

                CompactionDividerControl reloadDivider = dividers[1];
                Assert.Equal(CompactionMarker.DefaultContextReloadLabel, reloadDivider.Message);
                Assert.False(reloadDivider.ShowViewHandoff);
                Assert.Equal("IconRefresh", reloadDivider.IconKey);
                Button reloadBtn = FindVisualChildren<Button>(reloadDivider)
                    .Single(b => AutomationProperties.GetName(b) == "View handoff");
                Assert.Equal(Visibility.Collapsed, reloadBtn.Visibility);
                Assert.DoesNotContain('\u2014', reloadDivider.Message);

                Assert.True(view.ActualWidth <= width + 0.5, $"View overflowed at {width}.");
                Assert.True(view.DesiredSize.Width <= width + 0.5, $"Desired width overflowed at {width}.");
                Assert.Equal(
                    Visibility.Collapsed,
                    FindNamed<ScrollViewer>(view, "StreamScroll").ComputedHorizontalScrollBarVisibility);

                Rect reloadBounds = reloadDivider.TransformToAncestor(view)
                    .TransformBounds(new Rect(0, 0, reloadDivider.ActualWidth, reloadDivider.ActualHeight));
                Assert.True(reloadBounds.Width > 0 && reloadBounds.Height > 0);
                Assert.True(reloadBounds.Right <= width + 0.5, $"Divider clipped at {width}.");
            }
            finally
            {
                ThemePaletteService.ApplyTheme("carbon_cobalt", resources);
            }
        });
    }

    private static void RunOnStaWithBindingTrace(Action action)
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

    private static T FindNamed<T>(FrameworkElement root, string name)
        where T : DependencyObject
    {
        if (root.FindName(name) is T typed)
        {
            return typed;
        }

        return FindVisualChildren<T>(root).FirstOrDefault()
            ?? throw new InvalidOperationException($"Named element '{name}' was not found.");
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

    private sealed class NoopTimer : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
