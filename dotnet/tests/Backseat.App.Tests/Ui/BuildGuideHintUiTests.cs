using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class BuildGuideHintUiTests
{
    [Fact]
    public void Hint_toggle_and_copy_prompt_update_state_and_reset_on_panel_close()
    {
        using var toasts = CreateToastService();
        string? copied = null;
        GuidesViewModel vm = CreateViewModel(toasts, text => copied = text);

        Assert.False(vm.IsBuildGuideHintExpanded);
        Assert.False(vm.BuildGuidePromptCopied);
        Assert.Equal("Copy prompt", vm.CopyBuildGuidePromptLabel);
        Assert.DoesNotContain('\u2014', GuidesViewModel.BuildGuidePromptText);
        Assert.DoesNotContain("build.md", GuidesViewModel.BuildGuidePromptText, StringComparison.OrdinalIgnoreCase);

        vm.OpenAddGuideCommand.Execute(null);
        Assert.True(vm.IsGuidePanelOpen);
        Assert.False(vm.IsBuildGuideHintExpanded);

        vm.ToggleBuildGuideHintCommand.Execute(null);
        Assert.True(vm.IsBuildGuideHintExpanded);

        vm.CopyBuildGuidePromptCommand.Execute(null);
        Assert.Equal(GuidesViewModel.BuildGuidePromptText, copied);
        Assert.True(vm.BuildGuidePromptCopied);
        Assert.Equal("Copied", vm.CopyBuildGuidePromptLabel);
        Assert.Equal("Prompt copied. Paste it with a build guide into any AI or Backseat.", toasts.Toasts.LastOrDefault()?.Message);

        vm.ToggleBuildGuideHintCommand.Execute(null);
        Assert.False(vm.IsBuildGuideHintExpanded);
        Assert.False(vm.BuildGuidePromptCopied);
        Assert.Equal("Copy prompt", vm.CopyBuildGuidePromptLabel);

        vm.ToggleBuildGuideHintCommand.Execute(null);
        vm.CopyBuildGuidePromptCommand.Execute(null);
        Assert.True(vm.IsBuildGuideHintExpanded);
        Assert.True(vm.BuildGuidePromptCopied);

        vm.CancelGuidePanelCommand.Execute(null);
        Assert.False(vm.IsGuidePanelOpen);
        Assert.False(vm.IsBuildGuideHintExpanded);
        Assert.False(vm.BuildGuidePromptCopied);
    }

    [Fact]
    public void Copy_prompt_failure_surfaces_error_toast_without_marking_copied()
    {
        using var toasts = CreateToastService();
        GuidesViewModel vm = CreateViewModel(
            toasts,
            _ => throw new InvalidOperationException("Could not copy to clipboard: busy"));

        vm.OpenAddGuideCommand.Execute(null);
        vm.ToggleBuildGuideHintCommand.Execute(null);
        vm.CopyBuildGuidePromptCommand.Execute(null);

        Assert.False(vm.BuildGuidePromptCopied);
        Assert.Equal("Copy prompt", vm.CopyBuildGuidePromptLabel);
        Assert.NotEmpty(toasts.Toasts);
        Assert.Equal("Could not copy to clipboard: busy", toasts.Toasts.Last().Message);
    }

    [Theory]
    [InlineData(1280, 800, true)]
    [InlineData(560, 800, true)]
    [InlineData(1280, 800, false)]
    [InlineData(560, 800, false)]
    public void Build_md_hint_renders_collapsed_and_expanded_without_binding_errors_overflow_or_clipping(
        int width,
        int height,
        bool showHeader)
    {
        RunOnStaWithBindingTrace(() =>
        {
            using var toasts = CreateToastService();
            string? copied = null;
            GuidesViewModel vm = CreateViewModel(toasts, text => copied = text);
            vm.OpenAddGuideCommand.Execute(null);

            var view = new GuidesView { DataContext = vm, ShowHeader = showHeader };

            // Collapsed state: toggle visible, hint card collapsed, zero overflow.
            byte[] collapsedPng = VisualFixture.RenderPng(view, width, height);
            Assert.NotEmpty(collapsedPng);

            var toggle = FindRequired<Button>(view, "BuildMdHintToggleButton");
            var card = FindRequired<Border>(view, "BuildMdHintCard");
            Assert.True(IsEffectivelyVisible(toggle));
            Assert.Equal(Visibility.Collapsed, card.Visibility);
            Assert.True(HasVisibleText(view, "How do I bring in a guide from a website?"));
            Assert.DoesNotContain("build.md", CollectVisibleText(view), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("profiles/poe2.md", CollectVisibleText(view), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Edit Markdown", CollectVisibleText(view), StringComparison.OrdinalIgnoreCase);
            AssertNoHorizontalOverflow(view, width);

            // Expanded state: plain-English steps, prompt preview, and Copy prompt button fit cleanly.
            toggle.Command!.Execute(toggle.CommandParameter);
            byte[] expandedPng = VisualFixture.RenderPng(view, width, height);
            Assert.NotEmpty(expandedPng);

            string? exportDir = Environment.GetEnvironmentVariable("BACKSEAT_EXPORT_GUIDES_PNGS");
            if (showHeader && !string.IsNullOrWhiteSpace(exportDir))
            {
                System.IO.Directory.CreateDirectory(exportDir);
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(exportDir, $"guides_hint_expanded_{width}x{height}.png"), expandedPng);
            }

            Assert.True(IsEffectivelyVisible(card));
            var copyButton = FindRequired<Button>(view, "CopyBuildGuidePromptButton");
            Assert.True(IsEffectivelyVisible(copyButton));
            Assert.True(HasVisibleText(card, "Bring in any online build guide in a few seconds."));
            Assert.True(HasVisibleText(card, "Copy prompt"));
            Assert.True(HasVisibleText(card, GuidesViewModel.BuildGuidePromptText));
            Assert.DoesNotContain("build.md", CollectVisibleText(card), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("profiles/poe2.md", CollectVisibleText(card), StringComparison.OrdinalIgnoreCase);
            AssertNoHorizontalOverflow(view, width);
            AssertNoChildClipping(card);

            // After clicking Copy prompt: label updates to "Copied" and still fits cleanly.
            copyButton.Command!.Execute(copyButton.CommandParameter);
            byte[] copiedPng = VisualFixture.RenderPng(view, width, height);
            Assert.NotEmpty(copiedPng);

            Assert.Equal(GuidesViewModel.BuildGuidePromptText, copied);
            Assert.True(HasVisibleText(card, "Copied"));
            AssertNoHorizontalOverflow(view, width);
            AssertNoChildClipping(card);

            // Collapse again: returns to clean collapsed state.
            toggle.Command.Execute(toggle.CommandParameter);
            byte[] recollapsedPng = VisualFixture.RenderPng(view, width, height);
            Assert.NotEmpty(recollapsedPng);
            Assert.Equal(Visibility.Collapsed, card.Visibility);
            AssertNoHorizontalOverflow(view, width);
        });
    }

    private static GuidesViewModel CreateViewModel(ToastService toasts, Action<string> copyText)
    {
        var profiles = new StaticProfileService(key => new ProfileDocument
        {
            Key = key,
            DisplayName = "Path of Exile 2",
            PromptFile = $"profiles/{key}.md",
            Content = "## Act 1\n- Spark\n",
        });
        var guides = new StaticGuideService([]);
        var vm = new GuidesViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            profiles,
            guides,
            copyText: copyText);
        vm.SetActiveProfile("poe2");
        vm.EnsureLoadedAsync().GetAwaiter().GetResult();
        return vm;
    }

    private static ToastService CreateToastService()
    {
        return new ToastService(new ImmediateUiDispatcher(), timerFactory: (_, _) => new NoopTimer());
    }

    private static T FindRequired<T>(DependencyObject root, string name)
        where T : FrameworkElement
    {
        foreach (DependencyObject child in Descendants(root))
        {
            if (child is T typed && typed.Name == name)
            {
                return typed;
            }
        }

        throw new Xunit.Sdk.XunitException($"Could not find {typeof(T).Name} named '{name}'.");
    }

    private static string CollectVisibleText(DependencyObject root)
    {
        var sb = new StringBuilder();
        foreach (DependencyObject child in Descendants(root))
        {
            if (child is TextBlock block && IsEffectivelyVisible(block))
            {
                if (!string.IsNullOrEmpty(block.Text))
                {
                    sb.AppendLine(block.Text);
                }

                foreach (System.Windows.Documents.Inline inline in block.Inlines)
                {
                    if (inline is System.Windows.Documents.Run run && !string.IsNullOrEmpty(run.Text))
                    {
                        sb.Append(run.Text);
                    }
                }

                if (block.Inlines.Count > 0)
                {
                    sb.AppendLine();
                }
            }
        }

        return sb.ToString();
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
        foreach (DependencyObject child in Descendants(root))
        {
            if (child is ScrollViewer scroll && IsEffectivelyVisible(scroll) && scroll.Name == "PreviewScrollViewer")
            {
                Assert.True(
                    scroll.ScrollableWidth <= 0.5,
                    $"PreviewScrollViewer overflowed horizontally: scrollable={scroll.ScrollableWidth:0.##}, extent={scroll.ExtentWidth:0.##}, viewport={scroll.ViewportWidth:0.##}.");
            }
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

    private static void AssertNoChildClipping(Border container)
    {
        var violations = new List<string>();
        foreach (DependencyObject child in Descendants(container))
        {
            if (ReferenceEquals(child, container)
                || child is not FrameworkElement element
                || !IsEffectivelyVisible(element)
                || element.ActualWidth <= 0
                || element.ActualHeight <= 0)
            {
                continue;
            }

            Rect bounds;
            try
            {
                bounds = element.TransformToAncestor(container)
                    .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            if (bounds.Left < -0.5
                || bounds.Top < -0.5
                || bounds.Right > container.ActualWidth + 0.5
                || bounds.Bottom > container.ActualHeight + 0.5)
            {
                violations.Add(
                    $"{element.GetType().Name} '{element.Name}' bounds=({bounds.Left:0.##},{bounds.Top:0.##}..{bounds.Right:0.##},{bounds.Bottom:0.##}) container=({container.ActualWidth:0.##}x{container.ActualHeight:0.##})");
            }
        }

        Assert.True(
            violations.Count == 0,
            "Child clipping detected inside BuildMdHintCard:\n" + string.Join("\n", violations.Take(12)));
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

        public Task<ProfileDocument> GetAsync(string profileKey) => Task.FromResult(_load(profileKey));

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

        public IReadOnlyList<GuideSummary> List(string profileKey) => _guides;

        public Task<GuideMutation> CreateAsync(string profileKey, GuideWritePayload payload) =>
            Task.FromResult(new GuideMutation { Guides = _guides, Content = payload.Content ?? "" });

        public Task<GuideMutation> UpdateAsync(string profileKey, string guideId, GuideWritePayload payload) =>
            Task.FromResult(new GuideMutation { Guides = _guides, ActiveGuideId = guideId, Content = payload.Content ?? "" });

        public Task<GuideMutation> ActivateAsync(string profileKey, string guideId) =>
            Task.FromResult(new GuideMutation { Guides = _guides, ActiveGuideId = guideId, Content = "" });

        public Task<GuideMutation> DeleteAsync(string profileKey, string guideId) =>
            Task.FromResult(new GuideMutation { Guides = _guides, DeletedId = guideId, Content = "" });
    }
}
