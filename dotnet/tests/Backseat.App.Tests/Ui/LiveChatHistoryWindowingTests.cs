using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Backseat.Windows.Capture;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class LiveChatHistoryWindowingTests
{
    [Fact]
    public void Startup_with_restored_turns_anchors_scroll_viewer_at_bottom()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            TurnRecord[] turns = BuildTurns(20);
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                TurnCount = turns.Length,
                SessionRestored = new UiSessionRestoredInfo
                {
                    SessionId = "session-restore-scroll",
                    Title = "Restored session",
                    UpdatedAt = "2026-12-26T22:00:00.0000000+00:00",
                    TurnCount = turns.Length,
                },
                Turns = turns,
            });

            var view = new LiveView { DataContext = vm };
            Window window = CreateTestWindow(view, 1100, 620);
            try
            {
                window.Show();
                PumpDispatcher();
                window.UpdateLayout();
                PumpDispatcher();

                ScrollViewer scroll = FindNamed<ScrollViewer>(view, "StreamScroll");
                Assert.True(scroll.ScrollableHeight > 0, "Expected restored transcript to overflow viewport.");
                Assert.True(
                    scroll.VerticalOffset > 0,
                    $"Expected VerticalOffset > 0 after startup restore, got {scroll.VerticalOffset:F1}.");
                Assert.InRange(
                    scroll.ScrollableHeight - scroll.VerticalOffset,
                    0,
                    1.0);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Hydrating_85_turns_renders_latest_40_and_exposes_earlier_metadata()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        TurnRecord[] turns = BuildTurns(85);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            TurnCount = turns.Length,
            SessionRestored = new UiSessionRestoredInfo
            {
                SessionId = "session-85",
                Title = "Long chat",
                UpdatedAt = "2026-12-26T22:00:00.0000000+00:00",
                TurnCount = turns.Length,
            },
            Turns = turns,
        });

        Assert.Equal(LiveViewModel.DefaultVisibleTurnWindow, vm.Turns.Count);
        Assert.Equal("turn-46", vm.Turns[0].TurnId);
        Assert.Equal("turn-85", vm.Turns[^1].TurnId);
        Assert.True(vm.HasEarlierMessages);
        Assert.Equal(45, vm.EarlierMessagesCount);
        Assert.Equal("Load earlier messages (45 more)", vm.EarlierMessagesLabel);
        Assert.True(vm.LoadEarlierMessagesCommand.CanExecute(null));
    }

    [Fact]
    public void Load_earlier_pages_in_chunks_of_40_and_preserves_scroll_position()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            TurnRecord[] turns = BuildTurns(85);

            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                TurnCount = turns.Length,
                SessionRestored = new UiSessionRestoredInfo
                {
                    SessionId = "session-85-paging",
                    Title = "Long chat",
                    UpdatedAt = "2026-12-26T22:00:00.0000000+00:00",
                    TurnCount = turns.Length,
                },
                Turns = turns,
            });

            var view = new LiveView { DataContext = vm };
            Window window = CreateTestWindow(view, 1100, 620);
            try
            {
                window.Show();
                PumpDispatcher();
                window.UpdateLayout();
                PumpDispatcher();

                ScrollViewer scroll = FindNamed<ScrollViewer>(view, "StreamScroll");
                Button loadEarlierButton = FindNamed<Button>(view, "LoadEarlierMessagesButton");
                Assert.Equal(Visibility.Visible, loadEarlierButton.Visibility);
                Assert.Equal("Load earlier messages (45 more)", vm.EarlierMessagesLabel);

                // User scrolls to the top to click "Load earlier messages".
                scroll.ScrollToVerticalOffset(0);
                window.UpdateLayout();
                PumpDispatcher();
                double extentBeforeFirstPage = scroll.ExtentHeight;
                double offsetBeforeFirstPage = scroll.VerticalOffset;
                Assert.Equal(0, offsetBeforeFirstPage, 0.5);

                vm.LoadEarlierMessagesCommand.Execute(null);
                window.UpdateLayout();
                PumpDispatcher();

                Assert.Equal(80, vm.Turns.Count);
                Assert.Equal("turn-6", vm.Turns[0].TurnId);
                Assert.Equal("turn-85", vm.Turns[^1].TurnId);
                Assert.True(vm.HasEarlierMessages);
                Assert.Equal(5, vm.EarlierMessagesCount);
                Assert.Equal("Load earlier messages (5 more)", vm.EarlierMessagesLabel);
                Assert.Equal(Visibility.Visible, loadEarlierButton.Visibility);

                double expectedOffsetAfterFirstPage = Math.Clamp(
                    offsetBeforeFirstPage + (scroll.ExtentHeight - extentBeforeFirstPage),
                    0,
                    scroll.ScrollableHeight);
                Assert.True(
                    scroll.ExtentHeight > extentBeforeFirstPage,
                    "Expected ExtentHeight to grow after prepending 40 earlier turns.");
                Assert.True(
                    scroll.VerticalOffset > 0,
                    $"Expected scroll offset to stay anchored instead of jumping to 0 (got {scroll.VerticalOffset:F1}).");
                Assert.InRange(
                    Math.Abs(scroll.VerticalOffset - expectedOffsetAfterFirstPage),
                    0,
                    2.0);

                // Second call prepends the remaining 5 turns.
                double extentBeforeSecondPage = scroll.ExtentHeight;
                double offsetBeforeSecondPage = scroll.VerticalOffset;
                vm.LoadEarlierMessagesCommand.Execute(null);
                window.UpdateLayout();
                PumpDispatcher();

                Assert.Equal(85, vm.Turns.Count);
                Assert.Equal("turn-1", vm.Turns[0].TurnId);
                Assert.Equal("turn-85", vm.Turns[^1].TurnId);
                Assert.False(vm.HasEarlierMessages);
                Assert.Equal(0, vm.EarlierMessagesCount);
                Assert.Equal(string.Empty, vm.EarlierMessagesLabel);
                Assert.False(vm.LoadEarlierMessagesCommand.CanExecute(null));
                Assert.Equal(Visibility.Collapsed, loadEarlierButton.Visibility);

                double expectedOffsetAfterSecondPage = Math.Clamp(
                    offsetBeforeSecondPage + (scroll.ExtentHeight - extentBeforeSecondPage),
                    0,
                    scroll.ScrollableHeight);
                Assert.True(scroll.VerticalOffset > offsetBeforeSecondPage);
                Assert.InRange(
                    Math.Abs(scroll.VerticalOffset - expectedOffsetAfterSecondPage),
                    0,
                    2.0);

                string[] streamTurnIds = vm.StreamItems
                    .OfType<TurnItemViewModel>()
                    .Select(turn => turn.TurnId)
                    .ToArray();
                Assert.Equal(
                    Enumerable.Range(1, 85).Select(i => $"turn-{i}").ToArray(),
                    streamTurnIds);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Manual_scroll_up_is_respected_and_scrolling_to_bottom_resumes_auto_scroll()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            List<TurnRecord> turns = [.. BuildTurns(20)];
            UiSnapshot baseSnapshot = LiveTestData.Ready();
            vm.ApplySnapshot(baseSnapshot with
            {
                TurnCount = turns.Count,
                Turns = [.. turns],
            });

            var view = new LiveView { DataContext = vm };
            Window window = CreateTestWindow(view, 1100, 620);
            try
            {
                window.Show();
                PumpDispatcher();
                window.UpdateLayout();
                PumpDispatcher();

                ScrollViewer scroll = FindNamed<ScrollViewer>(view, "StreamScroll");
                Assert.True(scroll.ScrollableHeight > 200);
                Assert.InRange(scroll.ScrollableHeight - scroll.VerticalOffset, 0, 1.0);

                // User intentionally scrolls up away from bottom.
                double manualOffset = 120;
                scroll.ScrollToVerticalOffset(manualOffset);
                window.UpdateLayout();
                PumpDispatcher();
                Assert.InRange(Math.Abs(scroll.VerticalOffset - manualOffset), 0, 1.0);

                // New turn arrives: viewport must stay at manualOffset.
                turns.Add(BuildTurn(21));
                vm.ApplySnapshot(baseSnapshot with
                {
                    TurnCount = turns.Count,
                    Turns = [.. turns],
                });
                window.UpdateLayout();
                PumpDispatcher();

                Assert.InRange(Math.Abs(scroll.VerticalOffset - manualOffset), 0, 1.0);

                // User scrolls back to the bottom; subsequent turns resume auto-scrolling.
                scroll.ScrollToEnd();
                window.UpdateLayout();
                PumpDispatcher();
                Assert.InRange(scroll.ScrollableHeight - scroll.VerticalOffset, 0, 1.0);

                turns.Add(BuildTurn(22));
                vm.ApplySnapshot(baseSnapshot with
                {
                    TurnCount = turns.Count,
                    Turns = [.. turns],
                });
                window.UpdateLayout();
                PumpDispatcher();

                Assert.InRange(scroll.ScrollableHeight - scroll.VerticalOffset, 0, 1.0);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Profile_switch_and_clear_reset_earlier_buffer_without_leaking_stale_turns()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        TurnRecord[] poeTurns = BuildTurns(85, "poe");

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            ActiveProfile = "poe2",
            TurnCount = poeTurns.Length,
            SessionRestored = new UiSessionRestoredInfo
            {
                SessionId = "poe-session",
                Title = "PoE2 run",
                UpdatedAt = "2026-12-26T22:00:00.0000000+00:00",
                TurnCount = poeTurns.Length,
            },
            Turns = poeTurns,
        });

        Assert.Equal(40, vm.Turns.Count);
        Assert.Equal(45, vm.EarlierMessagesCount);

        // Page once so window limit grows to 80.
        vm.LoadEarlierMessagesCommand.Execute(null);
        Assert.Equal(80, vm.Turns.Count);
        Assert.Equal(5, vm.EarlierMessagesCount);

        // Switch to a different profile with 50 turns: window resets to 40 and no poe turns leak.
        TurnRecord[] d4Turns = BuildTurns(50, "d4");
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            ActiveProfile = "diablo4",
            Profiles =
            [
                new ProfileSummary
                {
                    Key = "diablo4",
                    DisplayName = "Diablo 4",
                    PromptFile = "C:/repo/profiles/d4.md",
                    GearFile = "C:/repo/profiles/d4_gear.md",
                },
            ],
            TurnCount = d4Turns.Length,
            SessionRestored = new UiSessionRestoredInfo
            {
                SessionId = "d4-session",
                Title = "D4 run",
                UpdatedAt = "2026-12-26T23:00:00.0000000+00:00",
                TurnCount = d4Turns.Length,
            },
            Turns = d4Turns,
        });

        Assert.Equal(40, vm.Turns.Count);
        Assert.Equal("d4-11", vm.Turns[0].TurnId);
        Assert.Equal("d4-50", vm.Turns[^1].TurnId);
        Assert.Equal(10, vm.EarlierMessagesCount);
        Assert.DoesNotContain(vm.Turns, turn => turn.TurnId.StartsWith("poe-", StringComparison.Ordinal));

        // Loading earlier on D4 must only contain D4 turns.
        vm.LoadEarlierMessagesCommand.Execute(null);
        Assert.Equal(50, vm.Turns.Count);
        Assert.Equal("d4-1", vm.Turns[0].TurnId);
        Assert.Equal("d4-50", vm.Turns[^1].TurnId);
        Assert.False(vm.HasEarlierMessages);
        Assert.Equal(0, vm.EarlierMessagesCount);
        Assert.DoesNotContain(vm.Turns, turn => turn.TurnId.StartsWith("poe-", StringComparison.Ordinal));

        // Clearing chat resets both visible turns and hidden earlier buffer.
        TurnRecord[] reloadedD4 = BuildTurns(60, "d4b");
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            ActiveProfile = "diablo4",
            TurnCount = reloadedD4.Length,
            Turns = reloadedD4,
        });
        Assert.True(vm.HasEarlierMessages);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            ActiveProfile = "diablo4",
            TurnCount = 0,
            Turns = [],
        });

        Assert.Empty(vm.Turns);
        Assert.False(vm.HasEarlierMessages);
        Assert.Equal(0, vm.EarlierMessagesCount);
        Assert.Equal(string.Empty, vm.EarlierMessagesLabel);
        Assert.False(vm.LoadEarlierMessagesCommand.CanExecute(null));
    }

    [Fact]
    public void Returning_to_live_view_via_content_control_preserves_scroll_or_applies_detached_restore()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            TurnRecord[] poeTurns = BuildTurns(20, "poe");
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                ActiveProfile = "poe2",
                TurnCount = poeTurns.Length,
                Turns = poeTurns,
            });

            var view = new LiveView { DataContext = vm };
            var host = new ContentControl { Content = view };
            Window window = CreateTestWindow(host, 1100, 620);
            try
            {
                window.Show();
                PumpDispatcher();
                window.UpdateLayout();
                PumpDispatcher();

                ScrollViewer scroll = FindNamed<ScrollViewer>(view, "StreamScroll");
                Assert.InRange(scroll.ScrollableHeight - scroll.VerticalOffset, 0, 1.0);

                // Navigate away and back while anchored at bottom: stays at bottom.
                host.Content = new Border();
                window.UpdateLayout();
                PumpDispatcher();
                host.Content = view;
                window.UpdateLayout();
                PumpDispatcher();
                Assert.InRange(scroll.ScrollableHeight - scroll.VerticalOffset, 0, 1.0);

                // Shrink window vertically while anchored at bottom: stays pinned at bottom.
                window.Height = 500;
                window.UpdateLayout();
                PumpDispatcher();
                Assert.InRange(scroll.ScrollableHeight - scroll.VerticalOffset, 0, 1.0);

                // User scrolls up manually, navigates away and back: stays scrolled up.
                double manualOffset = 100;
                scroll.ScrollToVerticalOffset(manualOffset);
                window.UpdateLayout();
                PumpDispatcher();
                Assert.InRange(Math.Abs(scroll.VerticalOffset - manualOffset), 0, 1.0);

                host.Content = new Border();
                window.UpdateLayout();
                PumpDispatcher();
                host.Content = view;
                window.UpdateLayout();
                PumpDispatcher();
                Assert.InRange(Math.Abs(scroll.VerticalOffset - manualOffset), 0, 1.0);

                // Profile switch occurs while LiveView is unloaded: scrolls to bottom on return.
                host.Content = new Border();
                window.UpdateLayout();
                PumpDispatcher();

                TurnRecord[] d4Turns = BuildTurns(25, "d4");
                vm.ApplySnapshot(LiveTestData.Ready() with
                {
                    ActiveProfile = "diablo4",
                    Profiles =
                    [
                        new ProfileSummary
                        {
                            Key = "diablo4",
                            DisplayName = "Diablo 4",
                            PromptFile = "C:/repo/profiles/d4.md",
                            GearFile = "C:/repo/profiles/d4_gear.md",
                        },
                    ],
                    TurnCount = d4Turns.Length,
                    SessionRestored = new UiSessionRestoredInfo
                    {
                        SessionId = "d4-detached-restore",
                        Title = "D4 detached",
                        UpdatedAt = "2026-12-26T23:30:00.0000000+00:00",
                        TurnCount = d4Turns.Length,
                    },
                    Turns = d4Turns,
                });

                host.Content = view;
                window.UpdateLayout();
                PumpDispatcher();
                Assert.True(scroll.ScrollableHeight > 0);
                Assert.InRange(scroll.ScrollableHeight - scroll.VerticalOffset, 0, 1.0);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Load_earlier_preserves_live_turn_instance_answer_timings_and_chips()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        TurnRecord[] turns = BuildTurns(45);
        turns[^1] = turns[^1] with
        {
            Answer = string.Empty,
            Status = "thinking",
            Model = string.Empty,
            SttMs = null,
            TtftMs = null,
            TtsMs = null,
            TotalMs = null,
        };

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Speaking,
            TurnCount = turns.Length,
            Turns = turns,
        });

        Assert.Equal(40, vm.Turns.Count);
        Assert.Equal(5, vm.EarlierMessagesCount);

        TurnItemViewModel liveTurn = vm.Turns[^1];
        Assert.Equal("turn-45", liveTurn.TurnId);

        Assert.True(vm.ApplyToken("turn-45", "Streamed "));
        Assert.True(vm.ApplyToken("turn-45", "final answer."));
        vm.ApplySoulUpdated(new UiSoulUpdatedEvent(
            Content: "Updated soul",
            Change: new MemoryChangeInfo
            {
                Kind = ChangeKind.Soul,
                Rev = 9,
                Label = "Updated tone preference",
                Undoable = true,
            },
            TurnId: "turn-45"));
        Assert.True(vm.ApplyTurnDone(new UiTurnDoneEvent(
            TurnId: "turn-45",
            Answer: "Streamed final answer.",
            Timings: new TurnTimings { SttMs = 110, TtftMs = 220, TtsMs = 330, TotalMs = 1500 },
            Model: "gemini-4-neon-low",
            TurnCount: turns.Length,
            MaxTurns: 20)));

        Assert.Single(liveTurn.MemoryChanges);

        vm.LoadEarlierMessagesCommand.Execute(null);

        Assert.Equal(45, vm.Turns.Count);
        Assert.Equal("turn-1", vm.Turns[0].TurnId);
        Assert.Same(liveTurn, vm.Turns[^1]);
        Assert.Equal("Streamed final answer.", liveTurn.Answer);
        Assert.Equal("done", liveTurn.Status);
        Assert.Equal("gemini-4-neon-low", liveTurn.Model);
        Assert.Equal(110, liveTurn.SttMs);
        Assert.Equal(220, liveTurn.TtftMs);
        Assert.Equal(330, liveTurn.TtsMs);
        Assert.Equal(1500, liveTurn.TotalMs);
        Assert.Single(liveTurn.MemoryChanges);
        Assert.Equal("Updated tone preference", liveTurn.MemoryChanges[0].Label);
    }

    [Theory]
    [InlineData(0, 0, 0, false)]
    [InlineData(1, 1, 0, false)]
    [InlineData(40, 40, 0, false)]
    [InlineData(41, 40, 1, true)]
    [InlineData(80, 40, 40, true)]
    [InlineData(81, 40, 41, true)]
    [InlineData(120, 40, 80, true)]
    public void Tail_window_handles_boundary_turn_counts(
        int totalTurns,
        int expectedVisible,
        int expectedEarlier,
        bool expectedHasEarlier)
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        TurnRecord[] turns = BuildTurns(totalTurns);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            TurnCount = totalTurns,
            Turns = turns,
        });

        Assert.Equal(expectedVisible, vm.Turns.Count);
        Assert.Equal(expectedEarlier, vm.EarlierMessagesCount);
        Assert.Equal(expectedHasEarlier, vm.HasEarlierMessages);
        Assert.Equal(expectedHasEarlier, vm.LoadEarlierMessagesCommand.CanExecute(null));
        Assert.Equal(
            expectedHasEarlier ? $"Load earlier messages ({expectedEarlier} more)" : string.Empty,
            vm.EarlierMessagesLabel);
        if (totalTurns > 0)
        {
            Assert.Equal($"turn-{expectedEarlier + 1}", vm.Turns[0].TurnId);
            Assert.Equal($"turn-{totalTurns}", vm.Turns[^1].TurnId);
        }
    }

    [Fact]
    public void Rendered_profile_switch_scrolls_to_bottom_after_manual_scroll_up()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            TurnRecord[] poeTurns = BuildTurns(25, "poe");
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                ActiveProfile = "poe2",
                TurnCount = poeTurns.Length,
                Turns = poeTurns,
            });

            var view = new LiveView { DataContext = vm };
            Window window = CreateTestWindow(view, 1100, 620);
            try
            {
                window.Show();
                PumpDispatcher();
                window.UpdateLayout();
                PumpDispatcher();

                ScrollViewer scroll = FindNamed<ScrollViewer>(view, "StreamScroll");
                double manualOffset = 80;
                scroll.ScrollToVerticalOffset(manualOffset);
                window.UpdateLayout();
                PumpDispatcher();
                Assert.InRange(Math.Abs(scroll.VerticalOffset - manualOffset), 0, 1.0);

                TurnRecord[] d4Turns = BuildTurns(30, "d4");
                vm.ApplySnapshot(LiveTestData.Ready() with
                {
                    ActiveProfile = "diablo4",
                    Profiles =
                    [
                        new ProfileSummary
                        {
                            Key = "diablo4",
                            DisplayName = "Diablo 4",
                            PromptFile = "C:/repo/profiles/d4.md",
                            GearFile = "C:/repo/profiles/d4_gear.md",
                        },
                    ],
                    TurnCount = d4Turns.Length,
                    Turns = d4Turns,
                });
                window.UpdateLayout();
                PumpDispatcher();

                Assert.True(scroll.ScrollableHeight > 0);
                Assert.InRange(scroll.ScrollableHeight - scroll.VerticalOffset, 0, 1.0);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Streaming_token_deltas_do_not_yank_scrolled_up_viewport()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            TurnRecord[] turns = BuildTurns(20);
            turns[^1] = turns[^1] with { Answer = "Start:", Status = "speaking" };
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                State = UiState.Speaking,
                TurnCount = turns.Length,
                Turns = turns,
            });

            var view = new LiveView { DataContext = vm };
            Window window = CreateTestWindow(view, 1100, 620);
            try
            {
                window.Show();
                PumpDispatcher();
                window.UpdateLayout();
                PumpDispatcher();

                ScrollViewer scroll = FindNamed<ScrollViewer>(view, "StreamScroll");
                double manualOffset = 100;
                scroll.ScrollToVerticalOffset(manualOffset);
                window.UpdateLayout();
                PumpDispatcher();
                Assert.InRange(Math.Abs(scroll.VerticalOffset - manualOffset), 0, 1.0);

                double extentBeforeStreaming = scroll.ExtentHeight;
                for (int i = 0; i < 8; i++)
                {
                    vm.ApplyToken(
                        "turn-20",
                        "\n\nParagraph " + i + ": detailed streaming response text to expand turn height significantly.");
                }

                // Wait for MarkdownContentView's 80ms streaming render timer to flush.
                WaitDispatcher(TimeSpan.FromMilliseconds(160));
                window.UpdateLayout();
                PumpDispatcher();

                Assert.True(scroll.ExtentHeight > extentBeforeStreaming);
                Assert.InRange(Math.Abs(scroll.VerticalOffset - manualOffset), 0, 1.0);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static TurnRecord[] BuildTurns(int count, string prefix = "turn")
    {
        return Enumerable.Range(1, count)
            .Select(index => BuildTurn(index, prefix))
            .ToArray();
    }

    private static TurnRecord BuildTurn(int index, string prefix = "turn")
    {
        return LiveTestData.Turn(
            id: $"{prefix}-{index}",
            question: $"Question {index}: what should I upgrade next?",
            answer: $"Answer {index}: prioritize resistance caps, life rolls, and steady movement speed for smoother mapping.",
            status: "done");
    }

    private static Window CreateTestWindow(FrameworkElement content, double width, double height)
    {
        MonitorInfo? secondary = new MonitorLocator()
            .EnumerateMonitors()
            .FirstOrDefault(monitor => !monitor.IsPrimary);
        double left = secondary is not null ? secondary.Left + 40 : -32000;
        double top = secondary is not null ? secondary.Top + 40 : -32000;
        return new Window
        {
            Content = content,
            Width = width,
            Height = height,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = left,
            Top = top,
            ShowInTaskbar = false,
            ShowActivated = false,
        };
    }

    private static void PumpDispatcher()
    {
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void WaitDispatcher(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher.CurrentDispatcher)
        {
            Interval = duration,
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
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
