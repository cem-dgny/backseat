using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Backseat.App.Controls.Common;
using Backseat.App.Controls.Live;
using Backseat.App.Infrastructure;

using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Backseat.Core.Poe2;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class GearDiffCardStaTests
{
    private static GearComparisonResult SampleResult() => new()
    {
        Slot = "Helm",
        CandidateName = "Brimstone Crown",
        CandidateBaseType = "Vaal Mask",
        CandidateRarity = "rare",
        EquippedName = "Gale Crown",
        EquippedBaseType = "Expert Hood",
        EquippedRarity = "unique",
        EquippedSlot = "Helm",
        StatDeltas =
        [
            new GearStatDelta
            {
                Label = "Life",
                EquippedValue = 60,
                CandidateValue = 80,
                EquippedText = "60",
                CandidateText = "80",
                DeltaText = "+20",
                Direction = GearDiffDirection.Up,
            },
            new GearStatDelta
            {
                Label = "Fire Resistance",
                EquippedValue = 30,
                CandidateValue = 10,
                EquippedText = "30%",
                CandidateText = "10%",
                DeltaText = "-20%",
                Direction = GearDiffDirection.Down,
            },
            new GearStatDelta
            {
                Label = "Cold Resistance",
                EquippedValue = 10,
                CandidateValue = 10,
                EquippedText = "10%",
                CandidateText = "10%",
                DeltaText = "0%",
                Direction = GearDiffDirection.Neutral,
            },
        ],
        AddedMods = ["+80 to maximum Life"],
        RemovedMods = ["+10% to Cold Resistance"],
    };

    private static GearComparisonResult FiveDeltaResult() => SampleResult() with
    {
        StatDeltas =
        [
            .. SampleResult().StatDeltas,
            new GearStatDelta
            {
                Label = "Lightning Resistance",
                EquippedValue = 20,
                CandidateValue = 40,
                EquippedText = "20%",
                CandidateText = "40%",
                DeltaText = "+20%",
                Direction = GearDiffDirection.Up,
            },
            new GearStatDelta
            {
                Label = "Spirit",
                EquippedValue = 10,
                CandidateValue = 30,
                EquippedText = "10",
                CandidateText = "30",
                DeltaText = "+20",
                Direction = GearDiffDirection.Up,
            },
        ],
    };

    private static StagedItemInfo Clip(string id) => new()
    {
        Id = id,
        Kind = "clipboard",
        Label = "Brimstone Crown",
        Detail = "Rare Helm",
        TtlRemainingS = 60,
        ItemText = GearDiffViewModelTests.HelmItemText,
    };

    private static (LiveViewModel Vm, GearDiffTestOrchestrator Orchestrator, ToastService Toasts) CreateViewModel(
        GearComparisonResult? result)
    {
        var dispatcher = new ImmediateUiDispatcher();
        var toasts = new ToastService(dispatcher, timerFactory: (_, _) => new NoopDisposable());
        var orchestrator = new GearDiffTestOrchestrator();
        var calculator = new GearDiffTestCalculator { Result = result };
        var vm = new LiveViewModel(
            dispatcher,
            toasts,
            orchestrator,
            null,
            new LiveFakeClipboard(),
            profileDocuments: new FakeProfileDocumentService(),
            gearDiffCalculator: calculator);
        return (vm, orchestrator, toasts);
    }

    [Fact]
    public void LiveView_without_staged_item_keeps_diff_hidden_with_zero_shift_and_no_overflow()
    {
        CompanionStaUi.RunWithBindingTrace(() =>
        {
            (LiveViewModel vm, _, ToastService toasts) = CreateViewModel(null);
            try
            {
                vm.ApplySnapshot(LiveTestData.Ready());
                var view = new LiveView { DataContext = vm };

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    CompanionStaUi.Layout(view, width, height);

                    Assert.True(view.ActualWidth <= width + 0.5, $"View overflowed at {width}.");
                    Assert.True(view.DesiredSize.Width <= width + 0.5, $"Desired width overflowed at {width}.");
                    Assert.Equal(
                        Visibility.Collapsed,
                        CompanionStaUi.FindNamed<ScrollViewer>(view, "StreamScroll")
                            .ComputedHorizontalScrollBarVisibility);
                    Assert.Equal(52, CompanionStaUi.FindNamed<Border>(view, "HeaderBorder").ActualHeight);

                    GearDiffCardControl card = CompanionStaUi.FindNamed<GearDiffCardControl>(view, "GearDiffCard");
                    Assert.Equal(Visibility.Collapsed, card.Visibility);
                    Assert.Equal(0, card.ActualHeight);

                    StagingTrayControl tray = Assert.Single(
                        CompanionStaUi.FindVisualChildren<StagingTrayControl>(view));
                    ChatComposerControl composer = Assert.Single(
                        CompanionStaUi.FindVisualChildren<ChatComposerControl>(view));
                    Grid dockGrid = Assert.IsType<Grid>(VisualTreeHelper.GetParent(card));
                    Assert.Equal(0, Grid.GetRow(card));
                    Assert.Equal(1, Grid.GetRow(tray));
                    Assert.Equal(2, Grid.GetRow(composer));
                    Assert.Equal(0, dockGrid.RowDefinitions[0].ActualHeight);

                    Border dock = CompanionStaUi.FindNamed<Border>(view, "DockBorder");
                    double trayTop = tray.TransformToAncestor(dock).Transform(new Point(0, 0)).Y;
                    Assert.Equal(dock.Padding.Top, trayTop, 0.5);
                }
            }
            finally
            {
                toasts.Dispose();
            }
        });
    }

    [Fact]
    public void GearDiffCard_shows_strip_expands_rows_and_mods_and_hides_on_escape_dismiss_or_save()
    {
        CompanionStaUi.RunWithBindingTrace(() =>
        {
            (LiveViewModel vm, GearDiffTestOrchestrator orchestrator, ToastService toasts) =
                CreateViewModel(SampleResult());
            try
            {
                vm.ApplySnapshot(LiveTestData.Ready() with
                {
                    Staging = new StagingState { TtlSeconds = 90, Clips = [Clip("clip1")] },
                    GearSlots =
                    [
                        new GearSlotInfo
                        {
                            Slot = "Helm",
                            Occupied = true,
                            Name = "Gale Crown",
                            BaseType = "Expert Hood",
                            Rarity = "unique",
                        },
                    ],
                });
                Assert.True(vm.GearDiff.IsVisible);
                var view = new LiveView { DataContext = vm };

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    CompanionStaUi.Layout(view, width, height);
                    Assert.True(view.ActualWidth <= width + 0.5, $"View overflowed at {width}.");
                    Assert.True(view.DesiredSize.Width <= width + 0.5, $"Desired width overflowed at {width}.");
                    Assert.Equal(
                        Visibility.Collapsed,
                        CompanionStaUi.FindNamed<ScrollViewer>(view, "StreamScroll")
                            .ComputedHorizontalScrollBarVisibility);
                    GearDiffCardControl probe = CompanionStaUi.FindNamed<GearDiffCardControl>(view, "GearDiffCard");
                    Assert.Equal(Visibility.Visible, probe.Visibility);
                }

                Application app = Application.Current
                    ?? throw new InvalidOperationException("Application not initialised.");
                CompanionStaUi.Layout(view, 1280, 800);
                GearDiffCardControl card = CompanionStaUi.FindNamed<GearDiffCardControl>(view, "GearDiffCard");
                Assert.Equal(Visibility.Visible, card.Visibility);
                Assert.True(card.ActualHeight > 0);

                List<TextBlock> stripBlocks = CompanionStaUi.FindVisualChildren<TextBlock>(card)
                    .Where(CompanionStaUi.IsEffectivelyVisible)
                    .ToList();
                Assert.Contains(stripBlocks, block => block.Text == "Brimstone Crown");
                Assert.Contains(stripBlocks, block => block.Text == "vs");
                Assert.Contains(stripBlocks, block => block.Text == "Gale Crown");
                Assert.Contains(stripBlocks, block => block.Text == "· Helm");
                Assert.DoesNotContain(stripBlocks, block => block.Text == "Brimstone Crown vs Gale Crown");

                TextBlock candidateName = stripBlocks.First(block => block.Text == "Brimstone Crown");
                Assert.Same(app.FindResource("RarityRareBrush"), candidateName.Foreground);
                TextBlock equippedName = stripBlocks.First(block => block.Text == "Gale Crown");
                Assert.Same(app.FindResource("RarityUniqueBrush"), equippedName.Foreground);

                Grid headerRow = CompanionStaUi.FindNamed<Grid>(card, "HeaderRow");
                Button compare = CompanionStaUi.FindNamed<Button>(card, "CompareButton");
                Button dismiss = CompanionStaUi.FindButton(card, "Dismiss comparison");
                Button save = CompanionStaUi.FindButton(card, "Save item to Gear");
                Assert.Same(headerRow, VisualTreeHelper.GetParent(compare));
                Assert.Same(headerRow, VisualTreeHelper.GetParent(dismiss));
                Assert.Same(headerRow, VisualTreeHelper.GetParent(save));
                Assert.Equal("Save to Gear", save.Content);
                Assert.Same(app.FindResource("AccentBrush"), save.Foreground);
                Assert.Same(app.FindResource("AccentTintBrush"), save.Background);
                Assert.True(compare.IsEnabled);
                Assert.Equal("IconChevronDown", CompanionStaUi.FindVisualChildren<IconView>(compare).Single().Icon);
                Assert.Equal("IconClose", CompanionStaUi.FindVisualChildren<IconView>(dismiss).Single().Icon);

                compare.Command!.Execute(compare.CommandParameter);
                CompanionStaUi.Layout(view, 1280, 800);
                Assert.Equal("IconChevronUp", CompanionStaUi.FindVisualChildren<IconView>(compare).Single().Icon);

                CompanionStaUi.Layout(view, 560, 800);
                Assert.True(view.ActualWidth <= 560.5);
                Assert.True(view.DesiredSize.Width <= 560.5);
                Assert.Equal(
                    Visibility.Collapsed,
                    CompanionStaUi.FindNamed<ScrollViewer>(view, "StreamScroll")
                        .ComputedHorizontalScrollBarVisibility);
                CompanionStaUi.Layout(view, 1280, 800);

                List<TextBlock> expandedBlocks = CompanionStaUi.FindVisualChildren<TextBlock>(card)
                    .Where(CompanionStaUi.IsEffectivelyVisible)
                    .ToList();
                Assert.DoesNotContain(expandedBlocks, block => block.Text == "Brimstone Crown vs Gale Crown");
                Assert.Equal(1, expandedBlocks.Count(block => block.Text == "Brimstone Crown"));
                Assert.Equal(1, expandedBlocks.Count(block => block.Text == "Gale Crown"));
                Assert.Equal(1, expandedBlocks.Count(block => block.Text == "vs"));
                Assert.Equal(1, expandedBlocks.Count(block => block.Text == "\u00b7 Helm"));
                Assert.Contains(expandedBlocks, block => block.Text == "Life");
                Assert.Contains(expandedBlocks, block => block.Text == "60 -> 80");
                Assert.Contains(expandedBlocks, block => block.Text == "Fire Resistance");
                Assert.Contains(expandedBlocks, block => block.Text == "30% -> 10%");
                Assert.Contains(expandedBlocks, block => block.Text == "Cold Resistance");

                TextBlock upDelta = expandedBlocks.First(block => block.Text == "+20");
                // StyleTrigger clones unfrozen theme-bound brushes while keeping their live Color binding.
                Assert.Equal(
                    Assert.IsType<SolidColorBrush>(app.FindResource("StateReadyBrush")).Color,
                    Assert.IsType<SolidColorBrush>(upDelta.Foreground).Color);
                TextBlock downDelta = expandedBlocks.First(block => block.Text == "-20%");
                Assert.Equal(
                    Assert.IsType<SolidColorBrush>(app.FindResource("StateErrorBrush")).Color,
                    Assert.IsType<SolidColorBrush>(downDelta.Foreground).Color);
                TextBlock neutralDelta = expandedBlocks.First(block => block.Text == "0%");
                Assert.Equal(
                    Assert.IsType<SolidColorBrush>(app.FindResource("TextMutedBrush")).Color,
                    Assert.IsType<SolidColorBrush>(neutralDelta.Foreground).Color);

                TextBlock addedMod = expandedBlocks.First(
                    block => CompanionStaUi.InlineText(block) == "Added: +80 to maximum Life");
                Assert.Same(app.FindResource("TextSecondaryBrush"), addedMod.Foreground);
                TextBlock removedMod = expandedBlocks.First(
                    block => CompanionStaUi.InlineText(block) == "Removed: +10% to Cold Resistance");
                Assert.Same(app.FindResource("TextMutedBrush"), removedMod.Foreground);

                Assert.True(vm.HandleEscape());
                CompanionStaUi.Layout(view, 1280, 800);
                Assert.Equal("IconChevronDown", CompanionStaUi.FindVisualChildren<IconView>(compare).Single().Icon);
                List<TextBlock> collapsedBlocks = CompanionStaUi.FindVisualChildren<TextBlock>(card)
                    .Where(CompanionStaUi.IsEffectivelyVisible)
                    .ToList();
                Assert.DoesNotContain(collapsedBlocks, block => block.Text == "Brimstone Crown vs Gale Crown");
                Assert.DoesNotContain(collapsedBlocks, block => block.Text == "Life");
                Assert.Equal(Visibility.Visible, card.Visibility);

                compare.Command!.Execute(compare.CommandParameter);
                CompanionStaUi.Layout(view, 1280, 800);
                dismiss.Command!.Execute(dismiss.CommandParameter);
                CompanionStaUi.Layout(view, 1280, 800);
                Assert.Equal(Visibility.Collapsed, card.Visibility);
                Assert.Equal(0, card.ActualHeight);

                vm.ApplyStaging(new StagingState { TtlSeconds = 90, Clips = [Clip("clip2")] });
                CompanionStaUi.Layout(view, 1280, 800);
                Assert.Equal(Visibility.Visible, card.Visibility);
                compare.Command!.Execute(compare.CommandParameter);
                CompanionStaUi.Layout(view, 1280, 800);
                save = CompanionStaUi.FindButton(card, "Save item to Gear");
                Assert.True(save.Command!.CanExecute(save.CommandParameter));
                save.Command.Execute(save.CommandParameter);
                CompanionStaUi.WaitFor(vm.GearDiff.CurrentSaveTask);
                CompanionStaUi.Layout(view, 1280, 800);
                Assert.Equal([GearDiffViewModelTests.HelmItemText], orchestrator.SavedTexts);
                Assert.Equal(Visibility.Collapsed, card.Visibility);
                Assert.Equal(0, card.ActualHeight);
            }
            finally
            {
                toasts.Dispose();
            }
        });
    }

    [Fact]
    public void GearDiffCard_is_compact_at_560_caps_inline_deltas_and_hides_raw_mods()
    {
        CompanionStaUi.RunWithBindingTrace(() =>
        {
            (LiveViewModel vm, _, ToastService toasts) = CreateViewModel(FiveDeltaResult());
            try
            {
                vm.ApplySnapshot(LiveTestData.Ready() with
                {
                    Staging = new StagingState { TtlSeconds = 90, Clips = [Clip("clip1")] },
                    GearSlots =
                    [
                        new GearSlotInfo { Slot = "Helm", Occupied = true, Name = "Gale Crown", Rarity = "unique" },
                    ],
                });
                vm.GearDiff.ToggleCompareCommand.Execute(null);
                var view = new LiveView { DataContext = vm };
                GearDiffCardControl card = CompanionStaUi.FindNamed<GearDiffCardControl>(view, "GearDiffCard");

                CompanionStaUi.Layout(view, 1280, 800);
                Assert.False(card.IsCompact);
                Assert.False(vm.GearDiff.IsCompact);
                List<TextBlock> wideBlocks = CompanionStaUi.FindVisualChildren<TextBlock>(card)
                    .Where(CompanionStaUi.IsEffectivelyVisible)
                    .ToList();
                Assert.Contains(wideBlocks, block => block.Text == "Lightning Resistance");
                Assert.Contains(wideBlocks, block => block.Text == "Spirit");
                Assert.Contains(wideBlocks, block => CompanionStaUi.InlineText(block) == "Added: +80 to maximum Life");
                Assert.DoesNotContain(wideBlocks, block => block.Text == "+2 more in Character");
                double wideHeight = card.ActualHeight;

                CompanionStaUi.Layout(view, 560, 800);
                Assert.True(card.IsCompact);
                Assert.True(vm.GearDiff.IsCompact);
                Assert.True(view.ActualWidth <= 560.5);
                Assert.Equal(
                    Visibility.Collapsed,
                    CompanionStaUi.FindNamed<ScrollViewer>(view, "StreamScroll")
                        .ComputedHorizontalScrollBarVisibility);
                List<TextBlock> compactBlocks = CompanionStaUi.FindVisualChildren<TextBlock>(card)
                    .Where(CompanionStaUi.IsEffectivelyVisible)
                    .ToList();
                Assert.Contains(compactBlocks, block => block.Text == "Life");
                Assert.Contains(compactBlocks, block => block.Text == "Fire Resistance");
                Assert.Contains(compactBlocks, block => block.Text == "Cold Resistance");
                Assert.DoesNotContain(compactBlocks, block => block.Text == "Lightning Resistance");
                Assert.DoesNotContain(compactBlocks, block => block.Text == "Spirit");
                Assert.Contains(compactBlocks, block => block.Text == "+2 more in Character");
                Assert.DoesNotContain(
                    compactBlocks,
                    block => CompanionStaUi.InlineText(block).StartsWith("Added:", StringComparison.Ordinal));
                Assert.DoesNotContain(
                    compactBlocks,
                    block => CompanionStaUi.InlineText(block).StartsWith("Removed:", StringComparison.Ordinal));
                Assert.True(card.ActualHeight < wideHeight);
                Assert.True(card.ActualHeight <= 240, $"Compact gear diff height {card.ActualHeight} was too tall.");
            }
            finally
            {
                toasts.Dispose();
            }
        });
    }

    [Fact]
    public void GearDiffCard_preserves_explicit_compact_setting_when_laid_out_wide()
    {
        CompanionStaUi.RunWithBindingTrace(() =>
        {
            (LiveViewModel vm, _, ToastService toasts) = CreateViewModel(FiveDeltaResult());
            try
            {
                vm.ApplySnapshot(LiveTestData.Ready() with
                {
                    Staging = new StagingState { TtlSeconds = 90, Clips = [Clip("clip1")] },
                    GearSlots =
                    [
                        new GearSlotInfo { Slot = "Helm", Occupied = true, Name = "Gale Crown", Rarity = "unique" },
                    ],
                });
                vm.GearDiff.ToggleCompareCommand.Execute(null);
                var card = new GearDiffCardControl { DataContext = vm.GearDiff, IsCompact = true };
                CompanionStaUi.Layout(card, 900, 400);

                Assert.True(card.IsCompact);
                Assert.True(vm.GearDiff.IsCompact);
                Assert.Equal(3, vm.GearDiff.InlineDeltas.Count);
                Assert.Equal(2, vm.GearDiff.HiddenDeltaCount);
                Assert.True(vm.GearDiff.ShowCompactOverflow);
                Assert.Equal("+2 more in Character", vm.GearDiff.CompactOverflowText);
            }
            finally
            {
                toasts.Dispose();
            }
        });
    }

    private sealed class NoopDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
