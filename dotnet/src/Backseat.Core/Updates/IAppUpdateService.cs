namespace Backseat.Core.Updates;

public interface IAppUpdateService : IDisposable
{
    SemVer CurrentVersion { get; }

    UpdateInstallMode InstallMode { get; }

    UpdatePreferences GetPreferences();

    Task SavePreferencesAsync(bool checkOnStartup, bool includePrereleases, CancellationToken ct = default);

    bool ShouldRunStartupCheck(DateTimeOffset nowUtc);

    Task<UpdateCheckResult> CheckForUpdatesAsync(
        bool? includePrereleasesOverride = null,
        bool forceRefresh = false,
        CancellationToken ct = default);

    Task<UpdateDownloadResult> DownloadAndVerifyInstallerAsync(
        GitHubReleaseInfo release,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken ct = default);

    bool LaunchVerifiedInstaller(UpdateDownloadResult download);

    Uri GetSafeReleasePageUri(GitHubReleaseInfo? release);
}
