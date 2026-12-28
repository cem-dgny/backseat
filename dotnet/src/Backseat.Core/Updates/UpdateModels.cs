namespace Backseat.Core.Updates;

public enum UpdateInstallMode
{
    InnoSetupPerUser,
    PortableOrDev,
}

public sealed record UpdateAssetInfo(string Name, Uri DownloadUrl, long SizeBytes);

public sealed record GitHubReleaseInfo(
    string TagName,
    SemVer Version,
    bool IsPrerelease,
    string Title,
    string Body,
    Uri HtmlUrl,
    DateTimeOffset PublishedAtUtc,
    UpdateAssetInfo? SetupAsset,
    UpdateAssetInfo? PortableZipAsset,
    UpdateAssetInfo? ChecksumsAsset);

public sealed record UpdateCheckResult(
    bool IsUpdateAvailable,
    SemVer CurrentVersion,
    UpdateInstallMode InstallMode,
    GitHubReleaseInfo? LatestRelease,
    bool FromCache,
    DateTimeOffset CheckedAtUtc,
    string? ErrorMessage = null);

public sealed record UpdateDownloadProgress(long BytesDownloaded, long? TotalBytes, double? Fraction);

public sealed record UpdateDownloadResult(
    string InstallerPath,
    string ExpectedSha256,
    string ActualSha256,
    SemVer TargetVersion,
    string AssetName);

public sealed record UpdatePreferences
{
    public bool CheckOnStartup { get; init; } = true;

    public bool? IncludePrereleases { get; init; }

    public DateTimeOffset? LastCheckedUtc { get; init; }

    public string? LastETag { get; init; }

    public string? CachedReleasesJson { get; init; }

    public bool ResolveIncludePrereleases(SemVer currentVersion) =>
        IncludePrereleases ?? currentVersion.IsPrerelease;
}
