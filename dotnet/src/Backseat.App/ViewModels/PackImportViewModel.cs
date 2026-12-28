using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Input;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
using Backseat.Core.Packs;
using Backseat.Core.Packs.Runtime;
using Backseat.Core.Profiles;

namespace Backseat.App.ViewModels;

/// <summary>
/// Plain-English capability line displayed in the Game Pack install preview.
/// </summary>
public sealed class PackCapabilityItemViewModel
{
    public PackCapabilityItemViewModel(
        string iconKey,
        string title,
        string detail = "",
        IReadOnlyList<string>? monoDetails = null)
    {
        IconKey = string.IsNullOrWhiteSpace(iconKey) ? "IconCheck" : iconKey;
        Title = title ?? string.Empty;
        Detail = detail ?? string.Empty;
        MonoDetails = monoDetails ?? [];
    }

    public string IconKey { get; }

    public string Title { get; }

    public string Detail { get; }

    public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);

    public IReadOnlyList<string> MonoDetails { get; }

    public bool HasMonoDetails => MonoDetails.Count > 0;
}

/// <summary>
/// Transparent trust-gate ViewModel for importing declarative Game Packs from a
/// ZIP archive or local folder. Clipboard auto-staging defaults to off so users
/// explicitly opt in before installing.
/// </summary>
public sealed class PackImportViewModel : ObservableObject
{
    private readonly GamePackImporter? _importer;
    private readonly IGamePackStore? _packStore;
    private readonly IProfileManager? _profileManager;
    private readonly GamePackRuntimeCoordinator? _runtimeCoordinator;
    private readonly IUiDispatcher? _dispatcher;
    private readonly ToastService? _toasts;
    private readonly Func<string?>? _pickZipFile;
    private readonly Func<string?>? _pickFolder;
    private readonly Func<string, bool, CancellationToken, Task<InstalledGamePack>>? _installZipAsync;
    private readonly Func<string, bool, CancellationToken, Task<InstalledGamePack>>? _installFolderAsync;
    private readonly Func<string, string?, string?, CancellationToken, Task<ProfileRecord>>? _createProfileFromPackAsync;
    private readonly Func<InstalledGamePack, bool, CancellationToken, Task>? _onPackInstalledAsync;
    private readonly Action<string>? _onCompleted;
    private readonly Action? _onPackRuntimeChanged;

    private bool _isOpen;
    private bool _isBusy;
    private string _sourcePath = string.Empty;
    private string _sourceKind = string.Empty;
    private GamePackInstallPreview? _preview;
    private bool _enableClipboardAutoStage;
    private bool _keepExistingNotes = true;
    private bool _isPromptPreviewExpanded;
    private string _installError = string.Empty;

    public PackImportViewModel(
        GamePackImporter? importer = null,
        IGamePackStore? packStore = null,
        IProfileManager? profileManager = null,
        GamePackRuntimeCoordinator? runtimeCoordinator = null,
        IUiDispatcher? dispatcher = null,
        ToastService? toasts = null,
        Func<string?>? pickZipFile = null,
        Func<string?>? pickFolder = null,
        Func<string, bool, CancellationToken, Task<InstalledGamePack>>? installZipAsync = null,
        Func<string, bool, CancellationToken, Task<InstalledGamePack>>? installFolderAsync = null,
        Func<string, string?, string?, CancellationToken, Task<ProfileRecord>>? createProfileFromPackAsync = null,
        Func<InstalledGamePack, bool, CancellationToken, Task>? onPackInstalledAsync = null,
        Action<string>? onCompleted = null,
        Action? onPackRuntimeChanged = null)
    {
        _importer = importer;
        _packStore = packStore;
        _profileManager = profileManager;
        _runtimeCoordinator = runtimeCoordinator;
        _dispatcher = dispatcher;
        _toasts = toasts;
        _pickZipFile = pickZipFile;
        _pickFolder = pickFolder;
        _installZipAsync = installZipAsync;
        _installFolderAsync = installFolderAsync;
        _createProfileFromPackAsync = createProfileFromPackAsync;
        _onPackInstalledAsync = onPackInstalledAsync;
        _onCompleted = onCompleted;
        _onPackRuntimeChanged = onPackRuntimeChanged;

        OpenCommand = new RelayCommand(Open, () => IsAvailable && !IsBusy);
        PickZipCommand = new RelayCommand(PickZipAndPreview, () => CanPickSource);
        PickFolderCommand = new RelayCommand(PickFolderAndPreview, () => CanPickSource);
        TogglePromptPreviewCommand = new RelayCommand(TogglePromptPreview, () => HasPreview);
        InstallCommand = new AsyncRelayCommand(() => InstallAsync(), () => CanInstall);
        CancelCommand = new RelayCommand(Cancel, () => !IsBusy);
    }

    public bool IsAvailable =>
        _importer is not null
        || _installZipAsync is not null
        || _installFolderAsync is not null;

    public bool CanPickSource => IsAvailable && !IsBusy && (_pickZipFile is not null || _pickFolder is not null || _importer is not null);

    public bool HasCustomZipPicker => _pickZipFile is not null;

    public bool HasCustomFolderPicker => _pickFolder is not null;

    public bool IsOpen
    {
        get => _isOpen;
        set
        {
            if (SetProperty(ref _isOpen, value))
            {
                NotifyCommands();
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                NotifyCommands();
            }
        }
    }

    public string SourcePath
    {
        get => _sourcePath;
        private set
        {
            if (SetProperty(ref _sourcePath, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasSource));
            }
        }
    }

    public bool HasSource => !string.IsNullOrWhiteSpace(SourcePath);

    public string SourceKind
    {
        get => _sourceKind;
        private set
        {
            if (SetProperty(ref _sourceKind, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(SourceBadgeText));
            }
        }
    }

    public string SourceBadgeText => string.Equals(SourceKind, GamePackSourceKinds.Folder, StringComparison.OrdinalIgnoreCase)
        ? "Local folder"
        : string.Equals(SourceKind, GamePackSourceKinds.Zip, StringComparison.OrdinalIgnoreCase)
            ? "ZIP archive"
            : string.Empty;

    public GamePackInstallPreview? Preview
    {
        get => _preview;
        private set
        {
            if (SetProperty(ref _preview, value))
            {
                NotifyPreviewProperties();
                NotifyCommands();
            }
        }
    }

    public bool HasPreview => _preview is not null;

    public bool ShowSourcePicker => !HasPreview && !HasErrors;

    public ObservableCollection<GamePackValidationError> ValidationErrors { get; } = [];

    public ObservableCollection<PackCapabilityItemViewModel> Capabilities { get; } = [];

    public ObservableCollection<string> ResolvedLogCandidates { get; } = [];

    public ObservableCollection<string> Warnings { get; } = [];

    public bool HasErrors => ValidationErrors.Count > 0 || !string.IsNullOrWhiteSpace(InstallError);

    public string InstallError
    {
        get => _installError;
        private set
        {
            if (SetProperty(ref _installError, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasInstallError));
                OnPropertyChanged(nameof(HasErrors));
                OnPropertyChanged(nameof(ShowSourcePicker));
                NotifyCommands();
            }
        }
    }

    public bool HasInstallError => !string.IsNullOrWhiteSpace(InstallError);

    public string ErrorTitle => HasErrors && !HasPreview
        ? "Could not load this game pack"
        : "Could not install this game pack";

    public string PackName => _preview?.Manifest.Name ?? string.Empty;

    public string PackVersionPill => _preview is null || string.IsNullOrWhiteSpace(_preview.Manifest.Version)
        ? string.Empty
        : $"v{_preview.Manifest.Version.Trim()}";

    public string PackAuthor => _preview?.Manifest.Author ?? string.Empty;

    public string PackAuthorLine => string.IsNullOrWhiteSpace(PackAuthor) ? string.Empty : $"by {PackAuthor}";

    public string PackLicense => _preview?.Manifest.License ?? string.Empty;

    public bool HasLicense => !string.IsNullOrWhiteSpace(PackLicense);

    public string PackDescription => _preview?.Manifest.Description ?? string.Empty;

    public string PackHomepage => _preview?.Manifest.Homepage ?? string.Empty;

    public bool HasHomepage => !string.IsNullOrWhiteSpace(PackHomepage);

    public string PackIconKey
    {
        get
        {
            string? icon = _preview?.Manifest.Icon;
            return GamePackLimits.IsAllowedIconKey(icon) ? icon! : GamePackLimits.DefaultIconKey;
        }
    }

    public bool IsUpdate => _preview?.IsUpdate == true;

    public bool IsDowngrade => _preview?.IsDowngrade == true;

    public bool ShowUpdateBanner => IsUpdate || IsDowngrade;

    public string UpdateBannerTitle
    {
        get
        {
            if (_preview is null)
            {
                return string.Empty;
            }

            string existing = string.IsNullOrWhiteSpace(_preview.ExistingInstalledVersion)
                ? "installed"
                : $"v{_preview.ExistingInstalledVersion}";
            string next = $"v{_preview.Manifest.Version}";
            return IsDowngrade
                ? $"Downgrade installed pack {existing} -> {next}"
                : $"Update installed pack {existing} -> {next}";
        }
    }

    public string UpdateBannerMessage => IsDowngrade
        ? "This archive is older than your installed version. Your edited coaching notes stay safe unless you turn off the option below."
        : "Your edited coaching notes stay safe unless you turn off the option below to reset to the pack default.";

    public bool KeepExistingNotes
    {
        get => _keepExistingNotes;
        set => SetProperty(ref _keepExistingNotes, value);
    }

    public bool HasClipboardMatcher => _preview?.Manifest.ClipboardMatcher is not null;

    public string ClipboardMatcherDisplayName
    {
        get
        {
            string? label = _preview?.Manifest.ClipboardMatcher?.DisplayName;
            return string.IsNullOrWhiteSpace(label) ? "matching game copies" : label.Trim();
        }
    }

    public bool EnableClipboardAutoStage
    {
        get => _enableClipboardAutoStage;
        set => SetProperty(ref _enableClipboardAutoStage, value);
    }

    public bool HasLogWatcher => _preview?.Manifest.LogWatcher is not null;

    public bool HasResolvedLogCandidates => ResolvedLogCandidates.Count > 0;

    public bool HasWarnings => Warnings.Count > 0;

    public bool IsPromptPreviewExpanded
    {
        get => _isPromptPreviewExpanded;
        set
        {
            if (SetProperty(ref _isPromptPreviewExpanded, value))
            {
                OnPropertyChanged(nameof(PromptPreviewToggleLabel));
                OnPropertyChanged(nameof(PromptPreviewChevronIcon));
            }
        }
    }

    public string PromptPreviewToggleLabel => IsPromptPreviewExpanded
        ? "Hide coaching rules"
        : "Preview coaching rules";

    public string PromptPreviewChevronIcon => IsPromptPreviewExpanded
        ? "IconChevronDown"
        : "IconChevronRight";

    public string PromptText => _preview?.PromptText ?? string.Empty;

    public bool CanInstall => HasPreview && ValidationErrors.Count == 0 && !IsBusy;

    public string InstallButtonLabel => ShowUpdateBanner ? "Update Pack" : "Install Pack";

    public RelayCommand OpenCommand { get; }

    public RelayCommand PickZipCommand { get; }

    public RelayCommand PickFolderCommand { get; }

    public RelayCommand TogglePromptPreviewCommand { get; }

    public AsyncRelayCommand InstallCommand { get; }

    public RelayCommand CancelCommand { get; }

    public event Action<InstalledGamePack, string>? PackInstalled;

    public void Open()
    {
        if (!IsAvailable || IsBusy)
        {
            return;
        }

        ResetState();
        IsOpen = true;
    }

    public void Cancel()
    {
        if (IsBusy)
        {
            return;
        }

        ResetState();
        IsOpen = false;
    }

    public void TogglePromptPreview()
    {
        if (!HasPreview)
        {
            return;
        }

        IsPromptPreviewExpanded = !IsPromptPreviewExpanded;
    }

    public void PickZipAndPreview()
    {
        if (!IsAvailable || IsBusy || _pickZipFile is null)
        {
            return;
        }

        string? selected = _pickZipFile();
        if (string.IsNullOrWhiteSpace(selected))
        {
            return;
        }

        LoadZipPreview(selected);
    }

    public void PickFolderAndPreview()
    {
        if (!IsAvailable || IsBusy || _pickFolder is null)
        {
            return;
        }

        string? selected = _pickFolder();
        if (string.IsNullOrWhiteSpace(selected))
        {
            return;
        }

        LoadFolderPreview(selected);
    }

    public void LoadZipPreview(string zipPath)
    {
        if (_importer is null)
        {
            ApplyErrors(zipPath, GamePackSourceKinds.Zip,
            [
                new GamePackValidationError(
                    GamePackValidationCodes.IoError,
                    "source",
                    "Game pack importer is not configured."),
            ]);
            return;
        }

        GamePackImportResult result = _importer.TryPreviewZip(zipPath);
        ApplyPreviewResult(zipPath, GamePackSourceKinds.Zip, result);
    }

    public void LoadFolderPreview(string folderPath)
    {
        if (_importer is null)
        {
            ApplyErrors(folderPath, GamePackSourceKinds.Folder,
            [
                new GamePackValidationError(
                    GamePackValidationCodes.IoError,
                    "source",
                    "Game pack importer is not configured."),
            ]);
            return;
        }

        GamePackImportResult result = _importer.TryPreviewFolder(folderPath);
        ApplyPreviewResult(folderPath, GamePackSourceKinds.Folder, result);
    }

    public void ApplyPreviewResult(string sourcePath, string sourceKind, GamePackImportResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        IsOpen = true;
        InstallError = string.Empty;
        IsPromptPreviewExpanded = false;
        EnableClipboardAutoStage = false;
        KeepExistingNotes = true;

        SourcePath = sourcePath ?? string.Empty;
        SourceKind = sourceKind ?? string.Empty;

        ValidationErrors.Clear();
        Capabilities.Clear();
        ResolvedLogCandidates.Clear();
        Warnings.Clear();

        if (!result.IsValid || result.Preview is null)
        {
            Preview = null;
            foreach (GamePackValidationError error in result.Errors)
            {
                ValidationErrors.Add(SanitizeError(error));
            }

            if (ValidationErrors.Count == 0)
            {
                ValidationErrors.Add(new GamePackValidationError(
                    GamePackValidationCodes.InvalidManifest,
                    "pack",
                    "This game pack could not be validated."));
            }

            OnPropertyChanged(nameof(HasErrors));
            OnPropertyChanged(nameof(ShowSourcePicker));
            OnPropertyChanged(nameof(ErrorTitle));
            NotifyCommands();
            return;
        }

        GamePackInstallPreview preview = result.Preview;
        Preview = preview;

        foreach (string candidate in preview.ResolvedLogCandidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                ResolvedLogCandidates.Add(candidate);
            }
        }

        if (ResolvedLogCandidates.Count == 0 && preview.Manifest.LogWatcher is not null)
        {
            foreach (string pattern in preview.Manifest.LogWatcher.CandidatePaths)
            {
                if (!string.IsNullOrWhiteSpace(pattern))
                {
                    ResolvedLogCandidates.Add(pattern);
                }
            }
        }

        PopulateCapabilities(preview.Manifest, ResolvedLogCandidates);

        foreach (string warning in preview.Warnings)
        {
            if (!string.IsNullOrWhiteSpace(warning))
            {
                Warnings.Add(warning.Replace("\u2014", "-", StringComparison.Ordinal));
            }
        }

        OnPropertyChanged(nameof(HasResolvedLogCandidates));
        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(HasErrors));
        OnPropertyChanged(nameof(ShowSourcePicker));
        OnPropertyChanged(nameof(ErrorTitle));
        NotifyCommands();
    }

    public async Task<bool> InstallAsync(CancellationToken ct = default)
    {
        if (!CanInstall || _preview is null)
        {
            return false;
        }

        string sourcePath = SourcePath;
        string sourceKind = SourceKind;
        bool enableClipboard = HasClipboardMatcher && EnableClipboardAutoStage;
        bool keepNotes = KeepExistingNotes;
        bool wasUpdate = ShowUpdateBanner;
        GamePackManifest manifest = _preview.Manifest;
        string upstreamPrompt = _preview.PromptText;

        await OnUiAsync(() =>
        {
            InstallError = string.Empty;
            IsBusy = true;
        }).ConfigureAwait(true);

        string previousManualLogPath = string.Empty;
        if (_packStore is not null && _packStore.TryGetInstalled(manifest.Id, out InstalledGamePack? existingPack))
        {
            previousManualLogPath = existingPack.Metadata.ManualLogPath ?? string.Empty;
        }

        try
        {
            InstalledGamePack installed;
            bool isFolder = string.Equals(sourceKind, GamePackSourceKinds.Folder, StringComparison.OrdinalIgnoreCase);
            if (isFolder)
            {
                installed = _installFolderAsync is not null
                    ? await _installFolderAsync(sourcePath, enableClipboard, ct).ConfigureAwait(true)
                    : _importer is not null
                        ? await _importer.InstallFromFolderAsync(sourcePath, enableClipboard, ct).ConfigureAwait(true)
                        : throw new InvalidOperationException("Folder installer is not configured.");
            }
            else
            {
                installed = _installZipAsync is not null
                    ? await _installZipAsync(sourcePath, enableClipboard, ct).ConfigureAwait(true)
                    : _importer is not null
                        ? await _importer.InstallFromZipAsync(sourcePath, enableClipboard, ct).ConfigureAwait(true)
                        : throw new InvalidOperationException("ZIP installer is not configured.");
            }

            if (_packStore is not null && !string.IsNullOrWhiteSpace(previousManualLogPath))
            {
                try
                {
                    PackInstallMetadata updatedMeta = _packStore.UpdateInstallMetadata(
                        installed.PackId,
                        meta => meta with { ManualLogPath = previousManualLogPath });
                    installed = installed with { Metadata = updatedMeta };
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Trace.TraceWarning($"Could not preserve manual log path for '{installed.PackId}': {ex.Message}");
                }
            }

            string profileKey = string.Empty;
            if (_profileManager is not null || _createProfileFromPackAsync is not null)
            {
                ProfileRecord? linked = _profileManager?.List().FirstOrDefault(record =>
                    string.Equals(record.PackId, installed.PackId, StringComparison.Ordinal));
                if (linked is null)
                {
                    ProfileRecord created = _createProfileFromPackAsync is not null
                        ? await _createProfileFromPackAsync(installed.PackId, null, installed.Manifest.Name, ct)
                            .ConfigureAwait(true)
                        : await _profileManager!.CreateFromPackAsync(
                                installed.PackId,
                                profileKey: null,
                                displayName: installed.Manifest.Name,
                                ct: ct)
                            .ConfigureAwait(true);
                    profileKey = created.Key;
                }
                else
                {
                    profileKey = linked.Key;
                    if (!keepNotes && _profileManager is not null)
                    {
                        await _profileManager.UpdateAsync(
                                linked.Key,
                                new ProfileUpdateRequest { PromptContent = upstreamPrompt },
                                ct)
                            .ConfigureAwait(true);
                    }
                }
            }

            if (_runtimeCoordinator is not null)
            {
                try
                {
                    await _runtimeCoordinator.RefreshActivePackAsync(ct).ConfigureAwait(true);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Trace.TraceWarning($"Could not refresh active pack runtime after install: {ex.Message}");
                }
            }

            if (_onPackInstalledAsync is not null)
            {
                await _onPackInstalledAsync(installed, keepNotes, ct).ConfigureAwait(true);
            }

            string toastText = wasUpdate
                ? $"Updated {installed.Manifest.Name} v{installed.Manifest.Version}"
                : $"Installed {installed.Manifest.Name} v{installed.Manifest.Version}";

            await OnUiAsync(() =>
            {
                ResetState();
                IsOpen = false;
                _toasts?.ShowSuccess(toastText);
                _onPackRuntimeChanged?.Invoke();
                PackInstalled?.Invoke(installed, profileKey);
                _onCompleted?.Invoke(profileKey);
            }).ConfigureAwait(true);

            return true;
        }
        catch (OperationCanceledException)
        {
            await OnUiAsync(() => InstallError = "Pack installation was cancelled.").ConfigureAwait(true);
            return false;
        }
        catch (GamePackImportException ex)
        {
            await OnUiAsync(() =>
            {
                ValidationErrors.Clear();
                foreach (GamePackValidationError error in ex.Errors)
                {
                    ValidationErrors.Add(SanitizeError(error));
                }

                InstallError = ex.Message.Replace("\u2014", "-", StringComparison.Ordinal);
                OnPropertyChanged(nameof(ErrorTitle));
                NotifyCommands();
            }).ConfigureAwait(true);
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            string message = ex is ProfileValidationException
                ? ex.Message
                : RelativeTimeFormatter.ErrorText(ex);
            await OnUiAsync(() =>
            {
                InstallError = message.Replace("\u2014", "-", StringComparison.Ordinal);
                OnPropertyChanged(nameof(ErrorTitle));
                NotifyCommands();
            }).ConfigureAwait(true);
            return false;
        }
        finally
        {
            await OnUiAsync(() => IsBusy = false).ConfigureAwait(true);
        }
    }

    private void ApplyErrors(
        string sourcePath,
        string sourceKind,
        IEnumerable<GamePackValidationError> errors)
    {
        ApplyPreviewResult(
            sourcePath,
            sourceKind,
            new GamePackImportResult { Errors = [.. errors] });
    }

    private void PopulateCapabilities(
        GamePackManifest manifest,
        IReadOnlyList<string> resolvedLogPaths)
    {
        Capabilities.Add(new PackCapabilityItemViewModel(
            "IconBook",
            "Adds game coaching rules and speech hints",
            manifest.StarterPrompts.Count > 0
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $"Includes {manifest.StarterPrompts.Count} starter question{(manifest.StarterPrompts.Count == 1 ? "" : "s")}.")
                : string.Empty));

        if (manifest.TrustedSites.Count > 0)
        {
            int count = manifest.TrustedSites.Count;
            IEnumerable<string> hosts = manifest.TrustedSites
                .Select(static site => ExtractHost(site.Url))
                .Where(static host => !string.IsNullOrWhiteSpace(host))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(4);
            string hostSummary = string.Join(", ", hosts);
            Capabilities.Add(new PackCapabilityItemViewModel(
                "IconSearch",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Adds {count} trusted wiki and guide site{(count == 1 ? "" : "s")}"),
                hostSummary));
        }

        if (manifest.LogWatcher is not null)
        {
            var patternSet = new HashSet<string>(
                manifest.LogWatcher.CandidatePaths.Where(static p => !string.IsNullOrWhiteSpace(p)),
                StringComparer.OrdinalIgnoreCase);
            string patterns = string.Join(", ", manifest.LogWatcher.CandidatePaths);
            IReadOnlyList<string> paths = resolvedLogPaths
                .Where(path => !string.IsNullOrWhiteSpace(path)
                    && !patternSet.Contains(path)
                    && !string.Equals(path, patterns, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            Capabilities.Add(new PackCapabilityItemViewModel(
                "IconActivity",
                "Reads game log file (read-only)",
                patterns,
                paths));
        }

        if (manifest.ClipboardMatcher is not null)
        {
            string displayName = string.IsNullOrWhiteSpace(manifest.ClipboardMatcher.DisplayName)
                ? "matching game copies"
                : manifest.ClipboardMatcher.DisplayName.Trim();
            Capabilities.Add(new PackCapabilityItemViewModel(
                "IconClipboard",
                $"Can watch clipboard for {displayName}",
                "Off by default until you turn it on below."));
        }

        if (manifest.CompanionCards.Count > 0)
        {
            int count = manifest.CompanionCards.Count;
            Capabilities.Add(new PackCapabilityItemViewModel(
                "IconLayers",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Adds {count} Companion status card{(count == 1 ? "" : "s")}")));
        }
    }

    private void ResetState()
    {
        SourcePath = string.Empty;
        SourceKind = string.Empty;
        Preview = null;
        ValidationErrors.Clear();
        Capabilities.Clear();
        ResolvedLogCandidates.Clear();
        Warnings.Clear();
        EnableClipboardAutoStage = false;
        KeepExistingNotes = true;
        IsPromptPreviewExpanded = false;
        InstallError = string.Empty;
        OnPropertyChanged(nameof(HasErrors));
        OnPropertyChanged(nameof(HasResolvedLogCandidates));
        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(ShowSourcePicker));
        OnPropertyChanged(nameof(ErrorTitle));
    }

    private void NotifyPreviewProperties()
    {
        OnPropertyChanged(nameof(HasPreview));
        OnPropertyChanged(nameof(ShowSourcePicker));
        OnPropertyChanged(nameof(PackName));
        OnPropertyChanged(nameof(PackVersionPill));
        OnPropertyChanged(nameof(PackAuthor));
        OnPropertyChanged(nameof(PackAuthorLine));
        OnPropertyChanged(nameof(PackLicense));
        OnPropertyChanged(nameof(HasLicense));
        OnPropertyChanged(nameof(PackDescription));
        OnPropertyChanged(nameof(PackHomepage));
        OnPropertyChanged(nameof(HasHomepage));
        OnPropertyChanged(nameof(PackIconKey));
        OnPropertyChanged(nameof(IsUpdate));
        OnPropertyChanged(nameof(IsDowngrade));
        OnPropertyChanged(nameof(ShowUpdateBanner));
        OnPropertyChanged(nameof(UpdateBannerTitle));
        OnPropertyChanged(nameof(UpdateBannerMessage));
        OnPropertyChanged(nameof(HasClipboardMatcher));
        OnPropertyChanged(nameof(ClipboardMatcherDisplayName));
        OnPropertyChanged(nameof(HasLogWatcher));
        OnPropertyChanged(nameof(PromptText));
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(InstallButtonLabel));
        OnPropertyChanged(nameof(ErrorTitle));
    }

    private void NotifyCommands()
    {
        OpenCommand?.NotifyCanExecuteChanged();
        PickZipCommand?.NotifyCanExecuteChanged();
        PickFolderCommand?.NotifyCanExecuteChanged();
        TogglePromptPreviewCommand?.NotifyCanExecuteChanged();
        InstallCommand?.NotifyCanExecuteChanged();
        CancelCommand?.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(CanPickSource));
    }

    private Task OnUiAsync(Action action)
    {
        if (_dispatcher is null || _dispatcher.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        return _dispatcher.InvokeAsync(action);
    }

    private static string ExtractHost(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return string.Empty;
        }

        if (Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri)
            && !string.IsNullOrWhiteSpace(uri.Host))
        {
            return uri.Host;
        }

        return url.Trim();
    }

    private static GamePackValidationError SanitizeError(GamePackValidationError error)
    {
        string message = (error.Message ?? string.Empty).Replace("\u2014", "-", StringComparison.Ordinal);
        return new GamePackValidationError(error.Code, error.Field, message);
    }
}
