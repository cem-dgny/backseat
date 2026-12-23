using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Backseat.Core.Contracts;

namespace Backseat.App.Infrastructure;

public static class ImagePreviewLoader
{
    private static readonly ConditionalWeakTable<ImagePreview, Dictionary<int, WeakReference<ImageSource>>> ThumbnailCache = new();
    private static readonly object CacheGate = new();

    public static ImageSource? Load(ImagePreview? preview, int decodePixelWidth = 0)
    {
        if (preview?.Data is null || preview.Data.Length == 0)
        {
            return null;
        }

        try
        {
            using var stream = new MemoryStream(preview.Data, writable: false);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
            if (decodePixelWidth > 0)
            {
                bitmap.DecodePixelWidth = decodePixelWidth;
            }

            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static ImageSource? ToThumbnail(ImagePreview? preview, int width = 64, int height = 48)
    {
        _ = height;
        if (preview?.Data is null || preview.Data.Length == 0 || width <= 0)
        {
            return null;
        }

        lock (CacheGate)
        {
            Dictionary<int, WeakReference<ImageSource>> perPreview = ThumbnailCache.GetOrCreateValue(preview);
            if (perPreview.TryGetValue(width, out WeakReference<ImageSource>? existing)
                && existing.TryGetTarget(out ImageSource? cached))
            {
                return cached;
            }
        }

        ImageSource? loaded = Load(preview, width);
        if (loaded is null)
        {
            return null;
        }

        lock (CacheGate)
        {
            Dictionary<int, WeakReference<ImageSource>> perPreview = ThumbnailCache.GetOrCreateValue(preview);
            perPreview[width] = new WeakReference<ImageSource>(loaded);
        }

        return loaded;
    }
}
