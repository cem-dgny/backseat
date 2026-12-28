using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Backseat.Core.Poe2;

namespace Backseat.App.ViewModels;

/// <summary>Game choice shown in Step 2 of the tester onboarding wizard.</summary>
public enum OnboardingGameChoice
{
    Poe2,
    AnotherGame,
    General,
}

/// <summary>Result of importing or downloading a build guide for the onboarding game step.</summary>
public sealed record OnboardingGuideImportResult(
    bool Ok,
    string? GuideTitle,
    int SectionCount,
    string? Message,
    bool BlockedBySite = false);

/// <summary>Settings payload applied when leaving Step 2 of the onboarding wizard.</summary>
public sealed record OnboardingGameApplyRequest(
    OnboardingGameChoice Choice,
    string TargetProfileKey,
    string? CustomGameName,
    string? ClientLogPath,
    bool AutoStageCopiedItems);

/// <summary>
/// ViewModel for Step 2 (Game) of the tester onboarding wizard. PoE2 users get
/// automatic Client.txt detection, optional guide import, and optional
/// Mobalytics build download with an honest blocked-site fallback. Another-game
/// users get quick-fill suggestions and a custom game profile key.
/// </summary>
public sealed class OnboardingGameStepViewModel : ObservableObject
{
    public const string MobalyticsBuildsUrl = "https://mobalytics.gg/poe-2/builds";
    public const string ClientLogFoundText = "Client.txt found. Build-stage sync is ready.";
    public const string ClientLogManualText = "Using your chosen Client.txt. Build-stage sync is ready.";
    public const string ClientLogNotFoundText = "Client.txt not found yet. You can point to it manually from your PoE2 install folder.";
    public const string ClientLogCheckFailedText = "Could not check for the Client.txt log right now.";
    public const string ClientLogDisplayFallback = "Not found yet";
    public const string MobalyticsDownloadUnavailableText =
        "Downloading from Mobalytics isn't available right now. Open the build in your browser, save it, then import the file below.";

    private const string EmptyCustomGameMessage = "Enter the name of the game you want to set up.";
    private const string CustomGameCreateFailedMessage = "Couldn't create a profile for that game. Try another name.";
    private const string CustomGameSaveFailedMessage = "Couldn't save your game choice. Try again.";
    private const string EmptyGuidePathMessage = "Choose a guide file to import.";
    private const string EmptyMobalyticsUrlMessage = "Paste a Mobalytics build link first.";
    private const string GuideImportFailedMessage = "Could not import that guide file.";
    private const string MobalyticsBlockedFallbackMessage =
        "Mobalytics blocked the automatic download. Open the build in your browser, save it, then import the file below.";
    private const string MobalyticsFailedFallbackMessage =
        "Could not download that build from Mobalytics. Open the build in your browser and import the saved file instead.";

    private static readonly IReadOnlyList<string> QuickFillSuggestionValues =
    [
        "Elden Ring",
        "Diablo IV",
        "Factorio",
    ];

    private readonly Func<string?> _discoverClientLog;
    private readonly Func<string, CancellationToken, Task<OnboardingGuideImportResult>> _importGuideFileAsync;
    private readonly Func<string, CancellationToken, Task<OnboardingGuideImportResult>> _downloadMobalyticsGuideAsync;
    private readonly Func<string, CancellationToken, Task<string>>? _createCustomGameAsync;
    private readonly Func<OnboardingGameApplyRequest, CancellationToken, Task>? _applySettingsAsync;
    private readonly Action<string> _openExternalUrl;
    private readonly IUiDispatcher _dispatcher;
    private readonly PackImportViewModel? _packImport;
    private readonly Action<string>? _onPackProfileImported;
    private readonly AsyncRelayCommand _downloadMobalyticsCommand;

    private AppConfig? _config;
    private OnboardingGameChoice _selectedChoice = OnboardingGameChoice.Poe2;

    private string _clientLogPath = string.Empty;
    private bool _isClientLogDetected;
    private string _clientLogStatusText = ClientLogNotFoundText;
    private bool _autoStageCopiedItems = true;

    private string _importedGuideTitle = string.Empty;
    private int _importedGuideSectionCount;
    private string _guideStatusText = string.Empty;
    private string _guideErrorText = string.Empty;

    private string _mobalyticsUrl = string.Empty;
    private bool _isDownloadingMobalytics;
    private string _mobalyticsStatusText = string.Empty;
    private string _mobalyticsErrorText = string.Empty;
    private bool _isMobalyticsExpanded;

    private string _customGameName = string.Empty;
    private string _customGameErrorText = string.Empty;
    private string _importedPackProfileKey = string.Empty;
    private string _importedPackGameName = string.Empty;

    public OnboardingGameStepViewModel(
        Func<string?>? discoverClientLog = null,
        Func<string, CancellationToken, Task<OnboardingGuideImportResult>>? importGuideFileAsync = null,
        Func<string, CancellationToken, Task<OnboardingGuideImportResult>>? downloadMobalyticsGuideAsync = null,
        Func<string, CancellationToken, Task<string>>? createCustomGameAsync = null,
        Func<OnboardingGameApplyRequest, CancellationToken, Task>? applySettingsAsync = null,
        Action<string>? openExternalUrl = null,
        IUiDispatcher? dispatcher = null,
        PackImportViewModel? packImport = null,
        Action<string>? onPackProfileImported = null)
    {
        _discoverClientLog = discoverClientLog ?? (() => ClientLogDiscovery.DiscoverClientLog());
        _importGuideFileAsync = importGuideFileAsync ?? DefaultImportGuideFileAsync;
        _downloadMobalyticsGuideAsync = downloadMobalyticsGuideAsync ?? DefaultDownloadMobalyticsGuideAsync;
        _createCustomGameAsync = createCustomGameAsync;
        _applySettingsAsync = applySettingsAsync;
        _openExternalUrl = openExternalUrl ?? DefaultOpenExternalUrl;
        _dispatcher = dispatcher ?? new ImmediateUiDispatcher();
        _packImport = packImport;
        _onPackProfileImported = onPackProfileImported;
        if (_packImport is not null)
        {
            _packImport.PackInstalled += OnPackInstalled;
        }

        OpenPackImportCommand = new RelayCommand(
            () => _packImport?.Open(),
            () => HasPackImport);

        _downloadMobalyticsCommand = new AsyncRelayCommand(
            async () => { await DownloadMobalyticsAsync().ConfigureAwait(true); },
            () => !IsDownloadingMobalytics);

        SelectGameChoiceCommand = new RelayCommand<object>(SelectGameChoiceFromParameter);
        OpenMobalyticsBuildsCommand = new RelayCommand(OpenMobalyticsBuilds);
        PickQuickGameSuggestionCommand = new RelayCommand<string>(PickQuickGameSuggestion);

        RefreshClientLogDetection();
    }

    public IReadOnlyList<string> QuickFillSuggestions => QuickFillSuggestionValues;

    public ICommand SelectGameChoiceCommand { get; }

    public AsyncRelayCommand DownloadMobalyticsCommand => _downloadMobalyticsCommand;

    public ICommand OpenMobalyticsBuildsCommand { get; }

    public ICommand PickQuickGameSuggestionCommand { get; }

    public PackImportViewModel? PackImport => _packImport;

    public bool HasPackImport => _packImport?.IsAvailable == true;

    public RelayCommand OpenPackImportCommand { get; }

    private void OnPackInstalled(Backseat.Core.Packs.InstalledGamePack pack, string profileKey)
    {
        _importedPackProfileKey = (profileKey ?? string.Empty).Trim();
        _importedPackGameName = (pack?.Manifest.Name ?? string.Empty).Trim();
        if (_importedPackGameName.Length > 0)
        {
            CustomGameName = _importedPackGameName;
        }

        if (_importedPackProfileKey.Length > 0)
        {
            _onPackProfileImported?.Invoke(_importedPackProfileKey);
        }
    }

    public OnboardingGameChoice SelectedChoice
    {
        get => _selectedChoice;
        set
        {
            if (SetProperty(ref _selectedChoice, value))
            {
                CustomGameErrorText = string.Empty;
                OnPropertyChanged(nameof(IsPoe2Selected));
                OnPropertyChanged(nameof(IsAnotherGameSelected));
                OnPropertyChanged(nameof(IsGeneralSelected));
                OnPropertyChanged(nameof(SummaryLabel));
            }
        }
    }

    public bool IsPoe2Selected => SelectedChoice == OnboardingGameChoice.Poe2;

    public bool IsAnotherGameSelected => SelectedChoice == OnboardingGameChoice.AnotherGame;

    public bool IsGeneralSelected => SelectedChoice == OnboardingGameChoice.General;

    // PoE2 client log state

    public string ClientLogPath
    {
        get => _clientLogPath;
        set
        {
            _clientLogPath = (value ?? string.Empty).Trim();
            RefreshClientLogDetection();
        }
    }

    public bool IsClientLogDetected
    {
        get => _isClientLogDetected;
        private set
        {
            if (SetProperty(ref _isClientLogDetected, value))
            {
                OnPropertyChanged(nameof(ClientLogDisplayPath));
            }
        }
    }

    public string ClientLogStatusText
    {
        get => _clientLogStatusText;
        private set => SetProperty(ref _clientLogStatusText, value);
    }

    public string ClientLogDisplayPath
    {
        get
        {
            string trimmed = _clientLogPath.Trim();
            return IsClientLogDetected && trimmed.Length > 0 ? trimmed : ClientLogDisplayFallback;
        }
    }

    public bool AutoStageCopiedItems
    {
        get => _autoStageCopiedItems;
        set => SetProperty(ref _autoStageCopiedItems, value);
    }

    // Imported guide state

    public string ImportedGuideTitle
    {
        get => _importedGuideTitle;
        private set
        {
            if (SetProperty(ref _importedGuideTitle, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasImportedGuide));
            }
        }
    }

    public int ImportedGuideSectionCount
    {
        get => _importedGuideSectionCount;
        private set => SetProperty(ref _importedGuideSectionCount, Math.Max(0, value));
    }

    public bool HasImportedGuide => !string.IsNullOrWhiteSpace(ImportedGuideTitle);

    public string GuideStatusText
    {
        get => _guideStatusText;
        private set => SetProperty(ref _guideStatusText, value);
    }

    public string GuideErrorText
    {
        get => _guideErrorText;
        private set => SetProperty(ref _guideErrorText, value);
    }

    // Optional Mobalytics download state

    public string MobalyticsUrl
    {
        get => _mobalyticsUrl;
        set => SetProperty(ref _mobalyticsUrl, value ?? string.Empty);
    }

    public bool IsDownloadingMobalytics
    {
        get => _isDownloadingMobalytics;
        private set
        {
            if (SetProperty(ref _isDownloadingMobalytics, value))
            {
                _downloadMobalyticsCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string MobalyticsStatusText
    {
        get => _mobalyticsStatusText;
        private set => SetProperty(ref _mobalyticsStatusText, value);
    }

    public string MobalyticsErrorText
    {
        get => _mobalyticsErrorText;
        private set => SetProperty(ref _mobalyticsErrorText, value);
    }

    public bool IsMobalyticsExpanded
    {
        get => _isMobalyticsExpanded;
        set => SetProperty(ref _isMobalyticsExpanded, value);
    }

    // Another game state

    public string CustomGameName
    {
        get => _customGameName;
        set
        {
            if (SetProperty(ref _customGameName, value ?? string.Empty))
            {
                if (_importedPackProfileKey.Length > 0
                    && !string.Equals(_customGameName.Trim(), _importedPackGameName, StringComparison.OrdinalIgnoreCase))
                {
                    _importedPackProfileKey = string.Empty;
                    _importedPackGameName = string.Empty;
                }

                if (CustomGameErrorText.Length > 0)
                {
                    CustomGameErrorText = string.Empty;
                }

                OnPropertyChanged(nameof(SummaryLabel));
            }
        }
    }

    public string CustomGameErrorText
    {
        get => _customGameErrorText;
        private set => SetProperty(ref _customGameErrorText, value ?? string.Empty);
    }

    public string SummaryLabel => SelectedChoice switch
    {
        OnboardingGameChoice.Poe2 => "Path of Exile 2",
        OnboardingGameChoice.General => "General Gaming",
        _ => string.IsNullOrWhiteSpace(CustomGameName) ? "Another game" : CustomGameName.Trim(),
    };

    public void RefreshClientLogDetection()
    {
        string manual = _clientLogPath.Trim();
        if (manual.Length > 0)
        {
            SetClientLogState(true, ClientLogManualText);
            return;
        }

        string? discovered;
        try
        {
            discovered = _discoverClientLog();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Onboarding client log discovery failed: {ex.Message}");
            _clientLogPath = string.Empty;
            SetClientLogState(false, ClientLogCheckFailedText);
            return;
        }

        if (!string.IsNullOrWhiteSpace(discovered))
        {
            _clientLogPath = discovered.Trim();
            SetClientLogState(true, ClientLogFoundText);
            return;
        }

        _clientLogPath = string.Empty;
        SetClientLogState(false, ClientLogNotFoundText);
    }

    public void SetClientLogPath(string path)
    {
        string trimmed = (path ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            _clientLogPath = string.Empty;
            RefreshClientLogDetection();
            return;
        }

        _clientLogPath = trimmed;
        SetClientLogState(true, ClientLogManualText);
    }

    public async Task<bool> ImportGuideFileAsync(string filePath, CancellationToken ct = default)
    {
        GuideErrorText = string.Empty;
        string trimmed = (filePath ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            GuideStatusText = string.Empty;
            GuideErrorText = EmptyGuidePathMessage;
            return false;
        }

        GuideStatusText = "Importing guide...";
        try
        {
            OnboardingGuideImportResult? result = await _importGuideFileAsync(trimmed, ct).ConfigureAwait(true);
            if (result is null)
            {
                await RunOnUiAsync(() =>
                {
                    GuideStatusText = string.Empty;
                    GuideErrorText = GuideImportFailedMessage;
                }).ConfigureAwait(true);
                return false;
            }

            await ApplyGuideResultAsync(
                result,
                "Imported",
                "That site blocked the import. Open the guide in your browser, save it, then import it here.",
                GuideImportFailedMessage).ConfigureAwait(true);
            return result.Ok;
        }
        catch (OperationCanceledException)
        {
            await RunOnUiAsync(() =>
            {
                GuideStatusText = string.Empty;
                GuideErrorText = "Guide import cancelled.";
            }).ConfigureAwait(true);
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Onboarding guide import failed: {ex.Message}");
            await RunOnUiAsync(() =>
            {
                GuideStatusText = string.Empty;
                GuideErrorText = GuideImportFailedMessage;
            }).ConfigureAwait(true);
            return false;
        }
    }

    public async Task<bool> DownloadMobalyticsAsync(CancellationToken ct = default)
    {
        MobalyticsErrorText = string.Empty;
        string url = (_mobalyticsUrl ?? string.Empty).Trim();
        if (url.Length == 0)
        {
            MobalyticsStatusText = string.Empty;
            MobalyticsErrorText = EmptyMobalyticsUrlMessage;
            return false;
        }

        if (IsDownloadingMobalytics)
        {
            return false;
        }

        IsDownloadingMobalytics = true;
        MobalyticsStatusText = "Downloading build from Mobalytics...";
        try
        {
            OnboardingGuideImportResult? result = await _downloadMobalyticsGuideAsync(url, ct).ConfigureAwait(true);
            if (result is null)
            {
                await RunOnUiAsync(() =>
                {
                    MobalyticsStatusText = string.Empty;
                    MobalyticsErrorText = MobalyticsFailedFallbackMessage;
                }).ConfigureAwait(true);
                return false;
            }

            if (result.Ok)
            {
                string title = string.IsNullOrWhiteSpace(result.GuideTitle)
                    ? "Mobalytics build"
                    : result.GuideTitle.Trim();
                int sections = Math.Max(0, result.SectionCount);
                await RunOnUiAsync(() =>
                {
                    ImportedGuideTitle = title;
                    ImportedGuideSectionCount = sections;
                    GuideStatusText = FormatImportedStatus("Imported", title, sections);
                    GuideErrorText = string.Empty;
                    MobalyticsStatusText = "Build downloaded and imported.";
                    MobalyticsErrorText = string.Empty;
                }).ConfigureAwait(true);
                return true;
            }

            string fallback = result.BlockedBySite
                ? MobalyticsBlockedFallbackMessage
                : MobalyticsFailedFallbackMessage;
            string message = string.IsNullOrWhiteSpace(result.Message) ? fallback : result.Message.Trim();
            await RunOnUiAsync(() =>
            {
                MobalyticsStatusText = string.Empty;
                MobalyticsErrorText = message;
            }).ConfigureAwait(true);
            return false;
        }
        catch (OperationCanceledException)
        {
            await RunOnUiAsync(() =>
            {
                MobalyticsStatusText = string.Empty;
                MobalyticsErrorText = "Download cancelled.";
            }).ConfigureAwait(true);
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Onboarding Mobalytics download failed: {ex.Message}");
            await RunOnUiAsync(() =>
            {
                MobalyticsStatusText = string.Empty;
                MobalyticsErrorText = MobalyticsFailedFallbackMessage;
            }).ConfigureAwait(true);
            return false;
        }
        finally
        {
            IsDownloadingMobalytics = false;
        }
    }

    public void LoadFromConfig(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;

        string activeKey = (config.ActiveProfileKey ?? string.Empty).Trim();
        if (activeKey.Equals("poe2", StringComparison.OrdinalIgnoreCase))
        {
            SelectedChoice = OnboardingGameChoice.Poe2;
        }
        else if (activeKey.Equals("general", StringComparison.OrdinalIgnoreCase))
        {
            SelectedChoice = OnboardingGameChoice.General;
        }
        else if (activeKey.Length > 0)
        {
            SelectedChoice = OnboardingGameChoice.AnotherGame;
            if (config.Profiles is not null
                && config.Profiles.TryGetValue(activeKey, out GameProfile? profile)
                && profile is not null)
            {
                string displayName = (profile.DisplayName ?? string.Empty).Trim();
                CustomGameName = displayName.Length > 0 ? displayName : activeKey;
            }
            else
            {
                CustomGameName = activeKey;
            }
        }

        AutoStageCopiedItems = config.Poe2?.AutoStageCopiedItems ?? false;
        string configuredLog = (config.Poe2?.ClientLogPath ?? string.Empty).Trim();
        if (configuredLog.Length > 0)
        {
            SetClientLogPath(configuredLog);
        }
        else
        {
            _clientLogPath = string.Empty;
            RefreshClientLogDetection();
        }
    }

    public async Task<bool> ApplyAsync(CancellationToken ct = default)
    {
        OnboardingGameApplyRequest request;
        switch (SelectedChoice)
        {
            case OnboardingGameChoice.Poe2:
                request = new OnboardingGameApplyRequest(
                    Choice: OnboardingGameChoice.Poe2,
                    TargetProfileKey: "poe2",
                    CustomGameName: null,
                    ClientLogPath: string.IsNullOrWhiteSpace(_clientLogPath) ? null : _clientLogPath.Trim(),
                    AutoStageCopiedItems: AutoStageCopiedItems);
                break;

            case OnboardingGameChoice.General:
                request = new OnboardingGameApplyRequest(
                    Choice: OnboardingGameChoice.General,
                    TargetProfileKey: "general",
                    CustomGameName: null,
                    ClientLogPath: null,
                    AutoStageCopiedItems: false);
                break;

            case OnboardingGameChoice.AnotherGame:
                string trimmed = (CustomGameName ?? string.Empty).Trim();
                if (trimmed.Length == 0)
                {
                    CustomGameErrorText = EmptyCustomGameMessage;
                    return false;
                }

                CustomGameErrorText = string.Empty;
                string targetKey;
                if (_importedPackProfileKey.Length > 0
                    && string.Equals(trimmed, _importedPackGameName, StringComparison.OrdinalIgnoreCase))
                {
                    targetKey = _importedPackProfileKey;
                }
                else if (TryFindProfileKeyByName(trimmed, out string existingKey))
                {
                    targetKey = existingKey;
                }
                else if (_createCustomGameAsync is not null)
                {
                    try
                    {
                        string createdKey = await _createCustomGameAsync(trimmed, ct).ConfigureAwait(true);
                        if (string.IsNullOrWhiteSpace(createdKey))
                        {
                            CustomGameErrorText = CustomGameCreateFailedMessage;
                            return false;
                        }

                        targetKey = createdKey.Trim();
                    }
                    catch (OperationCanceledException)
                    {
                        return false;
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        Trace.TraceWarning($"Creating onboarding custom game profile failed: {ex.Message}");
                        CustomGameErrorText = CustomGameCreateFailedMessage;
                        return false;
                    }
                }
                else
                {
                    targetKey = SlugifyGameName(trimmed);
                }

                request = new OnboardingGameApplyRequest(
                    Choice: OnboardingGameChoice.AnotherGame,
                    TargetProfileKey: targetKey,
                    CustomGameName: trimmed,
                    ClientLogPath: null,
                    AutoStageCopiedItems: false);
                break;

            default:
                return false;
        }

        if (_applySettingsAsync is null)
        {
            return true;
        }

        try
        {
            await _applySettingsAsync(request, ct).ConfigureAwait(true);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Applying onboarding game settings failed: {ex.Message}");
            if (SelectedChoice == OnboardingGameChoice.AnotherGame)
            {
                CustomGameErrorText = CustomGameSaveFailedMessage;
            }

            return false;
        }
    }

    private void SelectGameChoiceFromParameter(object? parameter)
    {
        if (parameter is OnboardingGameChoice choice)
        {
            SelectedChoice = choice;
            return;
        }

        if (parameter is string text)
        {
            switch (text.Trim().ToLowerInvariant())
            {
                case "poe2":
                    SelectedChoice = OnboardingGameChoice.Poe2;
                    break;
                case "another":
                    SelectedChoice = OnboardingGameChoice.AnotherGame;
                    break;
                case "general":
                    SelectedChoice = OnboardingGameChoice.General;
                    break;
            }
        }
    }

    private void PickQuickGameSuggestion(string? suggestion)
    {
        string trimmed = (suggestion ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return;
        }

        SelectedChoice = OnboardingGameChoice.AnotherGame;
        CustomGameName = trimmed;
    }

    private void OpenMobalyticsBuilds()
    {
        if (!Uri.TryCreate(MobalyticsBuildsUrl, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return;
        }

        try
        {
            _openExternalUrl(uri.AbsoluteUri);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Could not open external link: {ex.Message}");
        }
    }

    private void SetClientLogState(bool detected, string statusText)
    {
        IsClientLogDetected = detected;
        ClientLogStatusText = statusText;
        OnPropertyChanged(nameof(ClientLogPath));
        OnPropertyChanged(nameof(ClientLogDisplayPath));
    }

    private async Task ApplyGuideResultAsync(
        OnboardingGuideImportResult result,
        string successVerb,
        string blockedFallback,
        string failureFallback)
    {
        await RunOnUiAsync(() =>
        {
            if (result.Ok)
            {
                string title = string.IsNullOrWhiteSpace(result.GuideTitle)
                    ? "Imported guide"
                    : result.GuideTitle.Trim();
                int sections = Math.Max(0, result.SectionCount);
                ImportedGuideTitle = title;
                ImportedGuideSectionCount = sections;
                GuideStatusText = FormatImportedStatus(successVerb, title, sections);
                GuideErrorText = string.Empty;
                return;
            }

            if (result.BlockedBySite)
            {
                GuideStatusText = string.Empty;
                GuideErrorText = string.IsNullOrWhiteSpace(result.Message)
                    ? blockedFallback
                    : result.Message.Trim();
                return;
            }

            GuideStatusText = string.Empty;
            GuideErrorText = string.IsNullOrWhiteSpace(result.Message)
                ? failureFallback
                : result.Message.Trim();
        }).ConfigureAwait(true);
    }

    private bool TryFindProfileKeyByName(string name, out string key)
    {
        key = string.Empty;
        if (_config?.Profiles is null)
        {
            return false;
        }

        foreach (KeyValuePair<string, GameProfile> pair in _config.Profiles)
        {
            GameProfile? profile = pair.Value;
            string displayName = (profile?.DisplayName ?? string.Empty).Trim();
            if (displayName.Length > 0 && string.Equals(displayName, name, StringComparison.OrdinalIgnoreCase))
            {
                string profileKey = (profile?.Key ?? string.Empty).Trim();
                key = profileKey.Length > 0 ? profileKey : pair.Key;
                return key.Length > 0;
            }

            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                key = pair.Key;
                return true;
            }
        }

        return false;
    }

    private Task RunOnUiAsync(Action action)
    {
        if (_dispatcher.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        return _dispatcher.InvokeAsync(action);
    }

    private static string FormatImportedStatus(string verb, string title, int sections)
    {
        return sections > 0
            ? $"{verb} {title} ({sections} sections)"
            : $"{verb} {title}";
    }

    private static string SlugifyGameName(string name)
    {
        var builder = new System.Text.StringBuilder(name.Length);
        bool pendingSeparator = false;
        foreach (char c in name.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c))
            {
                if (pendingSeparator && builder.Length > 0)
                {
                    builder.Append('-');
                }

                pendingSeparator = false;
                builder.Append(c);
            }
            else
            {
                pendingSeparator = true;
            }
        }

        string slug = builder.ToString().Trim('-');
        if (slug.Length > 32)
        {
            slug = slug[..32].TrimEnd('-');
        }

        return slug.Length > 0 ? slug : "custom-game";
    }

    private static async Task<OnboardingGuideImportResult> DefaultImportGuideFileAsync(
        string filePath,
        CancellationToken ct)
    {
        string content;
        try
        {
            content = await File.ReadAllTextAsync(filePath, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (
            ex is IOException
                or UnauthorizedAccessException
                or NotSupportedException
                or ArgumentException)
        {
            return new OnboardingGuideImportResult(
                false,
                null,
                0,
                "Could not read that guide file. Check the path and try again.");
        }

        if (string.IsNullOrWhiteSpace(content))
        {
            return new OnboardingGuideImportResult(false, null, 0, "That guide file is empty.");
        }

        var profile = new GameProfile("poe2", "Path of Exile 2");
        GuideImport imported = BuildGuideImporter.Import(content, null, profile);
        string title = string.IsNullOrWhiteSpace(imported.InferredName)
            ? Path.GetFileNameWithoutExtension(filePath)
            : imported.InferredName.Trim();
        return new OnboardingGuideImportResult(
            true,
            title,
            CountMarkdownSections(imported.Markdown),
            null);
    }

    private static int CountMarkdownSections(string markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return 0;
        }

        int sections = 0;
        foreach (string line in markdown.Split('\n'))
        {
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith("## ", StringComparison.Ordinal)
                || trimmed.StartsWith("# ", StringComparison.Ordinal))
            {
                sections++;
            }
        }

        return sections > 0 ? sections : 1;
    }

    private static Task<OnboardingGuideImportResult> DefaultDownloadMobalyticsGuideAsync(
        string url,
        CancellationToken ct)
    {
        _ = url;
        _ = ct;
        return Task.FromResult(new OnboardingGuideImportResult(
            false,
            null,
            0,
            MobalyticsDownloadUnavailableText));
    }

    private static void DefaultOpenExternalUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Could not open external link: {ex.Message}");
        }
    }
}
