using System.Text.Json;

namespace Backseat.Core.Llm;

/// <summary>
/// Result of resolving the Codex executable. <see cref="Source"/> is one of
/// <c>"managed"</c>, <c>"system"</c>, or <c>"none"</c>.
/// </summary>
public sealed record CodexInstallInfo(
    bool Installed,
    string Path,
    string Source,
    string? Version)
{
    public static CodexInstallInfo None { get; } = new(false, string.Empty, CodexBinaryLocator.NoneSource, null);
}

/// <summary>
/// Resolves the Codex executable with deterministic precedence:
/// explicit configured path, then Backseat's app-managed runtime under
/// <c>%LOCALAPPDATA%\game-copilot\runtimes\codex\codex.exe</c>, then system
/// PATH and standard Windows install locations via <see cref="CliBinaryResolver"/>.
/// </summary>
public sealed class CodexBinaryLocator
{
    public const string ManagedSource = "managed";
    public const string SystemSource = "system";
    public const string NoneSource = "none";

    private static readonly JsonSerializerOptions MetadataJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly IReadOnlyDictionary<string, string?>? _environment;
    private readonly bool _isWindows;
    private readonly Func<string, string?, string?> _systemResolver;
    private readonly Func<string, string?> _metadataVersionReader;

    public CodexBinaryLocator(
        string? managedDirectory = null,
        IReadOnlyDictionary<string, string?>? environment = null,
        bool? isWindows = null,
        Func<string, string?, string?>? systemResolver = null,
        Func<string, string?>? metadataVersionReader = null)
    {
        _environment = environment;
        _isWindows = isWindows ?? OperatingSystem.IsWindows();
        ManagedDirectory = string.IsNullOrWhiteSpace(managedDirectory)
            ? ResolveDefaultManagedDirectory(environment, _isWindows)
            : Path.GetFullPath(managedDirectory);
        ManagedExecutablePath = Path.Combine(ManagedDirectory, CodexRuntimeManifest.ExecutableFileName);
        VersionMetadataPath = Path.Combine(ManagedDirectory, CodexRuntimeManifest.VersionMetadataFileName);
        _systemResolver = systemResolver
            ?? ((binaryName, configuredBinary) =>
                CliBinaryResolver.Resolve(binaryName, configuredBinary, environment, _isWindows));
        _metadataVersionReader = metadataVersionReader ?? ReadMetadataTag;
    }

    public string ManagedDirectory { get; }

    public string ManagedExecutablePath { get; }

    public string VersionMetadataPath { get; }

    public static string ResolveDefaultManagedDirectory(
        IReadOnlyDictionary<string, string?>? environment = null,
        bool? isWindows = null)
    {
        bool windows = isWindows ?? OperatingSystem.IsWindows();
        string? localAppData = GetVariable(environment, "LOCALAPPDATA", windows);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            return Path.Combine(
                localAppData,
                CodexRuntimeManifest.AppDirectoryName,
                CodexRuntimeManifest.RuntimesDirectoryName,
                CodexRuntimeManifest.CodexRuntimeDirectoryName);
        }

        string? home = GetVariable(environment, "USERPROFILE", windows)
            ?? GetVariable(environment, "HOME", windows);
        if (string.IsNullOrWhiteSpace(home))
        {
            home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        if (string.IsNullOrWhiteSpace(home))
        {
            home = Environment.GetEnvironmentVariable("HOME");
        }

        if (string.IsNullOrWhiteSpace(home))
        {
            home = Directory.GetCurrentDirectory();
        }

        return Path.Combine(
            home,
            "." + CodexRuntimeManifest.AppDirectoryName,
            CodexRuntimeManifest.RuntimesDirectoryName,
            CodexRuntimeManifest.CodexRuntimeDirectoryName);
    }

    public CodexInstallInfo Resolve(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            string expanded = CliBinaryResolver.Resolve(
                "codex",
                explicitPath,
                _environment,
                _isWindows);
            if (!string.IsNullOrWhiteSpace(expanded) && File.Exists(expanded))
            {
                string fullPath = Path.GetFullPath(expanded);
                bool isManaged = string.Equals(
                    fullPath,
                    ManagedExecutablePath,
                    _isWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
                return new CodexInstallInfo(
                    true,
                    fullPath,
                    isManaged ? ManagedSource : SystemSource,
                    isManaged ? _metadataVersionReader(VersionMetadataPath) : null);
            }
        }

        if (File.Exists(ManagedExecutablePath))
        {
            return new CodexInstallInfo(
                true,
                ManagedExecutablePath,
                ManagedSource,
                _metadataVersionReader(VersionMetadataPath));
        }

        string systemResolved = (_systemResolver("codex", null) ?? string.Empty).Trim();
        if (systemResolved.Length > 0 && File.Exists(systemResolved))
        {
            return new CodexInstallInfo(
                true,
                Path.GetFullPath(systemResolved),
                SystemSource,
                null);
        }

        return CodexInstallInfo.None;
    }

    public string? ResolvePreferredPath(string? explicitPath = null)
    {
        CodexInstallInfo info = Resolve(explicitPath);
        return info.Installed ? info.Path : null;
    }

    private static string? ReadMetadataTag(string metadataPath)
    {
        try
        {
            if (!File.Exists(metadataPath))
            {
                return null;
            }

            string json = File.ReadAllText(metadataPath);
            CodexInstalledVersionMetadata? metadata =
                JsonSerializer.Deserialize<CodexInstalledVersionMetadata>(json, MetadataJsonOptions);
            string? tag = metadata?.Tag.Trim();
            return string.IsNullOrEmpty(tag) ? null : tag;
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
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
}
