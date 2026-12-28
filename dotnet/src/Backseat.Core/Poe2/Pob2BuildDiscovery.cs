using System.Security;

namespace Backseat.Core.Poe2;

/// <summary>
/// Metadata for a locally discovered Path of Building 2 XML build file.
/// </summary>
public sealed record Pob2DiscoveredBuild(
    string FilePath,
    string DisplayName,
    DateTimeOffset LastWriteTimeUtc);

/// <summary>
/// Discovers local Path of Building 2 build directories and XML build files
/// across standard Windows Documents and OneDrive Documents locations.
/// </summary>
public interface IPob2BuildDiscovery
{
    IReadOnlyList<string> GetCandidateBuildsDirectories();

    string? FindExistingBuildsDirectory();

    Pob2DiscoveredBuild? FindLatestBuildXml();

    IReadOnlyList<Pob2DiscoveredBuild> ListRecentBuildXmls(int maxCount = 10);
}

/// <summary>
/// Read-only local filesystem discovery for Path of Building 2 builds.
/// Handles standard Documents, localized SpecialFolder.MyDocuments, and
/// OneDrive Documents redirection while skipping symlinks and bounding scan depth.
/// </summary>
public sealed class Pob2BuildDiscovery : IPob2BuildDiscovery
{
    public const int DefaultMaxDepth = 4;

    private static readonly string[] RelativeBuildFolders =
    [
        Path.Combine("Path of Building (PoE2)", "Builds"),
        Path.Combine("Path of Building Community (PoE2)", "Builds"),
    ];

    private readonly Func<Environment.SpecialFolder, string> _getFolderPath;
    private readonly Func<string, string?> _getEnvironmentVariable;
    private readonly int _maxDepth;

    public Pob2BuildDiscovery(
        Func<Environment.SpecialFolder, string>? getFolderPath = null,
        Func<string, string?>? getEnvironmentVariable = null,
        int maxDepth = DefaultMaxDepth)
    {
        _getFolderPath = getFolderPath ?? Environment.GetFolderPath;
        _getEnvironmentVariable = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        _maxDepth = Math.Max(0, maxDepth);
    }

    public IReadOnlyList<string> GetCandidateBuildsDirectories()
    {
        var baseDocuments = new List<string>();
        var seenBases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        AddBaseDirectory(baseDocuments, seenBases, SafeGetFolderPath(Environment.SpecialFolder.MyDocuments));

        string? userProfile = SafeGetEnv("USERPROFILE");
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            AddBaseDirectory(baseDocuments, seenBases, SafeCombine(userProfile, "Documents"));
        }

        string? oneDrive = SafeGetEnv("OneDrive");
        if (!string.IsNullOrWhiteSpace(oneDrive))
        {
            AddBaseDirectory(baseDocuments, seenBases, SafeCombine(oneDrive, "Documents"));
        }

        string? oneDriveConsumer = SafeGetEnv("OneDriveConsumer");
        if (!string.IsNullOrWhiteSpace(oneDriveConsumer))
        {
            AddBaseDirectory(baseDocuments, seenBases, SafeCombine(oneDriveConsumer, "Documents"));
        }

        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            AddBaseDirectory(baseDocuments, seenBases, SafeCombine(userProfile, "OneDrive", "Documents"));
        }

        var candidates = new List<string>();
        var seenCandidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string baseDir in baseDocuments)
        {
            foreach (string relative in RelativeBuildFolders)
            {
                string? candidate = SafeCombine(baseDir, relative);
                if (string.IsNullOrWhiteSpace(candidate))
                {
                    continue;
                }

                string? normalized = NormalizeDirectoryPath(candidate);
                if (normalized is not null && seenCandidates.Add(normalized))
                {
                    candidates.Add(normalized);
                }
            }
        }

        return candidates;
    }

    public string? FindExistingBuildsDirectory()
    {
        string? firstExisting = null;
        foreach (string candidate in GetCandidateBuildsDirectories())
        {
            if (!IsReadableDirectory(candidate))
            {
                continue;
            }

            firstExisting ??= candidate;
            if (ContainsAnyXml(candidate))
            {
                return candidate;
            }
        }

        return firstExisting;
    }

    public Pob2DiscoveredBuild? FindLatestBuildXml()
    {
        IReadOnlyList<Pob2DiscoveredBuild> recent = ListRecentBuildXmls(maxCount: 1);
        return recent.Count > 0 ? recent[0] : null;
    }

    public IReadOnlyList<Pob2DiscoveredBuild> ListRecentBuildXmls(int maxCount = 10)
    {
        if (maxCount <= 0)
        {
            return [];
        }

        var discovered = new List<Pob2DiscoveredBuild>();
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visitedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string root in GetCandidateBuildsDirectories())
        {
            if (!IsReadableDirectory(root))
            {
                continue;
            }

            ScanDirectory(root, depth: 0, visitedDirs, seenFiles, discovered);
        }

        discovered.Sort(static (left, right) =>
        {
            int timeCompare = right.LastWriteTimeUtc.CompareTo(left.LastWriteTimeUtc);
            if (timeCompare != 0)
            {
                return timeCompare;
            }

            return StringComparer.OrdinalIgnoreCase.Compare(left.FilePath, right.FilePath);
        });

        if (discovered.Count > maxCount)
        {
            discovered.RemoveRange(maxCount, discovered.Count - maxCount);
        }

        return discovered;
    }

    private void ScanDirectory(
        string directoryPath,
        int depth,
        HashSet<string> visitedDirs,
        HashSet<string> seenFiles,
        List<Pob2DiscoveredBuild> results)
    {
        string? normalizedDir = NormalizeDirectoryPath(directoryPath);
        if (normalizedDir is null || !visitedDirs.Add(normalizedDir))
        {
            return;
        }

        DirectoryInfo dirInfo;
        try
        {
            dirInfo = new DirectoryInfo(normalizedDir);
            if (!dirInfo.Exists || IsSymlinkOrJunction(dirInfo))
            {
                return;
            }
        }
        catch (Exception ex) when (IsFileSystemException(ex))
        {
            return;
        }

        try
        {
            foreach (FileInfo file in dirInfo.EnumerateFiles())
            {
                try
                {
                    if (!string.Equals(file.Extension, ".xml", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (IsSymlinkOrJunction(file))
                    {
                        continue;
                    }

                    string fullPath = Path.GetFullPath(file.FullName);
                    if (!seenFiles.Add(fullPath))
                    {
                        continue;
                    }

                    string displayName = Path.GetFileNameWithoutExtension(fullPath);
                    if (string.IsNullOrWhiteSpace(displayName))
                    {
                        displayName = file.Name;
                    }

                    var lastWriteUtc = new DateTimeOffset(DateTime.SpecifyKind(file.LastWriteTimeUtc, DateTimeKind.Utc));
                    results.Add(new Pob2DiscoveredBuild(fullPath, displayName, lastWriteUtc));
                }
                catch (Exception ex) when (IsFileSystemException(ex))
                {
                    // Skip unreadable individual files and continue scanning.
                }
            }
        }
        catch (Exception ex) when (IsFileSystemException(ex))
        {
            return;
        }

        if (depth >= _maxDepth)
        {
            return;
        }

        try
        {
            foreach (DirectoryInfo subDir in dirInfo.EnumerateDirectories())
            {
                try
                {
                    if (IsSymlinkOrJunction(subDir))
                    {
                        continue;
                    }

                    ScanDirectory(subDir.FullName, depth + 1, visitedDirs, seenFiles, results);
                }
                catch (Exception ex) when (IsFileSystemException(ex))
                {
                    // Skip unreadable subdirectories.
                }
            }
        }
        catch (Exception ex) when (IsFileSystemException(ex))
        {
            return;
        }
    }

    private bool ContainsAnyXml(string rootDirectory)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<(string Path, int Depth)>();
        stack.Push((rootDirectory, 0));

        while (stack.Count > 0)
        {
            (string current, int depth) = stack.Pop();
            string? normalized = NormalizeDirectoryPath(current);
            if (normalized is null || !visited.Add(normalized))
            {
                continue;
            }

            DirectoryInfo dirInfo;
            try
            {
                dirInfo = new DirectoryInfo(normalized);
                if (!dirInfo.Exists || IsSymlinkOrJunction(dirInfo))
                {
                    continue;
                }

                foreach (FileInfo file in dirInfo.EnumerateFiles())
                {
                    try
                    {
                        if (string.Equals(file.Extension, ".xml", StringComparison.OrdinalIgnoreCase)
                            && !IsSymlinkOrJunction(file))
                        {
                            return true;
                        }
                    }
                    catch (Exception ex) when (IsFileSystemException(ex))
                    {
                    }
                }

                if (depth >= _maxDepth)
                {
                    continue;
                }

                foreach (DirectoryInfo subDir in dirInfo.EnumerateDirectories())
                {
                    try
                    {
                        if (!IsSymlinkOrJunction(subDir))
                        {
                            stack.Push((subDir.FullName, depth + 1));
                        }
                    }
                    catch (Exception ex) when (IsFileSystemException(ex))
                    {
                    }
                }
            }
            catch (Exception ex) when (IsFileSystemException(ex))
            {
            }
        }

        return false;
    }

    private string? SafeGetFolderPath(Environment.SpecialFolder folder)
    {
        try
        {
            return _getFolderPath(folder);
        }
        catch (Exception ex) when (IsFileSystemException(ex))
        {
            return null;
        }
    }

    private string? SafeGetEnv(string name)
    {
        try
        {
            return _getEnvironmentVariable(name);
        }
        catch (Exception ex) when (IsFileSystemException(ex))
        {
            return null;
        }
    }

    private static void AddBaseDirectory(
        List<string> results,
        HashSet<string> seen,
        string? rawPath)
    {
        string? normalized = NormalizeDirectoryPath(rawPath);
        if (normalized is not null && seen.Add(normalized))
        {
            results.Add(normalized);
        }
    }

    private static string? SafeCombine(params string[] segments)
    {
        try
        {
            return Path.Combine(segments);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static string? NormalizeDirectoryPath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return null;
        }

        string trimmed = rawPath.Trim();
        if (StartsWithUncOrMixedSlashPrefix(trimmed) || !Path.IsPathFullyQualified(trimmed))
        {
            return null;
        }

        try
        {
            string full = Path.GetFullPath(trimmed);
            if (OperatingSystem.IsWindows() && !HasLocalWindowsDriveRoot(full))
            {
                return null;
            }

            string? root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root)
                && string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            {
                return full;
            }

            return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool StartsWithUncOrMixedSlashPrefix(string path)
    {
        return path.StartsWith(@"\\", StringComparison.Ordinal)
            || path.StartsWith("//", StringComparison.Ordinal)
            || path.StartsWith(@"\/", StringComparison.Ordinal)
            || path.StartsWith(@"/\", StringComparison.Ordinal);
    }

    private static bool HasLocalWindowsDriveRoot(string path)
    {
        return !path.StartsWith(@"\\", StringComparison.Ordinal)
            && path.Length >= 3
            && char.IsAsciiLetter(path[0])
            && path[1] == ':'
            && path[2] == '\\';
    }

    private static bool IsReadableDirectory(string path)
    {
        try
        {
            string? parentPath = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(parentPath))
            {
                var parentInfo = new DirectoryInfo(parentPath);
                if (!parentInfo.Exists || IsSymlinkOrJunction(parentInfo))
                {
                    return false;
                }
            }

            var info = new DirectoryInfo(path);
            return info.Exists && !IsSymlinkOrJunction(info);
        }
        catch (Exception ex) when (IsFileSystemException(ex))
        {
            return false;
        }
    }

    private static bool IsSymlinkOrJunction(FileSystemInfo info)
    {
        // FileSystemInfo.LinkTarget resolves both symlinks and NTFS mount points (junctions),
        // while staying null for normal folders and OneDrive Files On-Demand cloud placeholders.
        return info.LinkTarget is not null;
    }

    private static bool IsFileSystemException(Exception ex)
    {
        return ex is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException
            or SecurityException;
    }
}
