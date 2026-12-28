namespace Backseat.Core.Updates;

/// <summary>
/// Shared local Windows path hardening, reparse-point, and best-effort file
/// helpers for update state and installer paths.
/// </summary>
internal static class UpdatePathSafety
{
    public static bool TryNormalizeLocalPath(string? rawPath, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return false;
        }

        string candidate = rawPath.Trim();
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
            if (!HasWindowsDriveRoot(candidate))
            {
                return false;
            }

            if (HasAlternateDataStreamColon(candidate))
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
            if (!HasWindowsDriveRoot(normalized))
            {
                return false;
            }

            if (HasAlternateDataStreamColon(normalized))
            {
                return false;
            }
        }
        else if (!Path.IsPathFullyQualified(normalized))
        {
            return false;
        }

        fullPath = normalized;
        return true;
    }

    public static bool IsReparsePointChainSafe(string? path)
    {
        if (!TryNormalizeLocalPath(path, out string normalized))
        {
            return false;
        }

        foreach (string entry in EnumerateSelfAndAncestors(normalized))
        {
            if (!TryGetIsReparsePoint(entry, out bool isReparse) || isReparse)
            {
                return false;
            }
        }

        return true;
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

    public static void EnsureNoReparsePoint(string path, string label)
    {
        if (!TryNormalizeLocalPath(path, out string normalized))
        {
            throw new InvalidOperationException($"{label} is not a valid local path.");
        }

        if (!TryGetIsReparsePoint(normalized, out bool isReparse) || isReparse)
        {
            throw new InvalidOperationException($"{label} is a symlink or reparse point.");
        }
    }

    public static void EnsureNoReparsePointsInAncestors(string fullPath, string label)
    {
        if (!TryNormalizeLocalPath(fullPath, out string normalized))
        {
            throw new InvalidOperationException($"{label} is not a valid local path.");
        }

        foreach (string entry in EnumerateSelfAndAncestors(normalized))
        {
            if (!TryGetIsReparsePoint(entry, out bool isReparse) || isReparse)
            {
                throw new InvalidOperationException($"{label} is a symlink or reparse point.");
            }
        }
    }

    public static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            // Best-effort cleanup; locked files are ignored.
        }
    }

    public static bool IsFileAccessException(Exception ex) =>
        ex is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException
            or System.Security.SecurityException;

    private static List<string> EnumerateSelfAndAncestors(string normalizedFullPath)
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
