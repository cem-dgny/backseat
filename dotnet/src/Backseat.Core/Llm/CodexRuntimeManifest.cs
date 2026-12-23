namespace Backseat.Core.Llm;

/// <summary>
/// Verified release artifact metadata for the official <c>openai/codex</c>
/// Windows x64 executable.
/// </summary>
public sealed record CodexReleaseArtifact(
    string Tag,
    string AssetName,
    Uri DownloadUrl,
    long SizeBytes,
    string Sha256,
    string? BinarySha256 = null,
    long? BinarySizeBytes = null,
    string License = "Apache-2.0");

/// <summary>
/// Pinned official <c>openai/codex</c> release metadata and install layout
/// constants. Pinned values keep first-run installs deterministic even when
/// anonymous GitHub API calls are rate-limited or offline.
/// </summary>
public static class CodexRuntimeManifest
{
    public const string Repository = "openai/codex";
    public const string RepositoryUrl = "https://github.com/openai/codex";
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/openai/codex/releases/latest";
    public const string GitHubApiVersion = "2022-11-28";
    public const string UserAgent = "Backseat/1.0";
    public const string License = "Apache-2.0";

    public const string Tag = "rust-v0.180.0";
    public const string TagVersion = "0.180.0";
    public const string AssetName = "codex-x86_64-pc-windows-msvc.exe.tar.gz";
    public const string DownloadUrl =
        "https://github.com/openai/codex/releases/download/rust-v0.180.0/codex-x86_64-pc-windows-msvc.exe.tar.gz";

    public const long AssetSizeBytes = 139_403_122;
    public const string AssetSha256 =
        "8ca51234e167abcb26fcb94dddfef4d5a6f643d5c532aef8e395b72031f6a91e";

    public const long BinarySizeBytes = 412_357_936;
    public const string BinarySha256 =
        "1ced3037c27ab68bd7e53e7ef5801293fea743ec7474b6318d2788c8d0bbf9a2";

    public const long RequiredFreeSpaceBytes = 700L * 1024 * 1024;

    public const string AppDirectoryName = "game-copilot";
    public const string RuntimesDirectoryName = "runtimes";
    public const string CodexRuntimeDirectoryName = "codex";
    public const string ExecutableFileName = "codex.exe";
    public const string VersionMetadataFileName = "version.json";
    public const string DownloadPartFileName = "download.part";
    public const string StagingExecutableFileName = "codex.exe.new";
    public const string BackupExecutableFileName = "codex.exe.old";

    public static CodexReleaseArtifact PinnedRelease { get; } = new(
        Tag: Tag,
        AssetName: AssetName,
        DownloadUrl: new Uri(DownloadUrl, UriKind.Absolute),
        SizeBytes: AssetSizeBytes,
        Sha256: AssetSha256,
        BinarySha256: BinarySha256,
        BinarySizeBytes: BinarySizeBytes,
        License: License);

    public static bool IsAllowedDownloadHost(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri)
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)
            || string.Equals(uri.Host, "objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }
}
