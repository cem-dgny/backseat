using Backseat.Core.Contracts;
using Backseat.Core.Imaging;
using Xunit;

namespace Backseat.Core.Tests.Imaging;

public sealed class StagingPreviewTests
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

    [Fact]
    public void List_items_reuses_cached_image_preview_instance_for_unchanged_images()
    {
        var staging = new StagingManager(new ScreenConfig());
        staging.AddImage(Shot([1, 2, 3, 4], width: 320, height: 200), "Map");

        StagedItemInfo first = Assert.Single(staging.ListItems().Images);
        StagedItemInfo second = Assert.Single(staging.ListItems().Images);

        ImagePreview firstPreview = Assert.IsType<ImagePreview>(first.Preview);
        ImagePreview secondPreview = Assert.IsType<ImagePreview>(second.Preview);
        Assert.Same(firstPreview, secondPreview);
    }

    private static CapturedImage Shot(
        byte[] data,
        string mime = "image/jpeg",
        ulong dhash = 0,
        int width = 0,
        int height = 0)
    {
        return new CapturedImage(data, mime, dhash, 0.0, width, height);
    }

    [Fact]
    public void Add_image_with_label_preserves_custom_label_and_falls_back_per_index()
    {
        var staging = new StagingManager(new ScreenConfig());
        Assert.Equal(1, staging.AddImage(Shot([1], width: 320, height: 200), "Dropped map"));
        Assert.Equal(2, staging.AddImage(Shot([2], width: 320, height: 200)));
        Assert.Equal(3, staging.AddImage(Shot([3], width: 320, height: 200), "   "));
        Assert.Equal(4, staging.AddImage(Shot([4], width: 320, height: 200), "another label"));

        IReadOnlyList<StagedItemInfo> images = staging.ListItems().Images;
        Assert.Equal(4, images.Count);
        Assert.Equal("Dropped map", images[0].Label);
        Assert.Equal("Screenshot 2", images[1].Label);
        Assert.Equal("Screenshot 3", images[2].Label);
        Assert.Equal("another label", images[3].Label);
        Assert.All(images, item => Assert.Contains("320x200", item.Detail));
    }

    [Fact]
    public void List_items_includes_image_preview_for_small_payloads()
    {
        var staging = new StagingManager(new ScreenConfig());
        byte[] data = [1, 2, 3, 4];
        CapturedImage image = Shot(data, mime: "image/jpeg", width: 640, height: 480);
        staging.AddImage(image, "Map");
        staging.AddClipboard("RARE BOOTS\n+30% movement speed");

        (IReadOnlyList<StagedItemInfo> images, IReadOnlyList<StagedItemInfo> clips) =
            staging.ListItems();

        StagedItemInfo staged = Assert.Single(images);
        ImagePreview preview = Assert.IsType<ImagePreview>(staged.Preview);
        Assert.Same(data, preview.Data);
        Assert.Equal("image/jpeg", preview.Mime);
        Assert.Equal(640, preview.Width);
        Assert.Equal(480, preview.Height);
        Assert.Equal("img-1", staged.Id);
        Assert.Equal("image", staged.Kind);
        Assert.Equal("Map", staged.Label);

        StagedItemInfo clip = Assert.Single(clips);
        Assert.Null(clip.Preview);
    }

    [Fact]
    public void Preview_omits_oversized_and_empty_payloads_and_defaults_blank_mime()
    {
        var staging = new StagingManager(new ScreenConfig { MaxStagedImages = 4 });
        staging.AddImage(Shot(new byte[ImageImportLimits.MaxPreviewBytes + 1], width: 10, height: 10));
        staging.AddImage(Shot([], width: 10, height: 10));
        staging.AddImage(Shot([7], mime: "  ", width: 10, height: 10));
        staging.AddImage(Shot(new byte[ImageImportLimits.MaxPreviewBytes], width: 20, height: 30));

        IReadOnlyList<StagedItemInfo> images = staging.ListItems().Images;
        Assert.Equal(4, images.Count);
        Assert.Null(images[0].Preview);
        Assert.Null(images[1].Preview);
        ImagePreview defaulted = Assert.IsType<ImagePreview>(images[2].Preview);
        Assert.Equal("image/png", defaulted.Mime);
        Assert.Equal("Screenshot 3", images[2].Label);
        ImagePreview atLimit = Assert.IsType<ImagePreview>(images[3].Preview);
        Assert.Equal(ImageImportLimits.MaxPreviewBytes, atLimit.Data.Length);
        Assert.Equal(20, atLimit.Width);
        Assert.Equal(30, atLimit.Height);
    }

    [Fact]
    public void Labeled_add_still_honors_cap_and_ttl_and_drains_original_images()
    {
        var clock = new FakeClock();
        var staging = new StagingManager(
            new ScreenConfig { MaxStagedImages = 2, StagingTtlSeconds = 90 },
            clock);
        CapturedImage first = Shot([1], dhash: 1, width: 100, height: 80);
        CapturedImage second = Shot([2], dhash: 2, width: 100, height: 80);
        CapturedImage third = Shot([3], dhash: 3, width: 100, height: 80);

        Assert.Equal(1, staging.AddImage(first, "first"));
        Assert.Equal(2, staging.AddImage(second, "second"));
        Assert.Equal(2, staging.AddImage(third, "third"));

        IReadOnlyList<StagedItemInfo> images = staging.ListItems().Images;
        Assert.Equal(["second", "third"], images.Select(item => item.Label).ToArray());
        Assert.Equal(90.0, images[0].TtlRemainingS);

        clock.Advance(45);
        images = staging.ListItems().Images;
        Assert.All(images, item => Assert.Equal(45.0, item.TtlRemainingS));

        clock.Advance(46);
        Assert.Equal(0, staging.ImageCount);
        Assert.Empty(staging.ListItems().Images);
        Assert.Empty(staging.DrainImages(null));

        staging.AddImage(first, "fresh");
        clock.Advance(89);
        Assert.Equal(1, staging.ImageCount);
        Assert.Equal([first], staging.DrainImages(null));
        Assert.Equal(0, staging.ImageCount);
    }

    [Fact]
    public void One_argument_add_uses_fallback_label_and_preview()
    {
        var staging = new StagingManager(new ScreenConfig());
        CapturedImage image = Shot([42], mime: "image/bmp", width: 50, height: 60);
        staging.AddImage(image);

        StagedItemInfo staged = Assert.Single(staging.ListItems().Images);
        Assert.Equal("Screenshot 1", staged.Label);
        Assert.Equal("50x60 (1 KB)", staged.Detail);
        ImagePreview preview = Assert.IsType<ImagePreview>(staged.Preview);
        Assert.Same(image.Data, preview.Data);
        Assert.Equal("image/bmp", preview.Mime);
    }
}
