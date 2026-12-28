using System.Diagnostics;
using System.Globalization;
using System.Windows.Input;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
using Backseat.Core.Updates;

namespace Backseat.App.ViewModels;

/// <summary>
/// Backing ViewModel for the Settings Updates section. Coordinates manual and
/// quiet startup release checks, verified installer downloads with progress
/// and cancellation, release page navigation, and update preferences.
/// </summary>
public sealed class UpdateViewModel : ObservableObject, IDisposable
{
    private const int MaxReleaseNotesLength = 1200;
    private const double BytesPerMegabyte = 1024.0 * 1024.0;

    private readonly IAppUpdateService? _updateService;
    private readonly IUiDispatcher _dispatcher;
    private readonly ToastService? _toastService;
    private readonly Action? _requestAppShutdown;
    private readonly Action<Uri> _openExternalUri;
    private readonly IClock _clock;
    private readonly object _ctsGate = new();
    private readonly SemaphoreSlim _prefsGate = new(1, 1);

    private CancellationTokenSource? _activeOperationCts;
    private int _operationActive;
    private int _disposed;
    private Task _lastPreferenceSaveTask = Task.CompletedTask;

    private readonly SemVer _currentVersion;
    private readonly UpdateInstallMode _installMode;
    private readonly string _currentVersionText;
    private readonly string _installModeLabel;
    private readonly bool _isInstallerMode;

    private DateTimeOffset? _lastCheckedUtc;
    private GitHubReleaseInfo? _latestRelease;
    private bool _checkOnStartup = true;
    private bool _includePrereleases;
    private bool _isChecking;
    private bool _isDownloading;
    private bool _isVerifying;
    private bool _isInstalling;
    private bool _isUpdateAvailable;
    private bool _isUpToDate;
    private double _downloadProgressFraction;
    private double _downloadProgressPercent;
    private string _downloadProgressText = string.Empty;
    private string _statusMessage = string.Empty;
    private string? _errorMessage;
    private string _releaseNotesPreview = string.Empty;

    public UpdateViewModel(
        IAppUpdateService? updateService,
        IUiDispatcher dispatcher,
        ToastService? toastService = null,
        Action? requestAppShutdown = null,
        Action<Uri>? openExternalUri = null,
        IClock? clock = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);

        _updateService = updateService;
        _dispatcher = dispatcher;
        _toastService = toastService;
        _requestAppShutdown = requestAppShutdown;
        _openExternalUri = openExternalUri ?? DefaultOpenExternalUri;
        _clock = clock ?? new SystemClock();

        if (_updateService is not null)
        {
            _currentVersion = _updateService.CurrentVersion;
            _installMode = _updateService.InstallMode;
            _currentVersionText = _currentVersion.ToTagString();
            _isInstallerMode = _installMode == UpdateInstallMode.InnoSetupPerUser;
            _installModeLabel = _isInstallerMode ? "Installer" : "Portable / Dev";

            try
            {
                UpdatePreferences prefs = _updateService.GetPreferences();
                _checkOnStartup = prefs.CheckOnStartup;
                _includePrereleases = prefs.ResolveIncludePrereleases(_currentVersion);
                _lastCheckedUtc = prefs.LastCheckedUtc;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _checkOnStartup = true;
                _includePrereleases = _currentVersion.IsPrerelease;
                _lastCheckedUtc = null;
                Trace.TraceWarning($"Could not load update preferences: {ex.Message}");
            }
        }
        else
        {
            _currentVersion = default;
            _installMode = UpdateInstallMode.PortableOrDev;
            _currentVersionText = "Unavailable";
            _isInstallerMode = false;
            _installModeLabel = "Unavailable";
            _statusMessage = "Updates are not available in this session.";
        }

        CheckForUpdatesCommand = new AsyncRelayCommand(
            () => CheckForUpdatesAsync(),
            () => CanCheckForUpdates,
            OnCommandError);
        DownloadAndInstallCommand = new AsyncRelayCommand(
            () => DownloadAndInstallAsync(),
            () => CanDownloadAndInstall,
            OnCommandError);
        CancelDownloadCommand = new RelayCommand(
            CancelActiveDownload,
            () => CanCancelDownload);
        OpenReleasePageCommand = new RelayCommand(
            OpenReleasePage,
            () => IsAvailable);
    }

    public bool IsAvailable => _updateService is not null;

    public SemVer CurrentVersion => _currentVersion;

    public UpdateInstallMode InstallMode => _installMode;

    public string CurrentVersionText => _currentVersionText;

    public string InstallModeLabel => _installModeLabel;

    public bool IsInstallerMode => _isInstallerMode;

    public string VersionMetaText => IsAvailable
        ? $"{CurrentVersionText} \u00B7 {InstallModeLabel} \u00B7 {LastCheckedText}"
        : "Updates unavailable";

    public string LastCheckedText => FormatLastChecked(_lastCheckedUtc, _clock.UtcNow);

    public GitHubReleaseInfo? LatestRelease => _latestRelease;

    public bool IsChecking
    {
        get => _isChecking;
        private set
        {
            if (SetProperty(ref _isChecking, value))
            {
                NotifyStateDerivedProperties();
            }
        }
    }

    public bool IsDownloading
    {
        get => _isDownloading;
        private set
        {
            if (SetProperty(ref _isDownloading, value))
            {
                NotifyStateDerivedProperties();
            }
        }
    }

    public bool IsVerifying
    {
        get => _isVerifying;
        private set
        {
            if (SetProperty(ref _isVerifying, value))
            {
                NotifyStateDerivedProperties();
            }
        }
    }

    public bool IsInstalling
    {
        get => _isInstalling;
        private set
        {
            if (SetProperty(ref _isInstalling, value))
            {
                NotifyStateDerivedProperties();
            }
        }
    }

    public bool IsBusy => IsChecking || IsDownloading || IsVerifying || IsInstalling;

    public bool CanCheckForUpdates => IsAvailable && !IsBusy && Volatile.Read(ref _disposed) == 0;

    public bool CanCancelDownload => IsDownloading;

    public bool IsUpdateAvailable
    {
        get => _isUpdateAvailable;
        private set
        {
            if (SetProperty(ref _isUpdateAvailable, value))
            {
                NotifyStateDerivedProperties();
            }
        }
    }

    public bool IsUpToDate
    {
        get => _isUpToDate;
        private set
        {
            if (SetProperty(ref _isUpToDate, value))
            {
                NotifyStateDerivedProperties();
            }
        }
    }

    public bool CanDownloadAndInstall =>
        IsInstallerMode
        && IsUpdateAvailable
        && _latestRelease?.SetupAsset is not null
        && _latestRelease?.ChecksumsAsset is not null
        && !IsBusy;

    public bool ShowPortableUpdateHint => IsUpdateAvailable && !CanDownloadAndInstall && !IsBusy;

    public string ManualUpdateHintText => IsInstallerMode
        ? "This release does not include a verified installer package. Open the GitHub release page to update manually."
        : "Portable and dev builds update manually. Download the latest release from GitHub.";

    public bool ShowUpdateAvailableActions => IsUpdateAvailable && !IsDownloading && !IsVerifying && !IsInstalling;

    public bool ShowProgressArea => IsDownloading || IsVerifying || IsInstalling;

    public bool ShowStatusCard =>
        IsUpdateAvailable
        || IsUpToDate
        || IsDownloading
        || IsVerifying
        || IsInstalling
        || HasError;

    public bool ShowUpToDateCard =>
        IsUpToDate
        && !IsUpdateAvailable
        && !IsDownloading
        && !IsVerifying
        && !IsInstalling
        && !HasError;

    public string AvailableVersionText =>
        _latestRelease is null ? string.Empty : _latestRelease.Version.ToTagString();

    public string PublishedAtText
    {
        get
        {
            if (_latestRelease is null || _latestRelease.PublishedAtUtc == default)
            {
                return string.Empty;
            }

            return _latestRelease.PublishedAtUtc
                .ToLocalTime()
                .ToString("MMM d, yyyy", CultureInfo.CurrentCulture);
        }
    }

    public string AvailableReleaseMetaText
    {
        get
        {
            if (_latestRelease is null)
            {
                return string.Empty;
            }

            string tag = _latestRelease.IsPrerelease || _latestRelease.Version.IsPrerelease
                ? "Pre-release"
                : "Stable";
            string date = PublishedAtText;
            return string.IsNullOrEmpty(date) ? tag : $"{tag} \u00B7 Released {date}";
        }
    }

    public string ReleaseNotesPreview
    {
        get => _releaseNotesPreview;
        private set
        {
            if (SetProperty(ref _releaseNotesPreview, value))
            {
                OnPropertyChanged(nameof(HasReleaseNotes));
            }
        }
    }

    public bool HasReleaseNotes => !string.IsNullOrWhiteSpace(_releaseNotesPreview);

    public double DownloadProgressFraction
    {
        get => _downloadProgressFraction;
        private set => SetProperty(ref _downloadProgressFraction, value);
    }

    public double DownloadProgressPercent
    {
        get => _downloadProgressPercent;
        private set => SetProperty(ref _downloadProgressPercent, value);
    }

    public string DownloadProgressText
    {
        get => _downloadProgressText;
        private set => SetProperty(ref _downloadProgressText, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
                OnPropertyChanged(nameof(ShowStatusCard));
                OnPropertyChanged(nameof(ShowUpToDateCard));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(_errorMessage);

    public string CheckButtonText => IsChecking ? "Checking..." : "Check for updates";

    public bool CheckOnStartup
    {
        get => _checkOnStartup;
        set
        {
            if (!IsAvailable || !SetProperty(ref _checkOnStartup, value))
            {
                return;
            }

            QueuePreferenceSave();
        }
    }

    public bool IncludePrereleases
    {
        get => _includePrereleases;
        set
        {
            if (!IsAvailable || !SetProperty(ref _includePrereleases, value))
            {
                return;
            }

            QueuePreferenceSave();
        }
    }

    public AsyncRelayCommand CheckForUpdatesCommand { get; }

    public AsyncRelayCommand DownloadAndInstallCommand { get; }

    public RelayCommand CancelDownloadCommand { get; }

    public ICommand OpenReleasePageCommand { get; }

    internal Task LastPreferenceSaveTask => _lastPreferenceSaveTask;

    /// <summary>
    /// Performs a manual update check using the current pre-release toggle.
    /// </summary>
    public async Task CheckForUpdatesAsync(CancellationToken ct = default)
    {
        if (_updateService is null || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _operationActive, 1, 0) != 0)
        {
            return;
        }

        bool includePrereleases = _includePrereleases;
        CancellationTokenSource linkedCts = CreateOperationCts(ct);
        try
        {
            Dispatch(() =>
            {
                ErrorMessage = null;
                IsChecking = true;
                StatusMessage = "Checking for updates...";
            });

            UpdateCheckResult result = await _updateService
                .CheckForUpdatesAsync(
                    includePrereleasesOverride: includePrereleases,
                    forceRefresh: true,
                    ct: linkedCts.Token)
                .ConfigureAwait(false);

            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            Dispatch(() => ApplyCheckResult(result, quietStartup: false));
        }
        catch (OperationCanceledException)
        {
            if (Volatile.Read(ref _disposed) == 0)
            {
                Dispatch(() =>
                {
                    StatusMessage = "Update check canceled.";
                });
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (Volatile.Read(ref _disposed) == 0)
            {
                Dispatch(() =>
                {
                    ErrorMessage = "Could not check for updates right now. Please try again later.";
                    StatusMessage = "Update check failed.";
                });
            }
        }
        finally
        {
            ClearOperationCts(linkedCts);
            Interlocked.Exchange(ref _operationActive, 0);
            if (Volatile.Read(ref _disposed) == 0)
            {
                Dispatch(() =>
                {
                    IsChecking = false;
                    NotifyStateDerivedProperties();
                });
            }
        }
    }

    /// <summary>
    /// Runs a quiet startup check if the 24-hour interval has elapsed and
    /// startup checks are enabled. Errors and cancellations stay silent.
    /// </summary>
    public async Task RunStartupCheckIfDueAsync(CancellationToken ct = default)
    {
        if (_updateService is null || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        bool isDue;
        try
        {
            isDue = _updateService.ShouldRunStartupCheck(_clock.UtcNow);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Startup update due check failed: {ex.Message}");
            return;
        }

        if (!isDue)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _operationActive, 1, 0) != 0)
        {
            return;
        }

        CancellationTokenSource linkedCts = CreateOperationCts(ct);
        try
        {
            UpdateCheckResult result = await _updateService
                .CheckForUpdatesAsync(
                    includePrereleasesOverride: null,
                    forceRefresh: false,
                    ct: linkedCts.Token)
                .ConfigureAwait(false);

            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            if (result.ErrorMessage is null)
            {
                Dispatch(() => ApplyCheckResult(result, quietStartup: true));
            }
        }
        catch (OperationCanceledException)
        {
            // Keep startup checks completely quiet on shutdown or cancellation.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Keep startup checks completely quiet when offline or unavailable.
            Trace.TraceWarning($"Startup update check failed silently: {ex.Message}");
        }
        finally
        {
            ClearOperationCts(linkedCts);
            Interlocked.Exchange(ref _operationActive, 0);
            if (Volatile.Read(ref _disposed) == 0)
            {
                Dispatch(NotifyStateDerivedProperties);
            }
        }
    }

    /// <summary>
    /// Downloads and verifies the installer for the latest available release,
    /// then launches it and requests graceful shutdown only if launch succeeds.
    /// </summary>
    public async Task DownloadAndInstallAsync(CancellationToken ct = default)
    {
        GitHubReleaseInfo? release = _latestRelease;
        if (_updateService is null
            || Volatile.Read(ref _disposed) != 0
            || !CanDownloadAndInstall
            || release is null)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _operationActive, 1, 0) != 0)
        {
            return;
        }

        CancellationTokenSource linkedCts = CreateOperationCts(ct);
        try
        {
            Dispatch(() =>
            {
                ErrorMessage = null;
                IsDownloading = true;
                IsVerifying = false;
                IsInstalling = false;
                DownloadProgressFraction = 0.0;
                DownloadProgressPercent = 0.0;
                DownloadProgressText = "Preparing download...";
                StatusMessage = $"Downloading {release.Version.ToTagString()}...";
            });

            var progress = new DirectProgress<UpdateDownloadProgress>(update =>
            {
                if (Volatile.Read(ref _disposed) != 0 || linkedCts.IsCancellationRequested)
                {
                    return;
                }

                Dispatch(() => ApplyDownloadProgress(update));
            });

            UpdateDownloadResult download = await _updateService
                .DownloadAndVerifyInstallerAsync(release, progress, linkedCts.Token)
                .ConfigureAwait(false);

            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            if (linkedCts.IsCancellationRequested)
            {
                Dispatch(ResetDownloadAfterCancel);
                return;
            }

            // Ensure Verifying state is surfaced before launch even if the final 100%
            // progress tick was skipped (e.g., unknown Content-Length).
            if (!IsVerifying)
            {
                Dispatch(() =>
                {
                    if (Volatile.Read(ref _disposed) != 0 || linkedCts.IsCancellationRequested)
                    {
                        return;
                    }

                    EnterVerifyingState();
                });
            }

            if (linkedCts.IsCancellationRequested || Volatile.Read(ref _disposed) != 0)
            {
                Dispatch(ResetDownloadAfterCancel);
                return;
            }

            Dispatch(() =>
            {
                if (Volatile.Read(ref _disposed) != 0 || linkedCts.IsCancellationRequested)
                {
                    return;
                }

                IsVerifying = false;
                IsInstalling = true;
                DownloadProgressFraction = 1.0;
                DownloadProgressPercent = 100.0;
                DownloadProgressText = "Starting installer...";
                StatusMessage = "Starting installer...";
            });

            if (linkedCts.IsCancellationRequested || Volatile.Read(ref _disposed) != 0)
            {
                Dispatch(ResetDownloadAfterCancel);
                return;
            }

            bool launched = _updateService.LaunchVerifiedInstaller(download);
            if (!launched)
            {
                Dispatch(() =>
                {
                    if (Volatile.Read(ref _disposed) != 0)
                    {
                        return;
                    }

                    IsInstalling = false;
                    ErrorMessage = "Could not start the verified installer. Please try again or open the release page.";
                    StatusMessage = "Installer launch failed.";
                });
                return;
            }

            Dispatch(() =>
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    return;
                }

                StatusMessage = "Installer started. Closing Backseat to finish updating...";
                try
                {
                    _requestAppShutdown?.Invoke();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    ErrorMessage = "Installer started, but Backseat could not close automatically. Please close Backseat to finish updating.";
                    Trace.TraceWarning($"Shutdown handoff callback failed: {ex.Message}");
                }
            });
        }
        catch (OperationCanceledException)
        {
            if (Volatile.Read(ref _disposed) == 0)
            {
                Dispatch(ResetDownloadAfterCancel);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (Volatile.Read(ref _disposed) == 0)
            {
                string message = BuildFriendlyDownloadError(ex);
                Dispatch(() =>
                {
                    IsDownloading = false;
                    IsVerifying = false;
                    IsInstalling = false;
                    DownloadProgressFraction = 0.0;
                    DownloadProgressPercent = 0.0;
                    DownloadProgressText = string.Empty;
                    ErrorMessage = message;
                    StatusMessage = "Update failed.";
                });
            }
        }
        finally
        {
            ClearOperationCts(linkedCts);
            Interlocked.Exchange(ref _operationActive, 0);
            if (Volatile.Read(ref _disposed) == 0)
            {
                Dispatch(() =>
                {
                    IsDownloading = false;
                    IsVerifying = false;
                    NotifyStateDerivedProperties();
                });
            }
        }
    }

    public void CancelActiveDownload()
    {
        lock (_ctsGate)
        {
            CancellationTokenSource? cts = _activeOperationCts;
            if (cts is null)
            {
                return;
            }

            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    public void OpenReleasePage()
    {
        if (_updateService is null || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            Uri uri = _updateService.GetSafeReleasePageUri(_latestRelease);
            if (!UpdateNetworkGuard.IsAllowedReleasePageUri(uri))
            {
                ErrorMessage = "Could not open the release page because the link was not valid.";
                return;
            }

            _openExternalUri(uri);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ErrorMessage = "Could not open the release page in your browser.";
            Trace.TraceWarning($"Could not open release page: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        // Only cancel here; ClearOperationCts in each operation's finally block
        // is the sole owner of CancellationTokenSource.Dispose().
        lock (_ctsGate)
        {
            CancellationTokenSource? cts = _activeOperationCts;
            _activeOperationCts = null;
            if (cts is not null)
            {
                try
                {
                    cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }
    }

    private void ApplyCheckResult(UpdateCheckResult result, bool quietStartup)
    {
        if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
        {
            if (!quietStartup)
            {
                ErrorMessage = result.ErrorMessage;
                StatusMessage = "Update check failed.";
            }

            return;
        }

        _lastCheckedUtc = result.CheckedAtUtc;
        OnPropertyChanged(nameof(LastCheckedText));
        OnPropertyChanged(nameof(VersionMetaText));

        ErrorMessage = null;
        _latestRelease = result.LatestRelease;
        ReleaseNotesPreview = NormalizeReleaseNotes(result.LatestRelease?.Body);
        OnPropertyChanged(nameof(LatestRelease));
        OnPropertyChanged(nameof(AvailableVersionText));
        OnPropertyChanged(nameof(PublishedAtText));
        OnPropertyChanged(nameof(AvailableReleaseMetaText));

        if (result.IsUpdateAvailable && result.LatestRelease is not null)
        {
            IsUpdateAvailable = true;
            IsUpToDate = false;
            StatusMessage = $"Backseat {result.LatestRelease.Version.ToTagString()} is available.";
        }
        else
        {
            IsUpdateAvailable = false;
            IsUpToDate = true;
            StatusMessage = $"Backseat is up to date ({CurrentVersionText}).";
        }
    }

    private void ApplyDownloadProgress(UpdateDownloadProgress update)
    {
        if (!IsDownloading || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        double downloadedMb = Math.Max(0, update.BytesDownloaded) / BytesPerMegabyte;
        if (update.TotalBytes is long total && total > 0)
        {
            double totalMb = total / BytesPerMegabyte;
            double fraction = Math.Clamp(
                update.Fraction ?? ((double)update.BytesDownloaded / total),
                0.0,
                1.0);
            double percent = Math.Round(fraction * 100.0, 1);
            DownloadProgressFraction = fraction;
            DownloadProgressPercent = percent;

            if (update.BytesDownloaded >= total)
            {
                EnterVerifyingState();
            }
            else
            {
                int roundedPercent = (int)Math.Clamp(Math.Round(fraction * 100.0), 0, 100);
                DownloadProgressText = string.Create(
                    CultureInfo.InvariantCulture,
                    $"{downloadedMb:0} / {totalMb:0} MB ({roundedPercent}%)");
            }
        }
        else
        {
            double fraction = update.Fraction.HasValue ? Math.Clamp(update.Fraction.Value, 0.0, 1.0) : 0.0;
            DownloadProgressFraction = fraction;
            DownloadProgressPercent = Math.Round(fraction * 100.0, 1);
            DownloadProgressText = string.Create(
                CultureInfo.InvariantCulture,
                $"Downloading {downloadedMb:0.0} MB...");
        }
    }

    private void EnterVerifyingState()
    {
        IsDownloading = false;
        IsVerifying = true;
        DownloadProgressFraction = 1.0;
        DownloadProgressPercent = 100.0;
        DownloadProgressText = "Verifying SHA-256 checksum...";
        StatusMessage = "Verifying SHA-256 checksum...";
    }

    private void ResetDownloadAfterCancel()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        IsDownloading = false;
        IsVerifying = false;
        IsInstalling = false;
        DownloadProgressFraction = 0.0;
        DownloadProgressPercent = 0.0;
        DownloadProgressText = string.Empty;
        ErrorMessage = null;
        if (_latestRelease is not null && IsUpdateAvailable)
        {
            StatusMessage = $"Backseat {_latestRelease.Version.ToTagString()} is available.";
        }
        else
        {
            StatusMessage = "Download canceled.";
        }
    }

    private void QueuePreferenceSave()
    {
        if (_updateService is null || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _lastPreferenceSaveTask = PersistPreferencesAsync();
    }

    private async Task PersistPreferencesAsync()
    {
        if (_updateService is null || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            await _prefsGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    return;
                }

                await _updateService
                    .SavePreferencesAsync(_checkOnStartup, _includePrereleases)
                    .ConfigureAwait(false);
            }
            finally
            {
                _prefsGate.Release();
            }
        }
        catch (ObjectDisposedException)
        {
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (Volatile.Read(ref _disposed) == 0)
            {
                Dispatch(() =>
                {
                    ErrorMessage = "Could not save update preferences.";
                    _toastService?.ShowError("Could not save update preferences.");
                });
            }
        }
    }

    private CancellationTokenSource CreateOperationCts(CancellationToken externalCt)
    {
        var linked = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
        lock (_ctsGate)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                linked.Cancel();
                return linked;
            }

            _activeOperationCts = linked;
        }

        return linked;
    }

    private void ClearOperationCts(CancellationTokenSource cts)
    {
        lock (_ctsGate)
        {
            if (ReferenceEquals(_activeOperationCts, cts))
            {
                _activeOperationCts = null;
            }
        }

        cts.Dispose();
    }

    private void NotifyStateDerivedProperties()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanCheckForUpdates));
        OnPropertyChanged(nameof(CanCancelDownload));
        OnPropertyChanged(nameof(CanDownloadAndInstall));
        OnPropertyChanged(nameof(ShowPortableUpdateHint));
        OnPropertyChanged(nameof(ShowUpdateAvailableActions));
        OnPropertyChanged(nameof(ShowProgressArea));
        OnPropertyChanged(nameof(ShowStatusCard));
        OnPropertyChanged(nameof(ShowUpToDateCard));
        OnPropertyChanged(nameof(CheckButtonText));
        CheckForUpdatesCommand.NotifyCanExecuteChanged();
        DownloadAndInstallCommand.NotifyCanExecuteChanged();
        CancelDownloadCommand.NotifyCanExecuteChanged();
    }

    private void Dispatch(Action action)
    {
        if (_dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            _dispatcher.BeginInvoke(action);
        }
    }

    private void OnCommandError(Exception ex)
    {
        if (Volatile.Read(ref _disposed) == 0)
        {
            Dispatch(() =>
            {
                ErrorMessage = BuildFriendlyDownloadError(ex);
            });
        }
    }

    internal static string NormalizeReleaseNotes(string? rawBody)
    {
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            return string.Empty;
        }

        string normalized = rawBody
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');

        string[] lines = normalized.Split('\n');
        var cleaned = new List<string>(lines.Length);
        int blankRun = 0;
        foreach (string rawLine in lines)
        {
            string line = rawLine.TrimEnd();
            if (line.Length == 0)
            {
                blankRun++;
                if (blankRun <= 1 && cleaned.Count > 0)
                {
                    cleaned.Add(string.Empty);
                }

                continue;
            }

            blankRun = 0;
            cleaned.Add(line);
        }

        while (cleaned.Count > 0 && cleaned[^1].Length == 0)
        {
            cleaned.RemoveAt(cleaned.Count - 1);
        }

        string text = string.Join('\n', cleaned).Trim();
        if (text.Length > MaxReleaseNotesLength)
        {
            return text[..(MaxReleaseNotesLength - 3)].TrimEnd() + "...";
        }

        return text;
    }

    internal static string FormatLastChecked(DateTimeOffset? lastCheckedUtc, DateTimeOffset nowUtc)
    {
        if (lastCheckedUtc is not DateTimeOffset checkedAt)
        {
            return "Never checked";
        }

        TimeSpan elapsed = nowUtc - checkedAt;
        if (elapsed < TimeSpan.FromMinutes(1))
        {
            return "Checked just now";
        }

        if (elapsed < TimeSpan.FromHours(1))
        {
            int minutes = Math.Max(1, (int)elapsed.TotalMinutes);
            return minutes == 1 ? "Checked 1 min ago" : $"Checked {minutes} min ago";
        }

        if (elapsed < TimeSpan.FromHours(24))
        {
            int hours = Math.Max(1, (int)elapsed.TotalHours);
            return hours == 1 ? "Checked 1 hr ago" : $"Checked {hours} hr ago";
        }

        return "Checked " + checkedAt.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.CurrentCulture);
    }

    private static string BuildFriendlyDownloadError(Exception ex)
    {
        if (ex is InvalidOperationException invalidOp && !string.IsNullOrWhiteSpace(invalidOp.Message))
        {
            return invalidOp.Message;
        }

        return "Could not download or verify the update. Please try again.";
    }

    internal static void DefaultOpenExternalUri(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!UpdateNetworkGuard.IsAllowedReleasePageUri(uri))
        {
            return;
        }

        using Process? process = Process.Start(new ProcessStartInfo(uri.AbsoluteUri)
        {
            UseShellExecute = true,
        });
    }

    private sealed class DirectProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
