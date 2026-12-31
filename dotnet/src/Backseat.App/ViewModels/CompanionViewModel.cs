using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Input;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Backseat.Core.Llm;
using Backseat.Core.Memory;
using Backseat.Core.Packs;
using Backseat.Core.Profiles;

namespace Backseat.App.ViewModels;

public enum CompanionSubView
{
    Overview,
    Session,
    GameStatus,
    BuildGuide,
    EquippedGear,
    Memory,
    Handoff,
    TrustedLinks,
    PackStatus,
}

public sealed class BuildHighlightViewModel
{
    public string Heading { get; init; } = string.Empty;

    public IReadOnlyList<string> Bullets { get; init; } = [];
}

public sealed class GearRowViewModel
{
    public string Slot { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public string Rarity { get; init; } = string.Empty;

    public string ItemClass { get; init; } = string.Empty;

    public ICommand? OpenCommand { get; init; }

    public string AutomationName => $"Open {Slot} in Gear Locker";

    public string Tooltip => $"Open {Slot} in Gear Locker";
}

/// <summary>
/// Right companion panel for the Live view: PoE2 client status, active build highlights,
/// equipped gear, and a quick session handoff summary.
/// </summary>
public sealed class CompanionViewModel : ObservableObject, IDisposable
{
    public const int MaxFallbackBullets = 4;

    private const string LocalModelUnavailableHint =
        "No local model is available. Start Ollama or LM Studio, then open Settings -> AI & Model to choose a local model.";

    private const int FallbackGearTotal = 17;
    private static readonly Regex UrlRegex = new(
        @"https?://[^\s\)\]>""']+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex MultiSpaceRegex = new(
        @"\s{2,}",
        RegexOptions.Compiled);

    private readonly IUiDispatcher _dispatcher;
    private readonly IProfileDocumentService _profiles;
    private readonly Action? _onNavigateGuides;
    private readonly Action<string>? _onNavigateCharacterGearSlot;
    private readonly Action? _onNavigateCharacterHandoff;
    private readonly IConfigService? _config;
    private readonly ToastService? _toasts;
    private readonly IBuildStageMatcher? _stageMatcher;
    private readonly ILlmModelDiscoveryService? _modelDiscovery;
    private readonly IMemoryService? _memory;
    private readonly Action? _onMemoryMutated;
    private readonly SoulMemoryViewModel _soulMemory;
    private readonly bool _ownsSoulMemory;
    private readonly TrustedResourceLinksStore? _resourceLinksStore;
    private readonly TrustedResourceLinksViewModel _trustedLinks;
    private readonly IGamePackStore? _packStore;
    private readonly PackCompanionViewModel _packCompanion = new();
    private bool _trustedLinksInitialized;
    private readonly RelayCommand _undoLastMemoryCommand;
    private readonly RelayCommand _requestClearHandoffCommand;
    private readonly RelayCommand _confirmClearHandoffCommand;
    private readonly RelayCommand _cancelClearHandoffCommand;
    private readonly HashSet<string> _installedProviders;
    private LlmModelDiscoverySnapshot? _modelDiscoverySnapshot;
    private bool _disposed;

    private int _loadSequence;
    private UiSnapshot? _lastSnapshot;
    private string? _requestedKey;
    private string? _loadedContent;
    private bool _hasSnapshot;
    private bool _isBuildLoading;
    private string? _buildError;
    private string _activeProfileKey = "poe2";
    private string _activeProfileDisplayName = "Profile";
    private string _buildNotesSubtitle = string.Empty;
    private string _gearSummaryText = $"0 of {FallbackGearTotal} saved";
    private string[] _clientSummaryParts = [];
    private string _clientPath = string.Empty;
    private bool _isClientConnected;
    private bool _showClientLog;
    private bool _hasHandoff;
    private bool _isPoe2Profile = true;
    private string _handoffMetaText = string.Empty;
    private string _handoffGoalText = string.Empty;
    private bool _handoffStale;
    private string _handoffReasonLabel = string.Empty;
    private int _handoffTurnsSummarized;
    private CompanionSubView _activeSubView = CompanionSubView.Overview;
    private int _memoryFileCount;
    private int? _undoLastMemoryRev;
    private string _undoLastMemorySummary = string.Empty;
    private bool _isConfirmingClearHandoff;
    private ICommand? _compactCommand;
    private int _turnCount;
    private int _maxTurns;
    private int _autoAtTurns;
    private ContextUsageInfo? _contextUsage;
    private string _activeProvider = LlmProviderCatalog.Agy;
    private string _activeModel = string.Empty;
    private string _activeEffort = string.Empty;
    private string _localModelHint = string.Empty;
    private string _selectedProvider = LlmProviderCatalog.Agy;
    private string _selectedModel = string.Empty;
    private bool _modelSwitchInFlight;
    private int _modelSwitchVersion;
    private bool _providerSwitchInFlight;
    private int _providerSwitchVersion;
    private Task _providerSwitchTask = Task.CompletedTask;
    private Task _modelSwitchTask = Task.CompletedTask;
    private ActiveBuildStageInfo? _activeBuildStage;

    public CompanionViewModel(
        IUiDispatcher dispatcher,
        IProfileDocumentService profiles,
        Action? onNavigateGuides = null,
        Action<string>? onNavigateCharacterGearSlot = null,
        IConfigService? config = null,
        ToastService? toasts = null,
        IBuildStageMatcher? stageMatcher = null,
        ILlmModelDiscoveryService? modelDiscovery = null,
        ICliProviderDetector? providerDetector = null,
        Action? onNavigateCharacterHandoff = null,
        ICommand? compactCommand = null,
        IMemoryService? memory = null,
        SoulMemoryViewModel? soulMemory = null,
        Action? onStartInterview = null,
        Func<bool>? canStartInterview = null,
        Action? onMemoryMutated = null,
        Func<string, CancellationToken, Task<ProfileRecord>>? createQuickGame = null,
        TrustedResourceLinksStore? resourceLinksStore = null,
        Func<string, string, Task>? onResourceLinksSaved = null,
        IGamePackStore? packStore = null,
        SoulStore? soulStore = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(profiles);
        _dispatcher = dispatcher;
        _profiles = profiles;
        _onNavigateGuides = onNavigateGuides;
        _onNavigateCharacterGearSlot = onNavigateCharacterGearSlot;
        _onNavigateCharacterHandoff = onNavigateCharacterHandoff;
        _config = config;
        _toasts = toasts;
        _stageMatcher = stageMatcher;
        _modelDiscovery = modelDiscovery;
        _memory = memory;
        _onMemoryMutated = onMemoryMutated;
        _compactCommand = compactCommand;
        _resourceLinksStore = resourceLinksStore;
        _packStore = packStore;
        _packCompanion.PropertyChanged += OnPackCompanionPropertyChanged;
        _trustedLinks = new TrustedResourceLinksViewModel(
            resourceLinksStore,
            onResourceLinksSaved,
            dispatcher);
        _trustedLinks.PropertyChanged += OnTrustedLinksPropertyChanged;
        _installedProviders = DetectInstalledProviders(providerDetector ?? new CliProviderDetector());
        if (_modelDiscovery is not null)
        {
            _modelDiscovery.ModelsChanged += OnModelsChanged;
        }

        QuickAddGame = new QuickAddGameViewModel(
            dispatcher,
            toasts,
            createQuickGame,
            onAdded: _ => NavigateTo(CompanionSubView.Overview));

        _ownsSoulMemory = soulMemory is null;
        _soulMemory = soulMemory ?? new SoulMemoryViewModel(
            memory,
            () => _activeProfileKey,
            soulStore: soulStore,
            onStartInterview: onStartInterview,
            canStartInterview: () => SupportsMemory && (canStartInterview?.Invoke() ?? true),
            onMemoryMutated: OnCompanionMemoryMutated,
            dispatcher: dispatcher,
            getProfileDisplayName: () => _activeProfileDisplayName);

        _undoLastMemoryCommand = new RelayCommand(
            UndoLastMemory,
            () => SupportsMemory && _memory is not null && _undoLastMemoryRev.HasValue);
        _requestClearHandoffCommand = new RelayCommand(
            RequestClearHandoff,
            () => CanClearHandoff && !_isConfirmingClearHandoff);
        _confirmClearHandoffCommand = new RelayCommand(
            ConfirmClearHandoff,
            () => CanClearHandoff && _isConfirmingClearHandoff);
        _cancelClearHandoffCommand = new RelayCommand(
            CancelClearHandoff,
            () => _isConfirmingClearHandoff);

        RetryBuildNotesCommand = new RelayCommand(RetryBuildNotes);
        OpenGuidesCommand = new RelayCommand(() => _onNavigateGuides?.Invoke());
        OpenGearSlotCommand = new RelayCommand<string>(OpenGearSlot);
        OpenCharacterGearCommand = new RelayCommand(() => _onNavigateCharacterGearSlot?.Invoke(string.Empty));
        OpenCharacterHandoffCommand = new RelayCommand(() => _onNavigateCharacterHandoff?.Invoke());
        NavigateSubViewCommand = new RelayCommand<object?>(OnNavigateSubView);
        NavigateBackCommand = new RelayCommand(
            () => NavigateTo(CompanionSubView.Overview),
            () => _activeSubView != CompanionSubView.Overview);
        BuildNotesLoadTask = Task.CompletedTask;
        foreach (SettingOption option in LlmModelCatalog.ProviderOptions)
        {
            ProviderOptions.Add(option);
        }

        foreach (SettingOption option in LlmModelCatalog.ModelOptions)
        {
            ModelOptions.Add(option);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_modelDiscovery is not null)
        {
            _modelDiscovery.ModelsChanged -= OnModelsChanged;
        }

        _trustedLinks.PropertyChanged -= OnTrustedLinksPropertyChanged;
        _trustedLinks.Dispose();
        _packCompanion.PropertyChanged -= OnPackCompanionPropertyChanged;
        if (_ownsSoulMemory)
        {
            _soulMemory.Dispose();
        }
    }

    private void OnPackCompanionPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName)
            || e.PropertyName is nameof(PackCompanionViewModel.ShowOverviewRow)
                or nameof(PackCompanionViewModel.HasCards)
                or nameof(PackCompanionViewModel.OverviewTitle)
                or nameof(PackCompanionViewModel.IsLogConnected)
                or nameof(PackCompanionViewModel.HasLogWatcher))
        {
            OnPropertyChanged(nameof(ShowPackOverviewRow));
            OnPropertyChanged(nameof(PackOverviewCommand));
            OnPropertyChanged(nameof(SubViewTitle));
        }
    }

    private void OnModelsChanged(object? sender, LlmModelDiscoverySnapshot snapshot)
    {
        if (_disposed || snapshot is null)
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            try
            {
                _dispatcher.BeginInvoke(() => OnModelsChanged(sender, snapshot));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Failed to dispatch model discovery update: {ex}");
            }

            return;
        }

        if (_disposed)
        {
            return;
        }

        string provider = LlmProviderCatalog.NormalizeKey(snapshot.Provider);
        if (!LlmProviderCatalog.IsKnown(provider)
            || !string.Equals(provider, _activeProvider, StringComparison.Ordinal))
        {
            return;
        }

        _modelDiscoverySnapshot = snapshot;
        SyncModelOptions();
        UpdateLocalModelHint();
        OnPropertyChanged(nameof(ModelOptions));
        OnPropertyChanged(nameof(SelectedModelOption));
        OnPropertyChanged(nameof(ModelSwitcherTooltip));
        OnPropertyChanged(nameof(SessionRowValueText));
    }

    public ObservableCollection<BuildHighlightViewModel> BuildHighlights { get; } = [];

    public ObservableCollection<string> ActiveStageHighlights { get; } = [];

    public ObservableCollection<GearRowViewModel> OccupiedGear { get; } = [];

    public ObservableCollection<SettingOption> ProviderOptions { get; } = [];

    public ObservableCollection<SettingOption> ModelOptions { get; } = [];

    public ObservableCollection<MemoryFactLine> MemoryFacts { get; } = [];

    public ObservableCollection<MemoryFileEntry> MemoryFiles { get; } = [];

    public ObservableCollection<string> HandoffCurrentGoals { get; } = [];

    public ObservableCollection<string> HandoffRecentDecisions { get; } = [];

    public ObservableCollection<string> HandoffOpenQuestions { get; } = [];

    public ObservableCollection<string> HandoffActiveWarnings { get; } = [];

    public ICommand RetryBuildNotesCommand { get; }

    public ICommand OpenGuidesCommand { get; }

    public ICommand OpenGearSlotCommand { get; }

    public ICommand OpenCharacterGearCommand { get; }

    public ICommand OpenCharacterHandoffCommand { get; }

    public ICommand NavigateSubViewCommand { get; }

    public ICommand NavigateBackCommand { get; }

    public SoulMemoryViewModel SoulMemory => _soulMemory;

    public TrustedResourceLinksViewModel TrustedLinks => _trustedLinks;

    public PackCompanionViewModel PackCompanion => _packCompanion;

    public bool ShowPackOverviewRow => !ShowClientLog && _packCompanion.ShowOverviewRow;

    public ICommand? PackOverviewCommand => ShowPackOverviewRow && _packCompanion.HasCards
        ? NavigateSubViewCommand
        : null;

    public string TrustedLinksRowValueText =>
        _resourceLinksStore is null
            ? "No sites"
            : _trustedLinks.IsStateless
                ? "Stateless"
                : _trustedLinks.ActiveLinkCount switch
                {
                    <= 0 => "No sites",
                    1 => "1 site",
                    _ => string.Create(CultureInfo.InvariantCulture, $"{_trustedLinks.ActiveLinkCount} sites"),
                };

    public QuickAddGameViewModel QuickAddGame { get; }

    public bool IsStateless => ProfilePolicies.IsStateless(_activeProfileKey);

    public bool SupportsMemory => ProfilePolicies.SupportsMemory(_activeProfileKey);

    public const string StatelessMemoryTitle = "Stateless mode";

    public const string StatelessMemoryCopy =
        "General Gaming does not save notes between sessions. Add a game below to save progress and notes.";

    public ICommand UndoLastMemoryCommand => _undoLastMemoryCommand;

    public ICommand RequestClearHandoffCommand => _requestClearHandoffCommand;

    public ICommand ConfirmClearHandoffCommand => _confirmClearHandoffCommand;

    public ICommand CancelClearHandoffCommand => _cancelClearHandoffCommand;

    public bool CanUndoLastMemory => SupportsMemory && _memory is not null && _undoLastMemoryRev.HasValue;

    public int? UndoLastMemoryRev => _undoLastMemoryRev;

    public string UndoLastMemoryTooltip => string.IsNullOrWhiteSpace(_undoLastMemorySummary)
        ? "Undo last memory change"
        : $"Undo: {_undoLastMemorySummary}";

    public bool CanClearHandoff => _memory is not null && _hasHandoff;

    public bool IsConfirmingClearHandoff
    {
        get => _isConfirmingClearHandoff;
        private set
        {
            if (SetProperty(ref _isConfirmingClearHandoff, value))
            {
                OnPropertyChanged(nameof(ShowClearHandoffButton));
                _requestClearHandoffCommand.NotifyCanExecuteChanged();
                _confirmClearHandoffCommand.NotifyCanExecuteChanged();
                _cancelClearHandoffCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool ShowClearHandoffButton => CanClearHandoff && !_isConfirmingClearHandoff;

    public ICommand? CompactCommand
    {
        get => _compactCommand;
        set
        {
            if (SetProperty(ref _compactCommand, value))
            {
                OnPropertyChanged(nameof(HasCompactCommand));
            }
        }
    }

    public bool HasCompactCommand => _compactCommand is not null;

    public CompanionSubView ActiveSubView
    {
        get => _activeSubView;
        private set
        {
            if (!SetProperty(ref _activeSubView, value))
            {
                return;
            }

            if (_providerPickerRequested && value != CompanionSubView.Session)
            {
                _providerPickerRequested = false;
                OnPropertyChanged(nameof(ShowProviderSwitcher));
            }

            OnPropertyChanged(nameof(IsOverview));
            OnPropertyChanged(nameof(IsSessionSubView));
            OnPropertyChanged(nameof(IsGameStatusSubView));
            OnPropertyChanged(nameof(IsBuildGuideSubView));
            OnPropertyChanged(nameof(IsEquippedGearSubView));
            OnPropertyChanged(nameof(IsMemorySubView));
            OnPropertyChanged(nameof(ShowMemoryPersonalizeButton));
            OnPropertyChanged(nameof(ShowMemoryBrowser));
            OnPropertyChanged(nameof(ShowStatelessMemoryCard));
            OnPropertyChanged(nameof(IsHandoffSubView));
            OnPropertyChanged(nameof(IsTrustedLinksSubView));
            OnPropertyChanged(nameof(IsPackStatusSubView));
            OnPropertyChanged(nameof(SubViewTitle));
            if (NavigateBackCommand is RelayCommand back)
            {
                back.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsOverview => _activeSubView == CompanionSubView.Overview;

    public bool IsSessionSubView => _activeSubView == CompanionSubView.Session;

    public bool IsGameStatusSubView => _activeSubView == CompanionSubView.GameStatus;

    public bool IsBuildGuideSubView => _activeSubView == CompanionSubView.BuildGuide;

    public bool IsEquippedGearSubView => _activeSubView == CompanionSubView.EquippedGear;

    public bool IsMemorySubView => _activeSubView == CompanionSubView.Memory;

    public bool ShowMemoryPersonalizeButton => IsMemorySubView && SupportsMemory;

    public bool ShowMemoryBrowser => IsMemorySubView && SupportsMemory;

    public bool ShowStatelessMemoryCard => IsMemorySubView && IsStateless;

    public bool IsHandoffSubView => _activeSubView == CompanionSubView.Handoff;

    public bool IsTrustedLinksSubView => _activeSubView == CompanionSubView.TrustedLinks;

    public bool IsPackStatusSubView => _activeSubView == CompanionSubView.PackStatus;

    public string SubViewTitle => _activeSubView switch
    {
        CompanionSubView.Session => "Session",
        CompanionSubView.GameStatus => "Path of Exile 2",
        CompanionSubView.BuildGuide => "Build Guide",
        CompanionSubView.EquippedGear => "Equipped Gear",
        CompanionSubView.Memory => "Memory",
        CompanionSubView.Handoff => "Session Handoff",
        CompanionSubView.TrustedLinks => "Trusted Sites",
        CompanionSubView.PackStatus => !string.IsNullOrWhiteSpace(_packCompanion.OverviewTitle)
            ? _packCompanion.OverviewTitle
            : _packCompanion.PackName,
        _ => string.Empty,
    };

    public void NavigateTo(CompanionSubView subView)
    {
        if (subView == CompanionSubView.PackStatus && (!ShowPackOverviewRow || !_packCompanion.HasCards))
        {
            return;
        }

        if (subView != CompanionSubView.Handoff && _isConfirmingClearHandoff)
        {
            IsConfirmingClearHandoff = false;
        }

        ActiveSubView = subView;
        if (subView == CompanionSubView.Memory)
        {
            RefreshUndoLastMemoryState();
            _soulMemory.NotifyInterviewAvailabilityChanged();
        }
    }

    public bool HandleEscape()
    {
        if (_activeSubView == CompanionSubView.Overview)
        {
            return false;
        }

        if (_activeSubView == CompanionSubView.Handoff && _isConfirmingClearHandoff)
        {
            IsConfirmingClearHandoff = false;
            return true;
        }

        if (_activeSubView == CompanionSubView.Memory)
        {
            if (_soulMemory.IsConfirmingDeleteTopic && _soulMemory.CancelDeleteTopicCommand.CanExecute(null))
            {
                _soulMemory.CancelDeleteTopicCommand.Execute(null);
                return true;
            }

            if (_soulMemory.IsCreatingTopic && _soulMemory.CancelCreateTopicCommand.CanExecute(null))
            {
                _soulMemory.CancelCreateTopicCommand.Execute(null);
                return true;
            }

            if (_soulMemory.IsConfirmingResetSoul && _soulMemory.CancelResetSoulCommand.CanExecute(null))
            {
                _soulMemory.CancelResetSoulCommand.Execute(null);
                return true;
            }
        }

        IsConfirmingClearHandoff = false;
        ActiveSubView = CompanionSubView.Overview;
        return true;
    }

    private void OnNavigateSubView(object? parameter)
    {
        if (parameter is CompanionSubView target)
        {
            NavigateTo(target);
            return;
        }

        if (parameter is string text && Enum.TryParse(text, ignoreCase: true, out CompanionSubView parsed))
        {
            NavigateTo(parsed);
        }
    }

    public int InstalledProviderCount => _installedProviders.Count;

    public event Action? ProviderPickerFocusRequested;

    private bool _providerPickerRequested;

    internal void OpenProviderPicker()
    {
        NavigateTo(CompanionSubView.Session);
        _providerPickerRequested = true;
        OnPropertyChanged(nameof(ShowProviderSwitcher));
        ProviderPickerFocusRequested?.Invoke();
    }

    public bool ShowProviderSwitcher
    {
        get
        {
            if (_providerPickerRequested || _installedProviders.Count > 1)
            {
                return true;
            }

            string active = LlmProviderCatalog.NormalizeKey(_activeProvider);
            return !string.Equals(active, LlmProviderCatalog.DefaultProviderKey, StringComparison.Ordinal)
                && !_installedProviders.Contains(active);
        }
    }

    public bool ShowStaleHandoffLink => _hasHandoff && _handoffStale;

    public Task BuildNotesLoadTask { get; private set; }

    public bool HasSnapshot => _hasSnapshot;

    public string ActiveProvider => _activeProvider;

    public string ActiveModel => _activeModel;

    public string ActiveEffort => _activeEffort;

    public string? SelectedProvider
    {
        get => string.IsNullOrEmpty(_selectedProvider) ? _activeProvider : _selectedProvider;
        set
        {
            string next = LlmProviderCatalog.NormalizeKey(value);
            if (!LlmProviderCatalog.IsKnown(next))
            {
                next = _activeProvider;
            }

            if (string.Equals(next, _activeProvider, StringComparison.Ordinal))
            {
                if (!string.Equals(_selectedProvider, _activeProvider, StringComparison.Ordinal))
                {
                    _selectedProvider = _activeProvider;
                    OnPropertyChanged();
                }

                return;
            }

            if (_config is null)
            {
                _selectedProvider = _activeProvider;
                OnPropertyChanged();
                return;
            }

            _selectedProvider = next;
            _providerSwitchInFlight = true;
            int version = ++_providerSwitchVersion;
            OnPropertyChanged();
            _providerSwitchTask = SwitchProviderAsync(next, version);
        }
    }

    internal Task ProviderSwitchCompletion => _providerSwitchTask;

    internal Task ModelSwitchCompletion => _modelSwitchTask;

    public string ProviderSwitcherTooltip => _activeProvider.Length == 0
        ? "Switch Backseat provider live"
        : $"Switch Backseat provider live (active: {LlmModelCatalog.ProviderLabel(_activeProvider)})";

    public string? SelectedModel
    {
        get => string.IsNullOrEmpty(_selectedModel) ? _activeModel : _selectedModel;
        set
        {
            string next = (value ?? string.Empty).Trim();
            if (next.Length == 0)
            {
                if (_modelSwitchInFlight)
                {
                    return;
                }

                if (!string.Equals(_selectedModel, _activeModel, StringComparison.Ordinal))
                {
                    _selectedModel = _activeModel;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(SelectedModelOption));
                }

                return;
            }

            if (string.Equals(next, _activeModel, StringComparison.Ordinal))
            {
                if (_config is null)
                {
                    if (!string.Equals(_selectedModel, _activeModel, StringComparison.Ordinal))
                    {
                        _selectedModel = _activeModel;
                        OnPropertyChanged();
                        OnPropertyChanged(nameof(SelectedModelOption));
                    }

                    return;
                }

                if (_modelSwitchInFlight)
                {
                    _selectedModel = _activeModel;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(SelectedModelOption));
                    int restoreVersion = ++_modelSwitchVersion;
                    _modelSwitchTask = SwitchModelAsync(_activeModel, restoreVersion);
                    return;
                }

                if (!string.Equals(_selectedModel, _activeModel, StringComparison.Ordinal))
                {
                    _selectedModel = _activeModel;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(SelectedModelOption));
                }

                return;
            }

            if (_config is null)
            {
                _selectedModel = _activeModel;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SelectedModelOption));
                return;
            }

            _selectedModel = next;
            _modelSwitchInFlight = true;
            int version = ++_modelSwitchVersion;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedModelOption));
            _modelSwitchTask = SwitchModelAsync(next, version);
        }
    }

    public SettingOption? SelectedModelOption
    {
        get
        {
            string selected = SelectedModel ?? string.Empty;
            foreach (SettingOption option in ModelOptions)
            {
                if (string.Equals(option.Value, selected, StringComparison.Ordinal))
                {
                    return option;
                }
            }

            return null;
        }
        set
        {
            if (value is not null)
            {
                SelectedModel = value.Value;
            }
        }
    }

    public string ModelSwitcherTooltip => _activeModel.Length == 0
        ? "Switch Backseat model live"
        : $"{LlmModelCatalog.LabelFor(_activeProvider, _activeModel, _modelDiscoverySnapshot)} \u00b7 effort: {LlmModelCatalog.EffortLabel(_activeEffort)}";

    public string LocalModelHint => _localModelHint;

    public bool HasLocalModelHint => !string.IsNullOrWhiteSpace(_localModelHint);

    public string ActiveProfileKey
    {
        get => _activeProfileKey;
        private set => SetProperty(ref _activeProfileKey, value);
    }

    public string ActiveProfileDisplayName
    {
        get => _activeProfileDisplayName;
        private set => SetProperty(ref _activeProfileDisplayName, value);
    }

    public string BuildNotesSubtitle
    {
        get => _buildNotesSubtitle;
        private set => SetProperty(ref _buildNotesSubtitle, value);
    }

    public bool IsBuildLoading
    {
        get => _isBuildLoading;
        private set
        {
            if (SetProperty(ref _isBuildLoading, value))
            {
                NotifyBuildState();
            }
        }
    }

    public bool HasBuildError => !string.IsNullOrEmpty(_buildError);

    public string BuildErrorText => _buildError is null
        ? string.Empty
        : $"Could not load build notes. {_buildError}";

    public bool HasBuildHighlights => BuildHighlights.Count > 0;

    public ActiveBuildStageInfo? ActiveBuildStage => _activeBuildStage;

    public bool HasActiveBuildStage => _activeBuildStage is not null;

    public string ActiveStageBadgeText => _activeBuildStage is null
        ? string.Empty
        : $"Current \u00b7 {_activeBuildStage.StageTitle}";

    public string ActiveStageMatchReason => _activeBuildStage?.MatchReason ?? string.Empty;

    public bool HasActiveStageMatchReason => ActiveStageMatchReason.Length > 0;

    public bool HasActiveStageHighlights => ActiveStageHighlights.Count > 0;

    public string NextStageText => _activeBuildStage is null || _activeBuildStage.NextMilestone.Length == 0
        ? string.Empty
        : $"Up next: {_activeBuildStage.NextMilestone}";

    public bool HasNextStage => NextStageText.Length > 0;

    public bool ShowFallbackHighlights => !HasActiveBuildStage && HasBuildHighlights;

    public bool ShowNoSnapshotText => !_hasSnapshot && !_isBuildLoading && !HasBuildError;

    public bool ShowNoBuildHighlights => _hasSnapshot
        && !_isBuildLoading
        && !HasBuildError
        && _loadedContent is not null
        && BuildHighlights.Count == 0
        && !HasActiveBuildStage;

    public bool IsPoe2Profile => _isPoe2Profile;

    public string BuildGuideIntroText => _isPoe2Profile
        ? "Your active leveling or endgame guide. Backseat checks this before answering gem, passive, or gear questions."
        : "Strategy notes for this profile. Backseat checks these before answering questions about your plan or setup.";

    public string BuildGuideRowTooltip => _isPoe2Profile
        ? "Your active leveling or endgame guide that Backseat checks before giving build advice."
        : "Strategy notes that Backseat checks before answering questions about your plan.";

    public string BuildGuideActionLabel => _isPoe2Profile
        ? "Open full guide"
        : "Open profile notes";

    public string BuildGuideActionToolTip => _isPoe2Profile
        ? "Open Build Guide"
        : "Open profile notes";

    public string BuildEmptyText => _isPoe2Profile
        ? "No build notes in this profile. Open Build Guide to add notes."
        : "Strategy notes are not saved in this profile yet. Open profile notes to add notes.";

    public string BuildLoadingText => "Loading build notes...";

    public string BuildNoSnapshotText => "No build notes loaded yet.";

    public string GearSummaryText
    {
        get => _gearSummaryText;
        private set
        {
            if (SetProperty(ref _gearSummaryText, value))
            {
                OnPropertyChanged(nameof(GearRowValueText));
            }
        }
    }

    public string GearRowValueText => IsGearEmpty ? "No gear saved" : GearSummaryText;

    public bool HasGear => OccupiedGear.Count > 0;

    public bool IsGearEmpty => OccupiedGear.Count == 0;

    public string SessionRowValueText
    {
        get
        {
            string turns = MaxTurns > 0
                ? $"{TurnCount}/{MaxTurns}"
                : TurnCount.ToString(CultureInfo.InvariantCulture);
            string model = _activeModel.Length > 0
                ? LlmModelCatalog.LabelFor(_activeProvider, _activeModel, _modelDiscoverySnapshot)
                : LlmModelCatalog.ProviderLabel(_activeProvider);
            return model.Length > 0 ? $"{turns} \u00b7 {model}" : turns;
        }
    }

    public string BuildGuideRowValueText
    {
        get
        {
            if (IsBuildLoading)
            {
                return "Loading...";
            }

            if (HasBuildError)
            {
                return "Error";
            }

            if (_activeBuildStage is not null)
            {
                return _activeBuildStage.StageTitle;
            }

            if (BuildHighlights.Count > 0)
            {
                return BuildHighlights[0].Heading;
            }

            return "No guide";
        }
    }

    public int MemoryFileCount => _memoryFileCount;

    public string MemoryRowValueText => IsStateless
        ? "Stateless"
        : _memoryFileCount switch
        {
            <= 0 => "No notes yet",
            1 => "1 saved note",
            _ => string.Create(CultureInfo.InvariantCulture, $"{_memoryFileCount} saved notes"),
        };

    public bool HasMemoryFacts => MemoryFacts.Count > 0;

    public bool HasMemoryFiles => MemoryFiles.Count > 0;

    public string MemorySummaryText => MemoryFacts.Count == 0
        ? "No saved notes yet."
        : MemoryFacts.Count == 1
            ? "1 key fact"
            : $"{MemoryFacts.Count} key facts";

    public string HandoffRowValueText
    {
        get
        {
            if (!HasHandoff)
            {
                return "Empty";
            }

            if (HandoffStale)
            {
                return "Stale";
            }

            if (_handoffTurnsSummarized > 0)
            {
                return _handoffTurnsSummarized == 1
                    ? "Fresh \u00b7 1 turn"
                    : $"Fresh \u00b7 {_handoffTurnsSummarized} turns";
            }

            return "Fresh";
        }
    }

    public int HandoffTurnsSummarized => _handoffTurnsSummarized;

    public bool HasHandoffCurrentGoals => HandoffCurrentGoals.Count > 0;

    public bool HasHandoffRecentDecisions => HandoffRecentDecisions.Count > 0;

    public bool HasHandoffOpenQuestions => HandoffOpenQuestions.Count > 0;

    public bool HasHandoffActiveWarnings => HandoffActiveWarnings.Count > 0;

    public bool IsHandoffEmpty => !HasHandoff;

    public bool IsHandoffCurrentGoalsEmpty => HandoffCurrentGoals.Count == 0;

    public bool IsHandoffRecentDecisionsEmpty => HandoffRecentDecisions.Count == 0;

    public bool IsHandoffOpenQuestionsEmpty => HandoffOpenQuestions.Count == 0;

    public bool IsHandoffActiveWarningsEmpty => HandoffActiveWarnings.Count == 0;

    public bool ShowClientLog
    {
        get => _showClientLog;
        private set
        {
            if (SetProperty(ref _showClientLog, value))
            {
                OnPropertyChanged(nameof(ShowPackOverviewRow));
                OnPropertyChanged(nameof(PackOverviewCommand));
            }
        }
    }

    public bool IsClientConnected
    {
        get => _isClientConnected;
        private set => SetProperty(ref _isClientConnected, value);
    }

    public string ClientStatusText => _isClientConnected ? "Connected" : "Not connected";

    public string ClientSummaryText => string.Join(" \u00b7 ", _clientSummaryParts);

    public string ClientRowSubtitle => HasClientSummary ? ClientSummaryText : ClientStatusText;

    public string ClientPathText => !string.IsNullOrWhiteSpace(_clientPath)
        ? _clientPath
        : _isClientConnected
            ? "Auto-detect pending"
            : "Not configured";

    public string ZoneDisplayText => string.IsNullOrWhiteSpace(Zone) ? "Unknown" : Zone;

    public string AreaLevelDisplayText => AreaLevel is int areaLevel
        ? areaLevel.ToString(CultureInfo.InvariantCulture)
        : "Unknown";

    public string CharacterDisplayText
    {
        get
        {
            string name = Character.Trim();
            if (name.Length == 0)
            {
                return "Unknown";
            }

            return Level is int level
                ? $"{name} Lv {level.ToString(CultureInfo.InvariantCulture)}"
                : name;
        }
    }

    public string ClientDetailText
    {
        get
        {
            if (!_isClientConnected)
            {
                return string.Empty;
            }

            if (_clientSummaryParts.Length > 0)
            {
                return string.Empty;
            }

            return !string.IsNullOrWhiteSpace(_clientPath) ? _clientPath : "Auto-detect pending";
        }
    }

    public bool HasClientDetail => !string.IsNullOrEmpty(ClientDetailText);

    public bool HasHandoff
    {
        get => _hasHandoff;
        private set
        {
            if (SetProperty(ref _hasHandoff, value))
            {
                OnPropertyChanged(nameof(ShowStaleHandoffLink));
            }
        }
    }

    public string HandoffMetaText
    {
        get => _handoffMetaText;
        private set => SetProperty(ref _handoffMetaText, value);
    }

    public string HandoffGoalText
    {
        get => _handoffGoalText;
        private set => SetProperty(ref _handoffGoalText, value);
    }

    public bool HasHandoffGoal => !string.IsNullOrWhiteSpace(_handoffGoalText);

    public bool HandoffStale
    {
        get => _handoffStale;
        private set
        {
            if (SetProperty(ref _handoffStale, value))
            {
                OnPropertyChanged(nameof(ShowStaleHandoffLink));
            }
        }
    }

    public string HandoffReasonLabel
    {
        get => _handoffReasonLabel;
        private set => SetProperty(ref _handoffReasonLabel, value);
    }

    public void Update(UiSnapshot snapshot)
    {
        ApplySnapshot(snapshot);
    }

    public void ApplySnapshot(UiSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => ApplySnapshot(snapshot));
            return;
        }

        _lastSnapshot = snapshot;
        _hasSnapshot = true;

        string key = string.IsNullOrWhiteSpace(snapshot.ActiveProfile) ? "poe2" : snapshot.ActiveProfile;
        ProfileSummary? profile = snapshot.Profiles?.FirstOrDefault(item =>
            string.Equals(item.Key, key, StringComparison.Ordinal));
        string displayName = !string.IsNullOrWhiteSpace(profile?.DisplayName)
            ? profile.DisplayName
            : !string.IsNullOrWhiteSpace(key)
                ? key
                : "Profile";
        bool profileChanged = !string.Equals(_activeProfileKey, key, StringComparison.Ordinal);
        bool isPoe2Profile = GameCoachingFocusCatalog.IsPoe2(key, displayName, snapshot.Memory?.SchemaKey);
        bool guideCopyChanged = _isPoe2Profile != isPoe2Profile;
        _isPoe2Profile = isPoe2Profile;
        ActiveProfileKey = key;
        ActiveProfileDisplayName = displayName;
        BuildNotesSubtitle = displayName;
        if (profileChanged)
        {
            QuickAddGame.Clear();
        }

        if (!_trustedLinksInitialized || profileChanged)
        {
            _trustedLinksInitialized = true;
            _trustedLinks.LoadForProfile(key, displayName, snapshot.Memory?.SchemaKey);
            OnPropertyChanged(nameof(TrustedLinksRowValueText));
        }

        if (profileChanged || guideCopyChanged)
        {
            OnPropertyChanged(nameof(IsPoe2Profile));
            OnPropertyChanged(nameof(BuildGuideIntroText));
            OnPropertyChanged(nameof(BuildGuideRowTooltip));
            OnPropertyChanged(nameof(BuildGuideActionLabel));
            OnPropertyChanged(nameof(BuildGuideActionToolTip));
            OnPropertyChanged(nameof(BuildEmptyText));
        }

        OnPropertyChanged(nameof(IsStateless));
        OnPropertyChanged(nameof(SupportsMemory));
        OnPropertyChanged(nameof(MemoryRowValueText));
        OnPropertyChanged(nameof(ShowMemoryPersonalizeButton));
        OnPropertyChanged(nameof(ShowMemoryBrowser));
        OnPropertyChanged(nameof(ShowStatelessMemoryCard));
        OnPropertyChanged(nameof(CanUndoLastMemory));
        _undoLastMemoryCommand.NotifyCanExecuteChanged();

        if (!string.Equals(_requestedKey, key, StringComparison.Ordinal))
        {
            StartBuildNotesLoad(key);
        }

        ApplyGear(snapshot);
        ApplyClientLog(snapshot, key);
        if (!ShowClientLog && ActiveSubView is CompanionSubView.GameStatus or CompanionSubView.EquippedGear)
        {
            NavigateTo(CompanionSubView.Overview);
        }

        ApplyPackCompanion(snapshot, profile, displayName);
        ApplyHandoff(snapshot);
        ApplyMemory(snapshot);
        _soulMemory.ApplyMemoryView(snapshot.Memory ?? new MemoryView { Profile = key });
        _soulMemory.NotifyInterviewAvailabilityChanged();
        RefreshUndoLastMemoryState();
        ApplySession(snapshot);
        ApplyModel(snapshot);
        OnPropertyChanged(nameof(HasSnapshot));
        NotifyBuildState();
    }

    private void ApplyModel(UiSnapshot snapshot)
    {
        EngineStatus engine = snapshot.Engine ?? new EngineStatus();
        string provider = LlmProviderCatalog.NormalizeKey(engine.LlmProvider);
        _activeProvider = LlmProviderCatalog.IsKnown(provider)
            ? provider
            : LlmProviderCatalog.DefaultProviderKey;
        _activeModel = (engine.LlmModel ?? string.Empty).Trim();
        _activeEffort = (engine.LlmEffort ?? string.Empty).Trim().ToLowerInvariant();
        _modelDiscoverySnapshot = ResolveModelDiscoverySnapshot(_activeProvider);

        SyncModelOptions();
        UpdateLocalModelHint();

        if (!_modelSwitchInFlight)
        {
            _selectedModel = _activeModel;
        }

        if (!_providerSwitchInFlight)
        {
            _selectedProvider = _activeProvider;
        }

        OnPropertyChanged(nameof(ActiveProvider));
        OnPropertyChanged(nameof(SelectedProvider));
        OnPropertyChanged(nameof(ShowProviderSwitcher));
        OnPropertyChanged(nameof(ProviderSwitcherTooltip));
        OnPropertyChanged(nameof(ActiveModel));
        OnPropertyChanged(nameof(ActiveEffort));
        OnPropertyChanged(nameof(SelectedModel));
        OnPropertyChanged(nameof(SelectedModelOption));
        OnPropertyChanged(nameof(ModelSwitcherTooltip));
        OnPropertyChanged(nameof(SessionRowValueText));
    }

    private LlmModelDiscoverySnapshot? ResolveModelDiscoverySnapshot(string provider)
    {
        if (_modelDiscovery is null)
        {
            return null;
        }

        string key = LlmProviderCatalog.NormalizeKey(provider);
        if (_modelDiscoverySnapshot is { } current
            && string.Equals(LlmProviderCatalog.NormalizeKey(current.Provider), key, StringComparison.Ordinal)
            && current.Models.Count > 0)
        {
            return current;
        }

        LlmModelDiscoverySnapshot? cached = _modelDiscovery.GetCached(key);
        return cached is { Models.Count: > 0 } ? cached : null;
    }

    private void SyncModelOptions()
    {
        IReadOnlyList<SettingOption> catalog =
            LlmModelCatalog.OptionsFor(_activeProvider, _modelDiscoverySnapshot);
        string active = _activeModel;

        SettingOption? existingSynthetic = null;
        for (int index = catalog.Count; index < ModelOptions.Count; index++)
        {
            if (string.Equals(ModelOptions[index].Value, active, StringComparison.Ordinal))
            {
                existingSynthetic = ModelOptions[index];
                break;
            }
        }

        bool baseMatches = ModelOptions.Count >= catalog.Count;
        if (baseMatches)
        {
            for (int index = 0; index < catalog.Count; index++)
            {
                if (!ReferenceEquals(ModelOptions[index], catalog[index]))
                {
                    baseMatches = false;
                    break;
                }
            }
        }

        bool changed = false;
        if (!baseMatches)
        {
            ModelOptions.Clear();
            foreach (SettingOption option in catalog)
            {
                ModelOptions.Add(option);
            }

            changed = true;
        }
        else
        {
            while (ModelOptions.Count > catalog.Count)
            {
                ModelOptions.RemoveAt(ModelOptions.Count - 1);
                changed = true;
            }
        }

        bool activeInCatalog = active.Length > 0
            && catalog.Any(option => string.Equals(option.Value, active, StringComparison.Ordinal));
        if (active.Length == 0 || activeInCatalog)
        {
            if (changed)
            {
                OnPropertyChanged(nameof(ModelOptions));
            }

            return;
        }

        SettingOption synthetic = existingSynthetic ?? new SettingOption(active, active);
        ModelOptions.Add(synthetic);
        OnPropertyChanged(nameof(ModelOptions));
    }

    private async Task SwitchProviderAsync(string provider, int version)
    {
        // Defer out of the TwoWay binding setter so a synchronous PatchAsync failure
        // can roll back the ComboBox target after the binding update completes.
        await Task.Yield();
        string previousProvider = _activeProvider;
        string previousModel = _activeModel;
        string previousEffort = _activeEffort;
        string previousBaseUrl = string.Empty;
        bool baseUrlPatched = false;
        try
        {
            SetLocalModelHint(string.Empty);
            string model = LlmProviderCatalog.ResolveModelAfterProviderSwitch(
                previousProvider,
                provider,
                previousModel,
                keepCustomModel: false);
            string effort = LlmProviderCatalog.ResolveEffortAfterModelSwitch(provider, model, previousEffort);
            bool targetLocal = LlmProviderCatalog.IsLocalProvider(provider);
            string? apiBaseUrlPatch = null;
            if (_config is not null)
            {
                string currentBase = (_config.GetView().Llm.ApiBaseUrl ?? string.Empty).Trim();
                previousBaseUrl = currentBase;
                if (targetLocal)
                {
                    if (currentBase.Length == 0 || !LlmModelCatalog.IsLocalLoopbackBaseUrl(currentBase))
                    {
                        apiBaseUrlPatch = LlmProviderCatalog.LocalDefaultBaseEndpoint;
                        baseUrlPatched = true;
                    }
                }
                else if (LlmModelCatalog.IsLocalLoopbackBaseUrl(currentBase))
                {
                    apiBaseUrlPatch = string.Empty;
                    baseUrlPatched = true;
                }
            }

            ConfigPatchResult result = await _config!.PatchAsync(new ConfigPatch
            {
                Llm = new LlmConfigPatch
                {
                    Provider = provider,
                    Model = model,
                    Effort = effort,
                    ApiBaseUrl = apiBaseUrlPatch,
                },
            }).ConfigureAwait(true);
            if (version != _providerSwitchVersion)
            {
                return;
            }

            string nextProvider = LlmProviderCatalog.NormalizeKey(result.Config.Llm.Provider);
            if (!LlmProviderCatalog.IsKnown(nextProvider))
            {
                nextProvider = provider;
            }

            string nextModel = (result.Config.Llm.Model ?? string.Empty).Trim();
            string nextEffort = (result.Config.Llm.Effort ?? string.Empty).Trim().ToLowerInvariant();
            ApplyProviderSelectionState(nextProvider, nextModel, nextEffort);
            if (targetLocal)
            {
                await ResolveLocalModelAfterProviderSwitchAsync(
                    nextProvider,
                    nextModel,
                    nextEffort,
                    version,
                    previousProvider,
                    previousModel,
                    previousEffort,
                    baseUrlPatched ? previousBaseUrl : null).ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            if (version != _providerSwitchVersion)
            {
                return;
            }

            _selectedProvider = _activeProvider;
            OnPropertyChanged(nameof(SelectedProvider));
            OnPropertyChanged(nameof(ShowProviderSwitcher));
            _toasts?.ShowError($"Could not switch provider: {RelativeTimeFormatter.ErrorText(ex)}");
        }
        finally
        {
            if (version == _providerSwitchVersion)
            {
                _providerSwitchInFlight = false;
                OnPropertyChanged(nameof(SelectedProvider));
                OnPropertyChanged(nameof(ActiveProvider));
                OnPropertyChanged(nameof(ShowProviderSwitcher));
                OnPropertyChanged(nameof(ProviderSwitcherTooltip));
            }
        }
    }

    private async Task ResolveLocalModelAfterProviderSwitchAsync(
        string localProvider,
        string currentModel,
        string currentEffort,
        int version,
        string previousProvider,
        string previousModel,
        string previousEffort,
        string? restoreBaseUrl)
    {
        LlmModelDiscoverySnapshot? snapshot = null;
        if (_modelDiscovery is not null)
        {
            try
            {
                snapshot = await _modelDiscovery
                    .RefreshAsync(LlmProviderCatalog.Local, forceRefresh: true, CancellationToken.None)
                    .ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Local model discovery failed during provider switch: {ex.Message}");
                snapshot = null;
            }
        }

        if (_disposed || version != _providerSwitchVersion)
        {
            return;
        }

        string current = (currentModel ?? string.Empty).Trim();
        string discovered = snapshot?.Models
            .Select(static candidate => (candidate?.Id ?? string.Empty).Trim())
            .FirstOrDefault(static id => id.Length > 0)
            ?? string.Empty;
        bool currentValid = current.Length > 0
            && (snapshot is null
                || (snapshot.Models is { Count: > 0 }
                    && snapshot.Models.Any(candidate => string.Equals(
                        (candidate?.Id ?? string.Empty).Trim(),
                        current,
                        StringComparison.Ordinal))));
        string chosen = currentValid ? current : discovered;

        if (chosen.Length == 0)
        {
            await RollBackLocalProviderAsync(
                version,
                previousProvider,
                previousModel,
                previousEffort,
                restoreBaseUrl).ConfigureAwait(true);
            return;
        }

        if (snapshot is not null)
        {
            _modelDiscoverySnapshot = snapshot;
        }

        if (!string.Equals(chosen, current, StringComparison.Ordinal))
        {
            try
            {
                ConfigPatchResult modelResult = await _config!.PatchAsync(new ConfigPatch
                {
                    Llm = new LlmConfigPatch { Model = chosen },
                }).ConfigureAwait(true);
                if (_disposed || version != _providerSwitchVersion)
                {
                    return;
                }

                string finalProvider = LlmProviderCatalog.NormalizeKey(modelResult.Config.Llm.Provider);
                if (!LlmProviderCatalog.IsKnown(finalProvider))
                {
                    finalProvider = localProvider;
                }

                ApplyProviderSelectionState(
                    finalProvider,
                    (modelResult.Config.Llm.Model ?? chosen).Trim(),
                    (modelResult.Config.Llm.Effort ?? currentEffort).Trim().ToLowerInvariant());
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (_disposed || version != _providerSwitchVersion)
                {
                    return;
                }

                Trace.TraceWarning($"Local model selection failed: {ex.Message}");
                await RollBackLocalProviderAsync(
                    version,
                    previousProvider,
                    previousModel,
                    previousEffort,
                    restoreBaseUrl).ConfigureAwait(true);
                return;
            }
        }
        else
        {
            _modelDiscoverySnapshot = snapshot ?? ResolveModelDiscoverySnapshot(localProvider);
            ApplyProviderSelectionState(localProvider, chosen, currentEffort);
        }

        if (_disposed || version != _providerSwitchVersion)
        {
            return;
        }

        SetLocalModelHint(string.Empty);
    }

    private async Task RollBackLocalProviderAsync(
        int version,
        string previousProvider,
        string previousModel,
        string previousEffort,
        string? restoreBaseUrl)
    {
        if (_config is null)
        {
            return;
        }

        try
        {
            ConfigPatchResult rollback = await _config.PatchAsync(new ConfigPatch
            {
                Llm = new LlmConfigPatch
                {
                    Provider = previousProvider,
                    Model = previousModel,
                    Effort = previousEffort,
                    ApiBaseUrl = restoreBaseUrl,
                },
            }).ConfigureAwait(true);
            if (_disposed || version != _providerSwitchVersion)
            {
                return;
            }

            string backProvider = LlmProviderCatalog.NormalizeKey(rollback.Config.Llm.Provider);
            if (!LlmProviderCatalog.IsKnown(backProvider))
            {
                backProvider = previousProvider;
            }

            ApplyProviderSelectionState(
                backProvider,
                (rollback.Config.Llm.Model ?? previousModel).Trim(),
                (rollback.Config.Llm.Effort ?? previousEffort).Trim().ToLowerInvariant());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_disposed || version != _providerSwitchVersion)
            {
                return;
            }

            Trace.TraceWarning($"Local provider rollback failed: {ex.Message}");
            ApplyProviderSelectionState(previousProvider, previousModel, previousEffort);
        }

        if (_disposed || version != _providerSwitchVersion)
        {
            return;
        }

        SetLocalModelHint(LocalModelUnavailableHint);
    }

    private void ApplyProviderSelectionState(string provider, string model, string effort)
    {
        _activeProvider = provider;
        _activeModel = (model ?? string.Empty).Trim();
        _activeEffort = (effort ?? string.Empty).Trim().ToLowerInvariant();
        _modelDiscoverySnapshot = ResolveModelDiscoverySnapshot(_activeProvider);
        SyncModelOptions();
        UpdateLocalModelHint();
        _selectedProvider = _activeProvider;
        _selectedModel = _activeModel;
        OnPropertyChanged(nameof(ActiveProvider));
        OnPropertyChanged(nameof(SelectedProvider));
        OnPropertyChanged(nameof(ShowProviderSwitcher));
        OnPropertyChanged(nameof(ProviderSwitcherTooltip));
        OnPropertyChanged(nameof(ActiveModel));
        OnPropertyChanged(nameof(ActiveEffort));
        OnPropertyChanged(nameof(SelectedModel));
        OnPropertyChanged(nameof(SelectedModelOption));
        OnPropertyChanged(nameof(ModelOptions));
        OnPropertyChanged(nameof(ModelSwitcherTooltip));
        OnPropertyChanged(nameof(SessionRowValueText));
    }

    private void SetLocalModelHint(string text)
    {
        string next = (text ?? string.Empty).Trim();
        if (string.Equals(_localModelHint, next, StringComparison.Ordinal))
        {
            return;
        }

        _localModelHint = next;
        OnPropertyChanged(nameof(LocalModelHint));
        OnPropertyChanged(nameof(HasLocalModelHint));
    }

    private void UpdateLocalModelHint()
    {
        if (!LlmProviderCatalog.IsLocalProvider(_activeProvider))
        {
            SetLocalModelHint(string.Empty);
            return;
        }

        LlmModelDiscoverySnapshot? snapshot = _modelDiscoverySnapshot
            ?? _modelDiscovery?.GetCached(LlmProviderCatalog.Local);
        bool unavailable = snapshot is null
            || snapshot.Models is not { Count: > 0 }
            || !string.IsNullOrWhiteSpace(snapshot.Error);
        SetLocalModelHint(unavailable ? LocalModelUnavailableHint : string.Empty);
    }

    private async Task SwitchModelAsync(string model, int version)
    {
        // Defer out of the TwoWay binding setter so a synchronous PatchAsync failure
        // can roll back the ComboBox target after the binding update completes.
        await Task.Yield();
        try
        {
            bool agySuffix = string.Equals(
                    LlmProviderCatalog.NormalizeKey(_activeProvider),
                    LlmProviderCatalog.Agy,
                    StringComparison.Ordinal)
                && LlmModelCatalog.HasEffortSuffix(model);
            string? effort = agySuffix && _activeEffort.Length > 0
                ? string.Empty
                : null;
            ConfigPatchResult result = await _config!.PatchAsync(new ConfigPatch
            {
                Llm = new LlmConfigPatch { Model = model, Effort = effort },
            }).ConfigureAwait(true);
            if (version != _modelSwitchVersion)
            {
                return;
            }

            _activeModel = (result.Config.Llm.Model ?? string.Empty).Trim();
            _activeEffort = (result.Config.Llm.Effort ?? string.Empty).Trim().ToLowerInvariant();
            _modelDiscoverySnapshot = ResolveModelDiscoverySnapshot(_activeProvider);
            SyncModelOptions();
            _selectedModel = _activeModel;
        }
        catch (Exception ex)
        {
            if (version != _modelSwitchVersion)
            {
                return;
            }

            _selectedModel = _activeModel;
            _toasts?.ShowError($"Could not switch model: {RelativeTimeFormatter.ErrorText(ex)}");
        }
        finally
        {
            if (version == _modelSwitchVersion)
            {
                _modelSwitchInFlight = false;
                OnPropertyChanged(nameof(ActiveModel));
                OnPropertyChanged(nameof(ActiveEffort));
                OnPropertyChanged(nameof(SelectedModel));
                OnPropertyChanged(nameof(SelectedModelOption));
                OnPropertyChanged(nameof(ModelSwitcherTooltip));
                OnPropertyChanged(nameof(SessionRowValueText));
            }
        }
    }

    public int TurnCount
    {
        get => _turnCount;
        private set
        {
            if (SetProperty(ref _turnCount, value))
            {
                OnPropertyChanged(nameof(SessionTurnsText));
                OnPropertyChanged(nameof(SessionRowValueText));
            }
        }
    }

    public int MaxTurns
    {
        get => _maxTurns;
        private set
        {
            if (SetProperty(ref _maxTurns, value))
            {
                OnPropertyChanged(nameof(SessionTurnsText));
                OnPropertyChanged(nameof(SessionRowValueText));
                OnPropertyChanged(nameof(SessionIntroText));
            }
        }
    }

    public int AutoAtTurns
    {
        get => _autoAtTurns;
        private set
        {
            if (SetProperty(ref _autoAtTurns, value))
            {
                OnPropertyChanged(nameof(SessionIntroText));
            }
        }
    }

    public ContextUsageInfo? ContextUsage
    {
        get => _contextUsage;
        private set
        {
            if (SetProperty(ref _contextUsage, value))
            {
                NotifyContextUsageDerived();
            }
        }
    }

    public string SessionTurnsText => MaxTurns > 0 ? $"{TurnCount} / {MaxTurns} turns" : $"{TurnCount} turns";

    public string SessionIntroText => AutoAtTurns > 0
        ? $"Your active chat with Backseat. After {AutoAtTurns} turns (or when you click Compact), Backseat summarizes older messages so replies stay fast."
        : MaxTurns > 0
            ? $"Your active chat with Backseat. After {MaxTurns} turns, Backseat starts a fresh chat. You can also click Compact to summarize manually."
            : "Your active chat with Backseat. Start a fresh chat anytime, or click Compact to summarize older messages.";

    public bool HasContextUsage => ContextUsage is not null;

    public string ContextUsageText => ContextUsageFormatter.FormatCompanion(ContextUsage);

    public string ContextUsageTooltip => ContextUsageFormatter.FormatTooltip(ContextUsage);

    public double ContextUsagePercent => ContextUsageFormatter.Percent(ContextUsage);

    public bool ShowContextUsageBar => ContextUsage?.ContextWindowTokens is > 0;

    public ContextUsageBand ContextUsageBand => ContextUsageFormatter.Band(ContextUsage);

    private void ApplySession(UiSnapshot snapshot)
    {
        TurnCount = snapshot.TurnCount;
        MaxTurns = snapshot.MaxTurns;
        AutoAtTurns = snapshot.Compaction?.AutoAtTurns ?? 0;
        ContextUsage = snapshot.ContextUsage;
    }

    public void UpdateSession(int turnCount, int maxTurns)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => UpdateSession(turnCount, maxTurns));
            return;
        }

        TurnCount = turnCount;
        MaxTurns = maxTurns;
        if (_lastSnapshot is not null)
        {
            _lastSnapshot = _lastSnapshot with { TurnCount = turnCount, MaxTurns = maxTurns };
        }
    }

    private void NotifyContextUsageDerived()
    {
        OnPropertyChanged(nameof(HasContextUsage));
        OnPropertyChanged(nameof(ContextUsageText));
        OnPropertyChanged(nameof(ContextUsageTooltip));
        OnPropertyChanged(nameof(ContextUsagePercent));
        OnPropertyChanged(nameof(ShowContextUsageBar));
        OnPropertyChanged(nameof(ContextUsageBand));
    }

    public void OpenGearSlot(string? slot)
    {
        if (string.IsNullOrWhiteSpace(slot))
        {
            return;
        }

        _onNavigateCharacterGearSlot?.Invoke(slot);
    }

    public void RetryBuildNotes()
    {
        string? key = _requestedKey ?? _lastSnapshot?.ActiveProfile;
        if (string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        StartBuildNotesLoad(key);
    }

    private void StartBuildNotesLoad(string key)
    {
        _requestedKey = key;
        int sequence = ++_loadSequence;
        _loadedContent = null;
        _buildError = null;
        BuildHighlights.Clear();
        ClearActiveBuildStage();
        IsBuildLoading = true;
        OnPropertyChanged(nameof(HasBuildHighlights));
        NotifyBuildState();
        BuildNotesLoadTask = LoadBuildNotesAsync(key, sequence);
    }

    private async Task LoadBuildNotesAsync(string key, int sequence)
    {
        try
        {
            ProfileDocument document = await _profiles.GetAsync(key).ConfigureAwait(false);
            await _dispatcher.InvokeAsync(() =>
            {
                if (sequence != _loadSequence || !string.Equals(_requestedKey, key, StringComparison.Ordinal))
                {
                    return;
                }

                _loadedContent = document.Content ?? string.Empty;
                _buildError = null;
                BuildHighlights.Clear();
                foreach (BuildHighlightViewModel highlight in ParseFallbackHighlights(_loadedContent))
                {
                    BuildHighlights.Add(highlight);
                }

                RefreshActiveBuildStage();
                IsBuildLoading = false;
                OnPropertyChanged(nameof(HasBuildHighlights));
                NotifyBuildState();
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            string message = RelativeTimeFormatter.ErrorText(ex);
            await _dispatcher.InvokeAsync(() =>
            {
                if (sequence != _loadSequence || !string.Equals(_requestedKey, key, StringComparison.Ordinal))
                {
                    return;
                }

                _loadedContent = null;
                _buildError = message;
                BuildHighlights.Clear();
                ClearActiveBuildStage();
                IsBuildLoading = false;
                OnPropertyChanged(nameof(HasBuildHighlights));
                NotifyBuildState();
            }).ConfigureAwait(false);
        }
    }

    public void UpdateClientLog(ClientLogState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => UpdateClientLog(state));
            return;
        }

        string activeKey = _lastSnapshot?.ActiveProfile ?? _activeProfileKey;
        _lastSnapshot = _lastSnapshot is null
            ? new UiSnapshot { ClientLog = state }
            : _lastSnapshot with { ClientLog = state };
        ApplyClientLogState(state, activeKey);
    }

    public void UpdateGearSlots(IReadOnlyList<GearSlotInfo> slots)
    {
        ArgumentNullException.ThrowIfNull(slots);
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => UpdateGearSlots(slots));
            return;
        }

        _lastSnapshot = _lastSnapshot is null
            ? new UiSnapshot { GearSlots = slots }
            : _lastSnapshot with { GearSlots = slots };
        ApplyGearSlots(slots);
    }

    private void ApplyGear(UiSnapshot snapshot)
    {
        ApplyGearSlots(snapshot.GearSlots ?? []);
    }

    private void ApplyGearSlots(IReadOnlyList<GearSlotInfo> slots)
    {
        var occupied = slots.Where(slot => slot.Occupied).ToList();
        bool same = occupied.Count == OccupiedGear.Count;
        if (same)
        {
            for (int index = 0; index < occupied.Count; index++)
            {
                GearSlotInfo source = occupied[index];
                GearRowViewModel current = OccupiedGear[index];
                string slotName = source.Slot ?? string.Empty;
                string name = string.IsNullOrWhiteSpace(source.Name) ? slotName : source.Name;
                if (!string.Equals(current.Slot, slotName, StringComparison.Ordinal)
                    || !string.Equals(current.Name, name, StringComparison.Ordinal)
                    || !string.Equals(current.Rarity, source.Rarity ?? string.Empty, StringComparison.Ordinal)
                    || !string.Equals(current.ItemClass, source.ItemClass ?? string.Empty, StringComparison.Ordinal))
                {
                    same = false;
                    break;
                }
            }
        }

        if (!same)
        {
            OccupiedGear.Clear();
            foreach (GearSlotInfo slot in occupied)
            {
                string slotName = slot.Slot ?? string.Empty;
                OccupiedGear.Add(new GearRowViewModel
                {
                    Slot = slotName,
                    Name = string.IsNullOrWhiteSpace(slot.Name) ? slotName : slot.Name,
                    Rarity = slot.Rarity ?? string.Empty,
                    ItemClass = slot.ItemClass ?? string.Empty,
                    OpenCommand = new RelayCommand(() => OpenGearSlot(slotName)),
                });
            }
        }

        int total = slots.Count > 0 ? slots.Count : FallbackGearTotal;
        GearSummaryText = $"{occupied.Count} of {total} saved";
        OnPropertyChanged(nameof(HasGear));
        OnPropertyChanged(nameof(IsGearEmpty));
        OnPropertyChanged(nameof(GearRowValueText));
    }

    public void UpdatePackLiveState(PackLiveState? state)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => UpdatePackLiveState(state));
            return;
        }

        if (_lastSnapshot is not null)
        {
            _lastSnapshot = _lastSnapshot with { PackLiveState = state };
        }

        _packCompanion.UpdateLiveState(state);
        if (_activeSubView == CompanionSubView.PackStatus && (!ShowPackOverviewRow || !_packCompanion.HasCards))
        {
            ActiveSubView = CompanionSubView.Overview;
        }

        OnPropertyChanged(nameof(ShowPackOverviewRow));
        OnPropertyChanged(nameof(PackOverviewCommand));
    }

    public void UpdatePackStaging(StagingState? staging)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => UpdatePackStaging(staging));
            return;
        }

        _packCompanion.UpdateStaging(staging);
    }

    private void ApplyPackCompanion(UiSnapshot snapshot, ProfileSummary? profile, string displayName)
    {
        string packId = (profile?.PackId ?? string.Empty).Trim();
        if (_packStore is null
            || packId.Length == 0
            || !_packStore.TryGetInstalled(packId, out InstalledGamePack? pack))
        {
            _packCompanion.Clear();
            if (_activeSubView == CompanionSubView.PackStatus)
            {
                ActiveSubView = CompanionSubView.Overview;
            }

            OnPropertyChanged(nameof(ShowPackOverviewRow));
            OnPropertyChanged(nameof(PackOverviewCommand));
            return;
        }

        _packCompanion.Update(pack, snapshot.PackLiveState, snapshot.Staging, displayName);
        if (_activeSubView == CompanionSubView.PackStatus && (!ShowPackOverviewRow || !_packCompanion.HasCards))
        {
            ActiveSubView = CompanionSubView.Overview;
        }

        OnPropertyChanged(nameof(ShowPackOverviewRow));
        OnPropertyChanged(nameof(PackOverviewCommand));
    }

    private void ApplyClientLog(UiSnapshot snapshot, string activeKey)
    {
        ApplyClientLogState(snapshot.ClientLog ?? new ClientLogState(), activeKey);
    }

    private void ApplyClientLogState(ClientLogState log, string activeKey)
    {
        ShowClientLog = string.Equals(activeKey, "poe2", StringComparison.OrdinalIgnoreCase);
        IsClientConnected = log.Connected;
        _clientPath = log.Path ?? string.Empty;
        var parts = new List<string>(4);
        if (!string.IsNullOrWhiteSpace(log.Zone))
        {
            parts.Add(log.Zone.Trim());
        }

        if (log.AreaLevel is int areaLevel)
        {
            parts.Add($"Area {areaLevel.ToString(CultureInfo.InvariantCulture)}");
        }

        string character = log.Character?.Trim() ?? string.Empty;
        if (character.Length > 0)
        {
            string characterPart = log.Level is int level
                ? $"{character} Lv {level.ToString(CultureInfo.InvariantCulture)}"
                : character;
            parts.Add(characterPart);
        }

        _clientSummaryParts = [.. parts];
        OnPropertyChanged(nameof(ClientStatusText));
        OnPropertyChanged(nameof(ClientSummaryText));
        OnPropertyChanged(nameof(ClientRowSubtitle));
        OnPropertyChanged(nameof(HasClientSummary));
        OnPropertyChanged(nameof(ClientDetailText));
        OnPropertyChanged(nameof(ClientPathText));
        OnPropertyChanged(nameof(HasClientDetail));
        OnPropertyChanged(nameof(Zone));
        OnPropertyChanged(nameof(ZoneDisplayText));
        OnPropertyChanged(nameof(AreaLevel));
        OnPropertyChanged(nameof(AreaLevelDisplayText));
        OnPropertyChanged(nameof(Character));
        OnPropertyChanged(nameof(CharacterDisplayText));
        OnPropertyChanged(nameof(Level));
        RefreshActiveBuildStage();
    }

    private void ApplyMemory(UiSnapshot snapshot)
    {
        MemoryView? memory = snapshot.Memory;
        IReadOnlyList<MemoryFactLine> facts = memory?.MemoryFacts ?? [];
        IReadOnlyList<MemoryFileEntry> files = memory?.MemoryFiles ?? [];

        bool factsSame = facts.Count == MemoryFacts.Count;
        if (factsSame)
        {
            for (int i = 0; i < facts.Count; i++)
            {
                if (!Equals(facts[i], MemoryFacts[i]))
                {
                    factsSame = false;
                    break;
                }
            }
        }

        if (!factsSame)
        {
            MemoryFacts.Clear();
            foreach (MemoryFactLine fact in facts)
            {
                MemoryFacts.Add(fact);
            }
        }

        bool filesSame = files.Count == MemoryFiles.Count;
        if (filesSame)
        {
            for (int i = 0; i < files.Count; i++)
            {
                if (!Equals(files[i], MemoryFiles[i]))
                {
                    filesSame = false;
                    break;
                }
            }
        }

        if (!filesSame)
        {
            MemoryFiles.Clear();
            foreach (MemoryFileEntry file in files)
            {
                MemoryFiles.Add(file);
            }
        }

        int count = files.Count > 0 ? files.Count : (facts.Count > 0 ? 1 : 0);
        if (_memoryFileCount != count)
        {
            _memoryFileCount = count;
            OnPropertyChanged(nameof(MemoryFileCount));
            OnPropertyChanged(nameof(MemoryRowValueText));
        }

        OnPropertyChanged(nameof(HasMemoryFacts));
        OnPropertyChanged(nameof(HasMemoryFiles));
        OnPropertyChanged(nameof(MemorySummaryText));
    }

    private void OnTrustedLinksPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName)
            || string.Equals(e.PropertyName, nameof(TrustedResourceLinksViewModel.ActiveLinkCount), StringComparison.Ordinal)
            || string.Equals(e.PropertyName, nameof(TrustedResourceLinksViewModel.SummaryText), StringComparison.Ordinal)
            || string.Equals(e.PropertyName, nameof(TrustedResourceLinksViewModel.IsStateless), StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(TrustedLinksRowValueText));
        }
    }

    private void OnCompanionMemoryMutated()
    {
        if (_memoryFileCount != _soulMemory.MemoryFileCount)
        {
            _memoryFileCount = _soulMemory.MemoryFileCount;
            OnPropertyChanged(nameof(MemoryFileCount));
            OnPropertyChanged(nameof(MemoryRowValueText));
        }

        RefreshUndoLastMemoryState();
        _onMemoryMutated?.Invoke();
    }

    public void RefreshUndoLastMemoryState()
    {
        int? nextRev = null;
        string nextSummary = string.Empty;
        if (SupportsMemory && _memory is not null && !string.IsNullOrWhiteSpace(_activeProfileKey))
        {
            try
            {
                IReadOnlyList<MemoryHistoryEntry> entries = _memory.History(_activeProfileKey, 20);
                foreach (MemoryHistoryEntry entry in entries)
                {
                    if (!entry.Undoable || entry.Undone || entry.Undoes.HasValue)
                    {
                        continue;
                    }

                    if (entry.Kinds.Any(IsMemoryChangeKind))
                    {
                        nextRev = entry.Rev;
                        nextSummary = entry.Summary ?? string.Empty;
                        break;
                    }
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Could not read memory history for undo state: {ex.Message}");
            }
        }

        bool changed = _undoLastMemoryRev != nextRev
            || !string.Equals(_undoLastMemorySummary, nextSummary, StringComparison.Ordinal);
        _undoLastMemoryRev = nextRev;
        _undoLastMemorySummary = nextSummary;
        if (changed)
        {
            OnPropertyChanged(nameof(UndoLastMemoryRev));
            OnPropertyChanged(nameof(CanUndoLastMemory));
            OnPropertyChanged(nameof(UndoLastMemoryTooltip));
            _undoLastMemoryCommand.NotifyCanExecuteChanged();
        }
    }

    private void UndoLastMemory()
    {
        if (_memory is null || !_undoLastMemoryRev.HasValue)
        {
            return;
        }

        int rev = _undoLastMemoryRev.Value;
        try
        {
            ApplyResult result = _memory.Undo(_activeProfileKey, rev, MemoryOrigin.Undo);
            try
            {
                MemoryView refreshed = _memory.View(_activeProfileKey);
                if (refreshed is not null)
                {
                    _soulMemory.ApplyMemoryView(refreshed);
                    if (_lastSnapshot is not null)
                    {
                        _lastSnapshot = _lastSnapshot with { Memory = refreshed };
                    }

                    ApplyMemory(_lastSnapshot ?? new UiSnapshot { Memory = refreshed });
                }
            }
            catch (Exception refreshEx) when (refreshEx is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Could not refresh memory view after undo: {refreshEx.Message}");
            }

            if (_memoryFileCount != _soulMemory.MemoryFileCount)
            {
                _memoryFileCount = _soulMemory.MemoryFileCount;
                OnPropertyChanged(nameof(MemoryFileCount));
                OnPropertyChanged(nameof(MemoryRowValueText));
            }

            RefreshUndoLastMemoryState();
            _onMemoryMutated?.Invoke();
            string message = string.IsNullOrWhiteSpace(result.Summary) ? "Undid memory change" : result.Summary;
            _toasts?.ShowSuccess(message);
        }
        catch (Exception ex)
        {
            _toasts?.ShowError($"Could not undo memory change: {RelativeTimeFormatter.ErrorText(ex)}");
        }
    }

    private void RequestClearHandoff()
    {
        if (!CanClearHandoff)
        {
            return;
        }

        IsConfirmingClearHandoff = true;
    }

    private void CancelClearHandoff()
    {
        IsConfirmingClearHandoff = false;
    }

    private void ConfirmClearHandoff()
    {
        if (_memory is null || !_hasHandoff)
        {
            IsConfirmingClearHandoff = false;
            return;
        }

        try
        {
            _memory.ClearHandoff(_activeProfileKey, MemoryOrigin.Ui);
            IsConfirmingClearHandoff = false;
            if (_lastSnapshot is not null)
            {
                _lastSnapshot = _lastSnapshot with { Handoff = null };
            }

            ApplyHandoff(new UiSnapshot { Handoff = null });
            _onMemoryMutated?.Invoke();
            _toasts?.ShowSuccess("Cleared session handoff");
        }
        catch (Exception ex)
        {
            IsConfirmingClearHandoff = false;
            _toasts?.ShowError($"Could not clear handoff: {RelativeTimeFormatter.ErrorText(ex)}");
        }
    }

    private static bool IsMemoryChangeKind(ChangeKind kind) =>
        kind is ChangeKind.Memory or ChangeKind.MemoryTopic or ChangeKind.MemoryJournal;

    private void ApplyHandoff(UiSnapshot snapshot)
    {
        HandoffInfo? handoff = snapshot.Handoff;
        HasHandoff = handoff is not null;
        if (handoff is null)
        {
            IsConfirmingClearHandoff = false;
            HandoffMetaText = string.Empty;
            HandoffGoalText = string.Empty;
            HandoffReasonLabel = string.Empty;
            HandoffStale = false;
            _handoffTurnsSummarized = 0;
            SyncStringCollection(HandoffCurrentGoals, []);
            SyncStringCollection(HandoffRecentDecisions, []);
            SyncStringCollection(HandoffOpenQuestions, []);
            SyncStringCollection(HandoffActiveWarnings, []);
            NotifyHandoffDerived();
            return;
        }

        string reason = ReasonLabel(handoff.Reason);
        HandoffReasonLabel = reason;
        HandoffStale = handoff.Stale;
        _handoffTurnsSummarized = handoff.TurnsSummarized;
        string created = RelativeTimeFormatter.FormatTimestamp(handoff.CreatedAt);
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(created))
        {
            parts.Add($"Created {created} UTC");
        }

        if (handoff.TurnsSummarized > 0)
        {
            parts.Add(handoff.TurnsSummarized == 1 ? "after 1 turn" : $"after {handoff.TurnsSummarized} turns");
        }

        if (!string.IsNullOrWhiteSpace(reason))
        {
            parts.Add(reason);
        }

        HandoffMetaText = string.Join(" \u00b7 ", parts);
        HandoffGoalText = handoff.CurrentGoal?.FirstOrDefault(goal => !string.IsNullOrWhiteSpace(goal)) ?? string.Empty;
        SyncStringCollection(HandoffCurrentGoals, handoff.CurrentGoal);
        SyncStringCollection(HandoffRecentDecisions, handoff.RecentDecisions);
        SyncStringCollection(HandoffOpenQuestions, handoff.OpenQuestions);
        SyncStringCollection(HandoffActiveWarnings, handoff.ActiveWarnings);
        NotifyHandoffDerived();
    }

    private void NotifyHandoffDerived()
    {
        OnPropertyChanged(nameof(HasHandoffGoal));
        OnPropertyChanged(nameof(ShowStaleHandoffLink));
        OnPropertyChanged(nameof(HandoffTurnsSummarized));
        OnPropertyChanged(nameof(HandoffRowValueText));
        OnPropertyChanged(nameof(HasHandoffCurrentGoals));
        OnPropertyChanged(nameof(HasHandoffRecentDecisions));
        OnPropertyChanged(nameof(HasHandoffOpenQuestions));
        OnPropertyChanged(nameof(HasHandoffActiveWarnings));
        OnPropertyChanged(nameof(IsHandoffEmpty));
        OnPropertyChanged(nameof(IsHandoffCurrentGoalsEmpty));
        OnPropertyChanged(nameof(IsHandoffRecentDecisionsEmpty));
        OnPropertyChanged(nameof(IsHandoffOpenQuestionsEmpty));
        OnPropertyChanged(nameof(IsHandoffActiveWarningsEmpty));
        OnPropertyChanged(nameof(CanClearHandoff));
        OnPropertyChanged(nameof(ShowClearHandoffButton));
        _requestClearHandoffCommand.NotifyCanExecuteChanged();
        _confirmClearHandoffCommand.NotifyCanExecuteChanged();
        _cancelClearHandoffCommand.NotifyCanExecuteChanged();
    }

    private static void SyncStringCollection(ObservableCollection<string> target, IReadOnlyList<string>? source)
    {
        var items = source is null
            ? []
            : source.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList();
        bool same = items.Count == target.Count;
        if (same)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (!string.Equals(items[i], target[i], StringComparison.Ordinal))
                {
                    same = false;
                    break;
                }
            }
        }

        if (same)
        {
            return;
        }

        target.Clear();
        foreach (string item in items)
        {
            target.Add(item);
        }
    }

    public bool HasClientSummary => _clientSummaryParts.Length > 0;

    public string Zone => _lastSnapshot?.ClientLog?.Zone ?? string.Empty;

    public int? AreaLevel => _lastSnapshot?.ClientLog?.AreaLevel;

    public string Character => _lastSnapshot?.ClientLog?.Character ?? string.Empty;

    public int? Level => _lastSnapshot?.ClientLog?.Level;

    private void NotifyBuildState()
    {
        OnPropertyChanged(nameof(HasBuildError));
        OnPropertyChanged(nameof(BuildErrorText));
        OnPropertyChanged(nameof(HasBuildHighlights));
        OnPropertyChanged(nameof(ShowNoSnapshotText));
        OnPropertyChanged(nameof(ShowNoBuildHighlights));
        OnPropertyChanged(nameof(ShowFallbackHighlights));
        OnPropertyChanged(nameof(BuildGuideRowValueText));
    }

    private void RefreshActiveBuildStage()
    {
        ActiveBuildStageInfo? next = _loadedContent is null
            ? null
            : _stageMatcher?.Match(_loadedContent, _lastSnapshot?.ClientLog);
        if (SameActiveStage(next, _activeBuildStage))
        {
            return;
        }

        _activeBuildStage = next;
        ActiveStageHighlights.Clear();
        if (next is not null)
        {
            foreach (string highlight in next.Highlights)
            {
                ActiveStageHighlights.Add(highlight);
            }
        }

        NotifyActiveStageChanged();
        NotifyBuildState();
    }

    private void ClearActiveBuildStage()
    {
        if (_activeBuildStage is null && ActiveStageHighlights.Count == 0)
        {
            return;
        }

        _activeBuildStage = null;
        ActiveStageHighlights.Clear();
        NotifyActiveStageChanged();
    }

    private void NotifyActiveStageChanged()
    {
        OnPropertyChanged(nameof(ActiveBuildStage));
        OnPropertyChanged(nameof(HasActiveBuildStage));
        OnPropertyChanged(nameof(ActiveStageBadgeText));
        OnPropertyChanged(nameof(ActiveStageMatchReason));
        OnPropertyChanged(nameof(HasActiveStageMatchReason));
        OnPropertyChanged(nameof(ActiveStageHighlights));
        OnPropertyChanged(nameof(HasActiveStageHighlights));
        OnPropertyChanged(nameof(NextStageText));
        OnPropertyChanged(nameof(HasNextStage));
    }

    private static bool SameActiveStage(ActiveBuildStageInfo? left, ActiveBuildStageInfo? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null)
        {
            return false;
        }

        if (!string.Equals(left.StageId, right.StageId, StringComparison.Ordinal)
            || !string.Equals(left.StageTitle, right.StageTitle, StringComparison.Ordinal)
            || !string.Equals(left.MatchReason, right.MatchReason, StringComparison.Ordinal)
            || !string.Equals(left.NextMilestone, right.NextMilestone, StringComparison.Ordinal))
        {
            return false;
        }

        IReadOnlyList<string> leftHighlights = left.Highlights;
        IReadOnlyList<string> rightHighlights = right.Highlights;
        if (leftHighlights.Count != rightHighlights.Count)
        {
            return false;
        }

        for (int index = 0; index < leftHighlights.Count; index++)
        {
            if (!string.Equals(leftHighlights[index], rightHighlights[index], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static string ReasonLabel(CompactionReason reason) => reason switch
    {
        CompactionReason.Manual => "from the Compact button",
        CompactionReason.Voice => "by voice",
        CompactionReason.TurnLimit => "automatic",
        CompactionReason.Idle => "after idle time",
        _ => string.Empty,
    };

    private static HashSet<string> DetectInstalledProviders(ICliProviderDetector detector)
    {
        var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ProviderAvailability availability in detector.DetectAll())
        {
            if (!availability.Installed || !LlmProviderCatalog.IsKnown(availability.Provider))
            {
                continue;
            }

            installed.Add(LlmProviderCatalog.NormalizeKey(availability.Provider));
        }

        return installed;
    }

    private static List<BuildHighlightViewModel> ParseFallbackHighlights(string content)
    {
        var highlights = new List<BuildHighlightViewModel>();
        int remaining = MaxFallbackBullets;
        foreach (BuildHighlightSection section in BuildStageParser.ParseHighlights(content))
        {
            if (remaining <= 0)
            {
                break;
            }

            IReadOnlyList<string> bullets = section.Bullets;
            int take = Math.Min(remaining, bullets.Count);
            if (take <= 0)
            {
                continue;
            }

            var capped = new List<string>(take);
            for (int index = 0; index < take; index++)
            {
                string cleaned = CleanHighlightText(bullets[index]);
                if (cleaned.Length > 0)
                {
                    capped.Add(cleaned);
                }
            }

            if (capped.Count == 0)
            {
                continue;
            }

            highlights.Add(new BuildHighlightViewModel
            {
                Heading = section.Heading,
                Bullets = capped,
            });
            remaining -= capped.Count;
        }

        return highlights;
    }

    private static string CleanHighlightText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        string withoutUrls = UrlRegex.Replace(text, match =>
        {
            if (Uri.TryCreate(match.Value, UriKind.Absolute, out Uri? uri) && !string.IsNullOrWhiteSpace(uri.Host))
            {
                return uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
                    ? uri.Host[4..]
                    : uri.Host;
            }

            return string.Empty;
        });

        withoutUrls = withoutUrls.Replace("()", string.Empty, StringComparison.Ordinal);
        return MultiSpaceRegex.Replace(withoutUrls, " ").Trim();
    }
}
