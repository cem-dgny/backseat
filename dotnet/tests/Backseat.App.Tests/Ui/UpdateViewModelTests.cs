using System.Net.Http;
using Backseat.App.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Updates;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class UpdateViewModelTests
{
    private static readonly DateTimeOffset BaseNow = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Null_update_service_puts_view_model_in_safe_inert_state()
    {
        using var vm = new UpdateViewModel(null, new ImmediateUiDispatcher());

        Assert.False(vm.IsAvailable);
        Assert.Equal("Unavailable", vm.CurrentVersionText);
        Assert.Equal("Unavailable", vm.InstallModeLabel);
        Assert.False(vm.IsInstallerMode);
        Assert.False(vm.CanCheckForUpdates);
        Assert.False(vm.CanDownloadAndInstall);
        Assert.False(vm.IsUpdateAvailable);
        Assert.False(vm.IsUpToDate);
        Assert.False(vm.CheckForUpdatesCommand.CanExecute(null));
        Assert.False(vm.DownloadAndInstallCommand.CanExecute(null));
        Assert.False(vm.OpenReleasePageCommand.CanExecute(null));
    }

    [Theory]
    [InlineData("0.1.0-alpha.1", true)]
    [InlineData("0.2.0", false)]
    public void Initial_state_resolves_version_mode_and_default_prerelease_preference(
        string versionText,
        bool expectedIncludePrereleases)
    {
        var service = new FakeAppUpdateService
        {
            CurrentVersion = SemVer.Parse(versionText),
            InstallMode = UpdateInstallMode.InnoSetupPerUser,
            Preferences = new UpdatePreferences
            {
                CheckOnStartup = true,
                IncludePrereleases = null,
                LastCheckedUtc = null,
            },
        };
        var clock = new TestClock(BaseNow);

        using var vm = new UpdateViewModel(service, new ImmediateUiDispatcher(), clock: clock);

        Assert.True(vm.IsAvailable);
        Assert.Equal($"v{versionText}", vm.CurrentVersionText);
        Assert.Equal("Installer", vm.InstallModeLabel);
        Assert.True(vm.IsInstallerMode);
        Assert.Equal("Never checked", vm.LastCheckedText);
        Assert.True(vm.CheckOnStartup);
        Assert.Equal(expectedIncludePrereleases, vm.IncludePrereleases);
    }

    [Fact]
    public async Task Manual_check_handles_up_to_date_available_installer_portable_and_error()
    {
        var service = new FakeAppUpdateService
        {
            CurrentVersion = SemVer.Parse("0.1.0-alpha.1"),
            InstallMode = UpdateInstallMode.InnoSetupPerUser,
        };
        var clock = new TestClock(BaseNow);
        using var vm = new UpdateViewModel(service, new ImmediateUiDispatcher(), clock: clock);

        // Up to date
        service.CheckHandler = (_, _, _) => Task.FromResult(new UpdateCheckResult(
            IsUpdateAvailable: false,
            CurrentVersion: service.CurrentVersion,
            InstallMode: service.InstallMode,
            LatestRelease: CreateRelease("0.1.0-alpha.1", withInstaller: true),
            FromCache: false,
            CheckedAtUtc: BaseNow));

        await vm.CheckForUpdatesCommand.ExecuteAsync();
        Assert.True(vm.IsUpToDate);
        Assert.False(vm.IsUpdateAvailable);
        Assert.False(vm.CanDownloadAndInstall);
        Assert.False(vm.HasError);
        Assert.True(vm.ShowUpToDateCard);
        Assert.Equal("Checked just now", vm.LastCheckedText);

        // Update available in Installer mode
        string longNotes = string.Join('\n', Enumerable.Repeat("Line of release notes with details.", 60));
        service.CheckHandler = (_, _, _) => Task.FromResult(new UpdateCheckResult(
            IsUpdateAvailable: true,
            CurrentVersion: service.CurrentVersion,
            InstallMode: service.InstallMode,
            LatestRelease: CreateRelease("0.1.0-alpha.2", withInstaller: true, body: longNotes),
            FromCache: false,
            CheckedAtUtc: BaseNow));

        await vm.CheckForUpdatesCommand.ExecuteAsync();
        Assert.True(vm.IsUpdateAvailable);
        Assert.False(vm.IsUpToDate);
        Assert.True(vm.CanDownloadAndInstall);
        Assert.False(vm.ShowPortableUpdateHint);
        Assert.Equal("v0.1.0-alpha.2", vm.AvailableVersionText);
        Assert.True(vm.HasReleaseNotes);
        Assert.True(vm.ReleaseNotesPreview.Length <= 1200);
        Assert.EndsWith("...", vm.ReleaseNotesPreview, StringComparison.Ordinal);
        Assert.True(service.LastForceRefresh);

        // Error state
        service.CheckHandler = (_, _, _) => Task.FromResult(new UpdateCheckResult(
            IsUpdateAvailable: false,
            CurrentVersion: service.CurrentVersion,
            InstallMode: service.InstallMode,
            LatestRelease: null,
            FromCache: false,
            CheckedAtUtc: BaseNow,
            ErrorMessage: "Could not reach GitHub."));

        await vm.CheckForUpdatesCommand.ExecuteAsync();
        Assert.True(vm.HasError);
        Assert.Equal("Could not reach GitHub.", vm.ErrorMessage);
        Assert.False(vm.ShowUpToDateCard);

        // Portable mode update available
        var portableService = new FakeAppUpdateService
        {
            CurrentVersion = SemVer.Parse("0.1.0-alpha.1"),
            InstallMode = UpdateInstallMode.PortableOrDev,
            CheckHandler = (_, _, _) => Task.FromResult(new UpdateCheckResult(
                IsUpdateAvailable: true,
                CurrentVersion: SemVer.Parse("0.1.0-alpha.1"),
                InstallMode: UpdateInstallMode.PortableOrDev,
                LatestRelease: CreateRelease("0.1.0-alpha.2", withInstaller: true),
                FromCache: false,
                CheckedAtUtc: BaseNow)),
        };
        using var portableVm = new UpdateViewModel(portableService, new ImmediateUiDispatcher(), clock: clock);
        await portableVm.CheckForUpdatesCommand.ExecuteAsync();
        Assert.Equal("Portable / Dev", portableVm.InstallModeLabel);
        Assert.True(portableVm.IsUpdateAvailable);
        Assert.False(portableVm.CanDownloadAndInstall);
        Assert.True(portableVm.ShowPortableUpdateHint);
    }

    [Fact]
    public async Task Download_and_install_reports_progress_verifies_and_requests_shutdown_only_on_launch_success()
    {
        var shutdownCalls = 0;
        var service = new FakeAppUpdateService
        {
            CurrentVersion = SemVer.Parse("0.1.0-alpha.1"),
            InstallMode = UpdateInstallMode.InnoSetupPerUser,
            CheckHandler = (_, _, _) => Task.FromResult(new UpdateCheckResult(
                IsUpdateAvailable: true,
                CurrentVersion: SemVer.Parse("0.1.0-alpha.1"),
                InstallMode: UpdateInstallMode.InnoSetupPerUser,
                LatestRelease: CreateRelease("0.1.0-alpha.2", withInstaller: true),
                FromCache: false,
                CheckedAtUtc: BaseNow)),
            DownloadHandler = (_, progress, _) =>
            {
                long total = 391L * 1024 * 1024;
                long current = 266L * 1024 * 1024;
                progress?.Report(new UpdateDownloadProgress(current, total, (double)current / total));
                return Task.FromResult(new UpdateDownloadResult(
                    @"C:\Updates\Backseat-Setup-0.1.0-alpha.2.exe",
                    new string('a', 64),
                    new string('a', 64),
                    SemVer.Parse("0.1.0-alpha.2"),
                    "Backseat-Setup-0.1.0-alpha.2.exe"));
            },
            LaunchResult = true,
        };

        var seenProgressText = new List<string>();
        using var vm = new UpdateViewModel(
            service,
            new ImmediateUiDispatcher(),
            requestAppShutdown: () => shutdownCalls++);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(UpdateViewModel.DownloadProgressText))
            {
                seenProgressText.Add(vm.DownloadProgressText);
            }
        };

        await vm.CheckForUpdatesCommand.ExecuteAsync();
        await vm.DownloadAndInstallCommand.ExecuteAsync();

        Assert.Equal(1, service.LaunchCalls);
        Assert.Equal(1, shutdownCalls);
        Assert.Contains(seenProgressText, text => text == "266 / 391 MB (68%)");
        Assert.Contains(seenProgressText, text => text == "Verifying SHA-256 checksum...");
        Assert.Contains(seenProgressText, text => text == "Starting installer...");
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task Launch_failure_and_download_error_never_shut_down_app_and_reset_busy_state()
    {
        var shutdownCalls = 0;
        var service = new FakeAppUpdateService
        {
            CurrentVersion = SemVer.Parse("0.1.0-alpha.1"),
            InstallMode = UpdateInstallMode.InnoSetupPerUser,
            CheckHandler = (_, _, _) => Task.FromResult(new UpdateCheckResult(
                IsUpdateAvailable: true,
                CurrentVersion: SemVer.Parse("0.1.0-alpha.1"),
                InstallMode: UpdateInstallMode.InnoSetupPerUser,
                LatestRelease: CreateRelease("0.1.0-alpha.2", withInstaller: true),
                FromCache: false,
                CheckedAtUtc: BaseNow)),
            LaunchResult = false,
        };

        using var vm = new UpdateViewModel(
            service,
            new ImmediateUiDispatcher(),
            requestAppShutdown: () => shutdownCalls++);

        await vm.CheckForUpdatesCommand.ExecuteAsync();
        await vm.DownloadAndInstallCommand.ExecuteAsync();

        Assert.Equal(0, shutdownCalls);
        Assert.False(vm.IsBusy);
        Assert.False(vm.IsInstalling);
        Assert.True(vm.HasError);
        Assert.True(vm.IsUpdateAvailable);

        service.DownloadHandler = (_, _, _) =>
            throw new InvalidOperationException(AppUpdateService.InstallerVerificationFailedMessage);
        await vm.DownloadAndInstallCommand.ExecuteAsync();

        Assert.Equal(0, shutdownCalls);
        Assert.False(vm.IsBusy);
        Assert.True(vm.HasError);
        Assert.Equal(AppUpdateService.InstallerVerificationFailedMessage, vm.ErrorMessage);
    }

    [Fact]
    public async Task Cancel_download_returns_cleanly_to_update_available_without_error()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new FakeAppUpdateService
        {
            CurrentVersion = SemVer.Parse("0.1.0-alpha.1"),
            InstallMode = UpdateInstallMode.InnoSetupPerUser,
            CheckHandler = (_, _, _) => Task.FromResult(new UpdateCheckResult(
                IsUpdateAvailable: true,
                CurrentVersion: SemVer.Parse("0.1.0-alpha.1"),
                InstallMode: UpdateInstallMode.InnoSetupPerUser,
                LatestRelease: CreateRelease("0.1.0-alpha.2", withInstaller: true),
                FromCache: false,
                CheckedAtUtc: BaseNow)),
            DownloadHandler = async (_, _, ct) =>
            {
                started.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                throw new InvalidOperationException("unreachable");
            },
        };

        using var vm = new UpdateViewModel(service, new ImmediateUiDispatcher());
        await vm.CheckForUpdatesCommand.ExecuteAsync();

        Task downloadTask = vm.DownloadAndInstallAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(vm.IsDownloading);
        Assert.True(vm.CanCancelDownload);

        vm.CancelDownloadCommand.Execute(null);
        await downloadTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(vm.IsBusy);
        Assert.False(vm.IsDownloading);
        Assert.True(vm.IsUpdateAvailable);
        Assert.False(vm.HasError);
        Assert.Equal(0.0, vm.DownloadProgressFraction);
    }

    [Fact]
    public async Task Toggling_preferences_persists_values_via_service()
    {
        var service = new FakeAppUpdateService
        {
            CurrentVersion = SemVer.Parse("0.1.0-alpha.1"),
            Preferences = new UpdatePreferences
            {
                CheckOnStartup = true,
                IncludePrereleases = true,
            },
        };

        using var vm = new UpdateViewModel(service, new ImmediateUiDispatcher());

        vm.CheckOnStartup = false;
        await vm.LastPreferenceSaveTask;
        Assert.Single(service.SavedPreferences);
        Assert.Equal((false, true), service.SavedPreferences[0]);

        vm.IncludePrereleases = false;
        await vm.LastPreferenceSaveTask;
        Assert.Equal(2, service.SavedPreferences.Count);
        Assert.Equal((false, false), service.SavedPreferences[1]);
    }

    [Fact]
    public async Task Startup_check_skips_when_not_due_swallows_errors_and_surfaces_available_update_quietly()
    {
        var service = new FakeAppUpdateService
        {
            CurrentVersion = SemVer.Parse("0.1.0-alpha.1"),
            ShouldRunStartup = false,
        };
        using var vm = new UpdateViewModel(service, new ImmediateUiDispatcher(), clock: new TestClock(BaseNow));

        await vm.RunStartupCheckIfDueAsync();
        Assert.Equal(0, service.CheckCalls);

        // Due, but fails offline: stays quiet with no error banner
        service.ShouldRunStartup = true;
        service.CheckHandler = (_, _, _) => Task.FromResult(new UpdateCheckResult(
            IsUpdateAvailable: false,
            CurrentVersion: service.CurrentVersion,
            InstallMode: service.InstallMode,
            LatestRelease: null,
            FromCache: false,
            CheckedAtUtc: BaseNow,
            ErrorMessage: "Offline"));

        await vm.RunStartupCheckIfDueAsync();
        Assert.Equal(1, service.CheckCalls);
        Assert.False(vm.HasError);
        Assert.False(vm.IsUpdateAvailable);

        // Due and throws network exception: still quiet
        service.CheckHandler = (_, _, _) => throw new HttpRequestException("Network unreachable");
        await vm.RunStartupCheckIfDueAsync();
        Assert.Equal(2, service.CheckCalls);
        Assert.False(vm.HasError);

        // Due and finds update: sets IsUpdateAvailable quietly
        service.CheckHandler = (_, _, _) => Task.FromResult(new UpdateCheckResult(
            IsUpdateAvailable: true,
            CurrentVersion: service.CurrentVersion,
            InstallMode: service.InstallMode,
            LatestRelease: CreateRelease("0.1.0-alpha.2", withInstaller: true),
            FromCache: false,
            CheckedAtUtc: BaseNow));

        await vm.RunStartupCheckIfDueAsync();
        Assert.Equal(3, service.CheckCalls);
        Assert.False(service.LastForceRefresh);
        Assert.Null(service.LastIncludePrereleasesOverride);
        Assert.True(vm.IsUpdateAvailable);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task Open_release_page_invokes_seam_with_safe_https_uri()
    {
        Uri? opened = null;
        var service = new FakeAppUpdateService
        {
            CurrentVersion = SemVer.Parse("0.1.0-alpha.1"),
            SafeReleaseUri = new Uri("https://github.com/cem-dgny/backseat/releases/tag/v0.1.0-alpha.2"),
            CheckHandler = (_, _, _) => Task.FromResult(new UpdateCheckResult(
                IsUpdateAvailable: true,
                CurrentVersion: SemVer.Parse("0.1.0-alpha.1"),
                InstallMode: UpdateInstallMode.InnoSetupPerUser,
                LatestRelease: CreateRelease("0.1.0-alpha.2", withInstaller: true),
                FromCache: false,
                CheckedAtUtc: BaseNow)),
        };

        using var vm = new UpdateViewModel(
            service,
            new ImmediateUiDispatcher(),
            openExternalUri: uri => opened = uri);

        await vm.CheckForUpdatesCommand.ExecuteAsync();
        vm.OpenReleasePageCommand.Execute(null);

        Assert.Equal(new Uri("https://github.com/cem-dgny/backseat/releases/tag/v0.1.0-alpha.2"), opened);
    }

    [Fact]
    public async Task Reentrancy_guard_and_dispose_cancel_active_operation_cleanly()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new FakeAppUpdateService
        {
            CurrentVersion = SemVer.Parse("0.1.0-alpha.1"),
            CheckHandler = async (_, _, ct) =>
            {
                started.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                }
                catch (OperationCanceledException)
                {
                    canceled.TrySetResult();
                    throw;
                }

                throw new InvalidOperationException("unreachable");
            },
        };

        var vm = new UpdateViewModel(service, new ImmediateUiDispatcher());
        Task first = vm.CheckForUpdatesAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Second concurrent call is ignored
        await vm.CheckForUpdatesAsync();
        Assert.Equal(1, service.CheckCalls);

        // Dispose cancels the active check cleanly
        vm.Dispose();
        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await first.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Racing_cancel_and_dispose_against_active_download_never_throws_object_disposed()
    {
        for (int iteration = 0; iteration < 25; iteration++)
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var service = new FakeAppUpdateService
            {
                CurrentVersion = SemVer.Parse("0.1.0-alpha.1"),
                InstallMode = UpdateInstallMode.InnoSetupPerUser,
                CheckHandler = (_, _, _) => Task.FromResult(new UpdateCheckResult(
                    IsUpdateAvailable: true,
                    CurrentVersion: SemVer.Parse("0.1.0-alpha.1"),
                    InstallMode: UpdateInstallMode.InnoSetupPerUser,
                    LatestRelease: CreateRelease("0.1.0-alpha.2", withInstaller: true),
                    FromCache: false,
                    CheckedAtUtc: BaseNow)),
                DownloadHandler = async (_, _, ct) =>
                {
                    started.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                    throw new InvalidOperationException("unreachable");
                },
            };

            var vm = new UpdateViewModel(service, new ImmediateUiDispatcher());
            await vm.CheckForUpdatesCommand.ExecuteAsync();
            Task downloadTask = vm.DownloadAndInstallAsync();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Task cancelTask = Task.Run(() => vm.CancelDownloadCommand.Execute(null));
            Task disposeTask = Task.Run(() => vm.Dispose());
            await Task.WhenAll(cancelTask, disposeTask, downloadTask).WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task Request_app_shutdown_runs_on_ui_dispatcher_thread_only_when_launch_succeeds()
    {
        using var dispatcher = new DedicatedThreadUiDispatcher();
        int? downloadThreadId = null;
        int? shutdownThreadId = null;
        bool shutdownSawUiAccess = false;
        int shutdownCalls = 0;
        var shutdownInvoked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new FakeAppUpdateService
        {
            CurrentVersion = SemVer.Parse("0.1.0-alpha.1"),
            InstallMode = UpdateInstallMode.InnoSetupPerUser,
            CheckHandler = (_, _, _) => Task.FromResult(new UpdateCheckResult(
                IsUpdateAvailable: true,
                CurrentVersion: SemVer.Parse("0.1.0-alpha.1"),
                InstallMode: UpdateInstallMode.InnoSetupPerUser,
                LatestRelease: CreateRelease("0.1.0-alpha.2", withInstaller: true),
                FromCache: false,
                CheckedAtUtc: BaseNow)),
            DownloadHandler = async (_, progress, _) =>
            {
                await Task.Run(() =>
                {
                    downloadThreadId = Environment.CurrentManagedThreadId;
                    long total = 100L * 1024 * 1024;
                    progress?.Report(new UpdateDownloadProgress(total, total, 1.0));
                });
                return new UpdateDownloadResult(
                    @"C:\Updates\Backseat-Setup-0.1.0-alpha.2.exe",
                    new string('a', 64),
                    new string('a', 64),
                    SemVer.Parse("0.1.0-alpha.2"),
                    "Backseat-Setup-0.1.0-alpha.2.exe");
            },
            LaunchResult = false,
        };

        using var vm = new UpdateViewModel(
            service,
            dispatcher,
            requestAppShutdown: () =>
            {
                shutdownCalls++;
                shutdownThreadId = Environment.CurrentManagedThreadId;
                shutdownSawUiAccess = dispatcher.CheckAccess();
                shutdownInvoked.TrySetResult();
            });

        await vm.CheckForUpdatesCommand.ExecuteAsync();
        await dispatcher.FlushAsync();

        await vm.DownloadAndInstallCommand.ExecuteAsync();
        await dispatcher.FlushAsync();
        Assert.Equal(0, shutdownCalls);

        service.LaunchResult = true;
        await vm.DownloadAndInstallCommand.ExecuteAsync();
        await shutdownInvoked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await dispatcher.FlushAsync();

        Assert.Equal(1, shutdownCalls);
        Assert.True(shutdownSawUiAccess);
        Assert.Equal(dispatcher.ThreadId, shutdownThreadId);
        Assert.NotEqual(downloadThreadId, shutdownThreadId);
    }

    [Fact]
    public async Task Request_app_shutdown_exception_is_caught_and_surfaces_error_message()
    {
        var service = new FakeAppUpdateService
        {
            CurrentVersion = SemVer.Parse("0.1.0-alpha.1"),
            InstallMode = UpdateInstallMode.InnoSetupPerUser,
            CheckHandler = (_, _, _) => Task.FromResult(new UpdateCheckResult(
                IsUpdateAvailable: true,
                CurrentVersion: SemVer.Parse("0.1.0-alpha.1"),
                InstallMode: UpdateInstallMode.InnoSetupPerUser,
                LatestRelease: CreateRelease("0.1.0-alpha.2", withInstaller: true),
                FromCache: false,
                CheckedAtUtc: BaseNow)),
            LaunchResult = true,
        };

        using var vm = new UpdateViewModel(
            service,
            new ImmediateUiDispatcher(),
            requestAppShutdown: () => throw new InvalidOperationException("shutdown boom"));

        await vm.CheckForUpdatesCommand.ExecuteAsync();
        await vm.DownloadAndInstallCommand.ExecuteAsync();

        Assert.True(vm.HasError);
        Assert.Contains("could not close automatically", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Failed_manual_check_preserves_never_checked_timestamp()
    {
        var service = new FakeAppUpdateService
        {
            CurrentVersion = SemVer.Parse("0.1.0-alpha.1"),
            InstallMode = UpdateInstallMode.InnoSetupPerUser,
            Preferences = new UpdatePreferences { LastCheckedUtc = null },
            CheckHandler = (_, _, _) => Task.FromResult(new UpdateCheckResult(
                IsUpdateAvailable: false,
                CurrentVersion: SemVer.Parse("0.1.0-alpha.1"),
                InstallMode: UpdateInstallMode.InnoSetupPerUser,
                LatestRelease: null,
                FromCache: false,
                CheckedAtUtc: BaseNow,
                ErrorMessage: "Offline")),
        };

        using var vm = new UpdateViewModel(service, new ImmediateUiDispatcher(), clock: new TestClock(BaseNow));
        Assert.Equal("Never checked", vm.LastCheckedText);

        await vm.CheckForUpdatesCommand.ExecuteAsync();

        Assert.True(vm.HasError);
        Assert.Equal("Never checked", vm.LastCheckedText);
    }

    [Fact]
    public async Task Open_release_page_rejects_http_file_and_relative_uris()
    {
        int openCalls = 0;
        var service = new FakeAppUpdateService
        {
            CurrentVersion = SemVer.Parse("0.1.0-alpha.1"),
            CheckHandler = (_, _, _) => Task.FromResult(new UpdateCheckResult(
                IsUpdateAvailable: true,
                CurrentVersion: SemVer.Parse("0.1.0-alpha.1"),
                InstallMode: UpdateInstallMode.InnoSetupPerUser,
                LatestRelease: CreateRelease("0.1.0-alpha.2", withInstaller: true),
                FromCache: false,
                CheckedAtUtc: BaseNow)),
        };

        using var vm = new UpdateViewModel(
            service,
            new ImmediateUiDispatcher(),
            openExternalUri: _ => openCalls++);
        await vm.CheckForUpdatesCommand.ExecuteAsync();

        Uri[] invalidUris =
        [
            new("http://github.com/cem-dgny/backseat/releases", UriKind.Absolute),
            new("file:///C:/Windows/System32/cmd.exe", UriKind.Absolute),
            new("/cem-dgny/backseat/releases", UriKind.Relative),
        ];

        foreach (Uri invalid in invalidUris)
        {
            service.SafeReleaseUri = invalid;
            vm.OpenReleasePageCommand.Execute(null);
            UpdateViewModel.DefaultOpenExternalUri(invalid);
            Assert.True(vm.HasError);
        }

        Assert.Equal(0, openCalls);
    }

    [Fact]
    public async Task Preference_toggles_persist_cleanly_during_active_download()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDownload = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new FakeAppUpdateService
        {
            CurrentVersion = SemVer.Parse("0.1.0-alpha.1"),
            InstallMode = UpdateInstallMode.InnoSetupPerUser,
            Preferences = new UpdatePreferences { CheckOnStartup = true, IncludePrereleases = true },
            CheckHandler = (_, _, _) => Task.FromResult(new UpdateCheckResult(
                IsUpdateAvailable: true,
                CurrentVersion: SemVer.Parse("0.1.0-alpha.1"),
                InstallMode: UpdateInstallMode.InnoSetupPerUser,
                LatestRelease: CreateRelease("0.1.0-alpha.2", withInstaller: true),
                FromCache: false,
                CheckedAtUtc: BaseNow)),
            DownloadHandler = async (_, _, ct) =>
            {
                started.TrySetResult();
                await releaseDownload.Task.WaitAsync(ct);
                return new UpdateDownloadResult(
                    @"C:\Updates\Backseat-Setup-0.1.0-alpha.2.exe",
                    new string('a', 64),
                    new string('a', 64),
                    SemVer.Parse("0.1.0-alpha.2"),
                    "Backseat-Setup-0.1.0-alpha.2.exe");
            },
            LaunchResult = true,
        };

        using var vm = new UpdateViewModel(service, new ImmediateUiDispatcher());
        await vm.CheckForUpdatesCommand.ExecuteAsync();

        Task downloadTask = vm.DownloadAndInstallAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        vm.CheckOnStartup = false;
        await vm.LastPreferenceSaveTask;
        vm.IncludePrereleases = false;
        await vm.LastPreferenceSaveTask;

        releaseDownload.TrySetResult();
        await downloadTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal([(false, true), (false, false)], service.SavedPreferences);
        Assert.Equal(1, service.LaunchCalls);
    }

    [Fact]
    public async Task Manual_update_hint_tailors_copy_for_missing_installer_vs_portable_mode()
    {
        var installerMissingAssetService = new FakeAppUpdateService
        {
            CurrentVersion = SemVer.Parse("0.1.0-alpha.1"),
            InstallMode = UpdateInstallMode.InnoSetupPerUser,
            CheckHandler = (_, _, _) => Task.FromResult(new UpdateCheckResult(
                IsUpdateAvailable: true,
                CurrentVersion: SemVer.Parse("0.1.0-alpha.1"),
                InstallMode: UpdateInstallMode.InnoSetupPerUser,
                LatestRelease: CreateRelease("0.1.0-alpha.2", withInstaller: false),
                FromCache: false,
                CheckedAtUtc: BaseNow)),
        };

        using var installerVm = new UpdateViewModel(installerMissingAssetService, new ImmediateUiDispatcher());
        await installerVm.CheckForUpdatesCommand.ExecuteAsync();
        Assert.False(installerVm.CanDownloadAndInstall);
        Assert.True(installerVm.ShowPortableUpdateHint);
        Assert.Contains("does not include a verified installer package", installerVm.ManualUpdateHintText, StringComparison.Ordinal);

        var portableService = new FakeAppUpdateService
        {
            CurrentVersion = SemVer.Parse("0.1.0-alpha.1"),
            InstallMode = UpdateInstallMode.PortableOrDev,
            CheckHandler = (_, _, _) => Task.FromResult(new UpdateCheckResult(
                IsUpdateAvailable: true,
                CurrentVersion: SemVer.Parse("0.1.0-alpha.1"),
                InstallMode: UpdateInstallMode.PortableOrDev,
                LatestRelease: CreateRelease("0.1.0-alpha.2", withInstaller: true),
                FromCache: false,
                CheckedAtUtc: BaseNow)),
        };

        using var portableVm = new UpdateViewModel(portableService, new ImmediateUiDispatcher());
        await portableVm.CheckForUpdatesCommand.ExecuteAsync();
        Assert.Contains("Portable and dev builds update manually", portableVm.ManualUpdateHintText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Is_verifying_stays_true_after_100_percent_progress_until_installer_launch()
    {
        bool? isVerifyingDuringLaunch = null;
        var seenStates = new List<(bool Downloading, bool Verifying, bool Installing)>();
        var service = new FakeAppUpdateService
        {
            CurrentVersion = SemVer.Parse("0.1.0-alpha.1"),
            InstallMode = UpdateInstallMode.InnoSetupPerUser,
            CheckHandler = (_, _, _) => Task.FromResult(new UpdateCheckResult(
                IsUpdateAvailable: true,
                CurrentVersion: SemVer.Parse("0.1.0-alpha.1"),
                InstallMode: UpdateInstallMode.InnoSetupPerUser,
                LatestRelease: CreateRelease("0.1.0-alpha.2", withInstaller: true),
                FromCache: false,
                CheckedAtUtc: BaseNow)),
            DownloadHandler = (_, progress, _) =>
            {
                long total = 200L * 1024 * 1024;
                progress?.Report(new UpdateDownloadProgress(total, total, 1.0));
                return Task.FromResult(new UpdateDownloadResult(
                    @"C:\Updates\Backseat-Setup-0.1.0-alpha.2.exe",
                    new string('a', 64),
                    new string('a', 64),
                    SemVer.Parse("0.1.0-alpha.2"),
                    "Backseat-Setup-0.1.0-alpha.2.exe"));
            },
            LaunchResult = true,
        };

        using var vm = new UpdateViewModel(service, new ImmediateUiDispatcher());
        vm.PropertyChanged += (_, _) =>
            seenStates.Add((vm.IsDownloading, vm.IsVerifying, vm.IsInstalling));
        service.OnLaunch = () => isVerifyingDuringLaunch = vm.IsVerifying;

        await vm.CheckForUpdatesCommand.ExecuteAsync();
        await vm.DownloadAndInstallCommand.ExecuteAsync();

        Assert.Contains(seenStates, state => !state.Downloading && state.Verifying && !state.Installing);
        Assert.False(isVerifyingDuringLaunch);
        Assert.True(vm.IsInstalling);
    }

    private sealed class DedicatedThreadUiDispatcher : IUiDispatcher, IDisposable
    {
        private readonly System.Collections.Concurrent.BlockingCollection<Action> _queue = new();
        private readonly Thread _thread;

        public DedicatedThreadUiDispatcher()
        {
            _thread = new Thread(() =>
            {
                foreach (Action work in _queue.GetConsumingEnumerable())
                {
                    work();
                }
            })
            {
                IsBackground = true,
                Name = "UpdateViewModelTestUiDispatcher",
            };
            _thread.Start();
        }

        public int ThreadId => _thread.ManagedThreadId;

        public bool CheckAccess() => Environment.CurrentManagedThreadId == _thread.ManagedThreadId;

        public void BeginInvoke(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);
            if (!_queue.IsAddingCompleted)
            {
                _queue.Add(action);
            }
        }

        public Task FlushAsync() => InvokeAsync(static () => { });

        public Task InvokeAsync(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            BeginInvoke(() =>
            {
                try
                {
                    action();
                    tcs.TrySetResult();
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });
            return tcs.Task;
        }

        public Task InvokeAsync(Func<Task> action)
        {
            ArgumentNullException.ThrowIfNull(action);
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            BeginInvoke(async () =>
            {
                try
                {
                    await action();
                    tcs.TrySetResult();
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });
            return tcs.Task;
        }

        public Task<T> InvokeAsync<T>(Func<T> action)
        {
            ArgumentNullException.ThrowIfNull(action);
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            BeginInvoke(() =>
            {
                try
                {
                    tcs.TrySetResult(action());
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });
            return tcs.Task;
        }

        public Task<T> InvokeAsync<T>(Func<Task<T>> action)
        {
            ArgumentNullException.ThrowIfNull(action);
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            BeginInvoke(async () =>
            {
                try
                {
                    tcs.TrySetResult(await action());
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });
            return tcs.Task;
        }

        public void Dispose()
        {
            _queue.CompleteAdding();
            _thread.Join(TimeSpan.FromSeconds(5));
            _queue.Dispose();
        }
    }

    internal static GitHubReleaseInfo CreateRelease(
        string versionText,
        bool withInstaller,
        string body = "Bug fixes and stability improvements.")
    {
        SemVer version = SemVer.Parse(versionText);
        UpdateAssetInfo? setup = withInstaller
            ? new UpdateAssetInfo(
                $"Backseat-Setup-{versionText}.exe",
                new Uri($"https://github.com/cem-dgny/backseat/releases/download/{version.ToTagString()}/Backseat-Setup-{versionText}.exe"),
                391L * 1024 * 1024)
            : null;
        UpdateAssetInfo? checksums = withInstaller
            ? new UpdateAssetInfo(
                "SHA256SUMS.txt",
                new Uri($"https://github.com/cem-dgny/backseat/releases/download/{version.ToTagString()}/SHA256SUMS.txt"),
                512)
            : null;
        return new GitHubReleaseInfo(
            TagName: version.ToTagString(),
            Version: version,
            IsPrerelease: version.IsPrerelease,
            Title: $"Backseat {version.ToTagString()}",
            Body: body,
            HtmlUrl: new Uri($"https://github.com/cem-dgny/backseat/releases/tag/{version.ToTagString()}"),
            PublishedAtUtc: BaseNow,
            SetupAsset: setup,
            PortableZipAsset: null,
            ChecksumsAsset: checksums);
    }

    private sealed class TestClock(DateTimeOffset utcNow) : IClock
    {
        public double MonotonicSeconds => 0;

        public double UnixSeconds => utcNow.ToUnixTimeSeconds();

        public DateTimeOffset UtcNow => utcNow;
    }
}

internal sealed class FakeAppUpdateService : IAppUpdateService
{
    public SemVer CurrentVersion { get; set; } = SemVer.Parse("0.1.0-alpha.1");

    public UpdateInstallMode InstallMode { get; set; } = UpdateInstallMode.InnoSetupPerUser;

    public UpdatePreferences Preferences { get; set; } = new();

    public bool ShouldRunStartup { get; set; }

    public bool LaunchResult { get; set; } = true;

    public Uri SafeReleaseUri { get; set; } = new(UpdateLimits.ReleasesHtmlUrl);

    public int CheckCalls { get; private set; }

    public int LaunchCalls { get; private set; }

    public bool LastForceRefresh { get; private set; }

    public bool? LastIncludePrereleasesOverride { get; private set; }

    public List<(bool CheckOnStartup, bool IncludePrereleases)> SavedPreferences { get; } = [];

    public Func<bool?, bool, CancellationToken, Task<UpdateCheckResult>>? CheckHandler { get; set; }

    public Func<GitHubReleaseInfo, IProgress<UpdateDownloadProgress>?, CancellationToken, Task<UpdateDownloadResult>>? DownloadHandler { get; set; }

    public Action? OnLaunch { get; set; }

    public UpdatePreferences GetPreferences() => Preferences;

    public Task SavePreferencesAsync(bool checkOnStartup, bool includePrereleases, CancellationToken ct = default)
    {
        SavedPreferences.Add((checkOnStartup, includePrereleases));
        Preferences = Preferences with
        {
            CheckOnStartup = checkOnStartup,
            IncludePrereleases = includePrereleases,
        };
        return Task.CompletedTask;
    }

    public bool ShouldRunStartupCheck(DateTimeOffset nowUtc) => ShouldRunStartup;

    public Task<UpdateCheckResult> CheckForUpdatesAsync(
        bool? includePrereleasesOverride = null,
        bool forceRefresh = false,
        CancellationToken ct = default)
    {
        CheckCalls++;
        LastForceRefresh = forceRefresh;
        LastIncludePrereleasesOverride = includePrereleasesOverride;
        if (CheckHandler is not null)
        {
            return CheckHandler(includePrereleasesOverride, forceRefresh, ct);
        }

        return Task.FromResult(new UpdateCheckResult(
            IsUpdateAvailable: false,
            CurrentVersion: CurrentVersion,
            InstallMode: InstallMode,
            LatestRelease: null,
            FromCache: false,
            CheckedAtUtc: DateTimeOffset.UtcNow));
    }

    public Task<UpdateDownloadResult> DownloadAndVerifyInstallerAsync(
        GitHubReleaseInfo release,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (DownloadHandler is not null)
        {
            return DownloadHandler(release, progress, ct);
        }

        return Task.FromResult(new UpdateDownloadResult(
            @"C:\Updates\Backseat-Setup-0.1.0-alpha.2.exe",
            new string('a', 64),
            new string('a', 64),
            release.Version,
            release.SetupAsset?.Name ?? "Backseat-Setup-0.1.0-alpha.2.exe"));
    }

    public bool LaunchVerifiedInstaller(UpdateDownloadResult download)
    {
        LaunchCalls++;
        OnLaunch?.Invoke();
        return LaunchResult;
    }

    public Uri GetSafeReleasePageUri(GitHubReleaseInfo? release) => SafeReleaseUri;

    public void Dispose()
    {
    }
}
