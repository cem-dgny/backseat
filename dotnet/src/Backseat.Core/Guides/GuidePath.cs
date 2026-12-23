using System.Text;
using System.Text.RegularExpressions;

namespace Backseat.Core.Guides;

/// <summary>
/// Guide id, slug, and path confinement helpers mirroring <c>game_copilot.ui.guides</c>.
/// </summary>
public static partial class GuidePath
{
    public const int MaxSlugLength = 64;

    public const string PromptNotConfiguredMessage = "Profile has no prompt_file configured";

    public const string WorkspaceEscapeMessage = "Profile path is outside the workspace";

    public static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static bool IsValidGuideId(string? guideId)
    {
        return guideId is not null && GuideIdRegex().IsMatch(guideId);
    }

    public static void EnsureValidGuideId(string? guideId)
    {
        if (!IsValidGuideId(guideId))
        {
            throw new GuideValidationException("Invalid guide id");
        }
    }

    /// <summary>
    /// NFKD ASCII-fold, lowercase, collapse non-alphanumeric runs to '-', trim,
    /// ensure leading alphanumeric, truncate to 64 characters, and fall back to "guide".
    /// </summary>
    public static string Slugify(string name)
    {
        string normalized = (name ?? "").Normalize(NormalizationForm.FormKD);
        var ascii = new StringBuilder(normalized.Length);
        foreach (char ch in normalized)
        {
            if (ch <= 0x7F)
            {
                ascii.Append(ch);
            }
        }

        string slug = NonSlugRegex().Replace(ascii.ToString().ToLowerInvariant(), "-").Trim('-');
        if (slug.Length == 0)
        {
            slug = "guide";
        }

        if (!char.IsAsciiLetterOrDigit(slug[0]))
        {
            slug = "guide-" + slug;
        }

        if (slug.Length > MaxSlugLength)
        {
            slug = slug[..MaxSlugLength];
        }

        slug = slug.TrimEnd('-', '_');
        return slug.Length == 0 ? "guide" : slug;
    }

    public static string NormalizeRoot(string workspaceRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(workspaceRoot);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceRoot));
    }

    public static string GuideDirectory(string workspaceRoot, string profileKey)
    {
        if (string.IsNullOrEmpty(profileKey)
            || profileKey is "." or ".."
            || profileKey.Contains('\0', StringComparison.Ordinal)
            || profileKey.Contains('/', StringComparison.Ordinal)
            || profileKey.Contains('\\', StringComparison.Ordinal)
            || profileKey.Contains(':', StringComparison.Ordinal))
        {
            throw new GuidePathException("Invalid profile key for guides");
        }

        string root = ResolveFinalPath(NormalizeRoot(workspaceRoot));
        string baseDir = ResolveFinalPath(NormalizePath(Path.Combine(root, "profiles", "guides")));
        if (!IsWithinOrEqual(root, baseDir))
        {
            throw new GuidePathException("Guides directory is outside the workspace");
        }

        string candidate = ResolveFinalPath(NormalizePath(Path.Combine(baseDir, profileKey)));
        if (!IsStrictlyWithin(baseDir, candidate))
        {
            throw new GuidePathException("Guide directory is outside the workspace");
        }

        return candidate;
    }

    public static string? PromptPath(string workspaceRoot, string? rawPromptFile)
    {
        string raw = (rawPromptFile ?? "").Trim();
        if (raw.Length == 0)
        {
            return null;
        }

        return ConfinePromptPath(workspaceRoot, raw);
    }

    public static string ConfinePromptPath(string workspaceRoot, string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            throw new GuideValidationException(PromptNotConfiguredMessage);
        }

        string root = ResolveFinalPath(NormalizeRoot(workspaceRoot));
        string full;
        try
        {
            string candidate = Path.IsPathFullyQualified(rawPath)
                ? rawPath
                : Path.Combine(root, rawPath);
            full = ResolveFinalPath(Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate)));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new GuidePathException("Profile path cannot be resolved", ex);
        }

        if (!IsStrictlyWithin(root, full))
        {
            throw new GuidePathException(WorkspaceEscapeMessage);
        }

        return full;
    }

    public static string GuideFilePath(string guideDirectory, string guideId)
    {
        EnsureValidGuideId(guideId);
        string dir = ResolveFinalPath(Path.TrimEndingDirectorySeparator(Path.GetFullPath(guideDirectory)));
        string candidate = ResolveFinalPath(NormalizePath(Path.Combine(dir, $"{guideId}.md")));
        if (!IsStrictlyWithin(dir, candidate))
        {
            throw new GuidePathException("Guide file is outside the guides directory");
        }

        return candidate;
    }

    private static string ResolveFinalPath(string fullPath)
    {
        string? root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root))
        {
            return fullPath;
        }

        string current = root;
        string[] segments = fullPath[root.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        foreach (string segment in segments)
        {
            string candidate = Path.Combine(current, segment);
            string? target = null;
            try
            {
                FileSystemInfo? info = null;
                if (Directory.Exists(candidate))
                {
                    info = new DirectoryInfo(candidate);
                }
                else if (File.Exists(candidate))
                {
                    info = new FileInfo(candidate);
                }

                if (info?.LinkTarget is not null)
                {
                    FileSystemInfo? resolved = info.ResolveLinkTarget(returnFinalTarget: true);
                    if (resolved is not null)
                    {
                        target = resolved.FullName;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException
                or UnauthorizedAccessException
                or PlatformNotSupportedException
                or System.Security.SecurityException)
            {
                target = null;
            }

            current = target ?? candidate;
        }

        return Path.TrimEndingDirectorySeparator(current);
    }

    public static bool IsWithinOrEqual(string root, string candidate)
    {
        string normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string normalizedCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
        if (string.Equals(normalizedRoot, normalizedCandidate, PathComparison))
        {
            return true;
        }

        return HasDirectoryPrefix(normalizedRoot, normalizedCandidate);
    }

    public static bool IsStrictlyWithin(string root, string candidate)
    {
        string normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string normalizedCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
        if (string.Equals(normalizedRoot, normalizedCandidate, PathComparison))
        {
            return false;
        }

        return HasDirectoryPrefix(normalizedRoot, normalizedCandidate);
    }

    private static bool HasDirectoryPrefix(string directory, string candidate)
    {
        string prefix = Path.EndsInDirectorySeparator(directory)
            ? directory
            : directory + Path.DirectorySeparatorChar;
        return candidate.StartsWith(prefix, PathComparison);
    }

    private static string NormalizePath(string path)
    {
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new GuidePathException("Profile path cannot be resolved", ex);
        }
    }

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9_-]{0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex GuideIdRegex();

    [GeneratedRegex(@"[^a-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex NonSlugRegex();
}
