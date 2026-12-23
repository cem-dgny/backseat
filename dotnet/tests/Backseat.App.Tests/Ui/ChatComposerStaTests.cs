using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Backseat.App.Controls.Common;
using Backseat.App.Controls.Live;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class ChatComposerStaTests
{
    private const string SampleItem = "Item Class: Wands\nRarity: Rare\nBrimstone Weaver\nOmen Wand";

    [Fact]
    public void ChatComposerControl_renders_auto_grow_input_placeholder_and_action_bar()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            vm.ApplySnapshot(LiveTestData.Ready());
            var control = new ChatComposerControl { DataContext = vm };
            Layout(control, 528, 220);

            Assert.Equal("ChatComposer", AutomationProperties.GetAutomationId(control));
            TextBox box = FindNamed<TextBox>(control, "ComposerBox");
            Assert.Equal("ComposerBox", AutomationProperties.GetAutomationId(box));
            Assert.Equal("Message composer", AutomationProperties.GetName(box));
            Assert.Equal(44.0, box.MinHeight);
            Assert.Equal(96.0, box.MaxHeight);
            Assert.True(double.IsNaN(box.Height));
            Assert.Equal(44.0, box.ActualHeight, 0.5);
            Assert.True(box.AcceptsReturn);
            Assert.Equal(TextWrapping.Wrap, box.TextWrapping);
            Assert.Equal(ScrollBarVisibility.Auto, box.VerticalScrollBarVisibility);
            Assert.Equal(ScrollBarVisibility.Disabled, box.HorizontalScrollBarVisibility);

            TextBlock placeholder = FindVisualChildren<TextBlock>(control)
                .Single(block => block.Text == "Type a message...");
            Assert.Equal(Visibility.Visible, placeholder.Visibility);

            Button screen = FindButton(control, "Attach screen");
            Button clipboard = FindButton(control, "Attach clipboard");
            Button speak = FindButton(control, "Speak typed replies");
            Button send = FindButton(control, "Send message");
            Assert.NotNull(screen.Command);
            Assert.NotNull(clipboard.Command);
            Assert.NotNull(speak.Command);
            Assert.NotNull(send.Command);
            Assert.Equal("SendMessageButton", AutomationProperties.GetAutomationId(send));
            Assert.Equal("Send (Enter)", send.ToolTip?.ToString());
            Assert.Equal("Speak typed replies", speak.ToolTip?.ToString());
            Assert.Equal("Speak typed replies", AutomationProperties.GetName(speak));
            Assert.DoesNotContain(
                FindVisualChildren<TextBlock>(control),
                block => block.Text == "Speak replies");
            Assert.False(send.IsEnabled);
            Assert.Contains(FindVisualChildren<IconView>(screen), icon => icon.Icon == "IconScreen");
            Assert.Contains(FindVisualChildren<IconView>(clipboard), icon => icon.Icon == "IconClipboard");
            Assert.Contains(FindVisualChildren<IconView>(speak), icon => icon.Icon == "IconSpeakerMuted");
            Assert.Contains(FindVisualChildren<IconView>(send), icon => icon.Icon == "IconSend");
            Assert.True(control.DesiredSize.Width <= 528.5);

            double baselineHeight = control.ActualHeight;
            vm.ComposerText = "hello";
            Layout(control, 528, 220);
            Assert.Equal(Visibility.Collapsed, placeholder.Visibility);
            Assert.True(send.IsEnabled);
            Assert.Equal("hello", box.Text);
            Assert.Equal(baselineHeight, control.ActualHeight, 0.5);

            vm.ComposerText = "line one\nline two\nline three\nline four\nline five";
            Layout(control, 528, 300);
            Assert.True(box.ActualHeight > 44.0, $"Composer did not grow: {box.ActualHeight}");
            Assert.True(box.ActualHeight <= 96.0 + 0.5, $"Composer exceeded MaxHeight: {box.ActualHeight}");
        });
    }

    [Fact]
    public void ChatComposerControl_key_handling_enter_shift_enter_ime_and_smart_paste()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            vm.ApplySnapshot(LiveTestData.Ready());
            var control = new ChatComposerControl { DataContext = vm };
            Layout(control, 528, 220);
            TextBox box = FindNamed<TextBox>(control, "ComposerBox");

            harness.Orchestrator.OnSubmitText = (_, _) => Task.FromResult(true);
            vm.ComposerText = "draft";
            box.CaretIndex = 2;

            Assert.False(control.HandleComposerKey(Key.ImeProcessed, ModifierKeys.None));
            Assert.False(control.HandleComposerKey(Key.Enter, ModifierKeys.Shift));
            Assert.False(control.HandleComposerKey(Key.Enter, ModifierKeys.Control));
            Assert.False(control.HandleComposerKey(Key.Enter, ModifierKeys.Alt));
            Assert.Empty(harness.Orchestrator.SubmitTextCalls);
            Assert.Equal("draft", vm.ComposerText);

            Assert.True(control.HandleComposerKey(Key.Enter, ModifierKeys.None));
            Assert.Equal(("draft", false), Assert.Single(harness.Orchestrator.SubmitTextCalls));
            Assert.Equal(string.Empty, vm.ComposerText);

            vm.ComposerText = "AB";
            box.CaretIndex = 1;
            harness.Clipboard.Text = "XY";
            Assert.True(control.HandleComposerKey(Key.V, ModifierKeys.Control));
            Assert.Equal("AXYB", vm.ComposerText);
            Assert.Equal(3, box.CaretIndex);
            Assert.Equal(1, harness.Orchestrator.StageImageCalls);

            string rawItem = SampleItem;
            vm.ComposerText = "pre-";
            box.CaretIndex = 4;
            harness.Clipboard.Text = rawItem;
            Assert.True(control.HandleComposerKey(Key.V, ModifierKeys.Control | ModifierKeys.Shift));
            Assert.Equal("pre-" + rawItem, vm.ComposerText);
            Assert.Empty(harness.Orchestrator.StagedTexts);
            Assert.Empty(harness.Orchestrator.ActionEvents);

            harness.Toasts.Clear();
            vm.ComposerText = "keep item draft";
            harness.Clipboard.Text = rawItem;
            Assert.True(control.HandleComposerKey(Key.V, ModifierKeys.Control));
            Assert.Equal("keep item draft", vm.ComposerText);
            Assert.Equal(rawItem, Assert.Single(harness.Orchestrator.StagedTexts));
            Assert.Equal("Staged item: Brimstone Weaver", harness.Toasts.Toasts.Last().Message);

            harness.Toasts.Clear();
            vm.ComposerText = "keep image draft";
            harness.Clipboard.Text = null;
            harness.Orchestrator.OnStageImage = () => Task.FromResult(true);
            Assert.True(control.HandleComposerKey(Key.V, ModifierKeys.Control));
            Assert.Equal("keep image draft", vm.ComposerText);
            Assert.Equal("Staged clipboard image", harness.Toasts.Toasts.Last().Message);

            harness.Orchestrator.OnStageImage = () => Task.FromResult(false);
            vm.ComposerText = string.Empty;
            box.CaretIndex = 0;
            harness.Clipboard.Text = "menu paste";
            control.RoutePaste(ModifierKeys.Control);
            Assert.Equal("menu paste", vm.ComposerText);

            vm.ComposerText = string.Empty;
            box.CaretIndex = 0;
            harness.Clipboard.Text = rawItem;
            control.RoutePaste(ModifierKeys.Control | ModifierKeys.Shift);
            Assert.Equal(rawItem, vm.ComposerText);
        });
    }

    [Fact]
    public void ChatComposerControl_paste_replaces_selected_text_range()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            vm.ApplySnapshot(LiveTestData.Ready());
            var control = new ChatComposerControl { DataContext = vm };
            Layout(control, 528, 220);
            TextBox box = FindNamed<TextBox>(control, "ComposerBox");

            vm.ComposerText = "hello world";
            Layout(control, 528, 220);
            box.Select(6, 5);
            Assert.Equal(6, box.SelectionStart);
            Assert.Equal(5, box.SelectionLength);

            harness.Clipboard.Text = "there";
            control.RoutePaste(ModifierKeys.Control | ModifierKeys.Shift);

            Assert.Equal("hello there", vm.ComposerText);
            Assert.Equal("hello there", box.Text);
            Assert.Equal(11, box.CaretIndex);
            Assert.Equal(0, box.SelectionLength);

            box.CaretIndex = 5;
            box.Select(5, 0);
            harness.Clipboard.Text = ",";
            control.RoutePaste(ModifierKeys.Control | ModifierKeys.Shift);
            Assert.Equal("hello, there", vm.ComposerText);
            Assert.Equal(6, box.CaretIndex);
        });
    }

    [Fact]
    public void ChatComposerControl_speak_toggle_style_follows_snapshot_and_command_toggles()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            vm.ApplySnapshot(LiveTestData.Ready());
            var control = new ChatComposerControl { DataContext = vm };
            Layout(control, 528, 220);
            Application app = Application.Current ?? throw new InvalidOperationException("Application not initialised.");
            Color tint = ((SolidColorBrush)app.FindResource("AccentTintBrush")).Color;
            Color accent = ((SolidColorBrush)app.FindResource("AccentBrush")).Color;
            Button speak = FindButton(control, "Speak typed replies");

            Assert.NotEqual(tint, ((SolidColorBrush)speak.Background).Color);
            Assert.Equal("IconSpeakerMuted", Assert.Single(FindVisualChildren<IconView>(speak)).Icon);
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                Ui = new UiSettingsView { SpeakTypedReplies = true },
            });
            Layout(control, 528, 220);
            Assert.Equal(tint, ((SolidColorBrush)speak.Background).Color);
            Assert.Equal(accent, ((SolidColorBrush)speak.Foreground).Color);
            Assert.Equal("IconSpeaker", Assert.Single(FindVisualChildren<IconView>(speak)).Icon);

            speak.Command!.Execute(null);
            Assert.False(vm.SpeakTypedReplies);
            Layout(control, 528, 220);
            Assert.NotEqual(tint, ((SolidColorBrush)speak.Background).Color);
            Assert.Equal("IconSpeakerMuted", Assert.Single(FindVisualChildren<IconView>(speak)).Icon);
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
}
