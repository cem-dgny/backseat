using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Backseat.App.Controls.Common;
using Backseat.App.Controls.Live;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class StatusDockControlStaTests
{
    [Fact]
    public void Status_dock_mute_button_reflects_state_tooltip_icon_and_command()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                int muteCalls = 0;
                var dock = new StatusDockControl
                {
                    State = UiState.Ready,
                    ToggleMuteCommand = new RelayCommand(() => muteCalls++),
                    StopSpeakingCommand = new RelayCommand(() => { }),
                    ResetSessionCommand = new RelayCommand(() => { }),
                };
                Layout(dock, 224, 120);

                Assert.False(dock.IsTtsMuted);
                Assert.Equal("IconSpeaker", dock.MuteIcon);
                Assert.Equal("Mute voice", dock.MuteTooltip);
                Button mute = FindButton(dock, "Mute voice");
                Assert.Equal("Mute voice", mute.ToolTip);
                Assert.Equal(32, mute.ActualWidth, 0.5);
                Assert.Equal(32, mute.ActualHeight, 0.5);
                Assert.Same(dock.FindResource("IconButtonStyle"), mute.Style);
                IconView icon = Assert.IsType<IconView>(mute.Content);
                Assert.Equal("IconSpeaker", icon.Icon);
                Assert.Equal(14, icon.Width, 0.5);
                Assert.Same(
                    Application.Current!.FindResource("IconSpeaker"),
                    Assert.IsType<Path>(icon.FindName("Glyph")).Data);

                mute.Command!.Execute(null);
                Assert.Equal(1, muteCalls);

                dock.IsTtsMuted = true;
                Layout(dock, 224, 120);

                Assert.True(dock.IsTtsMuted);
                Assert.Equal("IconSpeakerMuted", dock.MuteIcon);
                Assert.Equal("Unmute voice", dock.MuteTooltip);
                Button unmute = FindButton(dock, "Unmute voice");
                Assert.Same(mute, unmute);
                Assert.Equal("Unmute voice", unmute.ToolTip);
                Assert.Equal("Unmute voice", AutomationProperties.GetName(unmute));
                IconView mutedIcon = Assert.IsType<IconView>(unmute.Content);
                Assert.Equal("IconSpeakerMuted", mutedIcon.Icon);
                Assert.Same(
                    Application.Current.FindResource("IconSpeakerMuted"),
                    Assert.IsType<Path>(mutedIcon.FindName("Glyph")).Data);

                unmute.Command!.Execute(null);
                Assert.Equal(2, muteCalls);

                dock.IsTtsMuted = false;
                Layout(dock, 224, 120);
                Button restore = FindButton(dock, "Mute voice");
                Assert.Same(mute, restore);
                Assert.Same(
                    Application.Current.FindResource("IconSpeaker"),
                    Assert.IsType<Path>(Assert.IsType<IconView>(restore.Content).FindName("Glyph")).Data);
            });
        });
    }

    [Fact]
    public void Status_dock_mute_button_keeps_fixed_geometry_across_widths_states_and_mute_toggles()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                int resetCalls = 0;
                var dock = new StatusDockControl
                {
                    State = UiState.Ready,
                    Detail = "Hold F9 or F10",
                    ToggleMuteCommand = new RelayCommand(() => { }),
                    StopSpeakingCommand = new RelayCommand(() => { }),
                    ResetSessionCommand = new RelayCommand(() => resetCalls++),
                };

                foreach ((double width, double height) in new[] { (224, 120), (180, 120), (560, 96) })
                {
                    Layout(dock, width, height);

                    Button mute = FindButton(dock, "Mute voice");
                    Button stop = FindButton(dock, "Stop speaking");
                    Rect muteBounds = Bounds(dock, mute);
                    Rect stopBounds = Bounds(dock, stop);

                    foreach (Button button in new[] { mute, stop })
                    {
                        Assert.Equal(32, button.ActualWidth, 0.5);
                        Assert.Equal(32, button.ActualHeight, 0.5);
                    }

                    Assert.True(muteBounds.Right <= stopBounds.Left + 0.5, $"Mute was not before stop at width {width}.");
                    Assert.True(muteBounds.Left >= -0.5, $"Mute underflowed at width {width}.");
                    Assert.True(stopBounds.Right <= width + 0.5, $"Actions overflowed at width {width}.");
                    Assert.DoesNotContain(
                        FindVisualChildren<Button>(dock),
                        button => AutomationProperties.GetName(button) == "New chat");
                    AssertNoHorizontalOverflow(dock, width);

                    dock.IsTtsMuted = true;
                    Layout(dock, width, height);
                    Button muted = FindButton(dock, "Unmute voice");
                    Assert.Same(mute, muted);
                    Assert.Equal(muteBounds, Bounds(dock, muted));
                    Assert.Equal(stopBounds, Bounds(dock, stop));

                    dock.State = UiState.Speaking;
                    Layout(dock, width, height);
                    Assert.True(stop.IsEnabled);
                    Assert.Equal(stopBounds, Bounds(dock, stop));
                    Assert.Equal(muteBounds, Bounds(dock, muted));

                    dock.State = UiState.Thinking;
                    Layout(dock, width, height);
                    Assert.True(stop.IsEnabled);
                    Assert.Equal(muteBounds, Bounds(dock, muted));

                    dock.State = UiState.Listening;
                    dock.IsTtsMuted = false;
                    Layout(dock, width, height);
                    Assert.False(stop.IsEnabled);
                    Assert.Equal(muteBounds, Bounds(dock, mute));
                    Assert.Equal(stopBounds, Bounds(dock, stop));
                }

                Assert.Equal(0, resetCalls);
            });
        });
    }

    [Fact]
    public void Status_dock_mute_button_without_command_keeps_existing_stop_behavior_and_no_new_chat_button()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                int stopCalls = 0;
                int resetCalls = 0;
                var dock = new StatusDockControl
                {
                    State = UiState.Speaking,
                    StopSpeakingCommand = new RelayCommand(() => stopCalls++),
                    ResetSessionCommand = new RelayCommand(() => resetCalls++),
                    StopSpeakingTooltip = "Stop speaking (CTRL+SHIFT+X)",
                    NewChatTooltip = "New chat (CTRL+SHIFT+R)",
                };
                Layout(dock, 224, 120);

                Button mute = FindButton(dock, "Mute voice");
                Assert.Null(mute.Command);
                Assert.Null(dock.ToggleMuteCommand);

                Button stop = FindButton(dock, "Stop speaking");
                Assert.True(stop.IsEnabled);
                Assert.Equal("Stop speaking (CTRL+SHIFT+X)", stop.ToolTip);
                Assert.DoesNotContain(
                    FindVisualChildren<Button>(dock),
                    button => AutomationProperties.GetName(button) == "New chat");
                Assert.NotNull(dock.ResetSessionCommand);

                stop.Command!.Execute(null);
                Assert.Equal(1, stopCalls);
                Assert.Equal(0, resetCalls);
            });
        });
    }

    private static Rect Bounds(FrameworkElement ancestor, FrameworkElement element)
    {
        return element.TransformToAncestor(ancestor)
            .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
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

    private static Button FindButton(FrameworkElement root, string automationName)
    {
        return FindVisualChildren<Button>(root)
            .FirstOrDefault(button => string.Equals(
                AutomationProperties.GetName(button),
                automationName,
                StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"Button '{automationName}' was not found.");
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
                bounds = element.TransformToAncestor(root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            string detail = element is TextBlock textBlock ? $" text='{textBlock.Text}'" : string.Empty;
            Assert.True(
                bounds.Right <= width + 1.0,
                $"{element.GetType().Name}{detail} overflowed at width {width}: right {bounds.Right}.");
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
}
