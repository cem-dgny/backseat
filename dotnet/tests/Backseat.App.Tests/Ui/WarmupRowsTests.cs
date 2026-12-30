using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Backseat.App.Controls.Common;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class WarmupRowsTests
{
    [Fact]
    public void Warmup_row_status_covers_ready_percent_loading_waiting_and_error()
    {
        Assert.Equal("Ready", new WarmupRowViewModel { IsDone = true }.StatusText);
        Assert.Equal("Error", new WarmupRowViewModel { IsFailed = true }.StatusText);
        Assert.Equal("Loading", new WarmupRowViewModel { IsRunning = true }.StatusText);
        Assert.Equal("42%", new WarmupRowViewModel { IsRunning = true, ProgressPercent = 42 }.StatusText);
        Assert.Equal("42%", new WarmupRowViewModel { IsRunning = true, ProgressPercent = 42.4 }.StatusText);
        Assert.Equal("Waiting", new WarmupRowViewModel { IsWaiting = true }.StatusText);
        Assert.Equal("Waiting", new WarmupRowViewModel().StatusText);
    }

    [Fact]
    public void Live_view_model_maps_warmup_steps_in_order_with_statuses()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        var warmup = new WarmupProgress
        {
            Steps =
            [
                new WarmupStepInfo
                {
                    Id = WarmupStepIds.Cuda,
                    Label = "Checking CUDA runtime & cuDNN",
                    Detail = "CUDA 13 / cuDNN 9 checked",
                    State = WarmupStepState.Done,
                },
                new WarmupStepInfo
                {
                    Id = WarmupStepIds.ClientLog,
                    Label = "Watching Client.txt",
                    Detail = "Client.txt start failed",
                    State = WarmupStepState.Failed,
                },
                new WarmupStepInfo
                {
                    Id = WarmupStepIds.Whisper,
                    Label = "Loading Whisper STT",
                    Detail = "Preparing large-v3-turbo",
                    State = WarmupStepState.Running,
                    ProgressPercent = 42,
                },
                new WarmupStepInfo
                {
                    Id = WarmupStepIds.Kokoro,
                    Label = "Loading Kokoro TTS",
                    Detail = "Preparing af_heart",
                    State = WarmupStepState.Running,
                },
                new WarmupStepInfo
                {
                    Id = WarmupStepIds.Agy,
                    Label = "Warming agy session",
                    Detail = "gemini-4-neon-low",
                    State = WarmupStepState.Waiting,
                },
            ],
        };

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Starting,
            Detail = "Checking CUDA runtime & cuDNN",
            Warmup = warmup,
        });

        Assert.Equal(5, vm.WarmupRows.Count);
        Assert.Equal(
            [
                WarmupStepIds.Cuda,
                WarmupStepIds.ClientLog,
                WarmupStepIds.Whisper,
                WarmupStepIds.Kokoro,
                WarmupStepIds.Agy,
            ],
            vm.WarmupRows.Select(row => row.Id));
        Assert.Equal("Checking CUDA runtime & cuDNN", vm.WarmupRows[0].Label);
        Assert.True(vm.WarmupRows[0].IsDone);
        Assert.Equal("Ready", vm.WarmupRows[0].StatusText);
        Assert.True(vm.WarmupRows[1].IsFailed);
        Assert.Equal("Error", vm.WarmupRows[1].StatusText);
        Assert.True(vm.WarmupRows[2].IsRunning);
        Assert.Equal(42, vm.WarmupRows[2].ProgressPercent);
        Assert.Equal("42%", vm.WarmupRows[2].StatusText);
        Assert.True(vm.WarmupRows[3].IsRunning);
        Assert.Null(vm.WarmupRows[3].ProgressPercent);
        Assert.Equal("Loading", vm.WarmupRows[3].StatusText);
        Assert.True(vm.WarmupRows[4].IsWaiting);
        Assert.Equal("Waiting", vm.WarmupRows[4].StatusText);
        Assert.Equal("Checking CUDA runtime & cuDNN", vm.StartingDescription);
    }

    [Fact]
    public void Live_view_model_keeps_fallback_engine_rows_when_warmup_is_null_or_empty()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;

        foreach (WarmupProgress? warmup in new WarmupProgress?[] { null, new WarmupProgress() })
        {
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                State = UiState.Starting,
                Detail = "Loading models",
                Engine = new EngineStatus
                {
                    ClientLogReady = true,
                    SttReady = true,
                    TtsReady = false,
                    LlmReady = false,
                    SttModel = "whisper",
                    TtsVoice = "af_heart",
                },
                Warmup = warmup,
            });

            Assert.Equal(4, vm.WarmupRows.Count);
            Assert.Equal(["Client.txt", "Speech to text", "Text to speech", "Backseat model"], vm.WarmupRows.Select(row => row.Label));
            Assert.Equal(["Ready", "Ready", "Loading", "Waiting"], vm.WarmupRows.Select(row => row.StatusText));
            Assert.Equal("af_heart", vm.WarmupRows[2].Detail);
            Assert.Equal("Warming up agy session", vm.WarmupRows[3].Detail);
        }
    }

    [Fact]
    public void Warmup_rows_update_in_place_across_progress_and_state_changes()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        WarmupProgress Progress(double percent, WarmupStepState whisperState, bool agyDone = false) => new()
        {
            Steps =
            [
                new WarmupStepInfo
                {
                    Id = WarmupStepIds.Cuda,
                    Label = "Checking CUDA runtime & cuDNN",
                    Detail = "CUDA 13 / cuDNN 9 checked",
                    State = WarmupStepState.Done,
                },
                new WarmupStepInfo
                {
                    Id = WarmupStepIds.ClientLog,
                    Label = "Watching Client.txt",
                    Detail = "Tracking zone and character",
                    State = WarmupStepState.Done,
                },
                new WarmupStepInfo
                {
                    Id = WarmupStepIds.Whisper,
                    Label = "Loading Whisper STT",
                    Detail = "Preparing large-v3-turbo",
                    State = whisperState,
                    ProgressPercent = percent,
                },
                new WarmupStepInfo
                {
                    Id = WarmupStepIds.Kokoro,
                    Label = "Loading Kokoro TTS",
                    Detail = "Preparing af_heart",
                    State = WarmupStepState.Waiting,
                },
                new WarmupStepInfo
                {
                    Id = WarmupStepIds.Agy,
                    Label = "Warming agy session",
                    Detail = "gemini-4-neon-low",
                    State = agyDone ? WarmupStepState.Done : WarmupStepState.Waiting,
                },
            ],
        };

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Starting,
            Detail = "Loading Whisper STT",
            Warmup = Progress(42, WarmupStepState.Running),
        });
        WarmupRowViewModel[] rows = vm.WarmupRows.ToArray();
        Assert.Equal(5, rows.Length);
        var changed = new List<string?>();
        rows[2].PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Starting,
            Detail = "Loading Whisper STT",
            Warmup = Progress(43, WarmupStepState.Running),
        });
        Assert.Equal(rows.Length, vm.WarmupRows.Count);
        for (int index = 0; index < rows.Length; index++)
        {
            Assert.Same(rows[index], vm.WarmupRows[index]);
        }

        Assert.Equal(43, rows[2].ProgressPercent);
        Assert.Equal("43%", rows[2].StatusText);
        Assert.Contains(nameof(WarmupRowViewModel.ProgressPercent), changed);
        Assert.Contains(nameof(WarmupRowViewModel.StatusText), changed);

        changed.Clear();
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Starting,
            Detail = "Loading Kokoro TTS",
            Warmup = Progress(100, WarmupStepState.Done, agyDone: true),
        });
        for (int index = 0; index < rows.Length; index++)
        {
            Assert.Same(rows[index], vm.WarmupRows[index]);
        }

        Assert.Equal("Ready", rows[2].StatusText);
        Assert.True(rows[2].IsDone);
        Assert.False(rows[2].IsRunning);
        Assert.Contains(nameof(WarmupRowViewModel.StatusText), changed);
    }

    [Fact]
    public void Warmup_rows_update_in_place_across_fallback_engine_progress()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready() with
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
                TtsVoice = "af_heart",
            },
        });
        WarmupRowViewModel[] rows = vm.WarmupRows.ToArray();
        Assert.Equal(["Ready", "Ready", "Loading", "Waiting"], rows.Select(row => row.StatusText));

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Starting,
            Detail = "Loading models",
            Engine = new EngineStatus
            {
                ClientLogReady = true,
                SttReady = true,
                TtsReady = true,
                LlmReady = false,
                SttModel = "whisper-large-v3-turbo",
                TtsVoice = "af_heart",
            },
        });
        Assert.Equal(rows.Length, vm.WarmupRows.Count);
        for (int index = 0; index < rows.Length; index++)
        {
            Assert.Same(rows[index], vm.WarmupRows[index]);
        }

        Assert.Equal(["Ready", "Ready", "Ready", "Loading"], rows.Select(row => row.StatusText));
    }

    [Fact]
    public void LiveView_starting_renders_warmup_steps_percent_failure_and_no_overflow()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            var warmup = new WarmupProgress
            {
                Steps =
                [
                    new WarmupStepInfo
                    {
                        Id = WarmupStepIds.Cuda,
                        Label = "Checking CUDA runtime & cuDNN",
                        Detail = "CUDA 13 / cuDNN 9 checked",
                        State = WarmupStepState.Done,
                    },
                    new WarmupStepInfo
                    {
                        Id = WarmupStepIds.ClientLog,
                        Label = "Watching Client.txt",
                        Detail = "Client.txt start failed",
                        State = WarmupStepState.Failed,
                    },
                    new WarmupStepInfo
                    {
                        Id = WarmupStepIds.Whisper,
                        Label = "Loading Whisper STT",
                        Detail = "Preparing large-v3-turbo",
                        State = WarmupStepState.Running,
                        ProgressPercent = 42,
                    },
                    new WarmupStepInfo
                    {
                        Id = WarmupStepIds.Kokoro,
                        Label = "Loading Kokoro TTS",
                        Detail = "Preparing af_heart",
                        State = WarmupStepState.Running,
                    },
                    new WarmupStepInfo
                    {
                        Id = WarmupStepIds.Agy,
                        Label = "Warming agy session",
                        Detail = "gemini-4-neon-low",
                        State = WarmupStepState.Waiting,
                    },
                ],
            };
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                State = UiState.Starting,
                Detail = "Checking CUDA runtime & cuDNN",
                Warmup = warmup,
            });
            var view = new LiveView { DataContext = vm };
            Color errorColor = ((SolidColorBrush)view.FindResource("StateErrorBrush")).Color;

            foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
            {
                Layout(view, width, height);

                Assert.Equal(52, FindNamed<Border>(view, "HeaderBorder").ActualHeight);
                Assert.True(view.ActualWidth <= width + 0.5, $"View overflowed at {width}.");
                Assert.True(view.DesiredSize.Width <= width + 0.5, $"Desired width overflowed at {width}.");
                Assert.Equal(
                    Visibility.Collapsed,
                    FindNamed<ScrollViewer>(view, "StreamScroll").ComputedHorizontalScrollBarVisibility);
                AssertNoHorizontalOverflow(view, width);

                string[] texts = FindVisualChildren<TextBlock>(view).Select(block => block.Text).ToArray();
                Assert.Contains("Checking CUDA runtime & cuDNN", texts);
                TextBlock statusText = FindVisualChildren<TextBlock>(view).First(block => block.Text == "42%");
                Assert.Equal(2, Grid.GetColumn(statusText));
                Assert.Equal(HorizontalAlignment.Right, statusText.HorizontalAlignment);
                var statusRow = Assert.IsType<Grid>(VisualTreeHelper.GetParent(statusText));
                Assert.Equal(new GridLength(56), statusRow.ColumnDefinitions[2].Width);
                Assert.Contains("Watching Client.txt", texts);
                Assert.Contains("Loading Whisper STT", texts);
                Assert.Contains("Loading Kokoro TTS", texts);
                Assert.Contains("Warming agy session", texts);
                Assert.Contains("Ready", texts);
                Assert.Contains("Error", texts);
                Assert.Contains("42%", texts);
                Assert.Contains("Loading", texts);
                Assert.Contains("Waiting", texts);

                IconView[] visibleAlerts = FindVisualChildren<IconView>(view)
                    .Where(icon => icon.Icon == "IconAlert" && icon.Visibility == Visibility.Visible)
                    .ToArray();
                Assert.Contains(
                    visibleAlerts,
                    icon => icon.Foreground is SolidColorBrush brush && brush.Color == errorColor);
                Assert.DoesNotContain(FindVisualChildren<ProgressBar>(view), bar => bar.IsVisible);
            }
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

    private static void AssertNoHorizontalOverflow(FrameworkElement root, double width)
    {
        foreach (FrameworkElement element in FindVisualChildren<FrameworkElement>(root))
        {
            if (!element.IsVisible || element.ActualWidth <= 0 || element.ActualHeight <= 0)
            {
                continue;
            }

            Rect bounds;
            try
            {
                bounds = element.TransformToAncestor(root)
                    .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            Assert.True(
                bounds.Right <= width + 1.0,
                $"{element.GetType().Name} overflowed at width {width}: right {bounds.Right}.");
            Assert.True(
                bounds.Left >= -1.0,
                $"{element.GetType().Name} underflowed at width {width}: left {bounds.Left}.");
        }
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
