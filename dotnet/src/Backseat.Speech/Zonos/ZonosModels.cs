namespace Backseat.Speech.Zonos;

/// <summary>
/// Compute policy for the local ZONOS3-Mini sidecar process. The default is
/// CPU only so a running game keeps all of its GPU VRAM. CUDA mode is opt-in
/// and automatically falls back to CPU when the CUDA launch or health check
/// fails.
/// </summary>
public enum ZonosComputeMode
{
    /// <summary>Run the sidecar with the CPU backend only. This is the default.</summary>
    CpuOnly = 0,

    /// <summary>Prefer the CUDA backend and retry on CPU if startup fails.</summary>
    CudaWithCpuFallback = 1,
}

/// <summary>
/// Shared defaults and cache paths for the ZONOS3-Mini engine.
/// </summary>
public static class ZonosPaths
{
    public const string EngineKey = "zonos";
    public const string ModelVersion = "zonos3-mini";
    public const string DefaultVoiceId = "savannah";
    public const string ServerExecutableName = "zonos3-server.exe";

    public static string ModelsDirectory =>
        Path.Combine(SpeechPaths.AppDataRoot, "models", ModelVersion);

    public static string DefaultServerExecutablePath(string modelsDirectory) =>
        Path.Combine(modelsDirectory, "bin", ServerExecutableName);
}

/// <summary>
/// Runtime configuration for the ZONOS3-Mini model store, sidecar process,
/// and speech client. All timeouts and byte caps are bounded so a bad sidecar
/// cannot exhaust memory or hang a speaking turn.
/// </summary>
public sealed class ZonosServerOptions
{
    public const int DefaultMaxAudioChunkBytes = 64 * 1024;
    public const long DefaultMaxTotalResponseBytes = 64L * 1024 * 1024;
    public const int MaximumAudioChunkBytes = 16 * 1024 * 1024;

    public static readonly TimeSpan DefaultIdleUnloadTimeout = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan DefaultStartupTimeout = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(30);

    public ZonosServerOptions(
        string? modelsDirectory = null,
        string? serverExecutablePath = null,
        ZonosComputeMode computeMode = ZonosComputeMode.CpuOnly,
        TimeSpan? idleUnloadTimeout = null,
        TimeSpan? startupTimeout = null,
        TimeSpan? requestTimeout = null,
        int maxAudioChunkBytes = DefaultMaxAudioChunkBytes,
        long maxTotalResponseBytes = DefaultMaxTotalResponseBytes)
    {
        ModelsDirectory = NormalizeDirectory(modelsDirectory);
        ServerExecutablePath = NormalizeFile(
            serverExecutablePath,
            ZonosPaths.DefaultServerExecutablePath(ModelsDirectory),
            nameof(serverExecutablePath));

        if (!Enum.IsDefined(computeMode))
        {
            throw new ArgumentOutOfRangeException(nameof(computeMode), computeMode, "Unknown ZONOS3 compute mode.");
        }

        ComputeMode = computeMode;
        IdleUnloadTimeout = idleUnloadTimeout ?? DefaultIdleUnloadTimeout;
        if (IdleUnloadTimeout != Timeout.InfiniteTimeSpan && IdleUnloadTimeout < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(idleUnloadTimeout),
                IdleUnloadTimeout,
                "Idle unload timeout must be non-negative or Timeout.InfiniteTimeSpan.");
        }

        StartupTimeout = startupTimeout ?? DefaultStartupTimeout;
        if (StartupTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(startupTimeout), StartupTimeout, "Startup timeout must be positive.");
        }

        RequestTimeout = requestTimeout ?? DefaultRequestTimeout;
        if (RequestTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(requestTimeout), RequestTimeout, "Request timeout must be positive.");
        }

        if (maxAudioChunkBytes < ZonosTextToSpeech.BytesPerSample || maxAudioChunkBytes > MaximumAudioChunkBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxAudioChunkBytes),
                maxAudioChunkBytes,
                $"Max audio chunk bytes must be between {ZonosTextToSpeech.BytesPerSample} and {MaximumAudioChunkBytes}.");
        }

        if (maxTotalResponseBytes < 2)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxTotalResponseBytes),
                maxTotalResponseBytes,
                "Max total response bytes must be at least 2.");
        }

        MaxAudioChunkBytes = maxAudioChunkBytes;
        MaxTotalResponseBytes = maxTotalResponseBytes;
    }

    public string ModelsDirectory { get; }

    public string ServerExecutablePath { get; }

    public ZonosComputeMode ComputeMode { get; }

    public TimeSpan IdleUnloadTimeout { get; }

    public TimeSpan StartupTimeout { get; }

    public TimeSpan RequestTimeout { get; }

    public int MaxAudioChunkBytes { get; }

    public long MaxTotalResponseBytes { get; }

    private static string NormalizeDirectory(string? raw)
    {
        string candidate = string.IsNullOrWhiteSpace(raw) ? ZonosPaths.ModelsDirectory : raw.Trim();
        if (!ZonosPathSafety.TryNormalizeLocalPath(candidate, out string full))
        {
            throw new ArgumentException(
                "Models directory must be a fully qualified local drive path without ADS colons, UNC, or device prefixes.",
                nameof(raw));
        }

        return Path.TrimEndingDirectorySeparator(full);
    }

    private static string NormalizeFile(string? raw, string fallback, string parameterName)
    {
        string candidate = string.IsNullOrWhiteSpace(raw) ? fallback : raw.Trim();
        if (!ZonosPathSafety.TryNormalizeLocalPath(candidate, out string full))
        {
            throw new ArgumentException(
                "Server executable path must be a fully qualified local drive path without ADS colons, UNC, or device prefixes.",
                parameterName);
        }

        return full;
    }
}

/// <summary>
/// Local Windows path hardening shared by the ZONOS3 model manifest and model
/// store: relative path validation, drive rooted full path checks, and
/// reparse point rejection.
/// </summary>
public static class ZonosPathSafety
{
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    /// <summary>
    /// True when the relative path is a bounded, printable, forward slash
    /// delimited path with no rooted prefix, drive/ADS colon, traversal
    /// segment, or control character.
    /// </summary>
    public static bool IsSafeRelativePath(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return false;
        }

        if (relativePath.Length > 512
            || relativePath[0] == '/'
            || relativePath[0] == '\\'
            || relativePath.Contains('\\')
            || relativePath.Contains(':'))
        {
            return false;
        }

        string[] segments = relativePath.Split('/');
        if (segments.Length == 0)
        {
            return false;
        }

        foreach (string segment in segments)
        {
            if (segment.Length == 0 || segment == "." || segment == "..")
            {
                return false;
            }

            if (segment.EndsWith('.') || char.IsWhiteSpace(segment[^1]))
            {
                return false;
            }

            foreach (char c in segment)
            {
                bool allowed = (c >= 'a' && c <= 'z')
                    || (c >= 'A' && c <= 'Z')
                    || (c >= '0' && c <= '9')
                    || c is '.' or '_' or '-';
                if (!allowed)
                {
                    return false;
                }
            }

            int firstDot = segment.IndexOf('.');
            string baseName = firstDot < 0 ? segment : segment[..firstDot];
            if (IsReservedWindowsDeviceName(baseName))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsReservedWindowsDeviceName(string baseName)
    {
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

    public static bool HasDisallowedPathPrefix(string? path) =>
        !string.IsNullOrEmpty(path)
        && (path.StartsWith(@"\\", StringComparison.Ordinal)
            || path.StartsWith("//", StringComparison.Ordinal)
            || path.StartsWith(@"\/", StringComparison.Ordinal)
            || path.StartsWith(@"/\", StringComparison.Ordinal)
            || path.StartsWith(@"\\?\", StringComparison.Ordinal)
            || path.StartsWith(@"\\.\", StringComparison.Ordinal)
            || path.StartsWith("//?/", StringComparison.Ordinal)
            || path.StartsWith("//./", StringComparison.Ordinal));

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
            if (!HasWindowsDriveRoot(candidate) || HasAlternateDataStreamColon(candidate))
            {
                return false;
            }
        }
        else if (!Path.IsPathFullyQualified(candidate))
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
            if (!HasWindowsDriveRoot(normalized) || HasAlternateDataStreamColon(normalized))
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

    public static bool TryResolveUnderDirectory(
        string baseDirectory,
        string relativePath,
        out string fullPath)
    {
        fullPath = string.Empty;
        if (!IsSafeRelativePath(relativePath))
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
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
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

    public static string EnsureSafeModelPath(string baseDirectory, string relativePath, string label)
    {
        if (!TryResolveUnderDirectory(baseDirectory, relativePath, out string fullPath))
        {
            throw new InvalidOperationException($"{label} resolves outside of the models directory or uses an unsafe path.");
        }

        EnsureNoReparsePointChain(fullPath, label);
        return fullPath;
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

    public static bool IsUsableFile(string? path, out long length)
    {
        length = 0;
        if (string.IsNullOrWhiteSpace(path) || !TryNormalizeLocalPath(path, out string normalized))
        {
            return false;
        }

        try
        {
            var info = new FileInfo(normalized);
            if (!info.Exists || info.Length <= 0)
            {
                return false;
            }

            length = info.Length;
            return true;
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            return false;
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
