using Backseat.Core.Contracts;
using Backseat.Core.Imaging;
using Xunit;

namespace Backseat.Core.Tests.Imaging;

public sealed class StagingManagerTests
{
    private sealed class FakeClock : IClock
    {
        public double MonotonicSeconds { get; set; } = 1000.0;

        public double UnixSeconds { get; set; } = 5000.0;

        public DateTimeOffset UtcNow => DateTimeOffset.UnixEpoch.AddSeconds(UnixSeconds);

        public void Advance(double seconds)
        {
            MonotonicSeconds += seconds;
            UnixSeconds += seconds;
        }
    }

    private static CapturedImage Shot(byte[] data, ulong dhash = 0, int width = 0, int height = 0)
    {
        return new CapturedImage(data, "image/jpeg", dhash, 0.0, width, height);
    }

    [Fact]
    public void Fifo_cap_evicts_oldest()
    {
        var staging = new StagingManager(new ScreenConfig { MaxStagedImages = 2, MaxStagedClips = 2 });
        CapturedImage a = Shot([1]);
        CapturedImage b = Shot([2]);
        CapturedImage c = Shot([3]);
        Assert.Equal(1, staging.AddImage(a));
        Assert.Equal(2, staging.AddImage(b));
        Assert.Equal(2, staging.AddImage(c));
        Assert.Equal([b, c], staging.DrainImages(null));

        Assert.Equal(1, staging.AddClipboard("one"));
        Assert.Equal(2, staging.AddClipboard("two"));
        Assert.Equal(2, staging.AddClipboard("three"));
        Assert.Equal(["two", "three"], staging.DrainClips(null));
    }

    [Fact]
    public void Cap_below_one_still_keeps_latest_item()
    {
        var staging = new StagingManager(new ScreenConfig { MaxStagedImages = 0, MaxStagedClips = -3 });
        staging.AddImage(Shot([1]));
        Assert.Equal(1, staging.AddImage(Shot([2])));
        Assert.Equal([2], staging.DrainImages(null).Select(img => img.Data[0]).ToArray());

        staging.AddClipboard("x");
        Assert.Equal(1, staging.AddClipboard("y"));
        Assert.Equal(["y"], staging.DrainClips(null));
    }

    [Fact]
    public void Ttl_expiry()
    {
        var clock = new FakeClock();
        var staging = new StagingManager(new ScreenConfig { StagingTtlSeconds = 90 }, clock);
        CapturedImage old = Shot([1]);
        CapturedImage fresh = Shot([2]);
        staging.AddImage(old);
        staging.AddClipboard("old clip");
        clock.Advance(60);
        staging.AddImage(fresh);
        staging.AddClipboard("new clip");
        Assert.Equal(2, staging.ImageCount);
        Assert.Equal(2, staging.ClipCount);

        clock.Advance(31); // "old" is now 91 s old, "new" 31 s
        Assert.Equal(1, staging.ImageCount);
        Assert.Equal(1, staging.ClipCount);
        Assert.Equal([fresh], staging.DrainImages(null));
        Assert.Equal(["new clip"], staging.DrainClips(null));

        // Expired items are purged before the count an add returns.
        staging.AddImage(old);
        clock.Advance(200);
        Assert.Equal(1, staging.AddImage(fresh));
    }

    [Fact]
    public void Ttl_zero_never_expires()
    {
        var clock = new FakeClock();
        var staging = new StagingManager(new ScreenConfig { StagingTtlSeconds = 0 }, clock);
        staging.AddImage(Shot([1]));
        staging.AddClipboard("a");
        clock.Advance(1_000_000);
        Assert.Equal(1, staging.ImageCount);
        Assert.Equal(1, staging.ClipCount);
    }

    [Fact]
    public void Dhash_dedupe_of_live_capture()
    {
        var staging = new StagingManager(new ScreenConfig());
        CapturedImage staged = Shot([1], dhash: 0b1111_0000);

        staging.AddImage(staged);
        CapturedImage near = Shot([2], dhash: 0b1111_0011); // 2 bits differ: same scene
        Assert.Equal([staged], staging.DrainImages(near));
        Assert.Equal(0, staging.ImageCount);

        staging.AddImage(staged);
        CapturedImage far = Shot([3], dhash: 0b1111_0111); // 3 bits differ: new scene
        Assert.Equal([staged, far], staging.DrainImages(far));

        staging.AddImage(staged);
        CapturedImage unhashed = Shot([4], dhash: 0); // 0 means "no hash", never a match
        Assert.Equal([staged, unhashed], staging.DrainImages(unhashed));

        staging.AddImage(Shot([5], dhash: 0));
        Assert.Equal(2, staging.DrainImages(Shot([6], dhash: 0b1)).Count);

        // Nothing staged: the live capture is always used.
        Assert.Equal([near], staging.DrainImages(near));
        Assert.Empty(staging.DrainImages(null));
    }

    [Fact]
    public void Dedupe_compares_live_only_with_newest_staged()
    {
        var staging = new StagingManager(new ScreenConfig());
        CapturedImage first = Shot([1], dhash: 0xABCD);
        CapturedImage second = Shot([2], dhash: 0x1234_0000);
        staging.AddImage(first);
        staging.AddImage(second);
        CapturedImage live = Shot([3], dhash: 0xABCD); // matches the older staged shot only
        Assert.Equal([first, second, live], staging.DrainImages(live));
    }

    [Fact]
    public void Clipboard_dedupe_of_live_text()
    {
        var staging = new StagingManager(new ScreenConfig());
        staging.AddClipboard("Item A\n");
        Assert.Equal(["Item A\n"], staging.DrainClips("  Item A  "));

        staging.AddClipboard("Item A");
        Assert.Equal(["Item A", "Item B"], staging.DrainClips("Item B"));

        Assert.Equal(["Item C"], staging.DrainClips("Item C"));
        Assert.Empty(staging.DrainClips(null));
        Assert.Empty(staging.DrainClips("   "));
    }

    [Fact]
    public void Blank_clipboard_is_not_staged()
    {
        var staging = new StagingManager(new ScreenConfig());
        Assert.Equal(0, staging.AddClipboard(""));
        Assert.Equal(0, staging.AddClipboard(" \n\t "));
        staging.AddClipboard("real");
        Assert.Equal(1, staging.AddClipboard("   "));
    }

    [Fact]
    public void Dedupe_disabled_keeps_duplicates()
    {
        var staging = new StagingManager(new ScreenConfig { DedupeLiveCapture = false });
        CapturedImage staged = Shot([1], dhash: 0xFF);
        staging.AddImage(staged);
        CapturedImage live = Shot([2], dhash: 0xFF);
        Assert.Equal([staged, live], staging.DrainImages(live));

        staging.AddClipboard("same");
        Assert.Equal(["same", "same"], staging.DrainClips("same"));
    }

    [Fact]
    public void Clear_empties_both_queues()
    {
        var staging = new StagingManager(new ScreenConfig());
        staging.AddImage(Shot([1]));
        staging.AddClipboard("a");
        staging.Clear();
        Assert.Equal(0, staging.ImageCount);
        Assert.Equal(0, staging.ClipCount);
        Assert.Empty(staging.DrainImages(null));
        Assert.Empty(staging.DrainClips(null));
    }

    [Fact]
    public void List_items_metadata_matches_python()
    {
        var clock = new FakeClock();
        var staging = new StagingManager(new ScreenConfig { StagingTtlSeconds = 90 }, clock);
        CapturedImage image = Shot(new byte[2048], width: 1600, height: 900);
        staging.AddImage(image);
        staging.AddClipboard("Item Class: Wands\nRarity: Rare\nBlight Spire\nWithered Wand\n--------\n");
        staging.AddClipboard("hello\nworld");
        clock.Advance(30);

        (IReadOnlyList<StagedItemInfo> images, IReadOnlyList<StagedItemInfo> clips) = staging.ListItems();

        StagedItemInfo imageInfo = Assert.Single(images);
        Assert.Equal("img-1", imageInfo.Id);
        Assert.Equal("image", imageInfo.Kind);
        Assert.Equal("Screenshot 1", imageInfo.Label);
        Assert.Equal("1600x900 (2 KB)", imageInfo.Detail);
        Assert.Equal(60.0, imageInfo.TtlRemainingS);
        Assert.Equal(5000.0, imageInfo.CreatedAt);

        Assert.Equal(2, clips.Count);
        Assert.Equal("clip-2", clips[0].Id);
        Assert.Equal("clipboard", clips[0].Kind);
        Assert.Equal("Blight Spire", clips[0].Label);
        Assert.Equal("Wands", clips[0].Detail);
        Assert.Equal(60.0, clips[0].TtlRemainingS);
        Assert.Equal(5000.0, clips[0].CreatedAt);

        Assert.Equal("clip-3", clips[1].Id);
        Assert.Equal("hello", clips[1].Label);
        Assert.Equal("11 chars", clips[1].Detail);
        Assert.Equal(60.0, clips[1].TtlRemainingS);
        Assert.Equal(5000.0, clips[1].CreatedAt);
    }

    [Fact]
    public void List_items_truncates_labels_and_handles_unknown_dimensions()
    {
        var staging = new StagingManager(new ScreenConfig());
        staging.AddImage(Shot(new byte[10]));
        string longLine = new('a', 80);
        staging.AddClipboard(longLine);
        staging.AddClipboard("   \nItem Class: Rings\n   \nRarity: Rare\n");

        (IReadOnlyList<StagedItemInfo> images, IReadOnlyList<StagedItemInfo> clips) = staging.ListItems();

        Assert.Equal("1 KB", images[0].Detail);
        Assert.Equal(new string('a', 60), clips[0].Label);
        Assert.Equal("80 chars", clips[0].Detail);
        // Fewer than 3 non-empty lines: falls back to first line.
        Assert.Equal("Item Class: Rings", clips[1].Label);
        Assert.Equal("39 chars", clips[1].Detail);
    }

    [Fact]
    public void Remove_item_by_id_and_purge_before_lookup()
    {
        var clock = new FakeClock();
        var staging = new StagingManager(new ScreenConfig { StagingTtlSeconds = 90 }, clock);
        staging.AddImage(Shot([1]));
        staging.AddClipboard("a");
        Assert.True(staging.RemoveItem("img-1"));
        Assert.False(staging.RemoveItem("img-1"));
        Assert.True(staging.RemoveItem("clip-2"));
        Assert.False(staging.RemoveItem("clip-2"));

        staging.AddClipboard("stale");
        clock.Advance(91);
        Assert.False(staging.RemoveItem("clip-3"));
        Assert.Equal(0, staging.ClipCount);
    }
}
