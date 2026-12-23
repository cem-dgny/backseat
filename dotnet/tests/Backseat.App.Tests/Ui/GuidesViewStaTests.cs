using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Backseat.App.Controls.Guides;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class GuidesViewStaTests
{
    private const string PreviewMarkdown = """
# Path of Exile 2 Copilot Profile

## Act 1
### Gear
- **Weapon**: Rare wand with +1 to all Spell Skill Gems and high cast speed
- **Boots**: 25% movement speed, high energy shield, and resistances

A long paragraph that should wrap cleanly inside the stage card at compact widths without causing horizontal overflow.
""";

    private const string SecondActMarkdown = """
## Act 2
### Skills
- **Bonestorm**: Use on bosses for single target damage
""";

    [Theory]
    [InlineData(1280, 800, "preview")]
    [InlineData(560, 800, "preview")]
    [InlineData(1280, 800, "empty")]
    [InlineData(560, 800, "empty")]
    [InlineData(1280, 800, "add")]
    [InlineData(560, 800, "add")]
    [InlineData(1280, 800, "editor")]
    [InlineData(560, 800, "editor")]
    public void GuidesView_renders_modes_without_binding_errors_or_horizontal_overflow(
        int width,
        int height,
        string mode)
    {
        RunOnStaWithBindingTrace(() =>
        {
            using var toasts = CreateToastService();
            GuidesViewModel viewModel = CreateViewModel(mode, toasts);
            var view = new GuidesView { DataContext = viewModel };

            byte[] png = VisualFixture.RenderPng(view, width, height);
            Assert.NotEmpty(png);

            FrameworkElement? header = FindByName<FrameworkElement>(view, "HeaderBorder");
            Assert.NotNull(header);
            Assert.Equal(52, header!.ActualHeight, 1);

            AssertNoHorizontalOverflow(view, width);

            switch (mode)
            {
                case "preview":
                    Assert.True(IsEffectivelyVisible(GetRequired(view, "StagePreview")));
                    var stageControl = (GuideStagePreviewControl)GetRequired(view, "StagePreview");
                    var stageList = (ListBox)GetRequired(stageControl, "StageList");
                    Assert.Equal(2, stageList.Items.Count);
                    Assert.True(HasVisibleText(view, "Act 1 Starter"));
                    Assert.True(HasVisibleText(view, "Weapon"));
                    break;
                case "empty":
                    Assert.True(HasVisibleText(view, "No build guide active"));
                    Assert.True(HasVisibleText(view, "Add build guide"));
                    break;
                case "add":
                    Assert.True(IsEffectivelyVisible(GetRequired(view, "GuideImportPanel")));
                    Assert.True(HasVisibleText(view, "Add build guide"));
                    Assert.True(HasVisibleText(view, "storm-weaver.build"));
                    Assert.True(HasVisibleText(view, "Save & Activate"));
                    break;
                case "editor":
                    Assert.True(IsEffectivelyVisible(GetRequired(view, "EditorControl")));
                    var editor = (GuideMarkdownEditorControl)GetRequired(view, "EditorControl");
                    var textBox = (TextBox)GetRequired(editor, "EditorTextBox");
                    Assert.Equal(viewModel.Draft, textBox.Text);
                    Assert.True(HasVisibleText(view, "Changes apply on the next new chat."));
                    Assert.True(HasVisibleText(view, "Save"));
                    Assert.True(HasVisibleText(view, "Revert"));
                    break;
            }
        });
    }

    [Theory]
    [InlineData(1280, 800)]
    [InlineData(560, 800)]
    public void GuidesView_embedded_without_header_hides_page_title_and_avoids_overflow(int width, int height)
    {
        RunOnStaWithBindingTrace(() =>
        {
            using var toasts = CreateToastService();
            GuidesViewModel viewModel = CreateViewModel("preview", toasts);
            var view = new GuidesView { DataContext = viewModel, ShowHeader = false };

            byte[] png = VisualFixture.RenderPng(view, width, height);
            Assert.NotEmpty(png);

            FrameworkElement? title = FindByName<FrameworkElement>(view, "HeaderTitle");
            Assert.NotNull(title);
            Assert.Equal(Visibility.Collapsed, title!.Visibility);
            FrameworkElement? icon = FindByName<FrameworkElement>(view, "HeaderIcon");
            Assert.NotNull(icon);
            Assert.Equal(Visibility.Collapsed, icon!.Visibility);
            FrameworkElement? meta = FindByName<FrameworkElement>(view, "HeaderMetaText");
            Assert.NotNull(meta);
            Assert.Equal(Visibility.Collapsed, meta!.Visibility);
            FrameworkElement? header = FindByName<FrameworkElement>(view, "HeaderBorder");
            Assert.NotNull(header);
            Assert.True(header!.ActualHeight < 52);
            Assert.False(HasVisibleText(view, "profiles/poe2.md"));
            Assert.True(HasVisibleText(view, "Active build guide"));
            AssertNoHorizontalOverflow(view, width);
        });
    }

    [Fact]
    public void Remove_confirmation_header_fits_at_compact_width_without_overflow()
    {
        RunOnStaWithBindingTrace(() =>
        {
            using var toasts = CreateToastService();
            GuidesViewModel viewModel = CreateViewModel("preview", toasts);
            viewModel.RequestRemoveCommand.Execute(null);
            Assert.True(viewModel.IsRemoveConfirming);

            var view = new GuidesView { DataContext = viewModel };
            VisualFixture.RenderPng(view, 560, 800);

            Assert.True(HasVisibleText(view, "Confirm remove"));
            Assert.True(HasVisibleText(view, "Cancel"));
            AssertNoHorizontalOverflow(view, 560);
        });
    }

    [Fact]
    public void Guides_without_active_guide_render_activation_empty_state_at_compact_width()
    {
        RunOnStaWithBindingTrace(() =>
        {
            using var toasts = CreateToastService();
            var profiles = new StaticProfileService(key => MakeDocument(key, PreviewMarkdown));
            var guides = new StaticGuideService([MakeGuide("g1", "Starter"), MakeGuide("g2", "Endgame")]);
            var viewModel = new GuidesViewModel(new ImmediateUiDispatcher(), toasts, profiles, guides);
            viewModel.SetActiveProfile("poe2");
            viewModel.EnsureLoadedAsync().GetAwaiter().GetResult();

            var view = new GuidesView { DataContext = viewModel };
            VisualFixture.RenderPng(view, 560, 800);

            Assert.True(HasVisibleText(view, "No build guide active"));
            Assert.True(HasVisibleText(view, "Choose a saved build guide above to activate it."));
            AssertNoHorizontalOverflow(view, 560);
        });
    }

    [Fact]
    public void Guide_list_failure_renders_banner_and_legacy_preview_at_compact_width()
    {
        RunOnStaWithBindingTrace(() =>
        {
            using var toasts = CreateToastService();
            var profiles = new StaticProfileService(key => MakeDocument(key, PreviewMarkdown));
            var guides = new StaticGuideService([]);
            guides.ListException = new IOException("index corrupt");
            var viewModel = new GuidesViewModel(new ImmediateUiDispatcher(), toasts, profiles, guides);
            viewModel.SetActiveProfile("poe2");
            viewModel.EnsureLoadedAsync().GetAwaiter().GetResult();

            var view = new GuidesView { DataContext = viewModel };
            VisualFixture.RenderPng(view, 560, 800);

            Assert.True(HasVisibleText(view, "Could not load saved build guides: index corrupt"));
            Assert.True(IsEffectivelyVisible(GetRequired(view, "StagePreview")));
            AssertNoHorizontalOverflow(view, 560);
        });
    }

    [Fact]
    public void Document_load_failure_renders_error_state_with_retry_at_compact_width()
    {
        RunOnStaWithBindingTrace(() =>
        {
            using var toasts = CreateToastService();
            var profiles = new StaticProfileService(_ => throw new IOException("Profile file missing"));
            var guides = new StaticGuideService([]);
            var viewModel = new GuidesViewModel(new ImmediateUiDispatcher(), toasts, profiles, guides);
            viewModel.SetActiveProfile("poe2");
            viewModel.EnsureLoadedAsync().GetAwaiter().GetResult();

            var view = new GuidesView { DataContext = viewModel };
            VisualFixture.RenderPng(view, 560, 800);

            Assert.True(HasVisibleText(view, "Could not load build guide"));
            Assert.True(HasVisibleText(view, "Profile file missing"));
            Assert.True(HasVisibleText(view, "Retry"));
            AssertNoHorizontalOverflow(view, 560);
        });
    }

    [Fact]
    public void Stage_pills_support_keyboard_left_right_home_end_navigation()
    {
        RunOnStaWithBindingTrace(() =>
        {
            using var toasts = CreateToastService();
            string markdown = PreviewMarkdown + "\n" + SecondActMarkdown + "\n## Act 3\n### Notes\n- Final notes\n";
            var profiles = new StaticProfileService(key => MakeDocument(key, markdown));
            var guides = new StaticGuideService([MakeGuide("g1", "Act 1 Starter", active: true)]);
            var viewModel = new GuidesViewModel(new ImmediateUiDispatcher(), toasts, profiles, guides);
            viewModel.SetActiveProfile("poe2");
            viewModel.EnsureLoadedAsync().GetAwaiter().GetResult();

            var view = new GuidesView { DataContext = viewModel };
            VisualFixture.RenderPng(view, 1280, 800);

            var stageControl = (GuideStagePreviewControl)GetRequired(view, "StagePreview");
            var stageList = (ListBox)GetRequired(stageControl, "StageList");
            Assert.Equal(["Act 1", "Act 2", "Act 3"], viewModel.Stages.Select(stage => stage.Title).ToArray());
            Assert.Equal(0, stageList.SelectedIndex);

            Assert.True(stageControl.HandleStageKey(Key.Right));
            Assert.Equal(1, stageList.SelectedIndex);
            Assert.Equal("Act 2", viewModel.SelectedStage?.Title);

            Assert.True(stageControl.HandleStageKey(Key.Right));
            Assert.Equal(2, stageList.SelectedIndex);
            Assert.Equal("Act 3", viewModel.SelectedStage?.Title);

            Assert.True(stageControl.HandleStageKey(Key.Right));
            Assert.Equal(0, stageList.SelectedIndex);
            Assert.Equal("Act 1", viewModel.SelectedStage?.Title);

            Assert.True(stageControl.HandleStageKey(Key.End));
            Assert.Equal(2, stageList.SelectedIndex);
            Assert.Equal("Act 3", viewModel.SelectedStage?.Title);

            Assert.True(stageControl.HandleStageKey(Key.Home));
            Assert.Equal(0, stageList.SelectedIndex);
            Assert.Equal("Act 1", viewModel.SelectedStage?.Title);

            Assert.True(stageControl.HandleStageKey(Key.Left));
            Assert.Equal(2, stageList.SelectedIndex);
            Assert.Equal("Act 3", viewModel.SelectedStage?.Title);

            Assert.False(stageControl.HandleStageKey(Key.A));
        });
    }

    private static GuidesViewModel CreateViewModel(string mode, ToastService toasts)
    {
        var profiles = new StaticProfileService(key => MakeDocument(
            key,
            mode == "empty" ? "" : PreviewMarkdown + "\n" + SecondActMarkdown));
        List<GuideSummary> guideList = mode == "empty"
            ? []
            : [MakeGuide("g1", "Act 1 Starter", active: true, source: "profiles/poe2.md", size: 1024), MakeGuide("g2", "Endgame")];
        var guides = new StaticGuideService(guideList);
        if (mode == "legacy")
        {
            guides.ListException = new IOException("index corrupt");
        }

        var pickerFiles = new List<GuideFileAttachment>
        {
            new("storm-weaver.build", "## Storm Weaver\n- Arcane Surge"),
            new("notes.md", "# Notes\n- Keep mana"),
        };
        var viewModel = new GuidesViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            profiles,
            guides,
            () => pickerFiles);
        viewModel.SetActiveProfile("poe2");
        viewModel.EnsureLoadedAsync().GetAwaiter().GetResult();

        switch (mode)
        {
            case "add":
                viewModel.OpenAddGuideCommand.Execute(null);
                viewModel.PickGuideFilesCommand.ExecuteAsync().GetAwaiter().GetResult();
                viewModel.GuidePanelName = "Storm Weaver";
                viewModel.GuidePanelNotes = "## Storm Weaver\n- Arcane Surge";
                break;
            case "editor":
                viewModel.ToggleModeCommand.Execute(null);
                viewModel.Draft = PreviewMarkdown + "\n## Act 3\n- Extra note\n";
                break;
        }

        return viewModel;
    }

    private static ProfileDocument MakeDocument(string key, string content)
    {
        return new ProfileDocument
        {
            Key = key,
            DisplayName = "Path of Exile 2",
            PromptFile = $"profiles/{key}.md",
            Content = content,
        };
    }

    private static GuideSummary MakeGuide(
        string id,
        string name,
        bool active = false,
        string source = "",
        int size = 0)
    {
        return new GuideSummary
        {
            Id = id,
            Name = name,
            Source = source,
            SizeBytes = size,
            IsActive = active,
        };
    }

    private static ToastService CreateToastService()
    {
        return new ToastService(new ImmediateUiDispatcher(), timerFactory: (_, _) => new NoopTimer());
    }

    private static FrameworkElement GetRequired(DependencyObject root, string name)
    {
        FrameworkElement? element = FindByName<FrameworkElement>(root, name);
        Assert.NotNull(element);
        return element!;
    }

    private static T? FindByName<T>(DependencyObject root, string name)
        where T : FrameworkElement
    {
        foreach (DependencyObject child in Descendants(root))
        {
            if (child is T typed && typed.Name == name)
            {
                return typed;
            }
        }

        return null;
    }

    private static bool HasVisibleText(DependencyObject root, string text)
    {
        foreach (DependencyObject child in Descendants(root))
        {
            if (child is TextBlock block
                && string.Equals(block.Text, text, StringComparison.Ordinal)
                && IsEffectivelyVisible(block))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsEffectivelyVisible(DependencyObject element)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is FrameworkElement framework && framework.Visibility != Visibility.Visible)
            {
                return false;
            }

            current = VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current);
        }

        return true;
    }

    private static void AssertNoHorizontalOverflow(FrameworkElement root, double width)
    {
        ScrollViewer? scroll = FindByName<ScrollViewer>(root, "PreviewScrollViewer");
        if (scroll is not null && IsEffectivelyVisible(scroll))
        {
            Assert.True(
                scroll.ScrollableWidth <= 0.5,
                $"PreviewScrollViewer overflowed horizontally: scrollable={scroll.ScrollableWidth:0.##}, extent={scroll.ExtentWidth:0.##}, viewport={scroll.ViewportWidth:0.##}.");
        }

        var violations = new List<string>();
        foreach (DependencyObject child in Descendants(root))
        {
            if (child is not FrameworkElement element
                || !IsEffectivelyVisible(element)
                || element.ActualWidth <= 0
                || element.ActualHeight <= 0)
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

            if (bounds.Left < -0.5 || bounds.Right > width + 0.5)
            {
                violations.Add(
                    $"{element.GetType().Name} '{element.Name}' bounds=({bounds.Left:0.##}..{bounds.Right:0.##}) width={width}");
            }
        }

        Assert.True(
            violations.Count == 0,
            "Horizontal overflow detected:\n" + string.Join("\n", violations.Take(12)));
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            foreach (DependencyObject nested in Descendants(child))
            {
                yield return nested;
            }
        }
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

    private sealed class StaticProfileService : IProfileDocumentService
    {
        private readonly Func<string, ProfileDocument> _load;

        public StaticProfileService(Func<string, ProfileDocument> load)
        {
            _load = load;
        }

        public Task<ProfileDocument> GetAsync(string profileKey)
        {
            try
            {
                return Task.FromResult(_load(profileKey));
            }
            catch (Exception ex)
            {
                return Task.FromException<ProfileDocument>(ex);
            }
        }

        public Task SaveAsync(string profileKey, string content) => Task.CompletedTask;

        public Task ActivateProfileAsync(string profileKey) => Task.CompletedTask;
    }

    private sealed class StaticGuideService : IGuideService
    {
        private readonly IReadOnlyList<GuideSummary> _guides;

        public StaticGuideService(IReadOnlyList<GuideSummary> guides)
        {
            _guides = guides;
        }

        public Exception? ListException { get; set; }

        public IReadOnlyList<GuideSummary> List(string profileKey)
        {
            if (ListException is not null)
            {
                throw ListException;
            }

            return _guides;
        }

        public Task<GuideMutation> CreateAsync(string profileKey, GuideWritePayload payload)
        {
            return Task.FromResult(new GuideMutation
            {
                Guides = _guides,
                ActiveGuideId = _guides.FirstOrDefault()?.Id,
                Content = payload.Content ?? "",
                PromptChanged = true,
            });
        }

        public Task<GuideMutation> UpdateAsync(string profileKey, string guideId, GuideWritePayload payload)
        {
            return Task.FromResult(new GuideMutation
            {
                Guides = _guides,
                ActiveGuideId = guideId,
                Content = payload.Content ?? "",
                PromptChanged = true,
            });
        }

        public Task<GuideMutation> ActivateAsync(string profileKey, string guideId)
        {
            return Task.FromResult(new GuideMutation
            {
                Guides = _guides,
                ActiveGuideId = guideId,
                Content = "",
                PromptChanged = true,
            });
        }

        public Task<GuideMutation> DeleteAsync(string profileKey, string guideId)
        {
            return Task.FromResult(new GuideMutation
            {
                Guides = _guides,
                ActiveGuideId = null,
                Content = "",
                DeletedId = guideId,
                PromptChanged = true,
            });
        }
    }
}
