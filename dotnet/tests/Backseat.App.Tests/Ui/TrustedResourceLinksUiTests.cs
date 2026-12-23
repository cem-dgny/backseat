using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Backseat.App.Controls.Common;
using Backseat.App.Controls.Live;
using Backseat.App.Controls.Settings;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class TrustedResourceLinksUiTests : IDisposable
{
    private readonly string _tempRoot;

    public TrustedResourceLinksUiTests()
    {
        _tempRoot = Path.Combine(
            Path.GetTempPath(),
            "backseat-trusted-links-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task Poe2_loads_shipped_defaults_supports_edit_discard_save_and_reset()
    {
        var store = new TrustedResourceLinksStore(_tempRoot);
        var savedCalls = new List<(string ProfileKey, string Content)>();
        using var vm = new TrustedResourceLinksViewModel(
            store,
            onSaved: (key, content) =>
            {
                savedCalls.Add((key, content));
                return Task.CompletedTask;
            });

        vm.LoadForProfile("poe2", "Path of Exile 2");

        Assert.Equal("poe2", vm.ProfileKey);
        Assert.Equal("Path of Exile 2", vm.DisplayName);
        Assert.False(vm.IsStateless);
        Assert.True(vm.IsAvailable);
        Assert.False(vm.IsDirty);
        Assert.True(vm.IsDefault);
        Assert.True(vm.HasShippedDefaults);
        Assert.Equal(6, vm.ActiveLinkCount);
        Assert.Equal("6 links", vm.SummaryText);
        Assert.False(vm.CanSave);
        Assert.False(vm.CanResetToDefault);
        Assert.False(vm.CanDiscard);
        Assert.Contains("poe2wiki.net", vm.Content, StringComparison.Ordinal);
        Assert.Contains("mobalytics.gg/poe-2", vm.Content, StringComparison.Ordinal);
        Assert.Contains("maxroll.gg/poe2", vm.Content, StringComparison.Ordinal);
        Assert.Contains("poe2db.tw", vm.Content, StringComparison.Ordinal);

        string original = vm.Content;

        // Edit and discard restores original content cleanly.
        vm.Content = "# Custom\n- https://custom.wiki.gg/ - Custom\n";
        Assert.True(vm.IsDirty);
        Assert.True(vm.CanSave);
        Assert.True(vm.CanResetToDefault);
        Assert.True(vm.CanDiscard);
        Assert.Equal(1, vm.ActiveLinkCount);
        Assert.Equal("1 link", vm.SummaryText);

        vm.DiscardChangesCommand.Execute(null);
        Assert.Equal(original, vm.Content);
        Assert.False(vm.IsDirty);
        Assert.False(vm.CanSave);
        Assert.False(vm.CanDiscard);
        Assert.Equal("6 links", vm.SummaryText);

        // Edit and save persists to disk and invokes onSaved.
        string customContent = "# Trusted Resource Links\n- https://my-poe2-notes.example/ - Personal guide\n";
        vm.Content = customContent;
        await vm.SaveCommand.ExecuteAsync();

        Assert.False(vm.IsDirty);
        Assert.False(vm.IsDefault);
        Assert.Equal("Saved", vm.StatusText);
        Assert.False(vm.HasError);
        Assert.Equal("1 link", vm.SummaryText);
        Assert.True(vm.CanResetToDefault);
        Assert.False(vm.CanSave);
        Assert.True(File.Exists(store.GetPath("poe2")));
        Assert.Equal(customContent, File.ReadAllText(store.GetPath("poe2")));
        Assert.Single(savedCalls);
        Assert.Equal(("poe2", customContent), savedCalls[0]);

        // Reset to default restores shipped PoE2 defaults and invokes onSaved.
        await vm.ResetToDefaultCommand.ExecuteAsync();

        Assert.False(vm.IsDirty);
        Assert.True(vm.IsDefault);
        Assert.Equal("Restored default links", vm.StatusText);
        Assert.Equal(6, vm.ActiveLinkCount);
        Assert.Equal("6 links", vm.SummaryText);
        Assert.False(vm.CanResetToDefault);
        Assert.Contains("poe2wiki.net", vm.Content, StringComparison.Ordinal);
        Assert.Equal(2, savedCalls.Count);
        Assert.Equal("poe2", savedCalls[1].ProfileKey);
        Assert.Contains("poe2db.tw", savedCalls[1].Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Custom_profile_reset_reports_starter_template_and_oversized_save_sets_error()
    {
        var store = new TrustedResourceLinksStore(_tempRoot);
        using var vm = new TrustedResourceLinksViewModel(
            store,
            onSaved: (_, _) => Task.FromException(new InvalidOperationException("callback boom")));

        vm.LoadForProfile("elden-ring", "Elden Ring");

        Assert.False(vm.IsStateless);
        Assert.True(vm.IsAvailable);
        Assert.False(vm.HasShippedDefaults);
        Assert.Equal(0, vm.ActiveLinkCount);
        Assert.Equal("None", vm.SummaryText);

        // Oversized content surfaces ArgumentException cleanly into ErrorMessage.
        vm.Content = new string('a', TrustedResourceLinksStore.MaxBytes + 32);
        await vm.SaveCommand.ExecuteAsync();
        Assert.True(vm.HasError);
        Assert.Contains("8192", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.True(vm.IsDirty);

        // Valid custom link save succeeds even if onSaved throws.
        vm.Content = "- https://eldenring.wiki.fextralife.com/\n";
        await vm.SaveCommand.ExecuteAsync();
        Assert.False(vm.HasError);
        Assert.False(vm.IsDirty);
        Assert.Equal("Saved", vm.StatusText);
        Assert.Equal("1 link", vm.SummaryText);

        // Reset to default for non-shipped profile sets starter template status.
        await vm.ResetToDefaultCommand.ExecuteAsync();
        Assert.True(vm.IsDefault);
        Assert.Equal("Reset to starter template", vm.StatusText);
        Assert.Equal("None", vm.SummaryText);
    }

    [Fact]
    public void External_store_change_refreshes_clean_viewmodel_and_preserves_dirty_edits()
    {
        var store = new TrustedResourceLinksStore(_tempRoot);
        using var vm = new TrustedResourceLinksViewModel(store);
        vm.LoadForProfile("poe2", "Path of Exile 2");

        string external = "- https://poe2db.tw/\n";
        store.Save("poe2", external, "Path of Exile 2");
        Assert.Equal(external, vm.Content);
        Assert.Equal("1 link", vm.SummaryText);
        Assert.False(vm.IsDirty);

        // Local unsaved edits are not overwritten by external changes.
        vm.Content = "- https://local-unsaved.example/\n";
        Assert.True(vm.IsDirty);
        store.Save("poe2", "- https://external-later.example/\n", "Path of Exile 2");
        Assert.Equal("- https://local-unsaved.example/\n", vm.Content);
        Assert.True(vm.IsDirty);

        // After Dispose, external events do not touch the ViewModel.
        vm.DiscardChangesCommand.Execute(null);
        vm.Dispose();
        store.Save("poe2", "- https://after-dispose.example/\n", "Path of Exile 2");
        Assert.Equal(external, vm.Content);
    }

    [Fact]
    public void General_gaming_is_stateless_and_hides_editor_in_panel()
    {
        RunWithBindingTrace(() =>
        {
            var store = new TrustedResourceLinksStore(_tempRoot);
            using var vm = new TrustedResourceLinksViewModel(store);
            vm.LoadForProfile("general", "General Gaming");

            Assert.True(vm.IsStateless);
            Assert.False(vm.IsAvailable);
            Assert.Equal("Stateless", vm.SummaryText);
            Assert.False(vm.CanSave);
            Assert.False(vm.CanResetToDefault);
            Assert.False(vm.CanDiscard);

            var panel = new TrustedResourceLinksPanelControl { DataContext = vm };
            byte[] png = VisualFixture.RenderPng(panel, 320, 400);
            Assert.NotEmpty(png);

            var statelessCard = Assert.IsType<Border>(panel.FindName("StatelessNoticeCard"));
            var editorCard = Assert.IsType<Border>(panel.FindName("EditorCard"));
            Assert.Equal(Visibility.Visible, statelessCard.Visibility);
            Assert.Equal(Visibility.Collapsed, editorCard.Visibility);

            string[] visibleTexts = VisibleTexts(panel);
            Assert.Contains(
                visibleTexts,
                text => text.Contains("General Gaming is stateless.", StringComparison.Ordinal));
            AssertNoHorizontalOverflow(panel, 320);
        });
    }

    [Fact]
    public void Companion_overview_navigates_to_trusted_links_and_escape_returns_to_overview()
    {
        RunWithBindingTrace(() =>
        {
            var store = new TrustedResourceLinksStore(_tempRoot);
            using var companion = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                new FakeProfileDocumentService(),
                resourceLinksStore: store);

            companion.ApplySnapshot(LiveTestData.Ready());

            Assert.Equal("6 links", companion.TrustedLinksRowValueText);
            Assert.True(companion.IsOverview);
            Assert.False(companion.IsTrustedLinksSubView);

            var panel = new CompanionPanelControl { ViewModel = companion };
            byte[] overviewPng = VisualFixture.RenderPng(panel, 320, 800);
            Assert.NotEmpty(overviewPng);
            AssertNoHorizontalOverflow(panel, 320);

            GroupedRowControl row = FindVisualChildren<GroupedRowControl>(panel)
                .Single(candidate => string.Equals(candidate.Title, "Trusted links", StringComparison.Ordinal));
            Assert.Equal(Visibility.Visible, row.Visibility);
            Assert.Equal("Trusted links", row.Title);
            Assert.Equal("6 links", row.ValueText);

            // Navigate via the row's command + parameter.
            row.Command!.Execute(row.CommandParameter);
            Assert.Equal(CompanionSubView.TrustedLinks, companion.ActiveSubView);
            Assert.True(companion.IsTrustedLinksSubView);
            Assert.Equal("Trusted links", companion.SubViewTitle);

            byte[] subViewPng = VisualFixture.RenderPng(panel, 320, 800);
            Assert.NotEmpty(subViewPng);
            AssertNoHorizontalOverflow(panel, 320);

            var header = Assert.IsType<SubViewHeaderControl>(panel.FindName("CompanionSubViewHeader"));
            Assert.Equal("Trusted links", header.CurrentTitle);

            var linksPanel = Assert.IsType<TrustedResourceLinksPanelControl>(
                panel.FindName("CompanionTrustedLinksPanel"));
            var editor = Assert.IsType<TextBox>(linksPanel.FindName("LinksEditorBox"));
            Assert.True(IsEffectivelyVisible(editor, panel));
            Assert.Contains("poe2wiki.net", editor.Text, StringComparison.Ordinal);

            // Dirty state at narrow 260px Companion width: Save, Reset, Discard wrap with zero overflow.
            companion.TrustedLinks.Content = "# Custom\n- https://www.poe2wiki.net/\n";
            byte[] narrowPng = VisualFixture.RenderPng(panel, 260, 800);
            Assert.NotEmpty(narrowPng);
            AssertNoHorizontalOverflow(panel, 260);
            var discardButton = Assert.IsType<Button>(linksPanel.FindName("DiscardLinksButton"));
            Assert.Equal(Visibility.Visible, discardButton.Visibility);

            // Escape returns to Overview cleanly.
            Assert.True(companion.HandleEscape());
            Assert.True(companion.IsOverview);
            Assert.False(companion.IsTrustedLinksSubView);

            // Switching to General Gaming updates row summary to Stateless and hides editor.
            companion.ApplySnapshot(LiveTestData.Ready() with { ActiveProfile = "general" });
            Assert.Equal("Stateless", companion.TrustedLinksRowValueText);
            companion.NavigateTo(CompanionSubView.TrustedLinks);
            byte[] statelessPng = VisualFixture.RenderPng(panel, 260, 800);
            Assert.NotEmpty(statelessPng);
            AssertNoHorizontalOverflow(panel, 260);
            Assert.Equal(Visibility.Visible, Assert.IsType<Border>(linksPanel.FindName("StatelessNoticeCard")).Visibility);
            Assert.Equal(Visibility.Collapsed, Assert.IsType<Border>(linksPanel.FindName("EditorCard")).Visibility);
        });
    }

    [Fact]
    public void Companion_without_store_shows_None_row_summary_and_keeps_backward_compatibility()
    {
        using var companion = new CompanionViewModel(
            new ImmediateUiDispatcher(),
            new FakeProfileDocumentService());
        companion.ApplySnapshot(LiveTestData.Ready());

        Assert.Equal("None", companion.TrustedLinksRowValueText);
        Assert.False(companion.TrustedLinks.IsAvailable);
    }

    [Fact]
    public async Task ProfileManager_edits_saves_reverts_and_resets_trusted_resource_links()
    {
        var store = new TrustedResourceLinksStore(_tempRoot);
        var savedCallbacks = new List<(string Key, string Content)>();
        using ToastService toasts = SettingsHarness.CreateToasts();
        var manager = new AppTestProfileManager();
        var vm = new ProfileManagerViewModel(
            manager,
            new ImmediateUiDispatcher(),
            toasts,
            resourceLinksStore: store,
            onResourceLinksSaved: (key, content) =>
            {
                savedCallbacks.Add((key, content));
                return Task.CompletedTask;
            });

        ProfileRowViewModel poe2Row = vm.Profiles.Single(row => row.Key == "poe2");
        ProfileRowViewModel generalRow = vm.Profiles.Single(row => row.Key == "general");

        // Editing PoE2 loads shipped defaults.
        poe2Row.EditCommand.Execute(null);
        await vm.PendingOperation;

        Assert.True(vm.ShowEditResourceLinks);
        Assert.False(vm.CanResetEditResourceLinks);
        Assert.Contains("poe2wiki.net", vm.EditResourceLinksContent, StringComparison.Ordinal);

        // Editing resource links enables Reset and Save persists both prompt and links.
        string customLinks = "# Custom\n- https://custom-poe2.example/\n";
        vm.EditPromptContent = "## Updated Act 1";
        vm.EditResourceLinksContent = customLinks;
        Assert.True(vm.CanResetEditResourceLinks);

        vm.SaveEditCommand.Execute(null);
        await vm.PendingOperation;

        Assert.False(vm.HasEditingProfile);
        Assert.Single(manager.UpdateRequests);
        Assert.Equal("## Updated Act 1", manager.Prompts["poe2"]);
        Assert.Equal(customLinks, store.Read("poe2").Content);
        Assert.Single(savedCallbacks);
        Assert.Equal(("poe2", customLinks), savedCallbacks[0]);

        // Re-opening PoE2 shows custom content and enables Reset to default.
        poe2Row = vm.Profiles.Single(row => row.Key == "poe2");
        poe2Row.EditCommand.Execute(null);
        await vm.PendingOperation;

        Assert.Equal(customLinks, vm.EditResourceLinksContent);
        Assert.True(vm.CanResetEditResourceLinks);

        // Reset loads default links into editor without writing to disk until Save.
        vm.ResetEditResourceLinksCommand.Execute(null);
        Assert.Contains("poe2wiki.net", vm.EditResourceLinksContent, StringComparison.Ordinal);
        Assert.Equal("Default links loaded; click Save to apply", vm.EditResourceLinksHint);
        Assert.True(vm.HasEditResourceLinksHint);
        Assert.False(vm.CanResetEditResourceLinks);
        Assert.Equal(customLinks, store.Read("poe2").Content);

        // Revert discards unsaved reset without modifying store.
        vm.RevertEditCommand.Execute(null);
        Assert.False(vm.HasEditingProfile);
        Assert.Equal(customLinks, store.Read("poe2").Content);

        // Re-open, reset, and save persists defaults.
        poe2Row = vm.Profiles.Single(row => row.Key == "poe2");
        poe2Row.EditCommand.Execute(null);
        await vm.PendingOperation;
        vm.ResetEditResourceLinksCommand.Execute(null);
        vm.SaveEditCommand.Execute(null);
        await vm.PendingOperation;

        Assert.True(store.Read("poe2").IsDefault);
        Assert.Equal(2, savedCallbacks.Count);

        // Editing General Gaming hides trusted resource links editor.
        generalRow = vm.Profiles.Single(row => row.Key == "general");
        generalRow.EditCommand.Execute(null);
        await vm.PendingOperation;
        Assert.False(vm.ShowEditResourceLinks);
        Assert.False(vm.CanResetEditResourceLinks);
    }

    [Fact]
    public void ProfileManagerPanel_renders_trusted_links_editor_at_560x800_without_overflow_or_binding_errors()
    {
        RunWithBindingTrace(() =>
        {
            var store = new TrustedResourceLinksStore(_tempRoot);
            using ToastService toasts = SettingsHarness.CreateToasts();
            var manager = new AppTestProfileManager();
            var vm = new ProfileManagerViewModel(
                manager,
                new ImmediateUiDispatcher(),
                toasts,
                resourceLinksStore: store);

            ProfileRowViewModel poe2Row = vm.Profiles.Single(row => row.Key == "poe2");
            poe2Row.EditCommand.Execute(null);
            vm.PendingOperation.GetAwaiter().GetResult();

            var panel = new ProfileManagerPanelControl { DataContext = vm };
            var scroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = (Brush)Application.Current!.FindResource("BgCanvasBrush"),
                Padding = new Thickness(16),
                Content = panel,
            };

            byte[] png = VisualFixture.RenderPng(scroll, 560, 800);
            Assert.NotEmpty(png);
            AssertNoHorizontalOverflow(scroll, 560);
            Assert.True(
                scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                $"ScrollViewer extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");

            TextBox linksBox = FindVisualChildren<TextBox>(panel)
                .Single(box => IsEffectivelyVisible(box, panel)
                    && string.Equals(
                        AutomationProperties.GetName(box),
                        "Edit trusted resource links",
                        StringComparison.Ordinal));
            Assert.Contains("poe2wiki.net", linksBox.Text, StringComparison.Ordinal);

            Button resetButton = FindVisualChildren<Button>(panel)
                .Single(button => IsEffectivelyVisible(button, panel)
                    && string.Equals(
                        AutomationProperties.GetName(button),
                        "Reset edit trusted resource links to default",
                        StringComparison.Ordinal));
            Assert.False(resetButton.IsEnabled);

            // Modify content and verify Reset button enables and still renders cleanly at 560x800.
            vm.EditResourceLinksContent = "- https://custom.poe2.example/\n";
            byte[] dirtyPng = VisualFixture.RenderPng(scroll, 560, 800);
            Assert.NotEmpty(dirtyPng);
            Assert.True(resetButton.IsEnabled);
            AssertNoHorizontalOverflow(scroll, 560);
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

    private static string[] VisibleTexts(FrameworkElement root)
    {
        return FindVisualChildren<TextBlock>(root)
            .Where(block => IsEffectivelyVisible(block, root))
            .Select(block => block.Text)
            .ToArray();
    }

    private static void AssertNoHorizontalOverflow(FrameworkElement root, int width)
    {
        foreach (FrameworkElement element in FindVisualChildren<FrameworkElement>(root))
        {
            if (!IsEffectivelyVisible(element, root)
                || element.ActualWidth <= 0
                || element.ActualHeight <= 0)
            {
                continue;
            }

            Rect bounds;
            try
            {
                bounds = element.TransformToAncestor(root).TransformBounds(
                    new Rect(0, 0, element.ActualWidth, element.ActualHeight));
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

    private static bool IsEffectivelyVisible(DependencyObject element, DependencyObject root)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is UIElement ui && ui.Visibility != Visibility.Visible)
            {
                return false;
            }

            if (ReferenceEquals(current, root))
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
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
