using System.Diagnostics.CodeAnalysis;

namespace Backseat.Core.Storage;

public sealed record RepoRootResult
{
    public string RepositoryRoot { get; init; } = "";

    public string ConfigPath { get; init; } = "";

    public bool FromExplicitConfig { get; init; }

    public IReadOnlyList<string> CheckedDirectories { get; init; } = [];
}

[SuppressMessage(
    "Design",
    "CA1032:Implement standard exception constructors",
    Justification = "Repository root lookup failures always carry the checked directory list.")]
public sealed class RepoRootNotFoundException : Exception
{
    public const string DefaultTitle = "Cannot locate Backseat repository root";

    public const string DefaultHint =
        "Open the solution inside the game-assistant repo, run from the repo root, or pass --config <path> to config.toml.";

    public const int ExitCodeValue = 2;

    public RepoRootNotFoundException(IReadOnlyList<string> checkedDirectories)
        : base(BuildMessage(checkedDirectories))
    {
        CheckedDirectories = checkedDirectories;
    }

    public IReadOnlyList<string> CheckedDirectories { get; }

    public string Title => DefaultTitle;

    public string Hint => DefaultHint;

    public int ExitCode => ExitCodeValue;

    private static string BuildMessage(IReadOnlyList<string> checkedDirectories)
    {
        var lines = new List<string> { "Checked directories:" };
        lines.AddRange(checkedDirectories.Select(dir => $"  - {dir}"));
        return string.Join("\n", lines);
    }
}

/// <summary>
/// Deterministic repository root and config path resolution (Section 1.5.1).
/// Pure logic mirroring the App host locator so tests can drive it with
/// synthetic command lines and directories.
/// </summary>
public static class RepoRootLocator
{
    public static RepoRootResult Locate(
        IReadOnlyList<string>? args = null,
        string? currentDirectory = null,
        string? baseDirectory = null)
    {
        string cwd = NormalizeDirectory(currentDirectory ?? Environment.CurrentDirectory);
        string? explicitConfig = FindConfigArgument(args ?? []);

        if (explicitConfig is not null)
        {
            string fullConfig = Path.GetFullPath(explicitConfig, cwd);
            string? configDir = Path.GetDirectoryName(fullConfig);
            if (string.IsNullOrEmpty(configDir))
            {
                configDir = Path.GetPathRoot(fullConfig) ?? cwd;
            }

            return new RepoRootResult
            {
                RepositoryRoot = configDir,
                ConfigPath = fullConfig,
                FromExplicitConfig = true,
                CheckedDirectories = [configDir],
            };
        }

        var candidates = new List<string> { cwd };
        string baseDir = NormalizeDirectory(baseDirectory ?? AppContext.BaseDirectory);
        if (!string.Equals(baseDir, cwd, StringComparison.OrdinalIgnoreCase))
        {
            candidates.Add(baseDir);
        }

        var checkedDirectories = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string candidate in candidates)
        {
            string? dir = candidate;
            while (!string.IsNullOrEmpty(dir))
            {
                string fullDir = Path.GetFullPath(dir);
                if (!seen.Add(fullDir))
                {
                    break;
                }

                checkedDirectories.Add(fullDir);
                if (IsRepositoryRootMarker(fullDir))
                {
                    return new RepoRootResult
                    {
                        RepositoryRoot = fullDir,
                        ConfigPath = Path.Combine(fullDir, "config.toml"),
                        FromExplicitConfig = false,
                        CheckedDirectories = checkedDirectories,
                    };
                }

                string? parent = Path.GetDirectoryName(fullDir);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, fullDir, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                dir = parent;
            }
        }

        throw new RepoRootNotFoundException(checkedDirectories);
    }

    private static bool IsRepositoryRootMarker(string directory)
    {
        if (File.Exists(Path.Combine(directory, "config.toml")))
        {
            return true;
        }

        bool hasProfiles = Directory.Exists(Path.Combine(directory, "profiles"));
        if (File.Exists(Path.Combine(directory, "config.example.toml")) && hasProfiles)
        {
            return true;
        }

        return hasProfiles && Directory.Exists(Path.Combine(directory, "src", "game_copilot"));
    }

    private static string? FindConfigArgument(IReadOnlyList<string> args)
    {
        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            if (arg == "--config")
            {
                if (i + 1 >= args.Count)
                {
                    throw new ArgumentException("Missing path after --config.", nameof(args));
                }

                string value = args[i + 1];
                if (string.IsNullOrWhiteSpace(value))
                {
                    throw new ArgumentException("Missing path after --config.", nameof(args));
                }

                return value;
            }

            if (arg.StartsWith("--config=", StringComparison.Ordinal))
            {
                string value = arg["--config=".Length..];
                if (string.IsNullOrWhiteSpace(value))
                {
                    throw new ArgumentException("Missing path after --config.", nameof(args));
                }

                return value;
            }
        }

        return null;
    }

    private static string NormalizeDirectory(string path)
    {
        string full = Path.GetFullPath(path);
        return full;
    }
}
