using System.IO;

namespace Backseat.App.Services;

/// <summary>
/// Locates the built <c>backseat-mem.exe</c> helper used by agy sessions.
/// Resolution order: explicit path, app base directory, repo Debug/Release
/// build outputs, then any build configuration under the MemCli project.
/// </summary>
public static class MemCliLocator
{
    public const string ExecutableName = "backseat-mem.exe";

    public static string? Locate(
        string? repositoryRoot = null,
        string? explicitPath = null,
        string? baseDirectory = null,
        string? configuration = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            string fullExplicit = Path.GetFullPath(explicitPath);
            return IsCompleteCandidate(fullExplicit) ? fullExplicit : null;
        }

        string resolvedBase = string.IsNullOrWhiteSpace(baseDirectory)
            ? AppContext.BaseDirectory
            : Path.GetFullPath(baseDirectory);
        string nextToApp = Path.Combine(resolvedBase, ExecutableName);
        if (IsCompleteCandidate(nextToApp))
        {
            return nextToApp;
        }

        if (string.IsNullOrWhiteSpace(repositoryRoot))
        {
            return null;
        }

        string repo = Path.GetFullPath(repositoryRoot);
        var configurations = new List<string>();
        if (!string.IsNullOrWhiteSpace(configuration))
        {
            configurations.Add(configuration);
        }

        if (!configurations.Contains("Debug", StringComparer.OrdinalIgnoreCase))
        {
            configurations.Add("Debug");
        }

        if (!configurations.Contains("Release", StringComparer.OrdinalIgnoreCase))
        {
            configurations.Add("Release");
        }

        foreach (string config in configurations)
        {
            foreach (string candidate in BuildCandidates(repo, config))
            {
                if (IsCompleteCandidate(candidate))
                {
                    return candidate;
                }
            }
        }

        string binRoot = Path.Combine(repo, "dotnet", "src", "Backseat.MemCli", "bin");
        if (!Directory.Exists(binRoot))
        {
            return null;
        }

        try
        {
            string[] found = Directory.GetFiles(binRoot, ExecutableName, SearchOption.AllDirectories);
            return found.FirstOrDefault(IsCompleteCandidate);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsCompleteCandidate(string executablePath)
    {
        if (!File.Exists(executablePath))
        {
            return false;
        }

        string? directory = Path.GetDirectoryName(executablePath);
        if (string.IsNullOrEmpty(directory))
        {
            return false;
        }

        string runtimeConfig = Path.Combine(
            directory,
            Path.ChangeExtension(ExecutableName, ".runtimeconfig.json"));
        if (!File.Exists(runtimeConfig))
        {
            return true;
        }

        string assembly = Path.Combine(
            directory,
            Path.ChangeExtension(ExecutableName, ".dll"));
        return File.Exists(assembly);
    }

    public static string? Find(
        string? repositoryRoot = null,
        string? explicitPath = null,
        string? baseDirectory = null,
        string? configuration = null)
    {
        return Locate(repositoryRoot, explicitPath, baseDirectory, configuration);
    }

    public const string RuntimeConfigFileName = "backseat-mem.runtimeconfig.json";
    public const string AssemblyFileName = "backseat-mem.dll";

    private static IEnumerable<string> BuildCandidates(string repositoryRoot, string configuration)
    {
        yield return Path.Combine(
            repositoryRoot,
            "dotnet",
            "src",
            "Backseat.MemCli",
            "bin",
            configuration,
            "net10.0",
            ExecutableName);
        yield return Path.Combine(
            repositoryRoot,
            "dotnet",
            "src",
            "Backseat.MemCli",
            "bin",
            "x64",
            configuration,
            "net10.0",
            ExecutableName);
        yield return Path.Combine(
            repositoryRoot,
            "dotnet",
            "src",
            "Backseat.MemCli",
            "bin",
            configuration,
            "net10.0",
            "win-x64",
            ExecutableName);
    }
}
