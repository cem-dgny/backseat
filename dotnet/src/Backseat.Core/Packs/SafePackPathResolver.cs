using Backseat.Core.Poe2;

namespace Backseat.Core.Packs;

/// <summary>Result of validating and expanding one candidate path from a pack manifest.</summary>
public sealed record PackPathResolution
{
    public string? Error { get; init; }

    public string RootToken { get; init; } = "";

    public string RelativePath { get; init; } = "";

    public IReadOnlyList<string> ResolvedPaths { get; init; } = [];

    public bool IsValid => Error is null;
}

/// <summary>
/// Resolves declarative pack candidate paths (for example
/// <c>%APPDATA%/Factorio/factorio-current.log</c>) against a strict allowlist of
/// logical roots. Rejects traversal, UNC paths, drive letters, wildcards,
/// control characters, arbitrary environment variables, reparse points, and
/// disallowed file extensions. Root directories and Steam libraries are
/// injectable for deterministic tests.
/// </summary>
public sealed class SafePackPathResolver
{
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    private static readonly char[] InvalidFileNameChars = ['<', '>', '"', '|', '?', '*', ':', '\\', '/'];

    private readonly Dictionary<string, string> _roots = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<IReadOnlyList<string>>? _steamLibrariesProvider;
    private readonly string? _steamOverrideRoot;
    private readonly Func<string, FileAttributes?> _attributesProbe;
    private readonly bool _useDefaultSteamLibraries;

    public SafePackPathResolver(
        IReadOnlyDictionary<string, string>? rootOverrides = null,
        Func<IReadOnlyList<string>>? steamLibrariesProvider = null,
        Func<string, FileAttributes?>? attributesProbe = null)
    {
        _steamLibrariesProvider = steamLibrariesProvider;
        _attributesProbe = attributesProbe ?? DefaultAttributesProbe;
        _useDefaultSteamLibraries = rootOverrides is null;

        if (rootOverrides is null)
        {
            foreach (KeyValuePair<string, string> pair in CreateDefaultRoots())
            {
                _roots[pair.Key] = pair.Value;
            }
        }
        else
        {
            foreach (KeyValuePair<string, string> pair in rootOverrides)
            {
                string token = NormalizeTokenKey(pair.Key, nameof(rootOverrides));
                if (string.IsNullOrWhiteSpace(pair.Value))
                {
                    throw new ArgumentException(
                        $"Root override for '{token}' must be a non-empty directory path.",
                        nameof(rootOverrides));
                }

                string fullPath;
                try
                {
                    fullPath = Path.GetFullPath(pair.Value);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    throw new ArgumentException(
                        $"Root override for '{token}' is not a valid directory path.",
                        nameof(rootOverrides),
                        ex);
                }

                if (string.Equals(token, "{STEAM_COMMON}", StringComparison.OrdinalIgnoreCase))
                {
                    _steamOverrideRoot = fullPath;
                }
                else
                {
                    _roots[token] = fullPath;
                }
            }
        }
    }

    /// <summary>Alias for <see cref="Resolve"/>.</summary>
    public PackPathResolution ResolveCandidate(string? candidatePath) => Resolve(candidatePath);

    /// <summary>
    /// Validates and expands one candidate path. For non-Steam roots this yields
    /// one resolved path; for <c>{STEAM_COMMON}</c> it yields one path per known
    /// Steam library root (possibly zero when no libraries are available).
    /// </summary>
    public PackPathResolution Resolve(string? candidatePath)
    {
        if (string.IsNullOrEmpty(candidatePath))
        {
            return Invalid("candidate path must not be empty");
        }

        string raw = candidatePath;
        if (raw.Length > GamePackLimits.MaxCandidatePathChars)
        {
            return Invalid($"candidate path must be at most {GamePackLimits.MaxCandidatePathChars} characters");
        }

        if (!string.Equals(raw, raw.Trim(), StringComparison.Ordinal))
        {
            return Invalid("candidate path must not have leading or trailing whitespace");
        }

        foreach (char ch in raw)
        {
            if (char.IsControl(ch))
            {
                return Invalid("candidate path must not contain control characters");
            }
        }

        if (raw.Contains('\\', StringComparison.Ordinal))
        {
            return Invalid("candidate path must use forward slashes and must not contain backslashes");
        }

        if (raw.IndexOfAny(['*', '?', ':']) >= 0)
        {
            return Invalid("candidate path must not contain wildcards, drive letters, or stream colons");
        }

        string? token = null;
        foreach (string allowedToken in GamePackLimits.LogicalRootTokens)
        {
            if (raw.StartsWith(allowedToken + "/", StringComparison.OrdinalIgnoreCase))
            {
                token = allowedToken;
                break;
            }
        }

        if (token is null)
        {
            return Invalid(
                "candidate path must start with an allowlisted logical root "
                + "(%LOCALAPPDATA%/, %APPDATA%/, %USERPROFILE%/, %DOCUMENTS%/, "
                + "%SAVEDGAMES%/, %PROGRAMDATA%/, or {STEAM_COMMON}/)");
        }

        string relative = raw[(token.Length + 1)..];
        if (relative.Length == 0)
        {
            return Invalid("candidate path must include a relative file path after the logical root");
        }

        string[] segments = relative.Split('/');
        foreach (string segment in segments)
        {
            if (segment.Length == 0)
            {
                return Invalid("candidate path must not contain empty path segments");
            }

            if (segment is "." or "..")
            {
                return Invalid("candidate path must not contain '.' or '..' segments");
            }

            if (segment.Length > GamePackLimits.MaxPackPathSegmentChars)
            {
                return Invalid(
                    $"candidate path segment must be at most {GamePackLimits.MaxPackPathSegmentChars} characters");
            }

            if (segment.EndsWith('.') || segment.EndsWith(' '))
            {
                return Invalid("candidate path segments must not end with a dot or space");
            }

            if (segment.IndexOfAny(InvalidFileNameChars) >= 0)
            {
                return Invalid("candidate path contains characters that are not allowed in file names");
            }

            if (GamePackLimits.IsWindowsReservedName(segment))
            {
                return Invalid($"candidate path uses reserved Windows device name '{segment}'");
            }
        }

        string extension = Path.GetExtension(segments[^1]);
        if (!GamePackLimits.IsAllowedLogExtension(extension))
        {
            return Invalid(
                $"file extension '{extension}' is not allowed; allowed extensions are "
                + string.Join(", ", GamePackLimits.AllowedLogExtensions));
        }

        string relativeNative = string.Join(Path.DirectorySeparatorChar, segments);
        var expandedRoots = new List<string>();
        if (string.Equals(token, "{STEAM_COMMON}", StringComparison.OrdinalIgnoreCase))
        {
            IReadOnlyList<string> libraries;
            try
            {
                libraries = ResolveSteamLibraries();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                return Invalid("could not determine Steam library roots");
            }

            foreach (string library in libraries)
            {
                if (string.IsNullOrWhiteSpace(library))
                {
                    continue;
                }

                string fullLibrary;
                try
                {
                    fullLibrary = Path.GetFullPath(library);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    return Invalid("logical root path is not valid");
                }

                string steamAppsPath = Path.Combine(fullLibrary, "steamapps");
                string commonPath = Path.Combine(steamAppsPath, "common");
                try
                {
                    string? ancestorError = CheckSteamAncestors(
                        fullLibrary,
                        steamAppsPath,
                        commonPath);
                    if (ancestorError is not null)
                    {
                        return Invalid(ancestorError);
                    }
                }
                catch (GamePackPathProbeException ex)
                {
                    return Invalid(ex.Message);
                }

                expandedRoots.Add(commonPath);
            }
        }
        else if (_roots.TryGetValue(token, out string? root))
        {
            expandedRoots.Add(root);
        }
        else
        {
            return Invalid($"logical root '{token}' is not configured for this resolver");
        }

        var resolved = new List<string>();
        foreach (string expandedRoot in expandedRoots)
        {
            string? error;
            string fullPath;
            try
            {
                error = ResolveAgainstRoot(expandedRoot, relativeNative, out fullPath);
            }
            catch (GamePackPathProbeException ex)
            {
                return Invalid(ex.Message);
            }

            if (error is not null)
            {
                return Invalid(error);
            }

            resolved.Add(fullPath);
        }

        return new PackPathResolution
        {
            RootToken = token,
            RelativePath = relative,
            ResolvedPaths = resolved,
        };
    }

    /// <summary>Expands all valid candidates and drops invalid ones.</summary>
    public IReadOnlyList<string> ResolveCandidates(IEnumerable<string>? candidates)
    {
        if (candidates is null)
        {
            return [];
        }

        var resolved = new List<string>();
        foreach (string candidate in candidates)
        {
            PackPathResolution result = Resolve(candidate);
            if (result.IsValid)
            {
                resolved.AddRange(result.ResolvedPaths);
            }
        }

        return resolved;
    }

    private IReadOnlyList<string> ResolveSteamLibraries()
    {
        if (_steamLibrariesProvider is not null)
        {
            return _steamLibrariesProvider() ?? [];
        }

        if (_steamOverrideRoot is not null)
        {
            return [_steamOverrideRoot];
        }

        return _useDefaultSteamLibraries ? DefaultSteamLibraries() : [];
    }

    private string? ResolveAgainstRoot(string rootPath, string relativeNative, out string resolvedPath)
    {
        resolvedPath = "";
        string rootFull;
        try
        {
            rootFull = Path.GetFullPath(rootPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "logical root path is not valid";
        }

        string rootPrefix = rootFull.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(Path.Combine(rootFull, relativeNative));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "candidate path cannot be resolved";
        }

        if (!fullPath.StartsWith(rootPrefix, PathComparison))
        {
            return "candidate path escapes its expanded logical root";
        }

        string? reparseError = CheckComponent(rootFull);
        if (reparseError is not null)
        {
            return reparseError;
        }

        string current = rootFull;
        string[] segments = relativeNative.Split(
            Path.DirectorySeparatorChar,
            StringSplitOptions.RemoveEmptyEntries);
        foreach (string segment in segments)
        {
            current = Path.Combine(current, segment);
            reparseError = CheckComponent(current);
            if (reparseError is not null)
            {
                return reparseError;
            }

            if (Probe(current) is null)
            {
                break;
            }
        }

        resolvedPath = fullPath;
        return null;
    }

    private string? CheckComponent(string path)
    {
        FileAttributes? attributes = Probe(path);
        if (attributes.HasValue && (attributes.Value & FileAttributes.ReparsePoint) != 0)
        {
            return "candidate path must not traverse symlinks or reparse points";
        }

        return null;
    }

    private string? CheckSteamAncestors(
        string libraryRoot,
        string steamAppsPath,
        string commonPath)
    {
        string? error = CheckComponent(libraryRoot);
        if (error is not null)
        {
            return error;
        }

        error = CheckComponent(steamAppsPath);
        if (error is not null)
        {
            return error;
        }

        return CheckComponent(commonPath);
    }

    private FileAttributes? Probe(string path)
    {
        try
        {
            return _attributesProbe(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            throw new GamePackPathProbeException(
                "could not verify that the candidate path is free of symlinks or reparse points");
        }
    }

    private static FileAttributes? DefaultAttributesProbe(string path)
    {
        try
        {
            return File.GetAttributes(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static string NormalizeTokenKey(string key, string paramName)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new ArgumentException("Logical root token must not be empty.", paramName);
        }

        string token = key.Trim().TrimEnd('/').ToUpperInvariant();
        if (!GamePackLimits.LogicalRootTokens.Contains(token, StringComparer.Ordinal))
        {
            throw new ArgumentException(
                $"Unknown logical root token '{key}'. Allowed tokens are "
                + string.Join(", ", GamePackLimits.LogicalRootTokens),
                paramName);
        }

        return token;
    }

    private static Dictionary<string, string> CreateDefaultRoots()
    {
        var roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        AddDefaultRoot(roots, "%LOCALAPPDATA%", Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        AddDefaultRoot(roots, "%APPDATA%", Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        AddDefaultRoot(roots, "%USERPROFILE%", userProfile);
        AddDefaultRoot(roots, "%DOCUMENTS%", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            AddDefaultRoot(roots, "%SAVEDGAMES%", Path.Combine(userProfile, "Saved Games"));
        }

        AddDefaultRoot(roots, "%PROGRAMDATA%", Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
        return roots;
    }

    private static void AddDefaultRoot(Dictionary<string, string> roots, string token, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            roots[token] = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // Unavailable environment roots stay unconfigured and fail closed.
        }
    }

    private static IReadOnlyList<string> DefaultSteamLibraries()
    {
        var libraries = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            try
            {
                string full = Path.GetFullPath(path);
                if (seen.Add(full))
                {
                    libraries.Add(full);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // Ignore malformed Steam paths.
            }
        }

        foreach (string vdfPath in ClientLogDiscovery.SteamLibraryFolders)
        {
            string? steamApps = Path.GetDirectoryName(vdfPath);
            string? steamRoot = steamApps is null ? null : Path.GetDirectoryName(steamApps);
            Add(steamRoot);
            if (!File.Exists(vdfPath))
            {
                continue;
            }

            try
            {
                foreach (string library in ClientLogDiscovery.LibraryPathsFromVdf(vdfPath))
                {
                    Add(library);
                }
            }
            catch (Exception ex) when (IsFileAccessException(ex))
            {
                // Ignore unreadable Steam library metadata; other roots still work.
            }
        }

        return libraries;
    }

    private static bool IsFileAccessException(Exception ex) =>
        ex is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException
            or System.Security.SecurityException;

    private static PackPathResolution Invalid(string error) => new() { Error = error };

    private sealed class GamePackPathProbeException : Exception
    {
        public GamePackPathProbeException(string message)
            : base(message)
        {
        }
    }
}
