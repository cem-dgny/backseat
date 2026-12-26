using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Backseat.App.Controls.Common;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class CommonControlsTests
{
    [Fact]
    public void IconView_resolves_geometry_and_respects_size()
    {
        RunWithBindingTrace(() =>
        {
            var view = new IconView
            {
                Icon = "IconLive",
                Size = 20,
                Foreground = LookupBrush("AccentBrush"),
            };

            Layout(view, 60, 60);

            Assert.Equal(20, view.Width);
            Assert.Equal(20, view.Height);
            Path? glyph = view.FindName("Glyph") as Path;
            Assert.NotNull(glyph);
            Assert.NotNull(glyph.Data);

            view.Icon = "live";
            Assert.NotNull(glyph.Data);
        });
    }

    [Fact]
    public void KeycapBadge_renders_monospace_text_without_binding_errors()
    {
        RunWithBindingTrace(() =>
        {
            var keycap = new KeycapBadge { Text = "F9" };
            Layout(keycap, 120, 40);

            Assert.True(keycap.ActualWidth > 0);
            Assert.True(keycap.ActualHeight >= 20);
            Assert.Equal("F9", AutomationProperties.GetName(keycap));
        });
    }

    [Fact]
    public void StateDot_tracks_ui_state_and_size()
    {
        RunWithBindingTrace(() =>
        {
            var dot = new StateDot { State = UiState.Listening, Size = 10 };
            Layout(dot, 40, 40);

            Assert.Equal(10, dot.ActualWidth);
            Assert.Equal(10, dot.ActualHeight);
            var ellipse = Assert.IsType<Ellipse>(dot.Content);
            var brush = Assert.IsType<SolidColorBrush>(ellipse.Fill);
            Assert.Equal((Color)ColorConverter.ConvertFromString("#f27468")!, brush.Color);

            dot.State = UiState.Error;
            Assert.Equal((Color)ColorConverter.ConvertFromString("#f47179")!, Assert.IsType<SolidColorBrush>(ellipse.Fill).Color);
        });
    }

    [Fact]
    public void EmptyStateCard_renders_content_and_action_command()
    {
        RunWithBindingTrace(() =>
        {
            bool invoked = false;
            var card = new EmptyStateCard
            {
                Icon = "IconGuides",
                Title = "No build guides yet",
                Message = "Add a guide or paste Markdown to get started.",
                ActionText = "Add guide",
                ActionCommand = new RelayCommand(() => invoked = true),
            };

            Layout(card, 420, 320);

            Assert.True(card.ActualWidth > 0);
            Assert.True(card.ActualHeight > 0);
            Button? button = FindVisualChild<Button>(card);
            Assert.NotNull(button);
            Assert.Equal("Add guide", button.Content);
            Assert.Equal(Visibility.Visible, button.Visibility);
            Assert.NotNull(button.Command);
            button.Command.Execute(null);
            Assert.True(invoked);
        });
    }

    [Fact]
    public void EmptyStateCard_hides_action_button_when_action_text_is_empty()
    {
        RunWithBindingTrace(() =>
        {
            var card = new EmptyStateCard
            {
                Title = "Nothing here",
                Message = "Check back later.",
            };

            Layout(card, 420, 320);

            Button? button = FindVisualChild<Button>(card);
            Assert.NotNull(button);
            Assert.Equal(Visibility.Collapsed, button.Visibility);
        });
    }

    [Fact]
    public void ErrorBanner_renders_message_and_action_and_collapses_empty_fields()
    {
        RunWithBindingTrace(() =>
        {
            bool invoked = false;
            var banner = new ErrorBanner
            {
                Title = "Could not load settings",
                Message = "The config file could not be parsed.",
                ActionText = "Retry",
                ActionCommand = new RelayCommand(() => invoked = true),
            };

            Layout(banner, 480, 120);

            Assert.True(banner.ActualHeight > 0);
            Button? button = FindVisualChild<Button>(banner);
            Assert.NotNull(button);
            Assert.Equal(Visibility.Visible, button.Visibility);
            button.Command.Execute(null);
            Assert.True(invoked);

            var emptyBanner = new ErrorBanner { Title = "Only a title" };
            Layout(emptyBanner, 480, 120);
            Assert.True(emptyBanner.ActualHeight > 0);
            Button? hidden = FindVisualChild<Button>(emptyBanner);
            Assert.NotNull(hidden);
            Assert.Equal(Visibility.Collapsed, hidden.Visibility);
        });
    }

    [Fact]
    public void ToastHost_renders_toast_items_and_dismisses_through_command()
    {
        RunWithBindingTrace(() =>
        {
            using var service = new ToastService(new ImmediateUiDispatcher());
            var host = new ToastHost { ItemsSource = service.Toasts };
            Layout(host, 520, 120);
            Assert.Empty(service.Toasts);

            service.ShowError("Could not save settings: permission denied");
            Layout(host, 520, 120);

            var items = (ItemsControl?)host.FindName("ToastItems");
            Assert.NotNull(items);
            Assert.Single(items.Items);
            Assert.True(host.ActualHeight > 0);

            Button? dismiss = FindVisualChild<Button>(host);
            Assert.NotNull(dismiss);
            Assert.Equal("Dismiss notification", AutomationProperties.GetName(dismiss));
            Assert.NotNull(dismiss.Command);
            dismiss.Command.Execute(null);
            Assert.Empty(service.Toasts);
        });
    }

    [Fact]
    public void Theme_input_styles_apply_without_binding_errors()
    {
        RunWithBindingTrace(() =>
        {
            var panel = new StackPanel();
            panel.Children.Add(new ComboBox
            {
                Style = (Style)Application.Current!.FindResource("DarkComboBoxStyle"),
                ItemsSource = new[] { "Default", "Headset" },
                SelectedIndex = 0,
            });
            panel.Children.Add(new TextBox
            {
                Style = (Style)Application.Current.FindResource("DarkTextBoxStyle"),
                Text = "gemini-4-neon-low",
            });
            panel.Children.Add(new TextBox
            {
                Style = (Style)Application.Current.FindResource("DarkMultilineTextBoxStyle"),
                Text = "Paste your build guide markdown here...",
            });
            panel.Children.Add(new CheckBox
            {
                Style = (Style)Application.Current.FindResource("DarkToggleSwitchStyle"),
                Content = "Chimes enabled",
                IsChecked = true,
            });
            panel.Children.Add(new Slider
            {
                Style = (Style)Application.Current.FindResource("DarkSliderStyle"),
                Minimum = 0,
                Maximum = 100,
                Value = 35,
            });
            panel.Children.Add(new Button
            {
                Style = (Style)Application.Current.FindResource("PrimaryButtonStyle"),
                Content = "Save changes",
            });

            Layout(panel, 480, 400);

            Assert.True(panel.DesiredSize.Width > 0);
            Assert.True(panel.DesiredSize.Height > 0);
        });
    }

    private static Brush LookupBrush(string key)
    {
        return (Brush)Application.Current!.FindResource(key);
    }

    private static void Layout(FrameworkElement element, double width, double height)
    {
        element.ApplyTemplate();
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
    }

    private static T? FindVisualChild<T>(DependencyObject root)
        where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T typed)
            {
                return typed;
            }

            T? nested = FindVisualChild<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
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
