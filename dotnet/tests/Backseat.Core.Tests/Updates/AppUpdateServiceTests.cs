using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Backseat.Core.Tests.Infrastructure;
using Backseat.Core.Updates;
using Xunit;

namespace Backseat.Core.Tests.Updates;

public sealed class AppUpdateServiceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 5, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _temp = new();
    private readonly string _updateRoot;
    private readonly string _statePath;
    private readonly FixedClock _clock = new(Now);

    public AppUpdateServiceTests()
    {
        _updateRoot = _temp.CreateDirectory("updates");
        _statePath = _temp.Combine("state", "update-state.json");
    }

    public void Dispose()
    {
        _temp.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void ShouldRunStartupCheck_respects_toggle_and_interval()
    {
        FakeStateStore store = CreateState(new UpdatePreferences
        {
            CheckOnStartup = false,
            LastCheckedUtc = Now.AddDays(-5),
        });
        using AppUpdateService disabled = CreateService(new FakeReleaseClient(), store);
        Assert.False(disabled.ShouldRunStartupCheck(Now));

        FakeStateStore neverChecked = CreateState(new UpdatePreferences { CheckOnStartup = true });
        using AppUpdateService firstRun = CreateService(new FakeReleaseClient(), neverChecked);
        Assert.True(firstRun.ShouldRunStartupCheck(Now));

        FakeStateStore recent = CreateState(new UpdatePreferences
        {
            CheckOnStartup = true,
            LastCheckedUtc = Now.AddHours(-23),
        });
        using AppUpdateService recentService = CreateService(new FakeReleaseClient(), recent);
        Assert.False(recentService.ShouldRunStartupCheck(Now));

        FakeStateStore due = CreateState(new UpdatePreferences
        {
            CheckOnStartup = true,
            LastCheckedUtc = Now - UpdateLimits.StartupCheckInterval,
        });
        using AppUpdateService dueService = CreateService(new FakeReleaseClient(), due);
        Assert.True(dueService.ShouldRunStartupCheck(Now));

        FakeStateStore future = CreateState(new UpdatePreferences
        {
            CheckOnStartup = true,
            LastCheckedUtc = Now.AddHours(2),
        });
        using AppUpdateService futureService = CreateService(new FakeReleaseClient(), future);
        Assert.False(futureService.ShouldRunStartupCheck(Now));
    }

    [Fact]
    public async Task SavePreferencesAsync_persists_flags_and_preserves_cached_fields()
    {
        DateTimeOffset lastChecked = Now.AddHours(-4);
        FakeStateStore store = CreateState(new UpdatePreferences
        {
            CheckOnStartup = true,
            IncludePrereleases = null,
            LastCheckedUtc = lastChecked,
            LastETag = "\"etag\"",
            CachedReleasesJson = "[]",
        });
        using AppUpdateService service = CreateService(new FakeReleaseClient(), store);

        await service.SavePreferencesAsync(checkOnStartup: false, includePrereleases: true);

        UpdatePreferences saved = Assert.Single(store.Saved);
        Assert.False(saved.CheckOnStartup);
        Assert.True(saved.IncludePrereleases);
        Assert.Equal(lastChecked, saved.LastCheckedUtc);
        Assert.Equal("\"etag\"", saved.LastETag);
        Assert.Equal("[]", saved.CachedReleasesJson);

        await service.SavePreferencesAsync(checkOnStartup: true, includePrereleases: false);
        UpdatePreferences second = store.Saved[^1];
        Assert.True(second.CheckOnStartup);
        Assert.False(second.IncludePrereleases);
        Assert.Equal("\"etag\"", second.LastETag);
    }

    [Fact]
    public async Task SavePreferencesAsync_round_trips_through_real_state_store()
    {
        var store = new UpdateStateStore(_statePath);
        using AppUpdateService service = CreateService(new FakeReleaseClient(), store);

        await service.SavePreferencesAsync(checkOnStartup: false, includePrereleases: true);

        UpdatePreferences loaded = new UpdateStateStore(_statePath).Load();
        Assert.False(loaded.CheckOnStartup);
        Assert.True(loaded.IncludePrereleases);
    }

    [Fact]
    public async Task SavePreferencesAsync_honors_cancellation()
    {
        using AppUpdateService service = CreateService(new FakeReleaseClient(), CreateState());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.SavePreferencesAsync(true, false, cts.Token));
    }

    [Fact]
    public void CurrentVersion_InstallMode_and_GetPreferences_reflect_seams()
    {
        SemVer current = SemVer.Parse("1.2.3-beta.1");
        UpdatePreferences preferences = new()
        {
            CheckOnStartup = false,
            IncludePrereleases = true,
            LastETag = "etag",
        };
        FakeStateStore store = CreateState(preferences);
        using AppUpdateService service = CreateService(
            new FakeReleaseClient(),
            store,
            mode: UpdateInstallMode.PortableOrDev,
            currentVersion: current);

        Assert.Equal(current, service.CurrentVersion);
        Assert.Equal(UpdateInstallMode.PortableOrDev, service.InstallMode);
        Assert.Equal(preferences, service.GetPreferences());
    }

    [Fact]
    public void UpdatePreferences_ResolveIncludePrereleases_auto_follows_current_channel()
    {
        var auto = new UpdatePreferences();
        var forcedOn = new UpdatePreferences { IncludePrereleases = true };
        var forcedOff = new UpdatePreferences { IncludePrereleases = false };

        Assert.False(auto.ResolveIncludePrereleases(SemVer.Parse("0.2.0")));
        Assert.True(auto.ResolveIncludePrereleases(SemVer.Parse("0.2.0-alpha.1")));
        Assert.True(forcedOn.ResolveIncludePrereleases(SemVer.Parse("0.2.0")));
        Assert.False(forcedOff.ResolveIncludePrereleases(SemVer.Parse("0.2.0-alpha.1")));
    }

    [Fact]
    public async Task CheckForUpdates_selects_highest_stable_release_and_persists_state()
    {
        GitHubReleaseInfo v025 = UpdateTestData.CreateRelease("v0.2.5");
        GitHubReleaseInfo v040Rc = UpdateTestData.CreateRelease("v0.4.0-rc.1", isPrerelease: true);
        GitHubReleaseInfo v035Flagged = UpdateTestData.CreateRelease("v0.3.5", isPrerelease: true);
        GitHubReleaseInfo v030 = UpdateTestData.CreateRelease("v0.3.0");
        const string rawJson = "{\"releases\":[]}";
        FakeReleaseClient releaseClient = new FakeReleaseClient().EnqueueResult(
            new GitHubReleaseFetchResult([v025, v040Rc, v035Flagged, v030], "\"new-etag\"", false, rawJson));
        FakeStateStore store = CreateState(new UpdatePreferences
        {
            CheckOnStartup = false,
            IncludePrereleases = null,
            LastETag = "\"old-etag\"",
            CachedReleasesJson = "[]",
        });
        using AppUpdateService service = CreateService(releaseClient, store, currentVersion: SemVer.Parse("0.2.0"));

        UpdateCheckResult result = await service.CheckForUpdatesAsync();

        Assert.True(result.IsUpdateAvailable);
        Assert.Equal("v0.3.0", result.LatestRelease!.TagName);
        Assert.False(result.FromCache);
        Assert.Null(result.ErrorMessage);
        Assert.Equal(Now, result.CheckedAtUtc);
        Assert.Equal(SemVer.Parse("0.2.0"), result.CurrentVersion);
        Assert.Equal(UpdateInstallMode.InnoSetupPerUser, result.InstallMode);
        Assert.Equal(new string?[] { "\"old-etag\"" }, releaseClient.RequestedETags);

        UpdatePreferences saved = Assert.Single(store.Saved);
        Assert.Equal(Now, saved.LastCheckedUtc);
        Assert.Equal("\"new-etag\"", saved.LastETag);
        Assert.Equal(rawJson, saved.CachedReleasesJson);
        Assert.False(saved.CheckOnStartup);
        Assert.Null(saved.IncludePrereleases);
    }

    [Fact]
    public async Task CheckForUpdates_respects_include_prereleases_option_and_override()
    {
        GitHubReleaseInfo stable = UpdateTestData.CreateRelease("v0.3.0");
        GitHubReleaseInfo prerelease = UpdateTestData.CreateRelease("v0.4.0-rc.1", isPrerelease: true);
        GitHubReleaseInfo flaggedStable = UpdateTestData.CreateRelease("v0.3.5", isPrerelease: true);
        GitHubReleaseInfo[] releases = [stable, prerelease, flaggedStable];
        SemVer current = SemVer.Parse("0.2.0");

        FakeStateStore prereleaseStore = CreateState(new UpdatePreferences { IncludePrereleases = true });
        using AppUpdateService includeService = CreateService(
            new FakeReleaseClient().EnqueueResult(new GitHubReleaseFetchResult(releases, "etag", false, "[]")),
            prereleaseStore,
            currentVersion: current);
        UpdateCheckResult includeResult = await includeService.CheckForUpdatesAsync();
        Assert.Equal("v0.4.0-rc.1", includeResult.LatestRelease!.TagName);

        FakeStateStore stableStore = CreateState(new UpdatePreferences { IncludePrereleases = false });
        using AppUpdateService excludeService = CreateService(
            new FakeReleaseClient().EnqueueResult(new GitHubReleaseFetchResult(releases, "etag", false, "[]")),
            stableStore,
            currentVersion: current);
        UpdateCheckResult excludeResult = await excludeService.CheckForUpdatesAsync();
        Assert.Equal("v0.3.0", excludeResult.LatestRelease!.TagName);

        using AppUpdateService overrideOffService = CreateService(
            new FakeReleaseClient().EnqueueResult(new GitHubReleaseFetchResult(releases, "etag", false, "[]")),
            CreateState(new UpdatePreferences { IncludePrereleases = true }),
            currentVersion: current);
        UpdateCheckResult overrideOff = await overrideOffService.CheckForUpdatesAsync(includePrereleasesOverride: false);
        Assert.Equal("v0.3.0", overrideOff.LatestRelease!.TagName);

        using AppUpdateService overrideOnService = CreateService(
            new FakeReleaseClient().EnqueueResult(new GitHubReleaseFetchResult(releases, "etag", false, "[]")),
            CreateState(new UpdatePreferences { IncludePrereleases = false }),
            currentVersion: current);
        UpdateCheckResult overrideOn = await overrideOnService.CheckForUpdatesAsync(includePrereleasesOverride: true);
        Assert.Equal("v0.4.0-rc.1", overrideOn.LatestRelease!.TagName);
    }

    [Fact]
    public async Task CheckForUpdates_auto_prerelease_setting_follows_current_version()
    {
        GitHubReleaseInfo rc = UpdateTestData.CreateRelease("v0.2.0-alpha.2", isPrerelease: true);
        GitHubReleaseInfo stable = UpdateTestData.CreateRelease("v0.2.0");

        using AppUpdateService prereleaseChannel = CreateService(
            new FakeReleaseClient().EnqueueResult(new GitHubReleaseFetchResult([rc], "etag", false, "[]")),
            CreateState(new UpdatePreferences { IncludePrereleases = null }),
            currentVersion: SemVer.Parse("0.2.0-alpha.1"));
        UpdateCheckResult prereleaseResult = await prereleaseChannel.CheckForUpdatesAsync();
        Assert.True(prereleaseResult.IsUpdateAvailable);
        Assert.Equal("v0.2.0-alpha.2", prereleaseResult.LatestRelease!.TagName);

        using AppUpdateService stableChannel = CreateService(
            new FakeReleaseClient().EnqueueResult(new GitHubReleaseFetchResult([rc, stable], "etag", false, "[]")),
            CreateState(new UpdatePreferences { IncludePrereleases = null }),
            currentVersion: SemVer.Parse("0.1.0"));
        UpdateCheckResult stableResult = await stableChannel.CheckForUpdatesAsync();
        Assert.Equal("v0.2.0", stableResult.LatestRelease!.TagName);
    }

    [Fact]
    public async Task CheckForUpdates_force_refresh_omits_etag()
    {
        FakeReleaseClient releaseClient = new FakeReleaseClient().EnqueueResult(
            new GitHubReleaseFetchResult([UpdateTestData.CreateRelease("v0.3.0")], "\"new\"", false, "[]"));
        FakeStateStore store = CreateState(new UpdatePreferences { LastETag = "\"stored\"" });
        using AppUpdateService service = CreateService(releaseClient, store);

        await service.CheckForUpdatesAsync(forceRefresh: true);

        Assert.Equal(new string?[] { null }, releaseClient.RequestedETags);
        Assert.Equal("\"new\"", store.Preferences.LastETag);
    }

    [Fact]
    public async Task CheckForUpdates_ignores_invalid_stored_etag_and_does_not_persist_invalid_response_etag()
    {
        FakeReleaseClient releaseClient = new FakeReleaseClient().EnqueueResult(
            new GitHubReleaseFetchResult(
                [UpdateTestData.CreateRelease("v0.3.0")],
                "bad\r\ninjected-etag",
                NotModified: false,
                RawJson: "[]"));
        FakeStateStore store = CreateState(new UpdatePreferences { LastETag = "bad\nstored-etag" });
        using AppUpdateService service = CreateService(releaseClient, store);

        UpdateCheckResult result = await service.CheckForUpdatesAsync();

        Assert.True(result.IsUpdateAvailable);
        Assert.Equal(new string?[] { null }, releaseClient.RequestedETags);
        Assert.Null(store.Preferences.LastETag);
    }

    [Fact]
    public async Task CheckForUpdates_uses_cached_releases_on_304_not_modified()
    {
        string cachedJson = UpdateTestData.ReleasesJson(
            UpdateTestData.ReleaseNode("v0.5.0"),
            UpdateTestData.ReleaseNode("v0.6.0-rc.1", prerelease: true));
        FakeReleaseClient releaseClient = new FakeReleaseClient().EnqueueResult(
            new GitHubReleaseFetchResult([], "\"cached-etag\"", NotModified: true, RawJson: null));
        FakeStateStore store = CreateState(new UpdatePreferences
        {
            CheckOnStartup = false,
            IncludePrereleases = null,
            LastCheckedUtc = Now.AddDays(-2),
            LastETag = "\"cached-etag\"",
            CachedReleasesJson = cachedJson,
        });
        using AppUpdateService service = CreateService(releaseClient, store, currentVersion: SemVer.Parse("0.2.0"));

        UpdateCheckResult result = await service.CheckForUpdatesAsync();

        Assert.True(result.IsUpdateAvailable);
        Assert.True(result.FromCache);
        Assert.Equal("v0.5.0", result.LatestRelease!.TagName);
        Assert.Null(result.ErrorMessage);
        Assert.Equal(Now, result.CheckedAtUtc);
        Assert.Equal(new string?[] { "\"cached-etag\"" }, releaseClient.RequestedETags);
        UpdatePreferences saved = Assert.Single(store.Saved);
        Assert.Equal(Now, saved.LastCheckedUtc);
        Assert.Equal("\"cached-etag\"", saved.LastETag);
        Assert.Equal(cachedJson, saved.CachedReleasesJson);
        Assert.False(saved.CheckOnStartup);
    }

    [Fact]
    public async Task CheckForUpdates_cached_release_not_newer_reports_not_available()
    {
        string cachedJson = UpdateTestData.ReleasesJson(UpdateTestData.ReleaseNode("v0.2.0"));
        FakeReleaseClient releaseClient = new FakeReleaseClient().EnqueueResult(
            new GitHubReleaseFetchResult([], "\"etag\"", NotModified: true, RawJson: null));
        FakeStateStore store = CreateState(new UpdatePreferences
        {
            LastETag = "\"etag\"",
            CachedReleasesJson = cachedJson,
        });
        using AppUpdateService service = CreateService(releaseClient, store, currentVersion: SemVer.Parse("0.2.0"));

        UpdateCheckResult result = await service.CheckForUpdatesAsync();

        Assert.False(result.IsUpdateAvailable);
        Assert.True(result.FromCache);
        Assert.Equal("v0.2.0", result.LatestRelease!.TagName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{not valid json")]
    [InlineData("{\"not\":\"an array\"}")]
    public async Task CheckForUpdates_304_with_missing_or_corrupt_cache_retries_once_without_etag(
        string? cachedJson)
    {
        GitHubReleaseInfo fresh = UpdateTestData.CreateRelease("v0.4.0");
        FakeReleaseClient releaseClient = new FakeReleaseClient()
            .EnqueueResult(new GitHubReleaseFetchResult([], "\"etag-1\"", NotModified: true, RawJson: null))
            .EnqueueResult(new GitHubReleaseFetchResult([fresh], "\"etag-2\"", false, "{\"fresh\":true}"));
        FakeStateStore store = CreateState(new UpdatePreferences
        {
            LastETag = "\"etag-1\"",
            CachedReleasesJson = cachedJson,
        });
        using AppUpdateService service = CreateService(releaseClient, store, currentVersion: SemVer.Parse("0.2.0"));

        UpdateCheckResult result = await service.CheckForUpdatesAsync();

        Assert.True(result.IsUpdateAvailable);
        Assert.False(result.FromCache);
        Assert.Equal("v0.4.0", result.LatestRelease!.TagName);
        Assert.Null(result.ErrorMessage);
        Assert.Equal(new string?[] { "\"etag-1\"", null }, releaseClient.RequestedETags);
        UpdatePreferences saved = Assert.Single(store.Saved);
        Assert.Equal("\"etag-2\"", saved.LastETag);
        Assert.Equal("{\"fresh\":true}", saved.CachedReleasesJson);
    }

    [Fact]
    public async Task CheckForUpdates_304_retry_returning_304_again_reports_clean_error()
    {
        FakeReleaseClient releaseClient = new FakeReleaseClient()
            .EnqueueResult(new GitHubReleaseFetchResult([], "\"etag-1\"", NotModified: true, RawJson: null))
            .EnqueueResult(new GitHubReleaseFetchResult([], "\"etag-1\"", NotModified: true, RawJson: null));
        FakeStateStore store = CreateState(new UpdatePreferences { LastETag = "\"etag-1\"" });
        using AppUpdateService service = CreateService(releaseClient, store);

        UpdateCheckResult result = await service.CheckForUpdatesAsync();

        Assert.False(result.IsUpdateAvailable);
        Assert.Null(result.LatestRelease);
        Assert.False(result.FromCache);
        Assert.NotNull(result.ErrorMessage);
        Assert.Equal(2, releaseClient.RequestedETags.Count);
        Assert.Equal(new string?[] { null }, releaseClient.RequestedETags.GetRange(1, 1));
        Assert.Empty(store.Saved);
    }

    [Fact]
    public async Task CheckForUpdates_returns_friendly_errors_without_leaking_internals()
    {
        (Exception Exception, string Fragment)[] cases =
        [
            (new HttpRequestException("secret stack trace at Foo.Bar"), "internet connection"),
            (new GitHubReleaseApiException(HttpStatusCode.TooManyRequests, true, "raw rate limit body"), "limiting"),
            (new GitHubReleaseApiException(HttpStatusCode.Forbidden, false, "raw forbidden body"), "403"),
            (new InvalidOperationException("raw internal message"), "unexpected update response"),
            (new IOException("disk secret path"), "Could not read"),
        ];

        foreach ((Exception exception, string fragment) in cases)
        {
            FakeReleaseClient releaseClient = new FakeReleaseClient().EnqueueThrows(exception);
            using AppUpdateService service = CreateService(releaseClient, CreateState());

            UpdateCheckResult result = await service.CheckForUpdatesAsync();

            Assert.False(result.IsUpdateAvailable);
            Assert.Null(result.LatestRelease);
            Assert.False(result.FromCache);
            Assert.Equal(Now, result.CheckedAtUtc);
            Assert.NotNull(result.ErrorMessage);
            Assert.Contains(fragment, result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("secret", result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("raw", result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("at Foo.Bar", result.ErrorMessage!, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task CheckForUpdates_honors_cancellation_before_fetching()
    {
        FakeReleaseClient releaseClient = new FakeReleaseClient();
        using AppUpdateService service = CreateService(releaseClient, CreateState());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.CheckForUpdatesAsync(ct: cts.Token));
        Assert.Empty(releaseClient.RequestedETags);
    }

    [Fact]
    public async Task CheckForUpdates_survives_state_store_save_failure()
    {
        FakeStateStore store = CreateState();
        store.ThrowOnSave = true;
        FakeReleaseClient releaseClient = new FakeReleaseClient().EnqueueResult(
            new GitHubReleaseFetchResult([UpdateTestData.CreateRelease("v0.3.0")], "etag", false, "[]"));
        using AppUpdateService service = CreateService(releaseClient, store);

        UpdateCheckResult result = await service.CheckForUpdatesAsync();

        Assert.True(result.IsUpdateAvailable);
        Assert.Equal("v0.3.0", result.LatestRelease!.TagName);
        Assert.Null(result.ErrorMessage);
        Assert.Empty(store.Saved);
    }

    [Fact]
    public async Task CheckForUpdates_with_no_releases_or_older_release_reports_no_update()
    {
        using AppUpdateService emptyService = CreateService(
            new FakeReleaseClient().EnqueueResult(new GitHubReleaseFetchResult([], "etag", false, "[]")),
            CreateState(),
            currentVersion: SemVer.Parse("0.2.0"));
        UpdateCheckResult emptyResult = await emptyService.CheckForUpdatesAsync();
        Assert.False(emptyResult.IsUpdateAvailable);
        Assert.Null(emptyResult.LatestRelease);
        Assert.Null(emptyResult.ErrorMessage);

        using AppUpdateService olderService = CreateService(
            new FakeReleaseClient().EnqueueResult(
                new GitHubReleaseFetchResult([UpdateTestData.CreateRelease("v0.1.5")], "etag", false, "[]")),
            CreateState(),
            currentVersion: SemVer.Parse("0.2.0"));
        UpdateCheckResult olderResult = await olderService.CheckForUpdatesAsync();
        Assert.False(olderResult.IsUpdateAvailable);
        Assert.Equal("v0.1.5", olderResult.LatestRelease!.TagName);
    }

    [Fact]
    public async Task CheckForUpdates_integrates_with_real_release_client_and_cache_revalidation()
    {
        JsonObject release = UpdateTestData.ReleaseNode(
            "v0.4.0",
            assets:
            [
                UpdateTestData.AssetNode(
                    "Backseat-v0.4.0-Setup.exe",
                    "https://github.com/cem-dgny/backseat/releases/download/v0.4.0/Backseat-v0.4.0-Setup.exe",
                    100),
                UpdateTestData.AssetNode(
                    "SHA256SUMS.txt",
                    "https://github.com/cem-dgny/backseat/releases/download/v0.4.0/SHA256SUMS.txt",
                    50),
            ]);
        string json = UpdateTestData.ReleasesJson(release);
        var handler = new StubHttpMessageHandler(request =>
        {
            if (request.Headers.IfNoneMatch.Count > 0)
            {
                var notModified = new HttpResponseMessage(HttpStatusCode.NotModified);
                notModified.Headers.ETag = new EntityTagHeaderValue("\"etag-v1\"");
                return notModified;
            }

            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
            response.Headers.ETag = new EntityTagHeaderValue("\"etag-v1\"");
            return response;
        });
        using var releaseClient = new GitHubReleaseClient(handler);
        FakeStateStore store = CreateState();
        using AppUpdateService service = CreateService(
            releaseClient,
            store,
            currentVersion: SemVer.Parse("0.2.0"));

        UpdateCheckResult first = await service.CheckForUpdatesAsync();
        UpdateCheckResult second = await service.CheckForUpdatesAsync();

        Assert.True(first.IsUpdateAvailable);
        Assert.False(first.FromCache);
        Assert.Equal("v0.4.0", first.LatestRelease!.TagName);
        Assert.NotNull(first.LatestRelease.SetupAsset);
        Assert.NotNull(first.LatestRelease.ChecksumsAsset);
        Assert.True(second.IsUpdateAvailable);
        Assert.True(second.FromCache);
        Assert.Equal("v0.4.0", second.LatestRelease!.TagName);
        Assert.Equal(2, handler.Requests.Count);
        Assert.False(handler.Requests[0].HasHeader("If-None-Match"));
        Assert.Equal("\"etag-v1\"", handler.Requests[1].GetHeaderValue("If-None-Match"));
    }

    [Fact]
    public async Task DownloadAndVerifyInstallerAsync_downloads_verifies_and_reports_progress()
    {
        SemVer target = SemVer.Parse("0.3.0");
        string setupName = UpdateTestData.SetupName(target);
        byte[] installerBytes = CreateInstallerBytes(150 * 1024);
        string expectedHash = UpdateTestData.ToSha256Hex(installerBytes);
        string sums = $"{expectedHash}  {setupName}\n";
        StubHttpMessageHandler handler = CreateDownloadHandler("v0.3.0", setupName, installerBytes, sums);
        using AppUpdateService service = CreateService(new FakeReleaseClient(), CreateState(), downloadHandler: handler);
        GitHubReleaseInfo release = UpdateTestData.CreateRelease("v0.3.0");
        var progress = new RecordingProgress();

        UpdateDownloadResult result = await service.DownloadAndVerifyInstallerAsync(release, progress);

        Assert.Equal(Path.Combine(_updateRoot, setupName), result.InstallerPath);
        Assert.Equal(expectedHash, result.ExpectedSha256);
        Assert.Equal(expectedHash, result.ActualSha256);
        Assert.Equal(target, result.TargetVersion);
        Assert.Equal(setupName, result.AssetName);
        Assert.Equal(installerBytes, await File.ReadAllBytesAsync(result.InstallerPath));
        AssertNoPartFiles();
        Assert.NotEmpty(progress.Reports);
        Assert.Equal(0, progress.Reports[0].BytesDownloaded);
        UpdateDownloadProgress last = progress.Reports[^1];
        Assert.Equal(installerBytes.Length, last.BytesDownloaded);
        Assert.Equal(installerBytes.Length, last.TotalBytes);
        Assert.Equal(1.0, last.Fraction);

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(HttpMethod.Get, handler.Requests[0].Method);
        Assert.Equal(HttpMethod.Get, handler.Requests[1].Method);
        Assert.Contains("text/plain", handler.Requests[0].GetHeaderValues("Accept"));
        Assert.Contains("application/octet-stream", handler.Requests[1].GetHeaderValues("Accept"));
        Assert.Equal("Backseat/0.2.0", handler.Requests[0].GetHeaderValue("User-Agent"));
        Assert.Equal("Backseat/0.2.0", handler.Requests[1].GetHeaderValue("User-Agent"));
    }

    [Fact]
    public async Task DownloadAndVerifyInstallerAsync_fails_closed_when_assets_are_missing()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using AppUpdateService service = CreateService(new FakeReleaseClient(), CreateState(), downloadHandler: handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.DownloadAndVerifyInstallerAsync(
                UpdateTestData.CreateRelease("v0.3.0", includeSetup: false)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.DownloadAndVerifyInstallerAsync(
                UpdateTestData.CreateRelease("v0.3.0", includeChecksums: false)));
        Assert.Empty(handler.Requests);
        Assert.Empty(Directory.GetFiles(_updateRoot));
    }

    [Fact]
    public async Task DownloadAndVerifyInstallerAsync_rejects_invalid_setup_asset_names()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using AppUpdateService service = CreateService(new FakeReleaseClient(), CreateState(), downloadHandler: handler);
        string[] invalidNames =
        [
            "../Backseat-v0.3.0-Setup.exe",
            "sub/Backseat-v0.3.0-Setup.exe",
            "sub\\Backseat-v0.3.0-Setup.exe",
            "Backseat-v0.3.0-a..b-Setup.exe",
            "Backseat-v0.3.0-Setup.exe.sig",
            "evil.exe",
            "Backseat-v0.3.0-Setup.exe ",
        ];

        foreach (string invalidName in invalidNames)
        {
            GitHubReleaseInfo release = UpdateTestData.CreateRelease("v0.3.0", setupNameOverride: invalidName);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.DownloadAndVerifyInstallerAsync(release));
        }

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task DownloadAndVerifyInstallerAsync_rejects_disallowed_asset_urls()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using AppUpdateService service = CreateService(new FakeReleaseClient(), CreateState(), downloadHandler: handler);
        GitHubReleaseInfo release = UpdateTestData.CreateRelease("v0.3.0");
        GitHubReleaseInfo badSetupUrl = release with
        {
            SetupAsset = release.SetupAsset! with { DownloadUrl = new Uri("https://evil.com/Backseat-v0.3.0-Setup.exe") },
        };
        GitHubReleaseInfo badChecksumsUrl = release with
        {
            ChecksumsAsset = release.ChecksumsAsset! with { DownloadUrl = new Uri("http://github.com/cem-dgny/backseat/SHA256SUMS.txt") },
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.DownloadAndVerifyInstallerAsync(badSetupUrl));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.DownloadAndVerifyInstallerAsync(badChecksumsUrl));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task DownloadAndVerifyInstallerAsync_throws_verification_error_and_cleans_part_on_hash_mismatch()
    {
        SemVer target = SemVer.Parse("0.3.0");
        string setupName = UpdateTestData.SetupName(target);
        byte[] installerBytes = CreateInstallerBytes(64 * 1024);
        string wrongHash = UpdateTestData.ToSha256Hex([1, 2, 3, 4]);
        string sums = $"{wrongHash}  {setupName}\n";
        StubHttpMessageHandler handler = CreateDownloadHandler("v0.3.0", setupName, installerBytes, sums);
        using AppUpdateService service = CreateService(new FakeReleaseClient(), CreateState(), downloadHandler: handler);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.DownloadAndVerifyInstallerAsync(UpdateTestData.CreateRelease("v0.3.0")));

        Assert.Equal(AppUpdateService.InstallerVerificationFailedMessage, exception.Message);
        Assert.Equal("Downloaded installer failed SHA-256 verification.", exception.Message);
        Assert.Empty(Directory.GetFiles(_updateRoot));
        AssertNoPartFiles();
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("malformed")]
    public async Task DownloadAndVerifyInstallerAsync_rejects_unusable_checksum_file(string mode)
    {
        SemVer target = SemVer.Parse("0.3.0");
        string setupName = UpdateTestData.SetupName(target);
        byte[] installerBytes = CreateInstallerBytes(1024);
        string expectedHash = UpdateTestData.ToSha256Hex(installerBytes);
        string sums = mode == "missing"
            ? $"{expectedHash}  Other-File.exe\n"
            : $"not-a-valid-sums-line for {setupName}\n";
        StubHttpMessageHandler handler = CreateDownloadHandler("v0.3.0", setupName, installerBytes, sums);
        using AppUpdateService service = CreateService(new FakeReleaseClient(), CreateState(), downloadHandler: handler);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.DownloadAndVerifyInstallerAsync(UpdateTestData.CreateRelease("v0.3.0")));

        Assert.Contains("checksum", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.GetFiles(_updateRoot));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task DownloadAndVerifyInstallerAsync_rejects_oversized_checksum_file()
    {
        SemVer target = SemVer.Parse("0.3.0");
        string setupName = UpdateTestData.SetupName(target);
        string oversizedSums = new string('a', UpdateLimits.MaxChecksumsBytes + 1);
        StubHttpMessageHandler handler = CreateDownloadHandler(
            "v0.3.0",
            setupName,
            CreateInstallerBytes(1024),
            oversizedSums);
        using AppUpdateService service = CreateService(new FakeReleaseClient(), CreateState(), downloadHandler: handler);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.DownloadAndVerifyInstallerAsync(UpdateTestData.CreateRelease("v0.3.0")));

        Assert.Contains("maximum allowed size", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.GetFiles(_updateRoot));
    }

    [Fact]
    public async Task DownloadAndVerifyInstallerAsync_rejects_declared_oversized_installer()
    {
        SemVer target = SemVer.Parse("0.3.0");
        string setupName = UpdateTestData.SetupName(target);
        byte[] installerBytes = CreateInstallerBytes(1024);
        string expectedHash = UpdateTestData.ToSha256Hex(installerBytes);
        string sums = $"{expectedHash}  {setupName}\n";
        string checksumsUri = UpdateTestData.ReleaseAssetUrl("v0.3.0", UpdateLimits.ChecksumsFileName).AbsoluteUri;
        var handler = new StubHttpMessageHandler(request =>
        {
            if (request.RequestUri!.AbsoluteUri == checksumsUri)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(sums, Encoding.UTF8, "text/plain"),
                };
            }

            var content = new ByteArrayContent([1, 2, 3]);
            content.Headers.ContentLength = UpdateLimits.MaxInstallerBytes + 1;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });
        using AppUpdateService service = CreateService(new FakeReleaseClient(), CreateState(), downloadHandler: handler);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.DownloadAndVerifyInstallerAsync(UpdateTestData.CreateRelease("v0.3.0")));

        Assert.Contains("maximum allowed size", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.GetFiles(_updateRoot));
    }

    [Fact]
    public async Task DownloadAndVerifyInstallerAsync_cleans_stale_part_and_installer_files()
    {
        string stalePart = Path.Combine(_updateRoot, "Backseat-v0.2.0-Setup.exe.abc.part");
        string staleSetup = Path.Combine(_updateRoot, "Backseat-v0.1.0-Setup.exe");
        string staleExtraExe = Path.Combine(_updateRoot, "old-helper.exe");
        string keepFile = Path.Combine(_updateRoot, "keep.txt");
        await File.WriteAllTextAsync(stalePart, "stale");
        await File.WriteAllTextAsync(staleSetup, "stale");
        await File.WriteAllTextAsync(staleExtraExe, "stale");
        await File.WriteAllTextAsync(keepFile, "keep");

        SemVer target = SemVer.Parse("0.3.0");
        string setupName = UpdateTestData.SetupName(target);
        byte[] installerBytes = CreateInstallerBytes(1024);
        string expectedHash = UpdateTestData.ToSha256Hex(installerBytes);
        string sums = $"{expectedHash}  {setupName}\n";
        StubHttpMessageHandler handler = CreateDownloadHandler("v0.3.0", setupName, installerBytes, sums);
        using AppUpdateService service = CreateService(new FakeReleaseClient(), CreateState(), downloadHandler: handler);

        UpdateDownloadResult result = await service.DownloadAndVerifyInstallerAsync(
            UpdateTestData.CreateRelease("v0.3.0"));

        Assert.False(File.Exists(stalePart));
        Assert.False(File.Exists(staleSetup));
        Assert.False(File.Exists(staleExtraExe));
        Assert.True(File.Exists(keepFile));
        Assert.True(File.Exists(result.InstallerPath));
    }

    [Fact]
    public async Task DownloadAndVerifyInstallerAsync_rejects_junction_update_directory()
    {
        string target = _temp.CreateDirectory("updates-target");
        string linked = Path.Combine(_temp.Root, "updates-link");
        if (!UpdateTestData.TryCreateJunction(linked, target))
        {
            return;
        }

        try
        {
            var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
            using AppUpdateService service = CreateService(
                new FakeReleaseClient(),
                CreateState(),
                downloadHandler: handler,
                updateDirectory: linked);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.DownloadAndVerifyInstallerAsync(UpdateTestData.CreateRelease("v0.3.0")));
            Assert.Empty(handler.Requests);
            Assert.Empty(Directory.GetFiles(target));
        }
        finally
        {
            UpdateTestData.TryDeleteJunction(linked);
        }
    }

    [Fact]
    public async Task DownloadAndVerifyInstallerAsync_rejects_ancestor_junction()
    {
        string target = _temp.CreateDirectory("updates-parent-target");
        string linkedParent = Path.Combine(_temp.Root, "updates-parent-link");
        if (!UpdateTestData.TryCreateJunction(linkedParent, target))
        {
            return;
        }

        try
        {
            string nested = Path.Combine(linkedParent, "nested-updates");
            var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
            using AppUpdateService service = CreateService(
                new FakeReleaseClient(),
                CreateState(),
                downloadHandler: handler,
                updateDirectory: nested);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.DownloadAndVerifyInstallerAsync(UpdateTestData.CreateRelease("v0.3.0")));
            Assert.Empty(handler.Requests);
            Assert.False(Directory.Exists(Path.Combine(target, "nested-updates")));
        }
        finally
        {
            UpdateTestData.TryDeleteJunction(linkedParent);
        }
    }

    [Fact]
    public async Task DownloadAndVerifyInstallerAsync_rejects_reparse_destination_file()
    {
        SemVer target = SemVer.Parse("0.3.0");
        string setupName = UpdateTestData.SetupName(target);
        string targetFile = _temp.WriteFile("reparse-target.bin", "target");
        string destination = Path.Combine(_updateRoot, setupName);
        try
        {
            File.CreateSymbolicLink(destination, targetFile);
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException or NotSupportedException)
        {
            return;
        }

        if ((File.GetAttributes(destination) & FileAttributes.ReparsePoint) == 0)
        {
            return;
        }

        byte[] installerBytes = CreateInstallerBytes(1024);
        string expectedHash = UpdateTestData.ToSha256Hex(installerBytes);
        string sums = $"{expectedHash}  {setupName}\n";
        StubHttpMessageHandler handler = CreateDownloadHandler("v0.3.0", setupName, installerBytes, sums);
        using AppUpdateService service = CreateService(new FakeReleaseClient(), CreateState(), downloadHandler: handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.DownloadAndVerifyInstallerAsync(UpdateTestData.CreateRelease("v0.3.0")));
        AssertNoPartFiles();
        Assert.Equal("target", await File.ReadAllTextAsync(targetFile));
    }

    [Fact]
    public async Task DownloadAndVerifyInstallerAsync_cleans_part_when_cancelled_during_streaming()
    {
        SemVer target = SemVer.Parse("0.3.0");
        string setupName = UpdateTestData.SetupName(target);
        byte[] installerBytes = CreateInstallerBytes(256 * 1024);
        string expectedHash = UpdateTestData.ToSha256Hex(installerBytes);
        string sums = $"{expectedHash}  {setupName}\n";
        StubHttpMessageHandler handler = CreateDownloadHandler("v0.3.0", setupName, installerBytes, sums);
        using AppUpdateService service = CreateService(new FakeReleaseClient(), CreateState(), downloadHandler: handler);
        using var cts = new CancellationTokenSource();
        var progress = new RecordingProgress
        {
            OnReport = report =>
            {
                if (report.BytesDownloaded >= 64 * 1024)
                {
                    cts.Cancel();
                }
            },
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.DownloadAndVerifyInstallerAsync(UpdateTestData.CreateRelease("v0.3.0"), progress, cts.Token));
        Assert.Empty(Directory.GetFiles(_updateRoot));
        AssertNoPartFiles();
    }

    [Fact]
    public async Task DownloadAndVerifyInstallerAsync_follows_allowed_redirect_for_installer()
    {
        SemVer target = SemVer.Parse("0.3.0");
        string setupName = UpdateTestData.SetupName(target);
        byte[] installerBytes = CreateInstallerBytes(4096);
        string expectedHash = UpdateTestData.ToSha256Hex(installerBytes);
        string sums = $"{expectedHash}  {setupName}\n";
        string checksumsUri = UpdateTestData.ReleaseAssetUrl("v0.3.0", UpdateLimits.ChecksumsFileName).AbsoluteUri;
        string setupUri = UpdateTestData.ReleaseAssetUrl("v0.3.0", setupName).AbsoluteUri;
        const string signedUri = "https://release-assets.githubusercontent.com/signed-installer";
        var handler = new StubHttpMessageHandler(request =>
        {
            string uri = request.RequestUri!.AbsoluteUri;
            if (uri == checksumsUri)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(sums, Encoding.UTF8, "text/plain"),
                };
            }

            if (uri == setupUri)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri(signedUri, UriKind.Absolute);
                return redirect;
            }

            if (uri == signedUri)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(installerBytes),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using AppUpdateService service = CreateService(new FakeReleaseClient(), CreateState(), downloadHandler: handler);

        UpdateDownloadResult result = await service.DownloadAndVerifyInstallerAsync(
            UpdateTestData.CreateRelease("v0.3.0"));

        Assert.Equal(expectedHash, result.ActualSha256);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task DownloadAndVerifyInstallerAsync_rejects_disallowed_redirect()
    {
        SemVer target = SemVer.Parse("0.3.0");
        string setupName = UpdateTestData.SetupName(target);
        byte[] installerBytes = CreateInstallerBytes(1024);
        string expectedHash = UpdateTestData.ToSha256Hex(installerBytes);
        string sums = $"{expectedHash}  {setupName}\n";
        string checksumsUri = UpdateTestData.ReleaseAssetUrl("v0.3.0", UpdateLimits.ChecksumsFileName).AbsoluteUri;
        var handler = new StubHttpMessageHandler(request =>
        {
            if (request.RequestUri!.AbsoluteUri == checksumsUri)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(sums, Encoding.UTF8, "text/plain"),
                };
            }

            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri("https://evil.com/installer.exe", UriKind.Absolute);
            return redirect;
        });
        using AppUpdateService service = CreateService(new FakeReleaseClient(), CreateState(), downloadHandler: handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.DownloadAndVerifyInstallerAsync(UpdateTestData.CreateRelease("v0.3.0")));
        Assert.Empty(Directory.GetFiles(_updateRoot));
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task DownloadAndVerifyInstallerAsync_wraps_network_and_http_failures_cleanly()
    {
        SemVer target = SemVer.Parse("0.3.0");
        string setupName = UpdateTestData.SetupName(target);
        string checksumsUri = UpdateTestData.ReleaseAssetUrl("v0.3.0", UpdateLimits.ChecksumsFileName).AbsoluteUri;

        var errorHandler = new StubHttpMessageHandler(request =>
        {
            if (request.RequestUri!.AbsoluteUri == checksumsUri)
            {
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using AppUpdateService errorService = CreateService(
            new FakeReleaseClient(),
            CreateState(),
            downloadHandler: errorHandler);
        InvalidOperationException httpError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            errorService.DownloadAndVerifyInstallerAsync(UpdateTestData.CreateRelease("v0.3.0")));
        Assert.Contains("checksum file", httpError.Message, StringComparison.OrdinalIgnoreCase);

        var throwingHandler = new StubHttpMessageHandler((_, _) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("socket raw")));
        using AppUpdateService throwingService = CreateService(
            new FakeReleaseClient(),
            CreateState(),
            downloadHandler: throwingHandler);
        InvalidOperationException networkError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            throwingService.DownloadAndVerifyInstallerAsync(UpdateTestData.CreateRelease("v0.3.0")));
        Assert.Contains("Could not download or verify", networkError.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("socket raw", networkError.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.GetFiles(_updateRoot));
    }

    [Fact]
    public async Task DownloadAndVerifyInstallerAsync_rejects_private_dns_resolution()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using AppUpdateService service = CreateService(
            new FakeReleaseClient(),
            CreateState(),
            downloadHandler: handler,
            dnsResolver: (_, _) => Task.FromResult(new[] { IPAddress.Parse("127.0.0.1") }));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.DownloadAndVerifyInstallerAsync(UpdateTestData.CreateRelease("v0.3.0")));
        Assert.Empty(handler.Requests);
        Assert.Empty(Directory.GetFiles(_updateRoot));
    }

    [Fact]
    public async Task DownloadAndVerifyInstallerAsync_rejects_null_release()
    {
        using AppUpdateService service = CreateService(new FakeReleaseClient(), CreateState());

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            service.DownloadAndVerifyInstallerAsync(null!));
    }

    [Theory]
    [InlineData("\\\\server\\share\\updates")]
    [InlineData("\\/server/share/updates")]
    [InlineData("/\\server/share/updates")]
    [InlineData("//server/share/updates")]
    [InlineData("\\\\?\\C:\\updates")]
    [InlineData("\\\\.\\C:\\updates")]
    [InlineData("C:\\temp\\Backseat:stream\\updates")]
    [InlineData("C:\\temp\\updates:stream")]
    [InlineData("updates")]
    [InlineData(".\\updates")]
    [InlineData("C:updates")]
    [InlineData("   ")]
    public void Constructor_rejects_unsafe_update_directory_paths(string updateDirectory)
    {
        Assert.Throws<ArgumentException>(() => new AppUpdateService(
            releaseClient: new FakeReleaseClient(),
            stateStore: CreateState(),
            installModeDetector: new FakeInstallModeDetector(UpdateInstallMode.InnoSetupPerUser),
            downloadHandler: new TrackingHttpMessageHandler(),
            updateDirectory: updateDirectory,
            currentVersionOverride: SemVer.Parse("0.2.0"),
            disposeHandler: true));
    }

    [Fact]
    public void LaunchVerifiedInstaller_rejects_portable_or_dev_mode()
    {
        bool starterCalled = false;
        using AppUpdateService service = CreateService(
            new FakeReleaseClient(),
            CreateState(),
            mode: UpdateInstallMode.PortableOrDev,
            processStarter: _ =>
            {
                starterCalled = true;
                return true;
            });
        (UpdateDownloadResult download, _) = CreateVerifiedDownload("v0.3.0");

        Assert.Throws<InvalidOperationException>(() => service.LaunchVerifiedInstaller(download));
        Assert.False(starterCalled);
    }

    [Fact]
    public void LaunchVerifiedInstaller_verifies_hash_and_builds_expected_process_start_info()
    {
        ProcessStartInfo? captured = null;
        using AppUpdateService service = CreateService(
            new FakeReleaseClient(),
            CreateState(),
            mode: UpdateInstallMode.InnoSetupPerUser,
            processStarter: startInfo =>
            {
                captured = startInfo;
                return true;
            });
        (UpdateDownloadResult download, _) = CreateVerifiedDownload("v0.3.0");

        bool launched = service.LaunchVerifiedInstaller(download);

        Assert.True(launched);
        Assert.NotNull(captured);
        Assert.Equal(download.InstallerPath, captured!.FileName);
        Assert.False(captured.UseShellExecute);
        Assert.Equal(_updateRoot, captured.WorkingDirectory);
        Assert.Equal(
            new[] { "/SILENT", "/CLOSEAPPLICATIONS", "/SUPPRESSMSGBOXES", "/NORESTART", "/RELAUNCH=1" },
            captured.ArgumentList.ToArray());
    }

    [Fact]
    public void LaunchVerifiedInstaller_rejects_tampered_installer_file()
    {
        bool starterCalled = false;
        using AppUpdateService service = CreateService(
            new FakeReleaseClient(),
            CreateState(),
            processStarter: _ =>
            {
                starterCalled = true;
                return true;
            });
        (UpdateDownloadResult download, _) = CreateVerifiedDownload("v0.3.0");
        byte[] otherBytes = Encoding.UTF8.GetBytes("different bytes");
        string otherHash = UpdateTestData.ToSha256Hex(otherBytes);
        UpdateDownloadResult tampered = download with { ExpectedSha256 = otherHash };

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => service.LaunchVerifiedInstaller(tampered));

        Assert.Equal(AppUpdateService.InstallerVerificationFailedMessage, exception.Message);
        Assert.False(starterCalled);
    }

    [Fact]
    public void LaunchVerifiedInstaller_verifies_file_on_disk_after_hash_recorded()
    {
        ProcessStartInfo? captured = null;
        using AppUpdateService service = CreateService(
            new FakeReleaseClient(),
            CreateState(),
            processStarter: startInfo =>
            {
                captured = startInfo;
                return true;
            });
        (UpdateDownloadResult download, byte[] bytes) = CreateVerifiedDownload("v0.3.0");
        byte[] tamperedBytes = bytes.ToArray();
        tamperedBytes[0] ^= 0xFF;
        File.WriteAllBytes(download.InstallerPath, tamperedBytes);

        Assert.Throws<InvalidOperationException>(() => service.LaunchVerifiedInstaller(download));
        Assert.Null(captured);
    }

    [Fact]
    public void LaunchVerifiedInstaller_rejects_paths_outside_update_directory_and_bad_names()
    {
        using AppUpdateService service = CreateService(new FakeReleaseClient(), CreateState());
        (UpdateDownloadResult valid, _) = CreateVerifiedDownload("v0.3.0");

        string outsideDir = _temp.CreateDirectory("outside");
        string outsidePath = Path.Combine(outsideDir, valid.AssetName);
        File.Copy(valid.InstallerPath, outsidePath);
        Assert.Throws<InvalidOperationException>(() =>
            service.LaunchVerifiedInstaller(valid with { InstallerPath = outsidePath }));

        string nestedDir = _temp.CreateDirectory("updates", "nested");
        string nestedPath = Path.Combine(nestedDir, valid.AssetName);
        File.Copy(valid.InstallerPath, nestedPath);
        Assert.Throws<InvalidOperationException>(() =>
            service.LaunchVerifiedInstaller(valid with { InstallerPath = nestedPath }));

        UpdateDownloadResult nameMismatch = valid with
        {
            AssetName = UpdateTestData.SetupName(SemVer.Parse("v0.4.0")),
        };
        Assert.Throws<InvalidOperationException>(() => service.LaunchVerifiedInstaller(nameMismatch));

        string invalidNamePath = Path.Combine(_updateRoot, "evil.exe");
        File.WriteAllBytes(invalidNamePath, [1, 2, 3]);
        UpdateDownloadResult invalidName = valid with
        {
            InstallerPath = invalidNamePath,
            AssetName = "evil.exe",
        };
        Assert.Throws<InvalidOperationException>(() => service.LaunchVerifiedInstaller(invalidName));

        UpdateDownloadResult missingFile = valid with
        {
            InstallerPath = Path.Combine(_updateRoot, UpdateTestData.SetupName(SemVer.Parse("v0.4.0"))),
            AssetName = UpdateTestData.SetupName(SemVer.Parse("v0.4.0")),
        };
        Assert.Throws<InvalidOperationException>(() => service.LaunchVerifiedInstaller(missingFile));
    }

    [Fact]
    public void LaunchVerifiedInstaller_rejects_invalid_expected_hash()
    {
        using AppUpdateService service = CreateService(new FakeReleaseClient(), CreateState());
        (UpdateDownloadResult valid, _) = CreateVerifiedDownload("v0.3.0");

        Assert.Throws<InvalidOperationException>(() =>
            service.LaunchVerifiedInstaller(valid with { ExpectedSha256 = "not-a-hash" }));
        Assert.Throws<InvalidOperationException>(() =>
            service.LaunchVerifiedInstaller(valid with { ExpectedSha256 = new string('a', 63) }));
    }

    [Theory]
    [InlineData("\\\\server\\share\\Backseat-v0.3.0-Setup.exe")]
    [InlineData("\\/server/share/Backseat-v0.3.0-Setup.exe")]
    [InlineData("/\\server/share/Backseat-v0.3.0-Setup.exe")]
    [InlineData("\\\\?\\C:\\updates\\Backseat-v0.3.0-Setup.exe")]
    [InlineData("\\\\.\\C:\\updates\\Backseat-v0.3.0-Setup.exe")]
    [InlineData("C:\\temp\\Backseat-v0.3.0-Setup.exe:ads")]
    [InlineData("Backseat-v0.3.0-Setup.exe")]
    public void LaunchVerifiedInstaller_rejects_unsafe_installer_paths(string installerPath)
    {
        using AppUpdateService service = CreateService(new FakeReleaseClient(), CreateState());
        var download = new UpdateDownloadResult(
            installerPath,
            new string('a', 64),
            new string('a', 64),
            SemVer.Parse("0.3.0"),
            UpdateTestData.SetupName(SemVer.Parse("v0.3.0")));

        Assert.Throws<InvalidOperationException>(() => service.LaunchVerifiedInstaller(download));
    }

    [Fact]
    public void LaunchVerifiedInstaller_rejects_junction_update_directory()
    {
        string target = _temp.CreateDirectory("launch-target");
        string linked = Path.Combine(_temp.Root, "launch-link");
        string setupName = UpdateTestData.SetupName(SemVer.Parse("v0.3.0"));
        byte[] bytes = Encoding.UTF8.GetBytes("installer payload");
        File.WriteAllBytes(Path.Combine(target, setupName), bytes);
        if (!UpdateTestData.TryCreateJunction(linked, target))
        {
            return;
        }

        try
        {
            using AppUpdateService service = CreateService(
                new FakeReleaseClient(),
                CreateState(),
                updateDirectory: linked,
                processStarter: _ => true);
            var download = new UpdateDownloadResult(
                Path.Combine(linked, setupName),
                UpdateTestData.ToSha256Hex(bytes),
                UpdateTestData.ToSha256Hex(bytes),
                SemVer.Parse("v0.3.0"),
                setupName);

            Assert.Throws<InvalidOperationException>(() => service.LaunchVerifiedInstaller(download));
        }
        finally
        {
            UpdateTestData.TryDeleteJunction(linked);
        }
    }

    [Fact]
    public void LaunchVerifiedInstaller_returns_false_when_process_starter_fails_or_throws()
    {
        (UpdateDownloadResult download, _) = CreateVerifiedDownload("v0.3.0");
        using AppUpdateService returnsFalse = CreateService(
            new FakeReleaseClient(),
            CreateState(),
            processStarter: _ => false);
        Assert.False(returnsFalse.LaunchVerifiedInstaller(download));

        using AppUpdateService throws = CreateService(
            new FakeReleaseClient(),
            CreateState(),
            processStarter: _ => throw new InvalidOperationException("cannot start"));
        Assert.False(throws.LaunchVerifiedInstaller(download));
    }

    [Fact]
    public void LaunchVerifiedInstaller_rejects_null_download()
    {
        using AppUpdateService service = CreateService(new FakeReleaseClient(), CreateState());

        Assert.Throws<ArgumentNullException>(() => service.LaunchVerifiedInstaller(null!));
    }

    [Fact]
    public void GetSafeReleasePageUri_returns_safe_pages_or_canonical_fallback()
    {
        using AppUpdateService service = CreateService(new FakeReleaseClient(), CreateState());
        Uri allowed = new($"https://github.com/cem-dgny/backseat/releases/tag/v0.3.0", UriKind.Absolute);
        GitHubReleaseInfo allowedRelease = UpdateTestData.CreateRelease("v0.3.0");

        Assert.Equal(allowed, service.GetSafeReleasePageUri(allowedRelease));

        GitHubReleaseInfo evilRelease = UpdateTestData.CreateRelease(
            "v0.3.0",
            htmlUrlOverride: new Uri("https://evil.com/cem-dgny/backseat/releases/tag/v0.3.0"));
        Uri safeFallback = service.GetSafeReleasePageUri(evilRelease);
        Assert.Equal("https://github.com/cem-dgny/backseat/releases/tag/v0.3.0", safeFallback.AbsoluteUri);
        Assert.True(UpdateNetworkGuard.IsAllowedReleasePageUri(safeFallback));

        Uri nullFallback = service.GetSafeReleasePageUri(null);
        Assert.Equal(UpdateLimits.ReleasesHtmlUrl, nullFallback.AbsoluteUri);
    }

    [Fact]
    public async Task Dispose_is_idempotent_and_respects_disposeHandler_flag()
    {
        var tracking = new TrackingHttpMessageHandler();
        AppUpdateService service = CreateService(
            new FakeReleaseClient(),
            CreateState(),
            downloadHandler: tracking,
            disposeHandler: false);
        service.Dispose();
        service.Dispose();
        Assert.False(tracking.Disposed);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => service.CheckForUpdatesAsync());
        Assert.Throws<ObjectDisposedException>(() => service.GetSafeReleasePageUri(null));

        var trackingDisposed = new TrackingHttpMessageHandler();
        AppUpdateService service2 = CreateService(
            new FakeReleaseClient(),
            CreateState(),
            downloadHandler: trackingDisposed,
            disposeHandler: true);
        service2.Dispose();
        service2.Dispose();
        Assert.True(trackingDisposed.Disposed);
    }

    [Fact]
    public async Task Concurrent_dispose_while_checks_and_saves_are_in_flight_never_throws_object_disposed()
    {
        var saveEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var saveRelease = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeStateStore store = CreateState();
        store.SaveHandler = async (_, ct) =>
        {
            saveEntered.TrySetResult(true);
            await saveRelease.Task.WaitAsync(ct).ConfigureAwait(false);
        };
        FakeReleaseClient releaseClient = new FakeReleaseClient();
        for (int i = 0; i < 4; i++)
        {
            releaseClient.EnqueueResult(
                new GitHubReleaseFetchResult(
                    [UpdateTestData.CreateRelease("v0.3.0")],
                    "\"etag\"",
                    NotModified: false,
                    RawJson: "[]"));
        }

        AppUpdateService service = CreateService(releaseClient, store);
        try
        {
            Task<UpdateCheckResult> firstCheck = service.CheckForUpdatesAsync();
            await saveEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));

            Task<UpdateCheckResult>[] additionalChecks = Enumerable.Range(0, 3)
                .Select(_ => service.CheckForUpdatesAsync())
                .ToArray();
            Task saveOne = service.SavePreferencesAsync(checkOnStartup: false, includePrereleases: true);
            Task saveTwo = service.SavePreferencesAsync(checkOnStartup: true, includePrereleases: false);

            service.Dispose();
            Task disposals = Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => service.Dispose())));
            saveRelease.TrySetResult(true);

            var pending = new List<Task> { firstCheck, saveOne, saveTwo, disposals };
            pending.AddRange(additionalChecks);
            await Task.WhenAll(pending);

            UpdateCheckResult result = await firstCheck;
            Assert.True(result.IsUpdateAvailable);
            Assert.Equal("v0.3.0", result.LatestRelease!.TagName);
        }
        finally
        {
            saveRelease.TrySetResult(true);
            service.Dispose();
        }
    }

    private FakeStateStore CreateState(UpdatePreferences? preferences = null) =>
        new() { Preferences = preferences ?? new UpdatePreferences() };

    private AppUpdateService CreateService(
        IGitHubReleaseClient releaseClient,
        IUpdateStateStore stateStore,
        UpdateInstallMode mode = UpdateInstallMode.InnoSetupPerUser,
        HttpMessageHandler? downloadHandler = null,
        Func<ProcessStartInfo, bool>? processStarter = null,
        Func<string, CancellationToken, Task<IPAddress[]>>? dnsResolver = null,
        SemVer? currentVersion = null,
        string? updateDirectory = null,
        bool disposeHandler = false) =>
        new(
            releaseClient: releaseClient,
            stateStore: stateStore,
            installModeDetector: new FakeInstallModeDetector(mode),
            clock: _clock,
            downloadHandler: downloadHandler,
            updateDirectory: updateDirectory ?? _updateRoot,
            processStarter: processStarter,
            dnsResolver: dnsResolver,
            currentVersionOverride: currentVersion ?? SemVer.Parse("0.2.0"),
            disposeHandler: disposeHandler);

    private (UpdateDownloadResult Download, byte[] Bytes) CreateVerifiedDownload(string tag, byte[]? bytes = null)
    {
        SemVer version = SemVer.Parse(tag);
        byte[] data = bytes ?? Encoding.UTF8.GetBytes("verified installer payload");
        string setupName = UpdateTestData.SetupName(version);
        string path = Path.Combine(_updateRoot, setupName);
        File.WriteAllBytes(path, data);
        string hash = UpdateTestData.ToSha256Hex(data);
        return (new UpdateDownloadResult(path, hash, hash, version, setupName), data);
    }

    private StubHttpMessageHandler CreateDownloadHandler(
        string tag,
        string setupName,
        byte[] installerBytes,
        string checksumsContent,
        string checksumsName = UpdateLimits.ChecksumsFileName)
    {
        string checksumsUri = UpdateTestData.ReleaseAssetUrl(tag, checksumsName).AbsoluteUri;
        string setupUri = UpdateTestData.ReleaseAssetUrl(tag, setupName).AbsoluteUri;
        return new StubHttpMessageHandler(request =>
        {
            string uri = request.RequestUri!.AbsoluteUri;
            if (string.Equals(uri, checksumsUri, StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(checksumsContent, Encoding.UTF8, "text/plain"),
                };
            }

            if (string.Equals(uri, setupUri, StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(installerBytes),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
    }

    private void AssertNoPartFiles()
    {
        Assert.DoesNotContain(
            Directory.GetFiles(_updateRoot),
            path => path.EndsWith(".part", StringComparison.OrdinalIgnoreCase));
    }

    private static byte[] CreateInstallerBytes(int length)
    {
        byte[] bytes = new byte[length];
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] = (byte)((i * 31) % 251);
        }

        return bytes;
    }
}
