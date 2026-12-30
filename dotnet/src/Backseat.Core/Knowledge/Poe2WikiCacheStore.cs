using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Backseat.Core.Contracts;

namespace Backseat.Core.Knowledge;

/// <summary>
/// Shared local Windows path hardening, reparse-point rejection, and bounded
/// helper utilities for PoE2 wiki cache storage.
/// </summary>
public static class Poe2WikiPathSafety
{
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    public static string DefaultCacheDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            localAppData = Path.GetTempPath();
        }

        return Path.Combine(localAppData, "Backseat", "cache", "poe2wiki");
    }

    public static bool TryNormalizeLocalPath(string? rawPath, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return false;
        }

        string candidate = rawPath;
        if (candidate.Length == 0)
        {
            return false;
        }

        foreach (char c in candidate)
        {
            if (char.IsControl(c))
            {
                return false;
            }
        }

        if (HasDisallowedPathPrefix(candidate))
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            if (!HasWindowsDriveRoot(candidate)
                || HasAlternateDataStreamColon(candidate)
                || HasUnsafeWindowsPathSegments(candidate))
            {
                return false;
            }
        }
        else if (!Path.IsPathFullyQualified(candidate))
        {
            return false;
        }

        if (!Path.IsPathFullyQualified(candidate))
        {
            return false;
        }

        string normalized;
        try
        {
            normalized = Path.GetFullPath(candidate);
        }
        catch (Exception ex) when (
            ex is ArgumentException
                or NotSupportedException
                or PathTooLongException
                or System.Security.SecurityException)
        {
            return false;
        }

        if (normalized.Length == 0 || HasDisallowedPathPrefix(normalized))
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            if (!HasWindowsDriveRoot(normalized)
                || HasAlternateDataStreamColon(normalized)
                || HasUnsafeWindowsPathSegments(normalized))
            {
                return false;
            }
        }
        else if (!Path.IsPathFullyQualified(normalized))
        {
            return false;
        }

        fullPath = Path.TrimEndingDirectorySeparator(normalized);
        if (fullPath.Length == 0)
        {
            return false;
        }

        return true;
    }

    public static bool TryResolveUnderDirectory(
        string baseDirectory,
        string relativePath,
        out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(relativePath)
            || relativePath.Length > 512
            || relativePath[0] == '/'
            || relativePath[0] == '\\'
            || relativePath.Contains('\\', StringComparison.Ordinal)
            || relativePath.Contains(':', StringComparison.Ordinal)
            || relativePath.Contains("..", StringComparison.Ordinal)
            || (OperatingSystem.IsWindows() && HasUnsafeWindowsPathSegments(relativePath)))
        {
            return false;
        }

        if (!TryNormalizeLocalPath(baseDirectory, out string normalizedBase))
        {
            return false;
        }

        string combined = Path.Combine(
            normalizedBase,
            relativePath.Replace('/', Path.DirectorySeparatorChar));
        string candidate;
        try
        {
            candidate = Path.GetFullPath(combined);
        }
        catch (Exception ex) when (
            ex is ArgumentException
                or NotSupportedException
                or PathTooLongException
                or System.Security.SecurityException)
        {
            return false;
        }

        string trimmedBase = Path.TrimEndingDirectorySeparator(normalizedBase);
        string prefix = Path.EndsInDirectorySeparator(trimmedBase)
            ? trimmedBase
            : trimmedBase + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(prefix, PathComparison)
            || string.Equals(candidate, trimmedBase, PathComparison))
        {
            return false;
        }

        fullPath = candidate;
        return true;
    }

    public static bool IsReparsePointChainSafe(string? path)
    {
        if (!TryNormalizeLocalPath(path, out string normalized))
        {
            return false;
        }

        return IsReparsePointChainSafeNormalized(normalized);
    }

    public static void EnsureNoReparsePointChain(string path, string label)
    {
        if (!TryNormalizeLocalPath(path, out string normalized))
        {
            throw new InvalidOperationException($"{label} is not a valid local path.");
        }

        foreach (string entry in EnumerateSelfAndAncestors(normalized))
        {
            if (!TryGetIsReparsePoint(entry, out bool isReparse) || isReparse)
            {
                throw new InvalidOperationException($"{label} includes a symlink or reparse point.");
            }
        }
    }

    public static bool TryGetIsReparsePoint(string path, out bool isReparse)
    {
        isReparse = false;
        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            isReparse = (attributes & FileAttributes.ReparsePoint) != 0;
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            return false;
        }
    }

    public static bool TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
                return true;
            }
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            // Best-effort cleanup; locked files are ignored.
        }

        return false;
    }

    public static bool IsFileAccessException(Exception ex) =>
        ex is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException
            or System.Security.SecurityException;

    internal static bool IsReparsePointChainSafeNormalized(string normalizedFullPath)
    {
        foreach (string entry in EnumerateSelfAndAncestors(normalizedFullPath))
        {
            if (!TryGetIsReparsePoint(entry, out bool isReparse) || isReparse)
            {
                return false;
            }
        }

        return true;
    }

    internal static List<string> EnumerateSelfAndAncestors(string normalizedFullPath)
    {
        var chain = new List<string>();
        string current = Path.TrimEndingDirectorySeparator(normalizedFullPath);
        while (!string.IsNullOrEmpty(current))
        {
            chain.Add(current);
            string? parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.Ordinal))
            {
                break;
            }

            current = parent;
        }

        chain.Reverse();
        return chain;
    }

    private static bool HasUnsafeWindowsPathSegments(string path)
    {
        string[] segments = path.Split(['\\', '/'], StringSplitOptions.None);
        for (int i = 0; i < segments.Length; i++)
        {
            string segment = segments[i];
            if (segment.Length == 0)
            {
                continue;
            }

            if (i == 0
                && segment.Length == 2
                && IsAsciiLetter(segment[0])
                && segment[1] == ':')
            {
                continue;
            }

            if (segment[^1] is '.' or ' ')
            {
                return true;
            }

            int firstDot = segment.IndexOf('.');
            string baseName = firstDot < 0 ? segment : segment[..firstDot];
            if (IsReservedWindowsDeviceName(baseName.TrimEnd(' ')))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsReservedWindowsDeviceName(string baseName)
    {
        if (baseName.Length == 0)
        {
            return false;
        }

        if (string.Equals(baseName, "CON", StringComparison.OrdinalIgnoreCase)
            || string.Equals(baseName, "PRN", StringComparison.OrdinalIgnoreCase)
            || string.Equals(baseName, "AUX", StringComparison.OrdinalIgnoreCase)
            || string.Equals(baseName, "NUL", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (baseName.Length == 4)
        {
            string prefix = baseName[..3];
            char suffix = baseName[3];
            if (suffix is >= '1' and <= '9'
                && (string.Equals(prefix, "COM", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(prefix, "LPT", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasDisallowedPathPrefix(string path) =>
        path.StartsWith(@"\\", StringComparison.Ordinal)
            || path.StartsWith("//", StringComparison.Ordinal)
            || path.StartsWith(@"\/", StringComparison.Ordinal)
            || path.StartsWith(@"/\", StringComparison.Ordinal)
            || path.StartsWith(@"\\?\", StringComparison.Ordinal)
            || path.StartsWith(@"\\.\", StringComparison.Ordinal)
            || path.StartsWith("//?/", StringComparison.Ordinal)
            || path.StartsWith("//./", StringComparison.Ordinal);

    private static bool HasWindowsDriveRoot(string path) =>
        path.Length >= 3
            && IsAsciiLetter(path[0])
            && path[1] == ':'
            && (path[2] == '\\' || path[2] == '/');

    private static bool HasAlternateDataStreamColon(string path)
    {
        for (int i = 2; i < path.Length; i++)
        {
            if (path[i] == ':')
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAsciiLetter(char c) =>
        (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
}

/// <summary>
/// Disk JSON cache for structured Path of Exile 2 wiki lookups. Entries are
/// stored as SHA-256 hex named files with a 24-hour default TTL, bounded size,
/// reparse-point rejection, and re-sanitization on every read.
/// </summary>
public sealed class Poe2WikiCacheStore
{
    public const int MaxCacheFileBytes = 256 * 1024;
    public const int DefaultMaxEntries = 500;
    public const int CurrentVersion = 1;

    public static readonly TimeSpan DefaultTtl = TimeSpan.FromHours(24);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
    };

    private readonly string _cacheDirectory;
    private readonly TimeSpan _ttl;
    private readonly IClock _clock;
    private readonly int _maxEntries;

    public Poe2WikiCacheStore(
        string? cacheDirectory = null,
        TimeSpan? ttl = null,
        IClock? clock = null,
        int maxEntries = DefaultMaxEntries)
    {
        string rawDirectory = string.IsNullOrWhiteSpace(cacheDirectory)
            ? Poe2WikiPathSafety.DefaultCacheDirectory()
            : cacheDirectory;
        if (!Poe2WikiPathSafety.TryNormalizeLocalPath(rawDirectory, out string normalized))
        {
            throw new ArgumentException(
                "The wiki cache directory must be an absolute local drive path.",
                nameof(cacheDirectory));
        }

        TimeSpan effectiveTtl = ttl ?? DefaultTtl;
        if (effectiveTtl <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(ttl), "The wiki cache TTL must be positive.");
        }

        if (maxEntries < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxEntries),
                "The wiki cache entry limit must be at least 1.");
        }

        _cacheDirectory = normalized;
        _ttl = effectiveTtl;
        _clock = clock ?? new SystemClock();
        _maxEntries = maxEntries;
    }

    public string CacheDirectory => _cacheDirectory;

    public TimeSpan Ttl => _ttl;

    public int MaxEntries => _maxEntries;

    public IClock Clock => _clock;

    public static bool TryNormalizeLocalPath(string? rawPath, out string fullPath) =>
        Poe2WikiPathSafety.TryNormalizeLocalPath(rawPath, out fullPath);

    public static string ComputeCacheKey(
        string? query,
        GameKnowledgeKind kindHint,
        string? gameId = "poe2")
    {
        string normalizedQuery = Poe2WikiTextSanitizer.NormalizeQuery(query);
        string normalizedGame = (gameId ?? string.Empty).Trim().ToLowerInvariant();
        return string.Concat(
            normalizedGame,
            "\n",
            ((int)kindHint).ToString(CultureInfo.InvariantCulture),
            "\n",
            normalizedQuery);
    }

    public static string ComputeCacheFileName(string cacheKey)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(cacheKey ?? string.Empty));
        return string.Concat(Convert.ToHexString(hash).ToLowerInvariant(), ".json");
    }

    public string GetCacheFilePath(GameKnowledgeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        string fileName = ComputeCacheFileName(
            ComputeCacheKey(request.Query, request.KindHint, request.GameId));
        string combined = Path.Combine(_cacheDirectory, fileName);
        if (!Poe2WikiPathSafety.TryNormalizeLocalPath(combined, out string normalized)
            || !Poe2WikiPathSafety.TryResolveUnderDirectory(_cacheDirectory, fileName, out string resolved)
            || !string.Equals(normalized, resolved, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The wiki cache file path is not allowed.");
        }

        return normalized;
    }

    public Task<GameKnowledgeEntry?> TryGetAsync(
        GameKnowledgeRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(TryGetCore(request));
    }

    private GameKnowledgeEntry? TryGetCore(GameKnowledgeRequest request)
    {
        string cachePath;
        try
        {
            cachePath = GetCacheFilePath(request);
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        if (!Poe2WikiPathSafety.IsReparsePointChainSafe(cachePath))
        {
            return null;
        }

        try
        {
            if (!File.Exists(cachePath))
            {
                return null;
            }

            byte[] bytes = ReadBoundedFile(cachePath, MaxCacheFileBytes);
            ReadOnlyMemory<byte> jsonBytes = bytes;
            if (bytes.Length >= 3
                && bytes[0] == 0xEF
                && bytes[1] == 0xBB
                && bytes[2] == 0xBF)
            {
                jsonBytes = bytes.AsMemory(3);
            }

            CacheDocument? document = JsonSerializer.Deserialize<CacheDocument>(jsonBytes.Span, JsonOptions);
            if (document is null || document.Version != CurrentVersion)
            {
                return null;
            }

            DateTimeOffset now = _clock.UtcNow;
            DateTimeOffset fetchedAt = document.FetchedAt;
            TimeSpan age = now - fetchedAt;
            if (age < TimeSpan.Zero)
            {
                if (age < TimeSpan.FromMinutes(-5))
                {
                    return null;
                }

                age = TimeSpan.Zero;
            }

            if (age >= _ttl)
            {
                return null;
            }

            GameKnowledgeKind kind = ParseKind(document.Kind);
            var rawEntry = new GameKnowledgeEntry(
                document.Title ?? string.Empty,
                kind,
                document.Summary ?? string.Empty,
                document.KeyFacts ?? [],
                null,
                document.IconFileTitle,
                document.CachedIconPath,
                fetchedAt,
                FromCache: true);
            GameKnowledgeEntry? sanitized = SanitizeAndValidateEntry(
                rawEntry,
                _cacheDirectory,
                now,
                fromCache: true);
            if (sanitized is null)
            {
                return null;
            }

            string? sourceUriText = document.SourceUri;
            Uri? sourceUri = null;
            if (!string.IsNullOrWhiteSpace(sourceUriText)
                && Uri.TryCreate(sourceUriText, UriKind.Absolute, out Uri? parsed)
                && Poe2WikiNetworkGuard.IsAllowedUri(parsed, Poe2WikiUrlScope.WikiPage))
            {
                sourceUri = parsed;
            }

            return sanitized with { SourceUri = sourceUri };
        }
        catch (Exception ex) when (
            ex is IOException
                or UnauthorizedAccessException
                or NotSupportedException
                or ArgumentException
                or JsonException
                or InvalidOperationException
                or System.Security.SecurityException)
        {
            return null;
        }
    }

    public async Task<bool> SaveAsync(
        GameKnowledgeRequest request,
        GameKnowledgeEntry entry,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(entry);
        ct.ThrowIfCancellationRequested();

        GameKnowledgeEntry? sanitized = SanitizeAndValidateEntry(
            entry,
            _cacheDirectory,
            _clock.UtcNow,
            fromCache: false);
        if (sanitized is null)
        {
            return false;
        }

        var document = new CacheDocument
        {
            Version = CurrentVersion,
            Title = sanitized.Title,
            Kind = sanitized.Kind.ToString(),
            Summary = sanitized.Summary,
            KeyFacts = sanitized.KeyFacts.ToArray(),
            SourceUri = sanitized.SourceUri?.AbsoluteUri,
            IconFileTitle = sanitized.IconFileTitle,
            CachedIconPath = sanitized.CachedIconPath,
            FetchedAt = sanitized.FetchedAt,
        };
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(document, JsonOptions);
        if (bytes.Length > MaxCacheFileBytes)
        {
            return false;
        }

        string targetPath = GetCacheFilePath(request);
        Poe2WikiPathSafety.EnsureNoReparsePointChain(
            _cacheDirectory,
            "The PoE2 wiki cache directory");
        if (!Directory.Exists(_cacheDirectory))
        {
            Directory.CreateDirectory(_cacheDirectory);
            Poe2WikiPathSafety.EnsureNoReparsePointChain(
                _cacheDirectory,
                "The PoE2 wiki cache directory");
        }

        Poe2WikiPathSafety.EnsureNoReparsePointChain(
            targetPath,
            "The PoE2 wiki cache file");

        string tempPath = Path.Combine(
            _cacheDirectory,
            string.Concat(".", Path.GetFileName(targetPath), ".", Guid.NewGuid().ToString("N"), ".tmp"));
        bool moved = false;
        try
        {
            Poe2WikiPathSafety.EnsureNoReparsePointChain(
                tempPath,
                "The PoE2 wiki cache temp file");
            await using (var stream = new FileStream(
                tempPath,
                new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    BufferSize = 8192,
                    Options = FileOptions.Asynchronous,
                }))
            {
                await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            ct.ThrowIfCancellationRequested();
            Poe2WikiPathSafety.EnsureNoReparsePointChain(
                targetPath,
                "The PoE2 wiki cache file");
            File.Move(tempPath, targetPath, overwrite: true);
            moved = true;
        }
        finally
        {
            if (!moved)
            {
                Poe2WikiPathSafety.TryDeleteFile(tempPath);
            }
        }

        PruneOldEntries(targetPath);
        return true;
    }

    internal static GameKnowledgeEntry? SanitizeAndValidateEntry(
        GameKnowledgeEntry? entry,
        string? cacheDirectory,
        DateTimeOffset fallbackFetchedAt,
        bool fromCache)
    {
        if (entry is null)
        {
            return null;
        }

        string title = Poe2WikiTextSanitizer.SanitizeField(
            entry.Title,
            Poe2WikiTextSanitizer.MaxTitleChars);
        if (title.Length == 0)
        {
            return null;
        }

        string summary = Poe2WikiTextSanitizer.SanitizeField(
            entry.Summary,
            Poe2WikiTextSanitizer.MaxSummaryChars);

        var facts = new List<string>();
        if (entry.KeyFacts is not null)
        {
            foreach (string rawFact in entry.KeyFacts)
            {
                if (facts.Count >= Poe2WikiTextSanitizer.MaxFacts)
                {
                    break;
                }

                string fact = Poe2WikiTextSanitizer.SanitizeField(
                    rawFact,
                    Poe2WikiTextSanitizer.MaxFactChars);
                if (fact.Length == 0
                    || facts.Exists(existing => string.Equals(
                        existing,
                        fact,
                        StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                facts.Add(fact);
            }
        }

        Uri? sourceUri = null;
        if (entry.SourceUri is Uri candidateUri
            && Poe2WikiNetworkGuard.IsAllowedUri(candidateUri, Poe2WikiUrlScope.WikiPage))
        {
            sourceUri = candidateUri;
        }

        string? iconFileTitle = Poe2WikiIconCache.IsSafeIconFileTitle(entry.IconFileTitle)
            ? entry.IconFileTitle!.Trim()
            : null;

        string? cachedIconPath = null;
        if (cacheDirectory is not null
            && !string.IsNullOrWhiteSpace(entry.CachedIconPath)
            && Poe2WikiIconCache.TryValidateCachedIconPath(
                entry.CachedIconPath,
                cacheDirectory,
                out string validIconPath))
        {
            cachedIconPath = validIconPath;
        }

        GameKnowledgeKind kind = Enum.IsDefined(entry.Kind)
            ? entry.Kind
            : GameKnowledgeKind.Unknown;
        DateTimeOffset fetchedAt = entry.FetchedAt == default
            ? fallbackFetchedAt
            : entry.FetchedAt;

        return new GameKnowledgeEntry(
            title,
            kind,
            summary,
            facts,
            sourceUri,
            iconFileTitle,
            cachedIconPath,
            fetchedAt,
            fromCache);
    }

    private static GameKnowledgeKind ParseKind(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return GameKnowledgeKind.Unknown;
        }

        string trimmed = raw.Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number)
            && Enum.IsDefined(typeof(GameKnowledgeKind), number))
        {
            return (GameKnowledgeKind)number;
        }

        if (Enum.TryParse(trimmed, ignoreCase: true, out GameKnowledgeKind parsed)
            && Enum.IsDefined(parsed))
        {
            return parsed;
        }

        return GameKnowledgeKind.Unknown;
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
            throw new IOException($"The wiki cache file exceeds {maxBytes} bytes.");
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
                throw new IOException($"The wiki cache file exceeds {maxBytes} bytes.");
            }

            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }

    private void PruneOldEntries(string currentPath)
    {
        try
        {
            Poe2WikiPathSafety.EnsureNoReparsePointChain(
                _cacheDirectory,
                "The PoE2 wiki cache directory");
            string[] files = Directory.GetFiles(
                _cacheDirectory,
                "*.json",
                SearchOption.TopDirectoryOnly);
            if (files.Length <= _maxEntries)
            {
                return;
            }

            var entries = new List<(string Path, DateTime LastWriteUtc)>(files.Length);
            foreach (string file in files)
            {
                if (!Poe2WikiPathSafety.IsReparsePointChainSafeNormalized(file))
                {
                    continue;
                }

                try
                {
                    entries.Add((file, File.GetLastWriteTimeUtc(file)));
                }
                catch (Exception ex) when (Poe2WikiPathSafety.IsFileAccessException(ex))
                {
                    // Skip files that disappear or cannot be inspected.
                }
            }

            entries.Sort(static (left, right) =>
            {
                int timeComparison = left.LastWriteUtc.CompareTo(right.LastWriteUtc);
                return timeComparison != 0
                    ? timeComparison
                    : StringComparer.OrdinalIgnoreCase.Compare(left.Path, right.Path);
            });

            int remaining = entries.Count;
            for (int i = 0; i < entries.Count && remaining > _maxEntries; i++)
            {
                string candidate = entries[i].Path;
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
            // Pruning is best effort and never fails a lookup.
        }
    }

    private sealed class CacheDocument
    {
        public int Version { get; init; }

        public string? Title { get; init; }

        public string? Kind { get; init; }

        public string? Summary { get; init; }

        public string[]? KeyFacts { get; init; }

        public string? SourceUri { get; init; }

        public string? IconFileTitle { get; init; }

        public string? CachedIconPath { get; init; }

        public DateTimeOffset FetchedAt { get; init; }
    }
}
