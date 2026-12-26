namespace Backseat.Core.Guides;

/// <summary>
/// Result of attempting to download a public Mobalytics Path of Exile 2 build page
/// and convert it into Markdown ready for <see cref="IGuideService"/>.
/// </summary>
public sealed record MobalyticsFetchResult(
    bool Ok,
    string? Title,
    string? Markdown,
    string? SourceUrl,
    string? ErrorMessage,
    bool BlockedBySite = false);

/// <summary>
/// Optional read-only fetcher for public Mobalytics Path of Exile 2 build pages.
/// Implementations must never bypass CAPTCHAs, anti-bot gates, or Cloudflare challenges.
/// </summary>
public interface IMobalyticsBuildFetcher
{
    Task<MobalyticsFetchResult> FetchBuildAsync(string url, CancellationToken cancellationToken = default);
}
