using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Backseat.Core.Knowledge;

/// <summary>
/// Disk cache for small Path of Exile 2 wiki icons. Files live under
/// &lt;cacheDir&gt;\icons\&lt;sha256&gt;.&lt;ext&gt; where the extension is derived
/// strictly from verified magic bytes rather than server metadata.
/// </summary>
public sealed class Poe2WikiIconCache
{
    public const int MaxIconBytes = 512 * 1024;
    public const int DefaultMaxIcons = 200;
    public const string IconsFolderName = "icons";

    private const int CopyChunkBytes = 16 * 1024;

    private static readonly string[] SupportedExtensions = [".png", ".webp", ".jpg", ".gif"];

    private readonly string _cacheDirectory;
    private readonly int _maxIcons;

    public Poe2WikiIconCache(string? cacheDirectory = null, int maxIcons = DefaultMaxIcons)
    {
        string rawDirectory = string.IsNullOrWhiteSpace(cacheDirectory)
            ? Poe2WikiPathSafety.DefaultCacheDirectory()
            : cacheDirectory;
        if (!Poe2WikiPathSafety.TryNormalizeLocalPath(rawDirectory, out string normalized))
        {
            throw new ArgumentException(
                "The wiki icon cache directory must be an absolute local drive path.",
                nameof(cacheDirectory));
        }

        if (maxIcons < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxIcons),
                "The wiki icon cache limit must be at least 1.");
        }

        string iconsDirectory = Path.Combine(normalized, IconsFolderName);
        if (!Poe2WikiPathSafety.TryNormalizeLocalPath(iconsDirectory, out string normalizedIcons))
        {
            throw new ArgumentException(
                "The wiki icon cache directory is not a valid local path.",
                nameof(cacheDirectory));
        }

        _cacheDirectory = normalized;
        IconsDirectory = normalizedIcons;
        _maxIcons = maxIcons;
    }

    public string CacheDirectory => _cacheDirectory;

    public string IconsDirectory { get; }

    public int MaxIcons => _maxIcons;

    public static bool TryNormalizeLocalPath(string? rawPath, out string fullPath) =>
        Poe2WikiPathSafety.TryNormalizeLocalPath(rawPath, out fullPath);

    public static bool IsSafeIconFileTitle(string? fileTitle)
    {
        if (string.IsNullOrWhiteSpace(fileTitle))
        {
            return false;
        }

        string trimmed = fileTitle.Trim();
        if (trimmed.Length > 200
            || !trimmed.StartsWith("File:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string name = trimmed[5..];
        if (name.Length == 0
            || name.Length > 190
            || name.StartsWith(' ')
            || name.EndsWith(' ')
            || name.StartsWith('.')
            || name.EndsWith('.')
            || name.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char c in name)
        {
            bool allowed = (c >= 'a' && c <= 'z')
                || (c >= 'A' && c <= 'Z')
                || (c >= '0' && c <= '9')
                || c is ' ' or '_' or '-' or '.' or '\'' or '(' or ')' or ',' or '+';
            if (!allowed)
            {
                return false;
            }
        }

        return true;
    }

    public static string ComputeIconKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(key.Length);
        bool pendingSpace = false;
        foreach (Rune rune in key.Trim().EnumerateRunes())
        {
            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate)
            {
                if (rune.Value is '\t' or '\r' or '\n')
                {
                    pendingSpace = builder.Length > 0;
                }

                continue;
            }

            if (category is UnicodeCategory.SpaceSeparator or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                || rune.Value == ' ')
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(rune.ToString().ToLowerInvariant());
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool TryDetectImageFormat(
        ReadOnlySpan<byte> data,
        out string extension,
        out string mimeType)
    {
        extension = string.Empty;
        mimeType = string.Empty;

        if (data.Length >= 8
            && data[0] == 0x89
            && data[1] == 0x50
            && data[2] == 0x4E
            && data[3] == 0x47
            && data[4] == 0x0D
            && data[5] == 0x0A
            && data[6] == 0x1A
            && data[7] == 0x0A)
        {
            extension = ".png";
            mimeType = "image/png";
            return true;
        }

        if (data.Length >= 3
            && data[0] == 0xFF
            && data[1] == 0xD8
            && data[2] == 0xFF)
        {
            extension = ".jpg";
            mimeType = "image/jpeg";
            return true;
        }

        if (data.Length >= 6
            && data[0] == 0x47
            && data[1] == 0x49
            && data[2] == 0x46
            && data[3] == 0x38
            && (data[4] == 0x37 || data[4] == 0x39)
            && data[5] == 0x61)
        {
            extension = ".gif";
            mimeType = "image/gif";
            return true;
        }

        if (data.Length >= 12
            && data[0] == 0x52
            && data[1] == 0x49
            && data[2] == 0x46
            && data[3] == 0x46
            && data[8] == 0x57
            && data[9] == 0x45
            && data[10] == 0x42
            && data[11] == 0x50)
        {
            uint riffPayloadSize = data[4]
                | ((uint)data[5] << 8)
                | ((uint)data[6] << 16)
                | ((uint)data[7] << 24);
            uint actualPayloadSize = (uint)(data.Length - 8);
            if (riffPayloadSize >= 4 && riffPayloadSize == actualPayloadSize)
            {
                extension = ".webp";
                mimeType = "image/webp";
                return true;
            }
        }

        return false;
    }

    public static bool TryValidateCachedIconPath(
        string? path,
        string? cacheDirectory,
        out string normalizedPath)
    {
        normalizedPath = string.Empty;
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(cacheDirectory))
        {
            return false;
        }

        if (!Poe2WikiPathSafety.TryNormalizeLocalPath(cacheDirectory, out string normalizedRoot))
        {
            return false;
        }

        string iconsDirectory = Path.Combine(normalizedRoot, IconsFolderName);
        if (!Poe2WikiPathSafety.TryNormalizeLocalPath(iconsDirectory, out string normalizedIcons))
        {
            return false;
        }

        if (!Poe2WikiPathSafety.TryNormalizeLocalPath(path, out string normalized)
            || !IsUnderDirectory(normalized, normalizedIcons)
            || !IsValidCachedIconFileName(Path.GetFileName(normalized)))
        {
            return false;
        }

        if (!Poe2WikiPathSafety.IsReparsePointChainSafeNormalized(normalized))
        {
            return false;
        }

        try
        {
            if (!File.Exists(normalized))
            {
                return false;
            }

            var info = new FileInfo(normalized);
            if (info.Length <= 0 || info.Length > MaxIconBytes)
            {
                return false;
            }

            byte[] bytes = ReadBoundedFile(normalized, MaxIconBytes);
            if (!TryDetectImageFormat(bytes, out string detectedExtension, out _))
            {
                return false;
            }

            string expectedExtension = Path.GetExtension(normalized);
            if (!string.Equals(expectedExtension, detectedExtension, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            normalizedPath = normalized;
            return true;
        }
        catch (Exception ex) when (Poe2WikiPathSafety.IsFileAccessException(ex))
        {
            return false;
        }
    }

    public bool TryGetCachedPath(string key, out string path)
    {
        path = string.Empty;
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        if (!Poe2WikiPathSafety.IsReparsePointChainSafe(IconsDirectory))
        {
            return false;
        }

        string hash = ComputeIconKey(key);
        if (hash.Length == 0)
        {
            return false;
        }

        foreach (string extension in SupportedExtensions)
        {
            string candidate = Path.Combine(IconsDirectory, string.Concat(hash, extension));
            if (TryValidateCachedIconPath(candidate, _cacheDirectory, out string validPath))
            {
                path = validPath;
                return true;
            }
        }

        return false;
    }

    public Task<string?> SaveIconAsync(string key, byte[] data, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        return SaveIconAsync(key, new ReadOnlyMemory<byte>(data), ct, onBytesWritten: null);
    }

    internal async Task<string?> SaveIconAsync(
        string key,
        ReadOnlyMemory<byte> data,
        CancellationToken ct,
        Action<int>? onBytesWritten)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new ArgumentException("An icon cache key is required.", nameof(key));
        }

        if (data.Length == 0)
        {
            throw new InvalidDataException("The wiki icon data is empty.");
        }

        if (data.Length > MaxIconBytes)
        {
            throw new InvalidDataException(
                $"The wiki icon exceeded the maximum allowed size of {MaxIconBytes} bytes.");
        }

        if (!TryDetectImageFormat(data.Span, out string extension, out _))
        {
            throw new InvalidDataException(
                "The wiki icon data is not a valid PNG, WebP, JPEG, or GIF image.");
        }

        ct.ThrowIfCancellationRequested();

        string hash = ComputeIconKey(key);
        if (hash.Length == 0)
        {
            throw new ArgumentException("The icon cache key is not usable.", nameof(key));
        }

        string fileName = string.Concat(hash, extension);
        if (!Poe2WikiPathSafety.TryResolveUnderDirectory(IconsDirectory, fileName, out string targetPath))
        {
            throw new InvalidOperationException("The wiki icon cache file path is not allowed.");
        }

        Poe2WikiPathSafety.EnsureNoReparsePointChain(
            IconsDirectory,
            "The PoE2 wiki icon cache directory");
        if (!Directory.Exists(IconsDirectory))
        {
            Directory.CreateDirectory(IconsDirectory);
            Poe2WikiPathSafety.EnsureNoReparsePointChain(
                IconsDirectory,
                "The PoE2 wiki icon cache directory");
        }

        Poe2WikiPathSafety.EnsureNoReparsePointChain(
            targetPath,
            "The PoE2 wiki icon cache file");

        string partPath = Path.Combine(
            IconsDirectory,
            string.Concat(hash, ".", Guid.NewGuid().ToString("N"), ".part"));
        bool moved = false;
        try
        {
            Poe2WikiPathSafety.EnsureNoReparsePointChain(
                partPath,
                "The PoE2 wiki icon cache temp file");
            await using (var stream = new FileStream(
                partPath,
                new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    BufferSize = CopyChunkBytes,
                    Options = FileOptions.Asynchronous,
                }))
            {
                int total = 0;
                while (total < data.Length)
                {
                    ct.ThrowIfCancellationRequested();
                    int chunk = Math.Min(CopyChunkBytes, data.Length - total);
                    await stream.WriteAsync(data.Slice(total, chunk), ct).ConfigureAwait(false);
                    total += chunk;
                    onBytesWritten?.Invoke(total);
                }

                await stream.FlushAsync(ct).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            ct.ThrowIfCancellationRequested();
            Poe2WikiPathSafety.EnsureNoReparsePointChain(
                IconsDirectory,
                "The PoE2 wiki icon cache directory");
            Poe2WikiPathSafety.EnsureNoReparsePointChain(
                targetPath,
                "The PoE2 wiki icon cache file");
            File.Move(partPath, targetPath, overwrite: true);
            moved = true;
        }
        finally
        {
            if (!moved)
            {
                Poe2WikiPathSafety.TryDeleteFile(partPath);
            }
        }

        PruneOldIcons(targetPath);
        return targetPath;
    }

    private void PruneOldIcons(string currentPath)
    {
        try
        {
            if (!Directory.Exists(IconsDirectory))
            {
                return;
            }

            Poe2WikiPathSafety.EnsureNoReparsePointChain(
                IconsDirectory,
                "The PoE2 wiki icon cache directory");
            string[] files = Directory.GetFiles(
                IconsDirectory,
                "*",
                SearchOption.TopDirectoryOnly);
            var icons = new List<(string Path, DateTime LastWriteUtc)>();
            foreach (string file in files)
            {
                string extension = Path.GetExtension(file);
                if (!SupportedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!Poe2WikiPathSafety.IsReparsePointChainSafeNormalized(file))
                {
                    continue;
                }

                try
                {
                    icons.Add((file, File.GetLastWriteTimeUtc(file)));
                }
                catch (Exception ex) when (Poe2WikiPathSafety.IsFileAccessException(ex))
                {
                    // Skip files that disappear or cannot be inspected.
                }
            }

            if (icons.Count <= _maxIcons)
            {
                return;
            }

            icons.Sort(static (left, right) =>
            {
                int timeComparison = left.LastWriteUtc.CompareTo(right.LastWriteUtc);
                return timeComparison != 0
                    ? timeComparison
                    : StringComparer.OrdinalIgnoreCase.Compare(left.Path, right.Path);
            });

            int remaining = icons.Count;
            for (int i = 0; i < icons.Count && remaining > _maxIcons; i++)
            {
                string candidate = icons[i].Path;
                if (string.Equals(candidate, currentPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (Poe2WikiPathSafety.TryDeleteFile(candidate) || !File.Exists(candidate))
                {
                    remaining--;
                }
            }
        }
        catch (Exception ex) when (
            Poe2WikiPathSafety.IsFileAccessException(ex) || ex is InvalidOperationException)
        {
            // Pruning is best effort and never fails an icon save.
        }
    }

    private static bool IsValidCachedIconFileName(string fileName)
    {
        if (fileName.Length <= 65 || fileName[64] != '.')
        {
            return false;
        }

        for (int i = 0; i < 64; i++)
        {
            char c = fileName[i];
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
            {
                return false;
            }
        }

        string extension = fileName[64..];
        return extension is ".png" or ".webp" or ".jpg" or ".gif";
    }

    private static bool IsUnderDirectory(string candidate, string directory)
    {
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        string trimmedDirectory = Path.TrimEndingDirectorySeparator(directory);
        string prefix = Path.EndsInDirectorySeparator(trimmedDirectory)
            ? trimmedDirectory
            : trimmedDirectory + Path.DirectorySeparatorChar;
        return candidate.StartsWith(prefix, comparison)
            && !string.Equals(candidate, trimmedDirectory, comparison);
    }

    private static byte[] ReadBoundedFile(string path, int maxBytes)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > maxBytes)
        {
            throw new IOException($"The wiki icon file exceeds {maxBytes} bytes.");
        }

        using var output = new MemoryStream();
        byte[] buffer = new byte[8192];
        int total = 0;
        while (true)
        {
            int read = stream.Read(buffer, 0, buffer.Length);
            if (read <= 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                throw new IOException($"The wiki icon file exceeds {maxBytes} bytes.");
            }

            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }
}
