using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Backseat.Core.Knowledge;

namespace Backseat.App.Infrastructure;

/// <summary>
/// Hardened loader for locally cached PoE2 wiki icon thumbnails. Enforces
/// containment inside the wiki icons directory, reparse-point rejection, size
/// and magic-byte checks, and in-memory decoding with BitmapCacheOption.OnLoad
/// so icon files are never locked on disk and corrupt data never crashes WPF.
/// </summary>
public static class WikiIconLoader
{
    public static ImageSource? LoadSafeIcon(string? cachedIconPath, string? cacheDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(cachedIconPath))
        {
            return null;
        }

        string root = string.IsNullOrWhiteSpace(cacheDirectory)
            ? Poe2WikiPathSafety.DefaultCacheDirectory()
            : cacheDirectory;
        if (!Poe2WikiIconCache.TryValidateCachedIconPath(cachedIconPath, root, out string validPath))
        {
            return null;
        }

        try
        {
            byte[] bytes = ReadBoundedBytes(validPath, Poe2WikiIconCache.MaxIconBytes);
            if (bytes.Length == 0
                || !Poe2WikiIconCache.TryDetectImageFormat(bytes, out string detectedExtension, out _))
            {
                return null;
            }

            string expectedExtension = Path.GetExtension(validPath);
            if (!string.Equals(expectedExtension, detectedExtension, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            using var stream = new MemoryStream(bytes, writable: false);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private static byte[] ReadBoundedBytes(string path, int maxBytes)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length <= 0 || stream.Length > maxBytes)
        {
            return [];
        }

        using var output = new MemoryStream();
        byte[] buffer = new byte[8192];
        int total = 0;
        while (true)
        {
            int toRead = Math.Min(buffer.Length, maxBytes + 1 - total);
            int read = stream.Read(buffer, 0, toRead);
            if (read <= 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                return [];
            }

            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }
}
