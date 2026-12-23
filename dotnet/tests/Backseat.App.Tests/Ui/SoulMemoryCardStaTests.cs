using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Backseat.App.Controls.Character;
using Backseat.App.Controls.Common;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class SoulMemoryCardStaTests
{
    [Fact]
    public void Soul_editor_and_memory_browser_render_wide_and_compact_with_zero_overflow()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                string root = Path.Combine(Path.GetTempPath(), "backseat-soul-sta-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(root);
                try
                {
                    var soulStore = new SoulStore(Path.Combine(root, "SOUL.md"));
                    soulStore.EnsureSeeded();
                    var memory = new FakeMemoryService();
                    memory.FileContents["boss-notes.md"] = "# Boss notes\nKeep hints light.";
                    memory.FileContents["journal/2026-12.md"] = "- 2026-12-01 Beat Act 1\n";
                    memory.SearchHits =
                    [
                        new MemorySearchHit
                        {
                            RelativePath = "boss-notes.md",
                            LineNumber = 2,
                            Snippet = "Keep hints light.",
                        },
                    ];
                    MemoryView memoryView = TestData.Poe2Memory() with
                    {
                        MemoryFiles =
                        [
                            Entry("MEMORY.md", "index", "MEMORY.md", 2),
                            Entry("boss-notes.md", "topic", "boss-notes", 2),
                            Entry("journal/2026-12.md", "journal", "2026-12", 1),
                        ],
                        MemoryFacts =
                        [
                            new MemoryFactLine { Date = "2026-12-19", Text = "Prefers spoiler-free hints." },
                            new MemoryFactLine { Date = "2026-12-18", Text = "New to PoE2." },
                        ],
                    };

                    var soul = new SoulMemoryViewModel(
                        memory,
                        () => "poe2",
                        soulStore,
                        onStartInterview: () => { },
                        canStartInterview: () => true);
                    soul.ApplyMemoryView(memoryView);

                    soul.OpenSoulCommand.Execute(null);
                    var soulPanel = new SoulEditorPanelControl { DataContext = soul };
                    try
                    {
                        RenderAndAssert(soulPanel, VisualFixture.WideWidth, VisualFixture.WideHeight);
                        RenderAndAssert(soulPanel, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                        var soulEditor = FindNamed<TextBox>(soulPanel, "SoulEditorTextBox");
                        Assert.Equal("Cascadia Mono, Consolas", soulEditor.FontFamily.Source);
                        Assert.True(soulEditor.AcceptsReturn);
                        Assert.Equal(TextWrapping.Wrap, soulEditor.TextWrapping);
                        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(
                            FindNamed<TextBlock>(soulPanel, "SoulErrorText")));
                        Assert.Contains(
                            "Global across all games. Backseat cannot edit SOUL.md.",
                            CollectVisibleText(soulPanel));
                        Assert.Contains("Saved", CollectVisibleText(soulPanel));

                        Button saveSoul = FindNamed<Button>(soulPanel, "SaveSoulButton");
                        Assert.Same(soul.SaveSoulCommand, saveSoul.Command);
                        Assert.Equal("Save", saveSoul.Content);

                        soul.SoulDraftText = "Custom soul \u2014 bad";
                        saveSoul.Command.Execute(null);
                        RenderAndAssert(soulPanel, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                        var soulError = FindNamed<TextBlock>(soulPanel, "SoulErrorText");
                        Assert.Equal(Visibility.Visible, soulError.Visibility);
                        Assert.Contains("em dashes", soulError.Text, StringComparison.OrdinalIgnoreCase);

                        Button resetSoul = FindNamed<Button>(soulPanel, "ResetSoulButton");
                        resetSoul.Command.Execute(null);
                        RenderAndAssert(soulPanel, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                        Assert.Equal(Visibility.Collapsed, resetSoul.Visibility);
                        FindNamed<Button>(soulPanel, "CancelResetSoulButton").Command.Execute(null);
                        Assert.Equal(Visibility.Visible, resetSoul.Visibility);
                    }
                    finally
                    {
                        soulPanel.DataContext = null;
                    }

                    soul.OpenMemoryCommand.Execute(null);
                    var browser = new MemoryBrowserPanelControl { DataContext = soul };
                    try
                    {
                        RenderAndAssert(browser, VisualFixture.WideWidth, VisualFixture.WideHeight);
                        Assert.False(browser.IsCompactLayout);
                        Assert.Equal(Visibility.Visible, FindNamed<ListBox>(browser, "FileList").Visibility);
                        Assert.Equal(Visibility.Collapsed, FindNamed<ComboBox>(browser, "CompactPicker").Visibility);

                        Button personalize = FindNamed<Button>(browser, "PersonalizeMemoryButton");
                        Assert.Equal("Personalize memory", personalize.Content);
                        Assert.Same(soul.StartInterviewCommand, personalize.Command);
                        List<string> memoryTexts = CollectVisibleText(browser);
                        Assert.Contains("Memory", memoryTexts);
                        Assert.Contains("3 files", memoryTexts);
                        Assert.Contains("MEMORY.md", memoryTexts);
                        Assert.Contains("boss-notes.md", memoryTexts);
                        Assert.Contains("journal/2026-12", memoryTexts);
                        Assert.Contains("Durable facts", memoryTexts);
                        Assert.Contains("Prefers spoiler-free hints.", memoryTexts);

                        RenderAndAssert(browser, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                        Assert.True(browser.IsCompactLayout);
                        Assert.Equal(Visibility.Collapsed, FindNamed<ListBox>(browser, "FileList").Visibility);
                        Assert.Equal(Visibility.Visible, FindNamed<ComboBox>(browser, "CompactPicker").Visibility);

                        soul.NewFactText = "Uses Spark";
                        soul.AddFactCommand.Execute(null);
                        RenderAndAssert(browser, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                        Assert.Contains("Uses Spark", CollectVisibleText(browser));

                        soul.SelectedFile = soul.Files.Single(file => file.RelativePath == "boss-notes.md");
                        RenderAndAssert(browser, VisualFixture.WideWidth, VisualFixture.WideHeight);
                        RenderAndAssert(browser, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                        var topicEditor = FindNamed<TextBox>(browser, "TopicEditor");
                        Assert.Equal("Cascadia Mono, Consolas", topicEditor.FontFamily.Source);
                        Assert.True(topicEditor.AcceptsReturn);

                        soul.SearchQuery = "light";
                        RenderAndAssert(browser, VisualFixture.WideWidth, VisualFixture.WideHeight);
                        Assert.Single(soul.SearchResults);
                        Assert.Contains("Keep hints light.", CollectVisibleText(browser));
                        soul.SearchResults[0].OpenCommand.Execute(null);
                        Assert.Equal("boss-notes.md", soul.SelectedFile!.RelativePath);
                    }
                    finally
                    {
                        browser.DataContext = null;
                    }
                }
                finally
                {
                    if (Directory.Exists(root))
                    {
                        Directory.Delete(root, recursive: true);
                    }
                }
            });
        });
    }

    private static MemoryFileEntry Entry(string relativePath, string kind, string displayName, int lines)
    {
        return new MemoryFileEntry
        {
            RelativePath = relativePath,
            Kind = kind,
            DisplayName = displayName,
            LineCount = lines,
            SizeBytes = 64,
            UpdatedAt = "2026-12-19T09:00:00Z",
        };
    }

    private static void RenderAndAssert(FrameworkElement view, int width, int height)
    {
        byte[] png = VisualFixture.RenderPng(view, width, height);
        Assert.True(png.Length > 8);
        view.UpdateLayout();
        Assert.InRange(view.ActualWidth, width - 0.5, width + 0.5);
        Assert.InRange(view.ActualHeight, height - 0.5, height + 0.5);

        foreach (ScrollViewer scrollViewer in FindVisualChildren<ScrollViewer>(view))
        {
            Assert.NotEqual(Visibility.Visible, scrollViewer.ComputedHorizontalScrollBarVisibility);
        }

        foreach (FrameworkElement element in FindVisualChildren<FrameworkElement>(view))
        {
            if (element is ScrollViewer || !IsEffectivelyVisible(element))
            {
                continue;
            }

            Assert.True(
                element.ActualWidth <= width + 1,
                $"{element.GetType().Name}#{element.Name} exceeded width {width}: {element.ActualWidth}");

            Rect bounds;
            try
            {
                bounds = element.TransformToAncestor(view).TransformBounds(
                    new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            Assert.True(
                bounds.Right <= width + 1.0,
                $"{element.GetType().Name}#{element.Name} overflowed at width {width}: right {bounds.Right}.");
            Assert.True(
                bounds.Left >= -1.0,
                $"{element.GetType().Name}#{element.Name} underflowed at width {width}: left {bounds.Left}.");
        }
    }

    private static bool IsEffectivelyVisible(DependencyObject element)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is UIElement { Visibility: not Visibility.Visible })
            {
                return false;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return true;
    }

    private static List<string> CollectVisibleText(DependencyObject root)
    {
        var texts = new List<string>();
        foreach (FrameworkElement element in FindVisualChildren<FrameworkElement>(root))
        {
            if (!IsEffectivelyVisible(element))
            {
                continue;
            }

            if (element is TextBlock textBlock && !string.IsNullOrEmpty(textBlock.Text))
            {
                texts.Add(textBlock.Text);
            }
            else if (element is TextBox textBox && !string.IsNullOrEmpty(textBox.Text))
            {
                texts.Add(textBox.Text);
            }
        }

        return texts;
    }

    private static T FindNamed<T>(FrameworkElement root, string name)
        where T : DependencyObject
    {
        return Assert.IsType<T>(root.FindName(name));
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root)
        where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T typed)
            {
                yield return typed;
            }

            foreach (T nested in FindVisualChildren<T>(child))
            {
                yield return nested;
            }
        }
    }
}
