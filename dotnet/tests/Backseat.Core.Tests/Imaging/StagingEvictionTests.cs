using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Imaging;
using Xunit;

namespace Backseat.Core.Tests.Imaging;

public sealed class StagingEvictionTests
{
    [Fact]
    public void Default_screen_config_and_view_cap_clips_at_ten()
    {
        Assert.Equal(10, new ScreenConfig().MaxStagedClips);
        Assert.Equal(10, new ScreenConfigView().MaxStagedClips);
    }

    [Fact]
    public void Add_clipboard_keeps_ten_items_then_evicts_oldest_with_label()
    {
        var staging = new StagingManager(new ScreenConfig());
        for (int index = 1; index <= 10; index++)
        {
            int count = staging.AddClipboard(
                $"Item {index}",
                $"Item {index}",
                "",
                out IReadOnlyList<string> evicted);
            Assert.Equal(index, count);
            Assert.Empty(evicted);
        }

        (_, IReadOnlyList<StagedItemInfo> atCap) = staging.ListItems();
        Assert.Equal(
            Enumerable.Range(1, 10).Select(index => $"Item {index}"),
            atCap.Select(item => item.Label));

        int eleventh = staging.AddClipboard("Item 11", "Item 11", "", out IReadOnlyList<string> evictedOnEleventh);
        Assert.Equal(10, eleventh);
        Assert.Equal(["Item 1"], evictedOnEleventh);

        (_, IReadOnlyList<StagedItemInfo> afterEviction) = staging.ListItems();
        Assert.Equal(
            Enumerable.Range(2, 10).Select(index => $"Item {index}"),
            afterEviction.Select(item => item.Label));
    }

    [Fact]
    public void Add_clipboard_reports_derived_poe2_item_name_and_custom_cap()
    {
        var staging = new StagingManager(new ScreenConfig { MaxStagedClips = 2 });
        staging.AddClipboard(PoeItem("Gale Crown"));
        staging.AddClipboard(PoeItem("Storm Song"));
        staging.AddClipboard(PoeItem("Doom Loop"), null, null, out IReadOnlyList<string> evicted);

        Assert.Equal(["Gale Crown"], evicted);
    }

    [Fact]
    public void Cap_shrink_reports_multiple_evictions_and_formats_plural_notice()
    {
        var cfg = new ScreenConfig { MaxStagedClips = 5 };
        var staging = new StagingManager(cfg);
        for (int index = 1; index <= 5; index++)
        {
            staging.AddClipboard($"Item {index}", $"Item {index}", "");
        }

        cfg.MaxStagedClips = 2;
        int count = staging.AddClipboard("Item 6", "Item 6", "", out IReadOnlyList<string> evicted);

        Assert.Equal(2, count);
        Assert.Equal(["Item 1", "Item 2", "Item 3", "Item 4"], evicted);
        Assert.Equal("2-item limit reached; dropped 4 oldest items.", StagingEvictionNotice.Format(2, evicted));
        Assert.Equal(
            ["Item 5", "Item 6"],
            staging.ListItems().Clips.Select(item => item.Label));
    }

    [Fact]
    public void Custom_cap_of_one_keeps_only_latest_item_and_reports_eviction()
    {
        var staging = new StagingManager(new ScreenConfig { MaxStagedClips = 1 });
        Assert.Equal(1, staging.AddClipboard("first", "first", ""));
        Assert.Equal(1, staging.AddClipboard("second", "second", "", out IReadOnlyList<string> evicted));

        Assert.Equal(["first"], evicted);
        Assert.Equal(["second"], staging.ListItems().Clips.Select(item => item.Label));
        Assert.Equal("1-item limit reached; dropped oldest item (first).", StagingEvictionNotice.Format(1, evicted));
    }

    [Fact]
    public void Whitespace_clipboard_add_returns_cleanly_without_eviction_or_mutation()
    {
        var staging = new StagingManager(new ScreenConfig { MaxStagedClips = 2 });
        staging.AddClipboard("first", "first", "");
        staging.AddClipboard("second", "second", "");

        int count = staging.AddClipboard(" \n\t ", "ignored", "", out IReadOnlyList<string> evicted);

        Assert.Equal(2, count);
        Assert.Empty(evicted);
        Assert.Equal(["first", "second"], staging.ListItems().Clips.Select(item => item.Label));
    }

    [Fact]
    public void Eviction_notice_formats_dynamic_limit_label_and_unnamed_fallback()
    {
        Assert.Equal(
            "10-item limit reached; dropped oldest item (Gale Crown).",
            StagingEvictionNotice.Format(10, ["Gale Crown"]));
        Assert.Equal(
            "4-item limit reached; dropped oldest item.",
            StagingEvictionNotice.Format(4, [""]));
        Assert.Equal("", StagingEvictionNotice.Format(10, []));
    }

    [Fact]
    public void Ui_event_bus_preserves_eviction_notice_and_cap()
    {
        var bus = new UiEventBus();
        bus.EmitStaging(new StagingState
        {
            TtlSeconds = 90,
            MaxStagedClips = 10,
            EvictionNotice = "10-item limit reached; dropped oldest item (Item 1).",
            Clips =
            [
                new StagedItemInfo
                {
                    Id = "clip-2",
                    Kind = "clipboard",
                    Label = "Item 2",
                    TtlRemainingS = 60,
                },
            ],
        });

        StagingState snapshot = bus.GetSnapshot().Staging;
        Assert.Equal(10, snapshot.MaxStagedClips);
        Assert.Equal("10-item limit reached; dropped oldest item (Item 1).", snapshot.EvictionNotice);
    }

    private static string PoeItem(string name) =>
        $"Item Class: Bows\r\nRarity: Rare\r\n{name}\r\nDualstring Bow\r\n--------\r\nBody";
}
