namespace Backseat.Core.Updates;

/// <summary>
/// Fixed limits, repository identifiers, and endpoints for the in-app updater.
/// </summary>
public static class UpdateLimits
{
    public const string DefaultRepositoryOwner = "cem-dgny";
    public const string DefaultRepositoryName = "backseat";
    public const string ReleasesApiUrl = "https://api.github.com/repos/cem-dgny/backseat/releases?per_page=15";
    public const string ReleasesHtmlUrl = "https://github.com/cem-dgny/backseat/releases";
    public const string ChecksumsFileName = "SHA256SUMS.txt";
    public const int MaxReleasesJsonBytes = 512 * 1024;
    public const int MaxChecksumsBytes = 64 * 1024;
    public const long MaxInstallerBytes = 600L * 1024 * 1024;
    public const int MaxRedirects = 5;
    public const int MaxReleaseBodyChars = 16 * 1024;
    public static readonly TimeSpan StartupCheckInterval = TimeSpan.FromHours(24);
}
