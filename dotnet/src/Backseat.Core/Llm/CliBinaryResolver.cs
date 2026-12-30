using System.Text.RegularExpressions;

namespace Backseat.Core.Llm;

/// <summary>
/// Resolves subscription CLI executables from PATH, expanded environment
/// variables, and per-provider Windows install directories without spawning a
/// process.
/// </summary>
public static partial class CliBinaryResolver
{
    public static string Resolve(string binaryName, string? configuredBinary = null)
        => Resolve(binaryName, configuredBinary, environment: null, isWindows: null);

    public static string Resolve(
        string binaryName,
        string? configuredBinary,
        IReadOnlyDictionary<string, string?>? environment,
        bool? isWindows = null)
    {
        bool windows = isWindows ?? OperatingSystem.IsWindows();
        string raw = (configuredBinary ?? binaryName ?? string.Empty).Trim();
        if (raw.Length == 0)
        {
            return string.Empty;
        }

        string expanded = ExpandPath(raw, environment, windows);

        // Explicit relative or absolute path: return the expanded form as-is.
        if (expanded.Contains(Path.DirectorySeparatorChar)
            || (Path.AltDirectorySeparatorChar != Path.DirectorySeparatorChar
                && expanded.Contains(Path.AltDirectorySeparatorChar)))
        {
            return expanded;
        }

        string? found = Which(expanded, searchPath: null, environment, windows);
        if (found is not null)
        {
            return found;
        }

        // Retry with environment variables expanded inside every PATH segment.
        string? rawPath = GetVariable(environment, "PATH", windows);
        if (!string.IsNullOrEmpty(rawPath)
            && (rawPath.Contains('%', StringComparison.Ordinal)
                || rawPath.Contains('$', StringComparison.Ordinal)
                || rawPath.Contains('~', StringComparison.Ordinal)))
        {
            var segments = new List<string>();
            foreach (string segment in rawPath.Split(Path.PathSeparator))
            {
                if (segment.Length == 0)
                {
                    continue;
                }

                segments.Add(ExpandPath(segment, environment, windows));
            }

            found = Which(expanded, string.Join(Path.PathSeparator, segments), environment, windows);
            if (found is not null)
            {
                return found;
            }
        }

        if (windows)
        {
            string? candidate = FindWindowsInstallCandidate(binaryName, environment);
            if (candidate is not null)
            {
                return Path.GetFullPath(candidate);
            }
        }

        return expanded;
    }

    public static string? Which(string command, string? searchPath = null)
        => Which(command, searchPath, environment: null, isWindows: OperatingSystem.IsWindows());

    public static string ExpandPath(string raw)
        => ExpandPath(raw, environment: null, OperatingSystem.IsWindows());

    internal static string ExpandPath(
        string raw,
        IReadOnlyDictionary<string, string?>? environment,
        bool isWindows)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return raw;
        }

        string withTilde = ExpandTilde(raw, environment, isWindows);
        return VariableRegex().Replace(withTilde, match =>
        {
            string name = match.Groups[1].Success
                ? match.Groups[1].Value
                : match.Groups[2].Success
                    ? match.Groups[2].Value
                    : match.Groups[3].Value;
            string? value = GetVariable(environment, name, isWindows);
            return value ?? match.Value;
        });
    }

    internal static string? Which(
        string command,
        string? searchPath,
        IReadOnlyDictionary<string, string?>? environment,
        bool isWindows)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return null;
        }

        string path = searchPath ?? GetVariable(environment, "PATH", isWindows) ?? string.Empty;
        string pathExt = GetVariable(environment, "PATHEXT", isWindows) ?? ".COM;.EXE;.BAT;.CMD";
        string[] extensions = pathExt.Split(
            ';',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (extensions.Length == 0)
        {
            extensions = [".COM", ".EXE", ".BAT", ".CMD"];
        }

        foreach (string rawDir in path.Split(Path.PathSeparator))
        {
            string dir = rawDir.Trim().Trim('"');
            if (dir.Length == 0)
            {
                continue;
            }

            string baseCandidate = Path.Combine(dir, command);
            if (!isWindows && File.Exists(baseCandidate))
            {
                return Path.GetFullPath(baseCandidate);
            }

            foreach (string extension in extensions)
            {
                string candidate = baseCandidate + extension;
                if (File.Exists(candidate))
                {
                    return Path.GetFullPath(candidate);
                }
            }

            // Windows PATHEXT executables (.exe, .cmd, .bat) must win over an
            // extensionless POSIX shell shim such as %APPDATA%\npm\pi.
            if (isWindows
                && File.Exists(baseCandidate)
                && !IsPosixShellShim(baseCandidate))
            {
                return Path.GetFullPath(baseCandidate);
            }
        }

        return null;
    }

    private static bool IsPosixShellShim(string path)
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            int first = stream.ReadByte();
            int second = stream.ReadByte();
            return first == '#' && second == '!';
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string? FindWindowsInstallCandidate(
        string? binaryName,
        IReadOnlyDictionary<string, string?>? environment)
    {
        string name = NormalizeBinaryName(binaryName);
        if (name.Length == 0
            || name.IndexOf(Path.DirectorySeparatorChar) >= 0
            || name.IndexOf(Path.AltDirectorySeparatorChar) >= 0)
        {
            return null;
        }

        string? localAppData = GetVariable(environment, "LOCALAPPDATA", isWindows: true);
        string? appData = GetVariable(environment, "APPDATA", isWindows: true);
        string? userProfile = GetVariable(environment, "USERPROFILE", isWindows: true)
            ?? GetVariable(environment, "HOME", isWindows: true);

        var candidates = new List<string>();
        switch (name)
        {
            case "agy":
                AddCandidate(candidates, localAppData, "agy", "bin", "agy.exe");
                AddCandidate(candidates, userProfile, "AppData", "Local", "agy", "bin", "agy.exe");
                AddCandidate(candidates, localAppData, "Programs", "Antigravity", "bin", "agy.cmd");
                AddCandidate(candidates, localAppData, "Programs", "Antigravity", "bin", "agy.exe");
                AddCandidate(candidates, userProfile, "AppData", "Local", "Programs", "Antigravity", "bin", "agy.cmd");
                AddCandidate(candidates, userProfile, "AppData", "Local", "Programs", "Antigravity", "bin", "agy.exe");
                AddCandidate(candidates, userProfile, ".local", "bin", "agy.exe");
                AddCandidate(candidates, appData, "npm", "agy.cmd");
                break;
            case "claude":
                AddCandidate(candidates, userProfile, ".local", "bin", "claude.exe");
                AddCandidate(candidates, appData, "npm", "claude.cmd");
                AddCandidate(candidates, localAppData, "Programs", "Claude", "claude.exe");
                AddCandidate(candidates, localAppData, "Programs", "claude", "claude.exe");
                break;
            case "pi":
                AddCandidate(candidates, appData, "npm", "pi.cmd");
                AddCandidate(candidates, localAppData, "pi", "pi.exe");
                AddCandidate(candidates, userProfile, ".local", "bin", "pi.exe");
                AddCandidate(candidates, userProfile, ".bun", "bin", "pi.exe");
                AddCandidate(candidates, localAppData, "Programs", "pi", "pi.exe");
                break;
            case "codex":
                AddCandidate(candidates, localAppData, "game-copilot", "runtimes", "codex", "codex.exe");
                AddCandidate(candidates, userProfile, ".local", "bin", "codex.exe");
                AddCandidate(candidates, appData, "npm", "codex.cmd");
                AddCandidate(candidates, localAppData, "Programs", "codex", "codex.exe");
                AddCandidate(candidates, userProfile, ".bun", "bin", "codex.exe");
                break;
        }

        AddCandidate(candidates, appData, "npm", $"{name}.cmd");
        AddCandidate(candidates, userProfile, ".local", "bin", $"{name}.exe");
        AddCandidate(candidates, userProfile, ".bun", "bin", $"{name}.exe");
        AddCandidate(candidates, localAppData, "Programs", name, $"{name}.exe");

        foreach (string candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static string NormalizeBinaryName(string? binaryName)
    {
        string name = (binaryName ?? string.Empty).Trim().ToLowerInvariant();
        if (name.EndsWith(".exe", StringComparison.Ordinal))
        {
            name = name[..^4];
        }
        else if (name.EndsWith(".cmd", StringComparison.Ordinal))
        {
            name = name[..^4];
        }

        return name;
    }

    private static void AddCandidate(List<string> candidates, string? root, params string[] parts)
    {
        if (string.IsNullOrEmpty(root))
        {
            return;
        }

        string path = root;
        foreach (string part in parts)
        {
            path = Path.Combine(path, part);
        }

        candidates.Add(path);
    }

    private static string ExpandTilde(
        string raw,
        IReadOnlyDictionary<string, string?>? environment,
        bool isWindows)
    {
        if (raw.Length == 0 || raw[0] != '~')
        {
            return raw;
        }

        if (raw.Length > 1 && raw[1] != '/' && raw[1] != '\\')
        {
            return raw;
        }

        string? home = GetVariable(environment, "USERPROFILE", isWindows)
            ?? GetVariable(environment, "HOME", isWindows);
        if (string.IsNullOrEmpty(home))
        {
            home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        if (string.IsNullOrEmpty(home))
        {
            return raw;
        }

        return raw.Length == 1 ? home : home + raw[1..];
    }

    private static string? GetVariable(
        IReadOnlyDictionary<string, string?>? environment,
        string name,
        bool isWindows)
    {
        if (environment is null)
        {
            return Environment.GetEnvironmentVariable(name);
        }

        if (environment.TryGetValue(name, out string? exact))
        {
            return exact;
        }

        if (isWindows)
        {
            foreach (KeyValuePair<string, string?> entry in environment)
            {
                if (string.Equals(entry.Key, name, StringComparison.OrdinalIgnoreCase))
                {
                    return entry.Value;
                }
            }
        }

        return null;
    }

    [GeneratedRegex("%([^%]+)%|\\$\\{([^}]+)\\}|\\$([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.CultureInvariant)]
    private static partial Regex VariableRegex();
}
