using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Knowledge;
using Backseat.Core.Llm;
using Backseat.Core.Memory;
using Backseat.Core.Packs;
using Backseat.Core.Packs.Runtime;
using Backseat.Core.Poe2;
using Backseat.Core.Poe2.Trade;
using Backseat.Core.State;

namespace Backseat.App.ViewModels;

/// <summary>
/// State and commands for the Live conversation view. Snapshots are applied on the
/// UI dispatcher via <see cref="ApplySnapshot"/> and update all bound properties.
/// </summary>
public sealed class LiveViewModel : ObservableObject, IDisposable
{
    public const int MaxDropImageBytes = ImageImportLimits.MaxStageImageBytes;
    public const int DefaultVisibleTurnWindow = 40;
    public const int LoadEarlierBatchSize = 40;
    public const double CompanionDefaultOpenBreakpoint = 1200;
    public const double ChatStreamMinWidth = 420;
    public const double CompanionDrawerMaxWidth = 340;
    public const double CompanionDrawerMargin = 36;
    public static readonly TimeSpan CompanionWidthDebounceDelay = TimeSpan.FromMilliseconds(250);

    private const string DefaultStartingDescription =
        "Speech and voice models load onto your GPU once at startup. Your game keeps running normally.";

    private readonly IUiDispatcher _dispatcher;
    private readonly ToastService _toasts;
    private readonly IOrchestrator _orchestrator;
    private readonly IUiNoticeSource? _noticeSource;
    private readonly IMemoryService? _memory;
    private readonly SoulStore? _soulStore;
    private readonly IGamePackStore? _packStore;
    private readonly GamePackRuntimeCoordinator? _packRuntime;
    private readonly IClipboard _clipboard;
    private readonly Action? _onNavigateCharacterNotes;
    private readonly Action<string>? _onNavigateCharacterGearSlot;
    private readonly Func<bool>? _supportsCompaction;
    private readonly Func<string, bool>? _isPlayerProfilePromptDismissed;
    private readonly Action<string>? _onDismissPlayerProfilePrompt;
    private readonly Action? _onFirstRunHintsDismissed;
    private readonly Action<int>? _onCompanionWidthChanged;
    private readonly Action<Uri>? _onOpenTrade2Uri;
    private readonly Action<Uri>? _onOpenWikiUri;
    private readonly string? _wikiIconCacheRoot;
    private readonly object _companionWidthLock = new();
    private readonly SystemClock _clock = new();
    private readonly HashSet<(bool IsSoul, int Rev)> _pendingUndos = [];
    private readonly HashSet<string> _dismissedPlayerProfilePrompts = new(StringComparer.OrdinalIgnoreCase);

    private CancellationTokenSource? _companionWidthDebounceCts;
    private int _disposed;
    private bool _companionWidthDirty;
    private int _companionWidth = UiWindowState.CompanionWidthDefault;
    private double _workspaceWidth;

    private CompanionViewModel _companion;
    private UiSnapshot? _lastSnapshot;
    private UiState _state = UiState.Starting;
    private PttMode? _mode;
    private string _detail = string.Empty;
    private int _turnCount;
    private int _maxTurns = 20;
    private int _autoAtTurns = 16;
    private IReadOnlyList<CompactionMarker> _markers = [];
    private CompactionState _compactionState = new();
    private string _compactionNotice = string.Empty;
    private bool _isCompactionFailed;
    private bool _isCompactionCancelled;
    private bool _isCompacting;
    private bool _isCompactionSupported = true;
    private bool _compactPending;
    private bool _isCompanionOpen = true;
    private bool _companionUserToggled;
    private bool _companionDefaultApplied;
    private AdaptiveState _adaptive = AdaptiveState.Wide;
    private string _headerSubtitle = string.Empty;
    private bool _hasHeaderSubtitle;
    private bool _canCompact;
    private string _compactTooltip = "Nothing to compact yet";
    private ErrorCardViewModel? _errorCard;
    private string _startingDescription = DefaultStartingDescription;
    private string _activeProfileKey = "poe2";
    private string _activeProfileDisplayName = "Profile";
    private string _profileSubtitleName = string.Empty;
    private string _profileIcon = "IconSpark";
    private string _turnCounterText = "0 / 20 turns";
    private string _turnCounterTooltip = "Compacts automatically after 16 turns";
    private string _visionKey = "F9";
    private string _clipboardKey = string.Empty;
    private string _voiceOnlyKey = string.Empty;
    private string _voiceButtonKey = "Voice";
    private string _conversationKey = string.Empty;
    private string _micMuteKey = string.Empty;
    private bool _isConversationActive;
    private bool _isMicMuted;
    private bool _isOpenMicActive;
    private string _snapVisionKey = "CTRL+F9";
    private string _snapClipboardKey = "CTRL+F10";
    private string _saveGearKey = "CTRL+SHIFT+G";
    private string _stopSpeakingKey = "CTRL+SHIFT+X";
    private string _resetMemoryKey = "CTRL+SHIFT+R";
    private double _micLevel;
    private double _recordingElapsedS;
    private PttMode? _activePressMode;
    private int _streamRevision;
    private readonly IConfigService? _configService;
    private string _composerText = string.Empty;
    private bool _speakTypedReplies;
    private bool _isSending;
    private bool _isCancelling;
    private bool _applyingUiSettings;
    private string _recordingMode = "hold";
    private ContextUsageInfo? _contextUsage;
    private int _speakPersistVersion;
    private bool _ttsMuted;
    private bool _dropInFlight;
    private string? _replayingTurnId;
    private UiSessionRestoredInfo? _sessionRestored;
    private int _restoreScrollRevision;
    private int _earlierLoadScrollRevision;
    private int _visibleTurnLimit = DefaultVisibleTurnWindow;
    private List<TurnRecord> _allTurnRecords = [];
    private int _earlierMessagesCount;
    private bool _firstRunHintsDismissed;
    private IReadOnlyList<string> _starterPrompts = [];

    public LiveViewModel(
        IUiDispatcher dispatcher,
        ToastService toasts,
        IOrchestrator orchestrator,
        IMemoryService? memory,
        IClipboard clipboard,
        Action? onNavigateCharacterNotes = null,
        Action<string>? onNavigateCharacterGearSlot = null,
        Func<bool>? supportsCompaction = null,
        IConfigService? configService = null,
        IChatSessionStore? chatSessions = null,
        IGearDiffCalculator? gearDiffCalculator = null,
        ILlmModelDiscoveryService? modelDiscovery = null,
        ICliProviderDetector? providerDetector = null,
        Func<string, bool>? isPlayerProfilePromptDismissed = null,
        Action<string>? onDismissPlayerProfilePrompt = null,
        int? initialCompanionWidth = null,
        Action<int>? onCompanionWidthChanged = null,
        IProfileManager? profileManager = null,
        Func<string, CancellationToken, Task<ProfileRecord>>? createQuickGame = null,
        TrustedResourceLinksStore? resourceLinksStore = null,
        bool firstRunHintsDismissed = false,
        Action? onFirstRunHintsDismissed = null,
        SoulStore? soulStore = null,
        IGamePackStore? packStore = null,
        GamePackRuntimeCoordinator? packRuntime = null,
        Action<Uri>? openExternalUri = null,
        Action<Uri>? openWikiExternalUri = null,
        string? wikiIconCacheRoot = null,
        GuidesViewModel? guidesViewModel = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(orchestrator);
        ArgumentNullException.ThrowIfNull(clipboard);
        _ = chatSessions;
        _dispatcher = dispatcher;
        _toasts = toasts;
        _orchestrator = orchestrator;
        if (orchestrator is IUiNoticeSource noticeSource)
        {
            _noticeSource = noticeSource;
            _noticeSource.NoticeRaised += OnNoticeRaised;
        }
        _memory = memory;
        _soulStore = soulStore;
        _packStore = packStore;
        _packRuntime = packRuntime;
        _clipboard = clipboard;
        _onNavigateCharacterNotes = onNavigateCharacterNotes;
        _onNavigateCharacterGearSlot = onNavigateCharacterGearSlot;
        _supportsCompaction = supportsCompaction;
        _isPlayerProfilePromptDismissed = isPlayerProfilePromptDismissed;
        _onDismissPlayerProfilePrompt = onDismissPlayerProfilePrompt;
        _firstRunHintsDismissed = firstRunHintsDismissed;
        _onFirstRunHintsDismissed = onFirstRunHintsDismissed;
        _starterPrompts = BuildStarterPrompts(_activeProfileKey, _activeProfileDisplayName);
        _onCompanionWidthChanged = onCompanionWidthChanged;
        _onOpenTrade2Uri = openExternalUri;
        _onOpenWikiUri = openWikiExternalUri;
        _wikiIconCacheRoot = string.IsNullOrWhiteSpace(wikiIconCacheRoot) ? null : wikiIconCacheRoot;
        _configService = configService;
        _companionWidth = initialCompanionWidth.HasValue
            ? UiWindowState.ClampCompanionWidth(initialCompanionWidth.Value)
            : UiWindowState.CompanionWidthDefault;

        Func<string, CancellationToken, Task<ProfileRecord>>? resolvedQuickAdd = createQuickGame
            ?? (profileManager is null
                ? null
                : (name, ct) => profileManager.CreateQuickGameProfileAsync(name, activate: true, ct));
        QuickAddGame = new QuickAddGameViewModel(_dispatcher, _toasts, resolvedQuickAdd);

        CompactCommand = new AsyncRelayCommand(
            () => CompactNowAsync(),
            () => CanCompact);

        _companion = new CompanionViewModel(
            dispatcher,
            onNavigateCharacterGearSlot,
            configService,
            _toasts,
            modelDiscovery,
            providerDetector,
            onNavigateCharacterHandoff: null,
            compactCommand: CompactCommand,
            memory: memory,
            onStartInterview: () => _ = StartPlayerProfileInterviewAsync(),
            canStartInterview: () => State != UiState.Starting && SupportsMemory,
            createQuickGame: resolvedQuickAdd,
            resourceLinksStore: resourceLinksStore,
            packStore: packStore,
            soulStore: _soulStore,
            guidesViewModel: guidesViewModel);
        ProfileSelector.Guide.AnswerSourceChanged += RefreshTurnAnswerSources;
        GearDiff = new GearDiffViewModel(orchestrator, toasts, gearDiffCalculator);

        Staging = new StagingViewModel();
        Staging.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(StagingViewModel.HasItems))
            {
                OnPropertyChanged(nameof(HasStagedItems));
                NotifyClearStagingCommand();
            }
        };

        RetryCompactionCommand = new AsyncRelayCommand(
            () => CompactNowAsync(),
            () => !_compactPending && State != UiState.Starting);
        ResetSessionCommand = new AsyncRelayCommand(ResetSessionAsync, () => State != UiState.Starting);
        ToggleConversationCommand = new AsyncRelayCommand(ToggleConversationAsync);
        StopSpeakingCommand = new AsyncRelayCommand(StopSpeakingAsyncCore);
        CancelTurnCommand = new AsyncRelayCommand(StopSpeakingAsyncCore, () => CanCancelTurn);
        CopyAnswerCommand = new RelayCommand<string>(
            turnId =>
            {
                if (!string.IsNullOrEmpty(turnId))
                {
                    CopyAnswer(turnId);
                }
            },
            turnId => !string.IsNullOrEmpty(turnId)
                && Turns.Any(turn => turn.TurnId == turnId && turn.CanCopy));
        LoadEarlierMessagesCommand = new RelayCommand(LoadEarlierMessages, () => HasEarlierMessages);
        UndoChangeCommand = new RelayCommand<int>(
            UndoChange,
            rev => _memory is not null && !_pendingUndos.Contains((false, rev)));
        ViewHandoffCommand = new RelayCommand(OpenHandoffInCompanion);
        SwitchProviderCommand = new RelayCommand(() =>
        {
            IsCompanionOpen = true;
            Companion.OpenProviderPicker();
        });
        ToggleCompanionCommand = new RelayCommand(() => IsCompanionOpen = !IsCompanionOpen);
        RemoveStagedItemCommand = new RelayCommand<string>(
            itemId =>
            {
                if (!string.IsNullOrEmpty(itemId))
                {
                    RemoveStagedItem(itemId);
                }
            });
        ClearStagingCommand = new RelayCommand(ClearStaging, () => Staging.HasItems);
        SendComposerCommand = new AsyncRelayCommand(() => SendComposerAsync(), () => CanSendComposer);
        UseStarterPromptCommand = new AsyncRelayCommand<string>(
            UseStarterPromptAsync,
            prompt => CanSubmitPrompt && !string.IsNullOrWhiteSpace(prompt));
        ToggleSpeakTypedRepliesCommand = new RelayCommand(() => SpeakTypedReplies = !SpeakTypedReplies);
        AttachScreenCommand = new AsyncRelayCommand(AttachScreenAsync, () => State != UiState.Starting);
        AttachClipboardCommand = new AsyncRelayCommand(AttachClipboardAsync, () => State != UiState.Starting);
        ToggleMuteCommand = new AsyncRelayCommand(ToggleMuteAsync);
        ToggleMicMuteCommand = new AsyncRelayCommand(ToggleMicMuteAsync);
        OpenStagedImageCommand = new RelayCommand<string>(itemId => OpenStagedImage(itemId));
        StartPlayerProfileInterviewCommand = new AsyncRelayCommand(
            StartPlayerProfileInterviewAsync,
            () => State != UiState.Starting && SupportsMemory);
        SkipPlayerProfilePromptCommand = new RelayCommand(SkipPlayerProfilePrompt);
    }

    public event Action<ImageLightboxRequest>? OpenImageRequested;

    public CompanionProfileSelectorViewModel ProfileSelector => Companion.ProfileSelector;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_noticeSource is not null)
        {
            _noticeSource.NoticeRaised -= OnNoticeRaised;
        }

        CancellationTokenSource? cts;
        lock (_companionWidthLock)
        {
            cts = _companionWidthDebounceCts;
            _companionWidthDebounceCts = null;
            _companionWidthDirty = false;
        }

        if (cts is not null)
        {
            cts.Cancel();
            cts.Dispose();
        }

        foreach (TurnItemViewModel turn in Turns)
        {
            turn.DisposeTrade2();
        }

        ProfileSelector.Guide.AnswerSourceChanged -= RefreshTurnAnswerSources;
        _companion.Dispose();
    }

    private void OnNoticeRaised(UiNotice notice)
    {
        if (Volatile.Read(ref _disposed) != 0
            || notice is null
            || string.IsNullOrWhiteSpace(notice.Message))
        {
            return;
        }

        string message = notice.Message.Trim();
        bool isError = string.Equals(notice.Severity, "error", StringComparison.OrdinalIgnoreCase);
        if (_dispatcher.CheckAccess())
        {
            ShowNoticeOnUiThread(message, isError);
            return;
        }

        _dispatcher.BeginInvoke(() => ShowNoticeOnUiThread(message, isError));
    }

    private void ShowNoticeOnUiThread(string message, bool isError)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (isError)
        {
            _toasts.ShowError(message);
        }
        else
        {
            _toasts.ShowInfo(message);
        }
    }

    public ObservableCollection<TurnItemViewModel> Turns { get; } = [];

    public ObservableCollection<object> StreamItems { get; } = [];

    public ObservableCollection<WarmupRowViewModel> WarmupRows { get; } = [];

    public ObservableCollection<WarmupRowViewModel> StartingRows => WarmupRows;

    public ObservableCollection<WarmupRowViewModel> EngineRows => WarmupRows;

    public StagingViewModel Staging { get; }

    public GearDiffViewModel GearDiff { get; }

    public QuickAddGameViewModel QuickAddGame { get; }

    public CompanionViewModel Companion
    {
        get => _companion;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (SetProperty(ref _companion, value))
            {
                if (value.CompactCommand is null)
                {
                    value.CompactCommand = CompactCommand;
                }

                if (_lastSnapshot is not null)
                {
                    value.ApplySnapshot(_lastSnapshot);
                }
            }
        }
    }

    public ICommand CompactCommand { get; }

    public ICommand RetryCompactionCommand { get; }

    public ICommand ResetSessionCommand { get; }

    public ICommand StopSpeakingCommand { get; }

    public ICommand CancelTurnCommand { get; }

    public ICommand ToggleConversationCommand { get; }

    public ICommand CopyAnswerCommand { get; }

    public ICommand LoadEarlierMessagesCommand { get; }

    public ICommand UndoChangeCommand { get; }

    public ICommand ViewHandoffCommand { get; }

    private ICommand SwitchProviderCommand { get; }

    public ICommand ToggleCompanionCommand { get; }

    public ICommand RemoveStagedItemCommand { get; }

    public ICommand ClearStagingCommand { get; }

    public ICommand SendComposerCommand { get; }

    public AsyncRelayCommand<string> UseStarterPromptCommand { get; }

    public ICommand ToggleSpeakTypedRepliesCommand { get; }

    public ICommand AttachScreenCommand { get; }

    public ICommand AttachClipboardCommand { get; }

    public AsyncRelayCommand ToggleMuteCommand { get; }

    public AsyncRelayCommand ToggleMicMuteCommand { get; }

    public RelayCommand<string> OpenStagedImageCommand { get; }

    public AsyncRelayCommand StartPlayerProfileInterviewCommand { get; }

    public RelayCommand SkipPlayerProfilePromptCommand { get; }

    public bool IsTtsMuted => _ttsMuted;

    public UiState State
    {
        get => _state;
        private set
        {
            if (SetProperty(ref _state, value))
            {
                NotifyComposerDerived();
                UpdateTurnRetryAvailability();
                if (StartPlayerProfileInterviewCommand is { } startInterview)
                {
                    startInterview.NotifyCanExecuteChanged();
                }

                _companion?.SoulMemory.NotifyInterviewAvailabilityChanged();
            }
        }
    }

    public PttMode? Mode
    {
        get => _mode;
        private set => SetProperty(ref _mode, value);
    }

    public string Detail
    {
        get => _detail;
        private set => SetProperty(ref _detail, value);
    }

    public int TurnCount
    {
        get => _turnCount;
        private set => SetProperty(ref _turnCount, value);
    }

    public int MaxTurns
    {
        get => _maxTurns;
        private set => SetProperty(ref _maxTurns, value);
    }

    public int AutoAtTurns
    {
        get => _autoAtTurns;
        private set => SetProperty(ref _autoAtTurns, value);
    }

    public IReadOnlyList<CompactionMarker> Markers => _markers;

    public CompactionState CompactionState => _compactionState;

    public string CompactionNotice => _compactionNotice;

    public bool HasCompactionNotice => !string.IsNullOrEmpty(_compactionNotice);

    public bool IsCompactionFailed => _isCompactionFailed;

    public bool IsCompactionCancelled => _isCompactionCancelled;

    public bool IsCompactionSupported => _isCompactionSupported;

    public bool IsCompanionOpen
    {
        get => _isCompanionOpen;
        set
        {
            if (_isCompanionOpen == value)
            {
                return;
            }

            _companionUserToggled = true;
            _isCompanionOpen = value;
            OnPropertyChanged();
            NotifyCompanionVisibility();
        }
    }

    public AdaptiveState Adaptive => _adaptive;

    public bool ShowCompanionToggle => true;

    public bool IsCompanionOverlay => _adaptive is AdaptiveState.Narrow or AdaptiveState.Compact;

    public bool IsCompanionInlineVisible => _isCompanionOpen && !IsCompanionOverlay;

    public bool IsCompanionDrawerVisible => _isCompanionOpen && IsCompanionOverlay;

    public bool IsCompanionVisible => _isCompanionOpen;

    public double CompanionMaxWidth => _workspaceWidth > 0
        ? Math.Min(
            UiWindowState.CompanionWidthMax,
            Math.Max(UiWindowState.CompanionWidthMin, _workspaceWidth - ChatStreamMinWidth))
        : UiWindowState.CompanionWidthMax;

    public double CompanionWidth => Math.Clamp(_companionWidth, UiWindowState.CompanionWidthMin, CompanionMaxWidth);

    public double CompanionDrawerWidth
    {
        get
        {
            double available = _workspaceWidth > 0 ? _workspaceWidth : 560;
            return Math.Max(200, Math.Min(CompanionDrawerMaxWidth, available - CompanionDrawerMargin));
        }
    }

    public void SetWorkspaceWidth(double workspaceWidth)
    {
        if (!double.IsFinite(workspaceWidth) || workspaceWidth <= 0)
        {
            return;
        }

        if (Math.Abs(_workspaceWidth - workspaceWidth) < 0.5)
        {
            return;
        }

        _workspaceWidth = workspaceWidth;
        OnPropertyChanged(nameof(CompanionMaxWidth));
        OnPropertyChanged(nameof(CompanionWidth));
        OnPropertyChanged(nameof(CompanionDrawerWidth));
    }

    public void SetCompanionWidth(double width)
    {
        if (!double.IsFinite(width))
        {
            return;
        }

        int clamped = (int)Math.Round(
            Math.Clamp(width, UiWindowState.CompanionWidthMin, CompanionMaxWidth));
        if (clamped == _companionWidth)
        {
            OnPropertyChanged(nameof(CompanionWidth));
            return;
        }

        _companionWidth = clamped;
        _companionWidthDirty = true;
        OnPropertyChanged(nameof(CompanionWidth));
        ScheduleCompanionWidthPersist(clamped);
    }

    public void AdjustCompanionWidth(double delta)
    {
        SetCompanionWidth(CompanionWidth + delta);
    }

    public void ResetCompanionWidth()
    {
        SetCompanionWidth(UiWindowState.CompanionWidthDefault);
    }

    public void FlushCompanionWidth()
    {
        int? pending = null;
        CancellationTokenSource? cts;
        lock (_companionWidthLock)
        {
            cts = _companionWidthDebounceCts;
            _companionWidthDebounceCts = null;
            if (_companionWidthDirty)
            {
                pending = _companionWidth;
                _companionWidthDirty = false;
            }
        }

        if (cts is not null)
        {
            cts.Cancel();
            cts.Dispose();
        }

        if (pending.HasValue)
        {
            _onCompanionWidthChanged?.Invoke(pending.Value);
        }
    }

    private void ScheduleCompanionWidthPersist(int width)
    {
        if (_onCompanionWidthChanged is null)
        {
            return;
        }

        CancellationTokenSource? previous;
        CancellationTokenSource next = new();
        lock (_companionWidthLock)
        {
            previous = _companionWidthDebounceCts;
            _companionWidthDebounceCts = next;
        }

        if (previous is not null)
        {
            previous.Cancel();
            previous.Dispose();
        }

        CancellationToken token = next.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(CompanionWidthDebounceDelay, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            lock (_companionWidthLock)
            {
                if (!ReferenceEquals(_companionWidthDebounceCts, next) || token.IsCancellationRequested)
                {
                    return;
                }

                _companionWidthDebounceCts = null;
                _companionWidthDirty = false;
            }

            next.Dispose();
            _onCompanionWidthChanged(width);
        });
    }

    private void NotifyCompanionVisibility()
    {
        OnPropertyChanged(nameof(IsCompanionVisible));
        OnPropertyChanged(nameof(IsCompanionOverlay));
        OnPropertyChanged(nameof(IsCompanionInlineVisible));
        OnPropertyChanged(nameof(IsCompanionDrawerVisible));
    }

    public bool ShowTurnCounterText => _adaptive != AdaptiveState.Compact;

    public bool ShowProfileLabel => _adaptive != AdaptiveState.Compact;

    public string HeaderSubtitle => _headerSubtitle;

    public bool HasHeaderSubtitle => _hasHeaderSubtitle;

    public bool IsCompacting => _isCompacting;

    public bool CanCompact => _canCompact;

    public string CompactTooltip => _compactTooltip;

    public bool IsEmpty => Turns.Count == 0 && State != UiState.Starting && State != UiState.Error;

    public ErrorCardViewModel? ErrorCard => _errorCard;

    public bool HasError => _errorCard is not null;

    public bool IsStarting => State == UiState.Starting;

    public bool IsReady => State == UiState.Ready;

    public bool IsListening => State == UiState.Listening;

    public bool IsThinking => State == UiState.Thinking;

    public bool IsSpeaking => State == UiState.Speaking;

    public bool IsErrorState => State == UiState.Error;

    public bool IsConversationActive => _isConversationActive;

    public bool IsMicMuted => _isMicMuted;

    public bool IsOpenMicActive => _isOpenMicActive;

    public bool IsOpenMicMode => string.Equals(_recordingMode, "open_mic", StringComparison.Ordinal);

    public bool IsMicPaused => IsOpenMicMode && _isMicMuted;

    public string MicMuteKey => _micMuteKey;

    public string ConversationKey => _conversationKey;

    public bool HasConversationKey => !string.IsNullOrWhiteSpace(_conversationKey);

    public bool HasClipboardKey => !string.IsNullOrWhiteSpace(_clipboardKey);

    public bool IsCompact => _adaptive == AdaptiveState.Compact;

    public string ConversationPillText => IsCompact || string.IsNullOrEmpty(_conversationKey)
        ? "Mic live"
        : $"Mic live \u00b7 {_conversationKey}";

    public string ConversationPillTooltip => string.IsNullOrEmpty(_conversationKey)
        ? "Hands-free conversation active. Click to end."
        : $"Hands-free conversation active. Click or press {_conversationKey} to end.";

    public string ComposerText
    {
        get => _composerText;
        set
        {
            string next = value ?? string.Empty;
            if (SetProperty(ref _composerText, next))
            {
                NotifyComposerDerived();
            }
        }
    }

    public bool IsTapMode => string.Equals(_recordingMode, "tap_silence", StringComparison.Ordinal);

    public string RecordingMode => _recordingMode;

    public string PttVerb => IsTapMode ? "Tap" : "Hold";

    public string PttPressedText => IsTapMode ? "Tap to finish" : "Release to send";

    public string ReadyHint => ReadyHintFormatter.Format(PttVerb, VisionKey, ConversationKey, _recordingMode);

    public string VisionHintText => IsOpenMicMode
        ? "Hold to ask with a screenshot of what is on screen. Hands-free listening resumes after."
        : IsTapMode
            ? "Press once to start, again to stop, with a screenshot of what is on screen. Staged clipboard items attach too."
            : "Hold to talk with a screenshot of what is on screen. Staged clipboard items attach too.";

    public string ClipboardHintText => "Grab live clipboard text on demand (optional)";

    public string TalkHintText => IsOpenMicMode
        ? "Press once to start or end Conversation mode. Open Mic listens automatically when you speak."
        : IsTapMode
            ? "Press once to start, again to stop. Ask out loud; staged clipboard items attach automatically."
            : "Hold to talk. Ask out loud; staged clipboard items attach automatically.";

    public string WelcomeFooterHint => "Copy items with Ctrl+C to stage them, or just type / paste below.";

    public string VoiceHintText => IsTapMode
        ? "Tap to ask without screen or clipboard"
        : "Hold to ask without screen or clipboard";

    public bool SpeakTypedReplies
    {
        get => _speakTypedReplies;
        set
        {
            if (!SetProperty(ref _speakTypedReplies, value))
            {
                return;
            }

            OnPropertyChanged(nameof(SpeakTypedRepliesIcon));
            if (_configService is not null && !_applyingUiSettings)
            {
                _ = PersistSpeakTypedRepliesAsync(value);
            }
        }
    }

    public string SpeakTypedRepliesIcon => SpeakTypedReplies ? "IconSpeaker" : "IconSpeakerMuted";

    public bool IsSending
    {
        get => _isSending;
        private set
        {
            if (SetProperty(ref _isSending, value))
            {
                NotifyComposerDerived();
                UpdateTurnRetryAvailability();
            }
        }
    }

    public bool IsFirstRunHintsDismissed => _firstRunHintsDismissed;

    public IReadOnlyList<string> StarterPrompts => _starterPrompts;

    public bool ShowStarterPrompts =>
        Turns.Count == 0
        && !ShowPlayerProfilePrompt
        && !_firstRunHintsDismissed
        && !IsConversationActive;

    private bool CanSubmitPrompt => !_isSending
        && State is not (UiState.Starting or UiState.Listening or UiState.Thinking)
        && !IsCompacting;

    public bool CanSendComposer => CanSubmitPrompt
        && !string.IsNullOrWhiteSpace(ComposerText);

    public bool IsCancelling
    {
        get => _isCancelling;
        private set
        {
            if (SetProperty(ref _isCancelling, value))
            {
                NotifyCancelDerived();
            }
        }
    }

    public bool CanCancelTurn => !_isCancelling && (State is UiState.Thinking or UiState.Speaking);

    public bool ShowComposerCancelButton => State is UiState.Thinking or UiState.Speaking;

    public bool ShowComposerSendButton => !ShowComposerCancelButton;

    public string ComposerCancelLabel => _isCancelling
        ? "Cancelling..."
        : IsThinking
            ? "Cancel"
            : "Stop";

    public string ComposerCancelTooltip => IsThinking
        ? string.IsNullOrWhiteSpace(StopSpeakingKey)
            ? "Cancel response (Esc)"
            : $"Cancel response (Esc or {StopSpeakingKey})"
        : string.IsNullOrWhiteSpace(StopSpeakingKey)
            ? "Stop speaking (Esc)"
            : $"Stop speaking (Esc or {StopSpeakingKey})";

    public ContextUsageInfo? ContextUsage => _contextUsage;

    public int ContextUsagePercent => ContextUsageFormatter.Percent(_contextUsage);

    public ContextUsageBand ContextUsageBand => ContextUsageFormatter.Band(_contextUsage);

    public bool ShowHeaderContextWarningPill =>
        _contextUsage?.ContextWindowTokens > 0 && ContextUsagePercent > 50;

    public bool ShowHeaderContextUsage => ShowHeaderContextWarningPill;

    public string HeaderContextText => ContextUsageFormatter.FormatHeader(_contextUsage);

    public string HeaderContextPercentText => _contextUsage?.ContextWindowTokens > 0
        ? $"{ContextUsagePercent}%"
        : string.Empty;

    public string HeaderContextPillText => ShowHeaderContextWarningPill
        ? HeaderContextPercentText
        : HeaderContextText;

    public string HeaderContextAutomationName => string.IsNullOrEmpty(HeaderContextText)
        ? "Context usage"
        : $"Context usage: {HeaderContextText}";

    public string ContextUsageTooltip => ContextUsageFormatter.FormatTooltip(_contextUsage);

    public double HeaderContextColumnWidth => _adaptive == AdaptiveState.Compact ? 76.0 : 96.0;

    public bool ShowStarting => State == UiState.Starting;

    public bool ShowWelcome => State == UiState.Ready
        && Turns.Count == 0
        && _errorCard is null
        && _markers.Count == 0
        && !HasCompactionNotice;

    public bool ShowStream => !ShowStarting && !ShowWelcome;

    public bool IsStateless => ProfilePolicies.IsStateless(ActiveProfileKey);

    public bool SupportsMemory => ProfilePolicies.SupportsMemory(ActiveProfileKey);

    public bool ShowStatelessQuickAddCard => IsStateless;

    public const string StatelessQuickAddTitle = "Add a game";

    public const string StatelessQuickAddCopy =
        "General Gaming is stateless (no saved memory). Add a game to track progress, notes, and tailored coaching.";

    public bool ShowPlayerProfilePrompt =>
        SupportsMemory
        && Turns.Count == 0
        && TurnCount == 0
        && !HasPlayerProfileBullets()
        && !IsPlayerProfilePromptDismissed(ActiveProfileKey);

    public string PlayerProfilePromptTitle => $"Personalize {ActiveProfileDisplayName}";

    public const string PlayerProfilePromptCopy =
        "Answer 3 to 4 quick questions by voice or chat so Backseat matches your experience and preferences.";

    public bool IsPttEnabled => State != UiState.Starting;

    public string StartingTitle => "Getting Backseat ready";

    public string StartingDescription
    {
        get => _startingDescription;
        private set => SetProperty(ref _startingDescription, value);
    }

    public string WelcomeTitle => "Ask Backseat while you play";

    public string WelcomeDescription =>
        "Ask out loud while you play and hear the answer in your headset. Screenshots and staged items ride along with the question.";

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

    public string ProfileIcon
    {
        get => _profileIcon;
        private set => SetProperty(ref _profileIcon, value);
    }

    public string TurnCounterText
    {
        get => _turnCounterText;
        private set => SetProperty(ref _turnCounterText, value);
    }

    public string TurnCounterTooltip
    {
        get => _turnCounterTooltip;
        private set => SetProperty(ref _turnCounterTooltip, value);
    }

    public string VisionKey
    {
        get => _visionKey;
        private set
        {
            if (SetProperty(ref _visionKey, value))
            {
                OnPropertyChanged(nameof(VisionButtonName));
                OnPropertyChanged(nameof(VisionButtonTooltip));
                OnPropertyChanged(nameof(StatusDetail));
            }
        }
    }

    public string ClipboardKey
    {
        get => _clipboardKey;
        private set
        {
            if (SetProperty(ref _clipboardKey, value))
            {
                OnPropertyChanged(nameof(HasClipboardKey));
                OnPropertyChanged(nameof(ClipboardButtonName));
                OnPropertyChanged(nameof(ClipboardButtonTooltip));
                OnPropertyChanged(nameof(StatusDetail));
            }
        }
    }

    public string VoiceOnlyKey
    {
        get => _voiceOnlyKey;
        private set
        {
            if (SetProperty(ref _voiceOnlyKey, value))
            {
                OnPropertyChanged(nameof(IsVoiceOnlyHintVisible));
            }
        }
    }

    public string VoiceButtonKey
    {
        get => _voiceButtonKey;
        private set
        {
            if (SetProperty(ref _voiceButtonKey, value))
            {
                OnPropertyChanged(nameof(VoiceButtonName));
                OnPropertyChanged(nameof(VoiceButtonTooltip));
            }
        }
    }

    public string SnapVisionKey
    {
        get => _snapVisionKey;
        private set => SetProperty(ref _snapVisionKey, value);
    }

    public string SnapClipboardKey
    {
        get => _snapClipboardKey;
        private set => SetProperty(ref _snapClipboardKey, value);
    }

    public string SaveGearKey
    {
        get => _saveGearKey;
        private set => SetProperty(ref _saveGearKey, value);
    }

    public string StopSpeakingKey
    {
        get => _stopSpeakingKey;
        private set
        {
            if (SetProperty(ref _stopSpeakingKey, value))
            {
                OnPropertyChanged(nameof(StopSpeakingTooltip));
                OnPropertyChanged(nameof(ComposerCancelTooltip));
            }
        }
    }

    public string ResetMemoryKey
    {
        get => _resetMemoryKey;
        private set
        {
            if (SetProperty(ref _resetMemoryKey, value))
            {
                OnPropertyChanged(nameof(NewChatTooltip));
            }
        }
    }

    public string StopSpeakingTooltip => IsThinking
        ? string.IsNullOrWhiteSpace(StopSpeakingKey)
            ? "Cancel response"
            : $"Cancel response ({StopSpeakingKey})"
        : string.IsNullOrWhiteSpace(StopSpeakingKey)
            ? "Stop speaking"
            : $"Stop speaking ({StopSpeakingKey})";

    public string NewChatTooltip => string.IsNullOrWhiteSpace(ResetMemoryKey)
        ? "New chat"
        : $"New chat ({ResetMemoryKey})";

    public bool IsVoiceOnlyHintVisible => false;

    public double MicLevel
    {
        get => _micLevel;
        private set => SetProperty(ref _micLevel, value);
    }

    public double RecordingElapsedS
    {
        get => _recordingElapsedS;
        private set
        {
            if (SetProperty(ref _recordingElapsedS, value))
            {
                OnPropertyChanged(nameof(StatusHeadline));
                OnPropertyChanged(nameof(DockHeadline));
                OnPropertyChanged(nameof(StatusDetail));
            }
        }
    }

    public string StatusHeadline
    {
        get
        {
            if (IsConversationActive)
            {
                return State switch
                {
                    UiState.Listening => "Live \u00b7 Listening",
                    UiState.Thinking => "Live \u00b7 Thinking...",
                    UiState.Speaking => "Live \u00b7 Speaking",
                    UiState.Starting => "Starting...",
                    UiState.Error => "Error",
                    _ => "Live \u00b7 Waiting",
                };
            }

            if (IsOpenMicMode)
            {
                return State switch
                {
                    UiState.Listening => IsMicMuted ? "Open mic paused" : "Hands-free listening",
                    UiState.Thinking => "Thinking...",
                    UiState.Speaking => "Speaking",
                    UiState.Starting => "Starting...",
                    UiState.Error => "Error",
                    _ => IsMicMuted ? "Open mic paused" : "Hands-free ready",
                };
            }

            return State switch
            {
                UiState.Ready => "Ready",
                UiState.Listening => $"Listening \u00b7 {RelativeTimeFormatter.FormatClock(RecordingElapsedS)}",
                UiState.Thinking => "Thinking...",
                UiState.Speaking => "Speaking",
                UiState.Starting => "Starting...",
                UiState.Error => "Error",
                _ => "Ready",
            };
        }
    }

    public string DockHeadline
    {
        get
        {
            if (!IsConversationActive && IsOpenMicMode)
            {
                return State switch
                {
                    UiState.Listening => IsMicMuted ? "Paused" : "Listening",
                    UiState.Thinking => "Thinking...",
                    UiState.Speaking => "Speaking",
                    UiState.Starting => "Starting...",
                    UiState.Error => "Error",
                    _ => IsMicMuted ? "Paused" : "Open mic",
                };
            }

            return StatusHeadline;
        }
    }

    public string StatusDetail
    {
        get
        {
            if (IsConversationActive)
            {
                string endDetail = string.IsNullOrEmpty(_conversationKey)
                    ? "Click Mic live to end"
                    : $"Press {_conversationKey} to end";
                return State == UiState.Listening
                    ? $"{RelativeTimeFormatter.FormatClock(RecordingElapsedS)} \u00b7 {endDetail}"
                    : endDetail;
            }

            return State switch
            {
                UiState.Ready => IsOpenMicMode
                    ? OpenMicReadyDetail()
                    : string.IsNullOrWhiteSpace(_detail) ? ReadyHint : _detail,
                UiState.Listening => IsOpenMicMode
                    ? IsMicMuted ? "Open mic paused" : "Pause to send"
                    : IsTapMode ? "Pause to send or tap to finish" : "Release to send",
                UiState.Thinking => string.IsNullOrWhiteSpace(Detail) ? "Working on your question" : Detail,
                UiState.Speaking => IsOpenMicMode
                    ? string.IsNullOrWhiteSpace(Detail) ? "Open mic resumes after the answer" : Detail
                    : string.IsNullOrWhiteSpace(Detail) ? "Answer playing" : Detail,
                UiState.Starting => string.IsNullOrWhiteSpace(Detail) ? "Loading models" : Detail,
                UiState.Error => !string.IsNullOrWhiteSpace(ErrorCard?.Title)
                    ? ErrorCard!.Title
                    : !string.IsNullOrWhiteSpace(Detail) ? Detail : "Something went wrong",
                _ => string.Empty,
            };
        }
    }

    private string OpenMicReadyDetail()
    {
        if (_isMicMuted)
        {
            return string.IsNullOrWhiteSpace(_micMuteKey)
                ? "Click the mic button to resume"
                : $"Press {_micMuteKey} to resume";
        }

        if (string.IsNullOrWhiteSpace(_detail)
            || string.Equals(_detail, "Microphone paused", StringComparison.Ordinal))
        {
            return ReadyHint;
        }

        return _detail;
    }

    public bool HasStagedItems => Staging.HasItems;

    public int StreamRevision => _streamRevision;

    public int RestoreScrollRevision => _restoreScrollRevision;

    public int EarlierLoadScrollRevision => _earlierLoadScrollRevision;

    public int EarlierMessagesCount => _earlierMessagesCount;

    public bool HasEarlierMessages => _earlierMessagesCount > 0;

    public string EarlierMessagesLabel => _earlierMessagesCount > 0
        ? $"Load earlier messages ({_earlierMessagesCount} more)"
        : string.Empty;

    public bool IsVisionPressed => _activePressMode == PttMode.Vision;

    public bool IsClipboardPressed => _activePressMode == PttMode.Clipboard;

    public bool IsVoicePressed => _activePressMode == PttMode.Voice;

    public string VisionButtonName => IsVisionPressed ? PttPressedText : $"{PttVerb} {VisionKey} Talk + Screenshot";

    public string VisionButtonTooltip => VisionButtonName;

    public string ClipboardButtonName => IsClipboardPressed
        ? PttPressedText
        : string.IsNullOrEmpty(ClipboardKey)
            ? $"{PttVerb} Clipboard"
            : $"{PttVerb} {ClipboardKey} Clipboard";

    public string ClipboardButtonTooltip => ClipboardButtonName;

    public string VoiceButtonName => IsVoicePressed
        ? PttPressedText
        : string.IsNullOrEmpty(VoiceOnlyKey)
            ? $"{PttVerb} Voice"
            : $"{PttVerb} {VoiceOnlyKey} Voice";

    public string VoiceButtonTooltip => VoiceButtonName;

    public string SaveGearHint => $"Save gear {SaveGearKey}";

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

        UiSnapshot effectiveSnapshot = snapshot.PackLiveState is null && _packRuntime?.CurrentLiveState is { } runtimeState
            ? snapshot with { PackLiveState = runtimeState }
            : snapshot;
        _lastSnapshot = effectiveSnapshot;

        State = effectiveSnapshot.State;
        Mode = snapshot.Mode;
        Detail = snapshot.Detail ?? string.Empty;
        _isConversationActive = snapshot.ConversationActive;
        _isMicMuted = snapshot.IsMicMuted;
        _isOpenMicActive = snapshot.IsOpenMicActive;
        TurnCount = snapshot.TurnCount;
        MaxTurns = snapshot.MaxTurns > 0 ? snapshot.MaxTurns : 20;

        if (EndsReplay(snapshot.State))
        {
            ClearReplayTracking();
        }

        string activeKey = string.IsNullOrWhiteSpace(snapshot.ActiveProfile) ? "poe2" : snapshot.ActiveProfile;
        bool profileChanged = !string.Equals(_activeProfileKey, activeKey, StringComparison.Ordinal);
        if (profileChanged)
        {
            ClearReplayTracking();
            QuickAddGame.Clear();
            ResetTurnWindow();
            _sessionRestored = null;
        }
        ProfileSummary? profile = snapshot.Profiles?.FirstOrDefault(item =>
            string.Equals(item.Key, activeKey, StringComparison.Ordinal));
        string displayName = !string.IsNullOrWhiteSpace(profile?.DisplayName)
            ? profile.DisplayName
            : !string.IsNullOrWhiteSpace(activeKey)
                ? activeKey
                : "Profile";
        ActiveProfileKey = activeKey;
        ActiveProfileDisplayName = displayName;
        _profileSubtitleName = string.IsNullOrWhiteSpace(profile?.DisplayName) ? string.Empty : profile.DisplayName;
        ProfileIcon = ProfileIconFor(activeKey);
        UpdateStarterPrompts(activeKey, displayName, profile);

        HotkeysConfigView keys = snapshot.Hotkeys ?? new HotkeysConfigView();
        VisionKey = string.IsNullOrWhiteSpace(keys.PttVision) ? "F9" : keys.PttVision;
        ClipboardKey = string.IsNullOrWhiteSpace(keys.PttClipboard) ? string.Empty : keys.PttClipboard.Trim();
        VoiceOnlyKey = string.IsNullOrWhiteSpace(keys.PttVoiceOnly) ? string.Empty : keys.PttVoiceOnly;
        VoiceButtonKey = string.IsNullOrWhiteSpace(keys.PttVoiceOnly) ? "Voice" : keys.PttVoiceOnly;
        SnapVisionKey = string.IsNullOrWhiteSpace(keys.SnapVision) ? "CTRL+F9" : keys.SnapVision;
        SnapClipboardKey = string.IsNullOrWhiteSpace(keys.SnapClipboard) ? "CTRL+F10" : keys.SnapClipboard;
        SaveGearKey = string.IsNullOrWhiteSpace(keys.SaveGear) ? "CTRL+SHIFT+G" : keys.SaveGear;
        StopSpeakingKey = string.IsNullOrWhiteSpace(keys.StopSpeaking) ? "CTRL+SHIFT+X" : keys.StopSpeaking;
        ResetMemoryKey = string.IsNullOrWhiteSpace(keys.ResetMemory) ? "CTRL+SHIFT+R" : keys.ResetMemory;
        _conversationKey = string.IsNullOrWhiteSpace(keys.Conversation)
            ? string.Empty
            : keys.Conversation.Trim().ToUpperInvariant();
        _micMuteKey = string.IsNullOrWhiteSpace(keys.ToggleMicMute)
            ? string.Empty
            : keys.ToggleMicMute.Trim().ToUpperInvariant();

        double rawMic = snapshot.MicLevel;
        MicLevel = double.IsFinite(rawMic) ? Math.Clamp(rawMic, 0, 1) : 0;
        RecordingElapsedS = snapshot.RecordingElapsedS >= 0 && double.IsFinite(snapshot.RecordingElapsedS)
            ? snapshot.RecordingElapsedS
            : 0;

        string snapshotMode = (snapshot.Ui?.RecordingMode ?? string.Empty).Trim().ToLowerInvariant();
        _recordingMode = snapshotMode is "tap_silence" or "open_mic" ? snapshotMode : "hold";
        _applyingUiSettings = true;
        try
        {
            SpeakTypedReplies = snapshot.Ui?.SpeakTypedReplies ?? SpeakTypedReplies;
            bool nextMuted = snapshot.Ui?.TtsMuted ?? _ttsMuted;
            if (_ttsMuted != nextMuted)
            {
                _ttsMuted = nextMuted;
                OnPropertyChanged(nameof(IsTtsMuted));
            }
        }
        finally
        {
            _applyingUiSettings = false;
        }

        _contextUsage = snapshot.ContextUsage;
        bool sessionRestoredChanged = snapshot.SessionRestored is not null
            && !SameRestoredSession(_sessionRestored, snapshot.SessionRestored);
        if (sessionRestoredChanged)
        {
            ResetTurnWindow();
        }

        if (profileChanged || sessionRestoredChanged)
        {
            _restoreScrollRevision++;
            OnPropertyChanged(nameof(RestoreScrollRevision));
        }

        _sessionRestored = snapshot.SessionRestored;

        bool providerLimit = ErrorCardViewModel.IsProviderLimit(
            snapshot.Error?.Message,
            snapshot.Error?.Code);
        bool shownOnTurn = providerLimit && effectiveSnapshot.Turns.LastOrDefault() is { Status: "error" } failed
            && failed.ErrorMessage == snapshot.Error?.Message;
        ErrorCardViewModel? nextErrorCard = snapshot.Error is null || shownOnTurn
            ? null
            : new ErrorCardViewModel
            {
                Code = snapshot.Error.Code ?? string.Empty,
                Title = string.IsNullOrWhiteSpace(snapshot.Error.Title)
                    ? "Something went wrong"
                    : snapshot.Error.Title,
                Message = snapshot.Error.Message ?? string.Empty,
                Hint = providerLimit ? string.Empty : snapshot.Error.Hint ?? string.Empty,
                ResetCommand = providerLimit ? SwitchProviderCommand : ResetSessionCommand,
            };
        _errorCard = nextErrorCard is not null && _errorCard is not null && SameErrorCard(_errorCard, nextErrorCard)
            ? _errorCard
            : nextErrorCard;

        ApplyCompaction(snapshot);
        ApplyEngine(snapshot);
        ApplyTurns(snapshot, resetWindow: profileChanged || sessionRestoredChanged);
        Staging.ApplyStaging(snapshot.Staging);
        NotifyClearStagingCommand();

        _markers = snapshot.CompactionMarkers is null ? [] : [.. snapshot.CompactionMarkers];

        UpdateTurnCounterProperties();

        RebuildStream(effectiveSnapshot);
        Companion.ApplySnapshot(effectiveSnapshot);
        GearDiff.Update(effectiveSnapshot.Staging, effectiveSnapshot.GearSlots);

        NotifySnapshotDerived();
    }

    public void RefreshActivePack()
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(RefreshActivePack);
            return;
        }

        if (_lastSnapshot is null)
        {
            return;
        }

        UiSnapshot refreshed = _lastSnapshot;
        if (_packRuntime?.CurrentLiveState is { } runtimeState)
        {
            refreshed = refreshed with { PackLiveState = runtimeState };
        }

        _lastSnapshot = refreshed;
        string activeKey = string.IsNullOrWhiteSpace(refreshed.ActiveProfile) ? "poe2" : refreshed.ActiveProfile;
        ProfileSummary? profile = refreshed.Profiles?.FirstOrDefault(item =>
            string.Equals(item.Key, activeKey, StringComparison.Ordinal));
        string displayName = !string.IsNullOrWhiteSpace(profile?.DisplayName)
            ? profile.DisplayName
            : activeKey;
        UpdateStarterPrompts(activeKey, displayName, profile);
        Companion.ApplySnapshot(refreshed);
    }

    public bool HandleEscape()
    {
        if (GearDiff.HandleEscape())
        {
            return true;
        }

        if (IsCompanionOverlay && _isCompanionOpen)
        {
            if (Companion.HandleEscape())
            {
                return true;
            }

            IsCompanionOpen = false;
            return true;
        }

        if (IsCompanionInlineVisible && Companion.HandleEscape())
        {
            return true;
        }

        if (CanCancelTurn)
        {
            CancelTurnCommand.Execute(null);
            return true;
        }

        return false;
    }

    public void SetAdaptiveState(AdaptiveState adaptive)
    {
        SetAdaptiveState(adaptive, 0);
    }

    public void SetAdaptiveState(AdaptiveState adaptive, double width)
    {
        bool adaptiveChanged = _adaptive != adaptive;
        if (adaptiveChanged)
        {
            _adaptive = adaptive;
        }

        bool workspaceChanged = false;
        if (double.IsFinite(width) && width > 0 && Math.Abs(_workspaceWidth - width) >= 0.5)
        {
            _workspaceWidth = width;
            workspaceChanged = true;
        }

        bool companionChanged = false;
        if (!_companionDefaultApplied && double.IsFinite(width) && width > 0)
        {
            _companionDefaultApplied = true;
            if (!_companionUserToggled
                && width < CompanionDefaultOpenBreakpoint
                && _isCompanionOpen)
            {
                _isCompanionOpen = false;
                companionChanged = true;
            }
        }

        if (!adaptiveChanged && !companionChanged && !workspaceChanged)
        {
            return;
        }

        if (adaptiveChanged)
        {
            OnPropertyChanged(nameof(Adaptive));
            OnPropertyChanged(nameof(ShowCompanionToggle));
            OnPropertyChanged(nameof(ShowTurnCounterText));
            OnPropertyChanged(nameof(ShowProfileLabel));
            OnPropertyChanged(nameof(HeaderContextColumnWidth));
            OnPropertyChanged(nameof(IsCompact));
            OnPropertyChanged(nameof(ConversationPillText));
        }

        if (adaptiveChanged || workspaceChanged)
        {
            OnPropertyChanged(nameof(CompanionMaxWidth));
            OnPropertyChanged(nameof(CompanionWidth));
            OnPropertyChanged(nameof(CompanionDrawerWidth));
        }

        if (companionChanged)
        {
            OnPropertyChanged(nameof(IsCompanionOpen));
        }

        NotifyCompanionVisibility();
    }

    public void ApplyMicLevel(double level, double elapsedSeconds)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => ApplyMicLevel(level, elapsedSeconds));
            return;
        }

        double clamped = double.IsFinite(level) ? Math.Clamp(level, 0, 1) : 0;
        double elapsed = double.IsFinite(elapsedSeconds) && elapsedSeconds >= 0 ? elapsedSeconds : 0;
        MicLevel = clamped;
        RecordingElapsedS = elapsed;
        if (_lastSnapshot is not null)
        {
            _lastSnapshot = _lastSnapshot with { MicLevel = clamped, RecordingElapsedS = elapsed };
        }

        foreach (TurnItemViewModel turn in Turns)
        {
            if (turn.IsListening)
            {
                turn.UpdateLiveLevel(clamped, elapsed);
            }
        }

        foreach (TurnItemViewModel turn in StreamItems.OfType<TurnItemViewModel>())
        {
            if (turn.IsListening)
            {
                turn.UpdateLiveLevel(clamped, elapsed);
            }
        }
    }

    public void ApplyClientLog(ClientLogState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => ApplyClientLog(state));
            return;
        }

        if (_lastSnapshot is not null)
        {
            _lastSnapshot = _lastSnapshot with { ClientLog = state };
        }

        Companion.UpdateClientLog(state);
    }

    public void ApplyPackLiveState(PackLiveState? state)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => ApplyPackLiveState(state));
            return;
        }

        if (_lastSnapshot is not null)
        {
            _lastSnapshot = _lastSnapshot with { PackLiveState = state };
        }

        Companion.UpdatePackLiveState(state);
    }

    public void ApplyGearSlots(IReadOnlyList<GearSlotInfo> slots)
    {
        ArgumentNullException.ThrowIfNull(slots);
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => ApplyGearSlots(slots));
            return;
        }

        if (_lastSnapshot is not null)
        {
            _lastSnapshot = _lastSnapshot with { GearSlots = slots };
        }

        Companion.UpdateGearSlots(slots);
        GearDiff.Update(_lastSnapshot?.Staging, slots);
    }

    public void ApplyStaging(StagingState? staging)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => ApplyStaging(staging));
            return;
        }

        if (_lastSnapshot is not null)
        {
            _lastSnapshot = _lastSnapshot with { Staging = staging ?? new StagingState() };
        }

        Staging.ApplyStaging(staging);
        Companion.UpdatePackStaging(staging);
        NotifyClearStagingCommand();
        GearDiff.Update(staging ?? new StagingState(), _lastSnapshot?.GearSlots ?? []);
    }

    public bool ApplyToken(string turnId, string text)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => ApplyToken(turnId, text));
            return true;
        }

        TurnItemViewModel? turn = Turns.FirstOrDefault(item =>
            string.Equals(item.TurnId, turnId, StringComparison.Ordinal));
        if (turn is null)
        {
            return false;
        }

        turn.AppendToken(text);
        SyncAllTurnRecord(turnId, record => record with
        {
            Answer = turn.Answer,
            Status = turn.Status,
        });
        return true;
    }

    public bool ApplyTurnDone(UiTurnDoneEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => ApplyTurnDone(evt));
            return true;
        }

        TurnItemViewModel? turn = Turns.FirstOrDefault(item =>
            string.Equals(item.TurnId, evt.TurnId, StringComparison.Ordinal));
        if (turn is null)
        {
            return false;
        }

        if (evt.Cancelled)
        {
            turn.MarkCancelled(evt.Answer, evt.Timings, evt.Model);
        }
        else
        {
            turn.MarkDone(evt.Answer, evt.Timings, evt.Model);
        }

        ApplyAnswerSource(turn);

        SyncAllTurnRecord(evt.TurnId, record => record with
        {
            Answer = turn.Answer,
            Status = turn.Status,
            Model = turn.Model,
            SttMs = turn.SttMs,
            TtftMs = turn.TtftMs,
            TtsMs = turn.TtsMs,
            TotalMs = turn.TotalMs,
        });
        TurnCount = evt.TurnCount;
        if (evt.MaxTurns > 0)
        {
            MaxTurns = evt.MaxTurns;
        }

        UpdateTurnCounterProperties();
        if (_lastSnapshot is not null)
        {
            _lastSnapshot = _lastSnapshot with { TurnCount = TurnCount, MaxTurns = MaxTurns };
        }

        Companion.UpdateSession(TurnCount, MaxTurns);
        NotifySnapshotDerived();
        return true;
    }

    public bool ApplyTrade2Search(string turnId, Trade2SearchOffer offer)
    {
        if (string.IsNullOrEmpty(turnId))
        {
            return false;
        }

        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => ApplyTrade2Search(turnId, offer));
            return true;
        }

        Trade2SearchOffer? sanitized = SnapshotBuilder.TrySanitizeTrade2Search(offer);
        if (sanitized is null)
        {
            return false;
        }

        TurnItemViewModel? turn = Turns.FirstOrDefault(item =>
            string.Equals(item.TurnId, turnId, StringComparison.Ordinal));
        if (turn is null)
        {
            return false;
        }

        turn.SetTrade2Search(sanitized);
        SyncAllTurnRecord(turnId, record => record with { Trade2Search = sanitized });
        return true;
    }

    private void OpenTrade2Uri(Uri uri)
    {
        if (!Poe2TradeLinkBuilder.IsAllowedTrade2Uri(uri))
        {
            _toasts.ShowError("Blocked invalid Trade2 search link.");
            return;
        }

        _onOpenTrade2Uri?.Invoke(uri);
    }

    private void CopyTrade2Link(string link)
    {
        _clipboard.WriteText(link);
        _toasts.ShowSuccess("Copied Trade2 search link");
    }

    private void ReportTrade2Error(string message)
    {
        if (!string.IsNullOrWhiteSpace(message))
        {
            _toasts.ShowError(message);
        }
    }

    public bool ApplyWikiKnowledge(string turnId, WikiKnowledgeCardInfo knowledge)
    {
        if (string.IsNullOrEmpty(turnId))
        {
            return false;
        }

        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => ApplyWikiKnowledge(turnId, knowledge));
            return true;
        }

        WikiKnowledgeCardInfo? sanitized = SnapshotBuilder.TrySanitizeWikiKnowledge(knowledge, _wikiIconCacheRoot);
        if (sanitized is null)
        {
            return false;
        }

        TurnItemViewModel? turn = Turns.FirstOrDefault(item =>
            string.Equals(item.TurnId, turnId, StringComparison.Ordinal));
        if (turn is null)
        {
            return false;
        }

        turn.SetWikiKnowledge(sanitized);
        SyncAllTurnRecord(turnId, record => record with { WikiKnowledge = sanitized });
        return true;
    }

    private void OpenWikiUri(Uri uri)
    {
        if (!Poe2WikiNetworkGuard.IsAllowedWikiPageUri(uri))
        {
            _toasts.ShowError("Blocked invalid poe2wiki.net link.");
            return;
        }

        _onOpenWikiUri?.Invoke(uri);
    }

    private void ReportWikiError(string message)
    {
        if (!string.IsNullOrWhiteSpace(message))
        {
            _toasts.ShowError(message);
        }
    }

    public void ApplyContextReloaded(UiContextReloadedEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => ApplyContextReloaded(evt));
            return;
        }

        int nextTurnCount = Math.Max(0, evt.TurnCount);
        int nextMaxTurns = evt.MaxTurns > 0 ? evt.MaxTurns : MaxTurns;
        TurnCount = nextTurnCount;
        MaxTurns = nextMaxTurns;
        _contextUsage = null;

        if (State == UiState.Error)
        {
            State = UiState.Ready;
            _errorCard = null;
        }

        List<CompactionMarker> updatedMarkers = [.. _markers];
        if (evt.Marker is CompactionMarker marker)
        {
            bool alreadyPresent = updatedMarkers.Any(existing => Equals(existing, marker));
            if (!alreadyPresent)
            {
                updatedMarkers.Add(marker);
            }
        }
        else if (Turns.Count > 0)
        {
            string normalizedReason = string.IsNullOrWhiteSpace(evt.Reason)
                ? CompactionMarker.ContextReloadKind
                : evt.Reason.Trim();
            string normalizedLabel = string.IsNullOrWhiteSpace(evt.Label)
                ? (normalizedReason.Contains("profile", StringComparison.OrdinalIgnoreCase)
                    ? CompactionMarker.DefaultProfileReloadLabel
                    : CompactionMarker.DefaultContextReloadLabel)
                : evt.Label.Trim();
            string? afterTurnId = Turns[^1].TurnId;
            var fallbackMarker = new CompactionMarker
            {
                AfterTurnId = string.IsNullOrEmpty(afterTurnId) ? null : afterTurnId,
                At = _clock.UnixSeconds,
                Reason = normalizedReason,
                Kind = CompactionMarker.ContextReloadKind,
                Label = normalizedLabel,
            };
            bool duplicateLatest = updatedMarkers.Count > 0
                && updatedMarkers[^1].IsContextReload
                && string.Equals(updatedMarkers[^1].AfterTurnId, fallbackMarker.AfterTurnId, StringComparison.Ordinal)
                && string.Equals(updatedMarkers[^1].Label, fallbackMarker.Label, StringComparison.Ordinal);
            if (!duplicateLatest)
            {
                updatedMarkers.Add(fallbackMarker);
            }
        }

        _markers = updatedMarkers;

        UiSnapshot next = (_lastSnapshot ?? new UiSnapshot
        {
            State = State,
            Mode = Mode,
            Detail = Detail,
        }) with
        {
            State = State,
            Error = State == UiState.Error ? _lastSnapshot?.Error : null,
            TurnCount = nextTurnCount,
            MaxTurns = nextMaxTurns,
            ContextUsage = null,
            CompactionMarkers = _markers,
        };
        _lastSnapshot = next;

        UpdateTurnCounterProperties();
        RecomputeCompactionDerived();
        RebuildStream(next);
        Companion.UpdateSession(TurnCount, MaxTurns);
        Companion.ApplySnapshot(next);
        NotifySnapshotDerived();
    }

    private static bool SameErrorCard(ErrorCardViewModel left, ErrorCardViewModel right)
    {
        return string.Equals(left.Title, right.Title, StringComparison.Ordinal)
            && string.Equals(left.Message, right.Message, StringComparison.Ordinal)
            && string.Equals(left.Hint, right.Hint, StringComparison.Ordinal)
            && string.Equals(left.Code, right.Code, StringComparison.Ordinal)
            && ReferenceEquals(left.ResetCommand, right.ResetCommand);
    }

    public void ApplyStateEvent(
        UiState state,
        PttMode? mode,
        string detail,
        double? startedAt)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => ApplyStateEvent(state, mode, detail, startedAt));
            return;
        }

        UiSnapshot next = (_lastSnapshot ?? new UiSnapshot
        {
            State = State,
            Mode = Mode,
            Detail = Detail,
        }) with
        {
            State = state,
            Mode = mode,
            Detail = detail ?? string.Empty,
            StartedAt = startedAt,
        };
        if (state != UiState.Listening)
        {
            next = next with { MicLevel = 0, RecordingElapsedS = 0 };
        }

        if (state != UiState.Error)
        {
            next = next with { Error = null };
        }

        _lastSnapshot = next;
        State = next.State;
        Mode = next.Mode;
        Detail = next.Detail;
        MicLevel = next.MicLevel;
        RecordingElapsedS = next.RecordingElapsedS;
        if (state != UiState.Error)
        {
            _errorCard = null;
        }

        if (IsTapMode && state != UiState.Listening && _activePressMode is not null)
        {
            _activePressMode = null;
            NotifyPressedState();
        }

        if (EndsReplay(state))
        {
            ClearReplayTracking();
        }

        if (state == UiState.Ready)
        {
            foreach (TurnItemViewModel turn in Turns)
            {
                turn.CloseActiveStatus();
            }
        }

        ApplyCompaction(next);
        RebuildStream(next);
        NotifySnapshotDerived();
    }

    public async Task PressPtt(PttMode mode)
    {
        if (State == UiState.Starting)
        {
            return;
        }

        bool firstPress = false;
        if (IsTapMode)
        {
            if (_activePressMode is null)
            {
                _activePressMode = mode;
                firstPress = true;
                NotifyPressedState();
            }
            else if (State != UiState.Listening)
            {
                return;
            }
        }
        else
        {
            if (_activePressMode is not null)
            {
                return;
            }

            _activePressMode = mode;
            firstPress = true;
            NotifyPressedState();
        }

        try
        {
            await _orchestrator.HandlePttAsync(new PttEvent(mode, PttAction.Press, _clock.MonotonicSeconds));
        }
        catch (Exception ex)
        {
            if (firstPress)
            {
                _activePressMode = null;
                NotifyPressedState();
            }

            _toasts.ShowError($"Could not start listening: {RelativeTimeFormatter.ErrorText(ex)}");
        }
    }

    public async Task ReleasePtt(PttMode mode)
    {
        if (IsTapMode || _activePressMode is null)
        {
            return;
        }

        PttMode active = _activePressMode.Value;
        _ = mode;
        _activePressMode = null;
        NotifyPressedState();
        try
        {
            await _orchestrator.HandlePttAsync(new PttEvent(active, PttAction.Release, _clock.MonotonicSeconds));
        }
        catch (Exception ex)
        {
            _toasts.ShowError($"Could not release push to talk: {RelativeTimeFormatter.ErrorText(ex)}");
        }
    }

    public async Task SendComposerAsync()
    {
        if (!CanSendComposer)
        {
            return;
        }

        string text = ComposerText.Trim();
        if (text.Length == 0)
        {
            return;
        }

        string previous = ComposerText;
        await SubmitPromptTextAsync(text, clearComposerIfEquals: previous);
    }

    private async Task UseStarterPromptAsync(string? prompt)
    {
        string text = (prompt ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return;
        }

        DismissFirstRunHints();
        await SubmitPromptTextAsync(text, clearComposerIfEquals: null);
    }

    private async Task SubmitPromptTextAsync(string text, string? clearComposerIfEquals)
    {
        if (!CanSubmitPrompt || text.Length == 0)
        {
            return;
        }

        IsSending = true;
        try
        {
            bool accepted = await _orchestrator.SubmitTextTurnAsync(text, SpeakTypedReplies);
            if (accepted)
            {
                if (clearComposerIfEquals is not null
                    && string.Equals(ComposerText, clearComposerIfEquals, StringComparison.Ordinal))
                {
                    ComposerText = string.Empty;
                }
            }
            else
            {
                _toasts.ShowError("Cannot send while listening, thinking, or compacting");
            }
        }
        catch (Exception ex)
        {
            _toasts.ShowError($"Could not send message: {RelativeTimeFormatter.ErrorText(ex)}");
        }
        finally
        {
            IsSending = false;
        }
    }

    public async Task SmartPasteAsync(Action<string> insertPlainText)
    {
        ArgumentNullException.ThrowIfNull(insertPlainText);
        string? text;
        try
        {
            text = _clipboard.ReadText();
        }
        catch (Exception ex)
        {
            _toasts.ShowError($"Could not read clipboard: {RelativeTimeFormatter.ErrorText(ex)}");
            return;
        }

        if (!string.IsNullOrEmpty(text))
        {
            ParsedPoe2Item? parsed = null;
            try
            {
                parsed = ItemParser.Parse(text);
            }
            catch (FormatException)
            {
            }

            if (parsed is not null)
            {
                try
                {
                    _ = _orchestrator.StageClipboardText(parsed.RawText);
                    string label = !string.IsNullOrWhiteSpace(parsed.Name)
                        ? parsed.Name
                        : !string.IsNullOrWhiteSpace(parsed.BaseType)
                            ? parsed.BaseType
                            : parsed.ItemClass;
                    _toasts.ShowSuccess($"Staged item: {label}");
                }
                catch (Exception ex)
                {
                    _toasts.ShowError($"Could not stage item: {RelativeTimeFormatter.ErrorText(ex)}");
                }

                return;
            }
        }

        try
        {
            bool imageStaged = await _orchestrator.StageClipboardImageAsync();
            if (imageStaged)
            {
                _toasts.ShowSuccess("Staged clipboard image");
                return;
            }
        }
        catch (Exception ex)
        {
            _toasts.ShowError($"Could not stage clipboard image: {RelativeTimeFormatter.ErrorText(ex)}");
        }

        if (!string.IsNullOrEmpty(text))
        {
            insertPlainText(text);
        }
    }

    public Task PastePlainTextAsync(Action<string> insertPlainText)
    {
        ArgumentNullException.ThrowIfNull(insertPlainText);
        try
        {
            string? text = _clipboard.ReadText();
            if (!string.IsNullOrEmpty(text))
            {
                insertPlainText(text);
            }
        }
        catch (Exception ex)
        {
            _toasts.ShowError($"Could not paste: {RelativeTimeFormatter.ErrorText(ex)}");
        }

        return Task.CompletedTask;
    }

    public async Task AttachScreenAsync()
    {
        try
        {
            await _orchestrator.HandleActionAsync(new ActionEvent(HotkeyActionKind.SnapVision, _clock.MonotonicSeconds));
        }
        catch (Exception ex)
        {
            _toasts.ShowError($"Could not stage screenshot: {RelativeTimeFormatter.ErrorText(ex)}");
        }
    }

    public async Task AttachClipboardAsync()
    {
        try
        {
            string? text = _clipboard.ReadText();
            if (!string.IsNullOrWhiteSpace(text))
            {
                await _orchestrator.HandleActionAsync(new ActionEvent(HotkeyActionKind.SnapClipboard, _clock.MonotonicSeconds));
                return;
            }

            bool staged = await _orchestrator.StageClipboardImageAsync();
            if (!staged)
            {
                _toasts.ShowInfo("Clipboard is empty");
            }
        }
        catch (Exception ex)
        {
            _toasts.ShowError($"Could not stage clipboard: {RelativeTimeFormatter.ErrorText(ex)}");
        }
    }

    private async Task PersistSpeakTypedRepliesAsync(bool value)
    {
        if (_configService is null)
        {
            return;
        }

        int version = ++_speakPersistVersion;
        try
        {
            await _configService.PatchAsync(new ConfigPatch
            {
                Ui = new UiConfigPatch { SpeakTypedReplies = value },
            });
        }
        catch (Exception ex)
        {
            if (version != _speakPersistVersion)
            {
                return;
            }

            _applyingUiSettings = true;
            try
            {
                SpeakTypedReplies = !value;
            }
            finally
            {
                _applyingUiSettings = false;
            }

            _toasts.ShowError($"Could not save speak-replies setting: {RelativeTimeFormatter.ErrorText(ex)}");
        }
    }

    public void CopyAnswer(string? turnId)
    {
        _ = CopyAnswerAsync(turnId);
    }

    public void CopyQuestion(string? turnId)
    {
        _ = CopyQuestionAsync(turnId);
    }

    public async Task CopyQuestionAsync(string? turnId)
    {
        if (string.IsNullOrEmpty(turnId))
        {
            return;
        }

        TurnItemViewModel? turn = Turns.FirstOrDefault(item =>
            string.Equals(item.TurnId, turnId, StringComparison.Ordinal));
        if (turn is null || !turn.CanCopyQuestion)
        {
            return;
        }

        string question = turn.Question;
        try
        {
            await Task.Run(() => _clipboard.WriteText(question)).ConfigureAwait(true);
            await _dispatcher.InvokeAsync(() => _toasts.ShowSuccess("Copied question")).ConfigureAwait(true);
        }
        catch (Exception)
        {
            await _dispatcher.InvokeAsync(() => _toasts.ShowError("Could not copy question")).ConfigureAwait(true);
        }
    }

    public void RetryTurn(string? turnId)
    {
        _ = RetryTurnAsync(turnId);
    }

    public async Task RetryTurnAsync(string? turnId)
    {
        if (Volatile.Read(ref _disposed) != 0 || string.IsNullOrEmpty(turnId))
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            await _dispatcher.InvokeAsync(() => RetryTurnCoreAsync(turnId)).ConfigureAwait(true);
            return;
        }

        await RetryTurnCoreAsync(turnId).ConfigureAwait(true);
    }

    private async Task RetryTurnCoreAsync(string turnId)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        TurnItemViewModel? turn = Turns.FirstOrDefault(item =>
            string.Equals(item.TurnId, turnId, StringComparison.Ordinal));
        if (turn is null || !turn.CanRetry)
        {
            return;
        }

        var request = new RetryTurnRequest
        {
            TurnId = turn.TurnId,
            Prompt = turn.Question,
            Mode = turn.Mode,
            Attachments = [.. turn.AttachmentSummaries],
            SpeakReply = turn.Mode == PttMode.Typed ? SpeakTypedReplies : true,
        };

        IsSending = true;
        try
        {
            bool accepted = await _orchestrator.RetryTurnAsync(request).ConfigureAwait(true);
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            if (!accepted)
            {
                if (string.IsNullOrWhiteSpace(request.Prompt))
                {
                    _toasts.ShowError("Cannot retry this turn because its attachments are no longer available");
                }
                else
                {
                    _toasts.ShowInfo("Cannot retry while listening, thinking, or compacting");
                }
            }
        }
        catch (Exception ex)
        {
            if (Volatile.Read(ref _disposed) == 0)
            {
                _toasts.ShowError($"Could not retry message: {RelativeTimeFormatter.ErrorText(ex)}");
            }
        }
        finally
        {
            IsSending = false;
        }
    }

    public async Task ReplayAnswerAsync(string? turnId)
    {
        if (string.IsNullOrEmpty(turnId))
        {
            return;
        }

        TurnItemViewModel? turn = Turns.FirstOrDefault(item =>
            string.Equals(item.TurnId, turnId, StringComparison.Ordinal));
        if (turn is null || !turn.CanReplay)
        {
            return;
        }

        SetReplayingTurn(turn.TurnId);
        try
        {
            bool accepted = await _orchestrator.ReplayTurnAudioAsync(turn.Answer).ConfigureAwait(true);
            if (!accepted)
            {
                ClearReplayTracking();
                _toasts.ShowInfo("Cannot replay while listening or thinking");
            }
        }
        catch (Exception)
        {
            ClearReplayTracking();
            _toasts.ShowError("Could not replay answer");
        }
    }

    private async Task ToggleConversationAsync()
    {
        try
        {
            await _orchestrator.ToggleConversationAsync();
        }
        catch (Exception ex)
        {
            _toasts.ShowError($"Could not toggle conversation mode: {RelativeTimeFormatter.ErrorText(ex)}");
        }
    }

    public async Task ToggleMuteAsync()
    {
        bool next = !_ttsMuted;
        if (_configService is null)
        {
            _ttsMuted = next;
            OnPropertyChanged(nameof(IsTtsMuted));
            return;
        }

        try
        {
            ConfigPatchResult result = await _configService.PatchAsync(new ConfigPatch
            {
                Audio = new AudioConfigPatch { TtsMuted = next },
            }).ConfigureAwait(true);
            bool applied = result.Config.Audio.TtsMuted;
            _ttsMuted = applied;
            OnPropertyChanged(nameof(IsTtsMuted));

            if (_lastSnapshot is not null)
            {
                _lastSnapshot = _lastSnapshot with
                {
                    Ui = (_lastSnapshot.Ui ?? new UiSettingsView()) with { TtsMuted = applied },
                };
            }
        }
        catch (Exception)
        {
            _toasts.ShowError("Could not change voice mute");
        }
    }

    public async Task ToggleMicMuteAsync()
    {
        try
        {
            await _orchestrator.ToggleMicMuteAsync();
        }
        catch (Exception ex)
        {
            _toasts.ShowError($"Could not change open mic pause: {RelativeTimeFormatter.ErrorText(ex)}");
        }
    }

    public async Task StageDroppedFilesAsync(IReadOnlyList<string> paths)
    {
        if (paths is null)
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            await _dispatcher.InvokeAsync(() => StageDroppedFilesAsync(paths)).ConfigureAwait(true);
            return;
        }

        if (_dropInFlight)
        {
            return;
        }

        _dropInFlight = true;
        int staged = 0;
        int skipped = 0;
        int failed = 0;
        try
        {
            foreach (string rawPath in paths)
            {
                if (string.IsNullOrWhiteSpace(rawPath))
                {
                    skipped++;
                    continue;
                }

                string? mime = GetSupportedImageMime(rawPath);
                if (mime is null)
                {
                    skipped++;
                    continue;
                }

                try
                {
                    var info = new FileInfo(rawPath);
                    if (!info.Exists || info.Length <= 0 || info.Length > MaxDropImageBytes)
                    {
                        skipped++;
                        continue;
                    }

                    byte[] bytes = await File.ReadAllBytesAsync(rawPath).ConfigureAwait(true);
                    if (bytes.Length <= 0 || bytes.Length > MaxDropImageBytes)
                    {
                        skipped++;
                        continue;
                    }

                    bool accepted = await _orchestrator
                        .StageImageBytesAsync(bytes, mime, Path.GetFileName(rawPath))
                        .ConfigureAwait(true);
                    if (accepted)
                    {
                        staged++;
                    }
                    else
                    {
                        failed++;
                    }
                }
                catch (Exception)
                {
                    failed++;
                }
            }

            int rejected = skipped + failed;
            if (staged > 0 && rejected == 0)
            {
                _toasts.ShowSuccess($"Staged {staged} image{(staged == 1 ? string.Empty : "s")}");
            }
            else if (staged > 0)
            {
                _toasts.ShowInfo($"Staged {staged} image(s); skipped {rejected} file(s)");
            }
            else
            {
                _toasts.ShowError("Only PNG, JPG, and BMP images up to 25 MB can be staged");
            }
        }
        finally
        {
            _dropInFlight = false;
        }
    }

    public void OpenStagedImage(string? itemId)
    {
        if (string.IsNullOrEmpty(itemId))
        {
            return;
        }

        StagedItemViewModel? item = Staging.Find(itemId);
        if (item?.Preview is not ImagePreview preview)
        {
            return;
        }

        OpenImageRequested?.Invoke(new ImageLightboxRequest(preview, $"{item.Label} \u00b7 {item.DetailDisplay}"));
    }

    public void OpenAttachmentImage(ImagePreview? preview, string label, string detail)
    {
        if (preview is null)
        {
            return;
        }

        string candidateLabel = label ?? string.Empty;
        string candidateDetail = detail ?? string.Empty;
        OpenImageRequested?.Invoke(new ImageLightboxRequest(preview, $"{candidateLabel} \u00b7 {candidateDetail}"));
    }

    internal static string? GetSupportedImageMime(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".bmp" => "image/bmp",
            _ => null,
        };
    }

    internal static bool IsSupportedDropImage(string path)
    {
        if (GetSupportedImageMime(path) is null)
        {
            return false;
        }

        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length > 0 && info.Length <= MaxDropImageBytes;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void ReplayAnswer(string turnId)
    {
        _ = ReplayAnswerAsync(turnId);
    }

    private void RaiseOpenImage(ImageLightboxRequest request)
    {
        OpenImageRequested?.Invoke(request);
    }

    public async Task CopyAnswerAsync(string? turnId)
    {
        if (string.IsNullOrEmpty(turnId))
        {
            return;
        }

        TurnItemViewModel? turn = Turns.FirstOrDefault(item =>
            string.Equals(item.TurnId, turnId, StringComparison.Ordinal));
        if (turn is null || !turn.CanCopy)
        {
            return;
        }

        string answer = turn.Answer;
        try
        {
            await Task.Run(() => _clipboard.WriteText(answer)).ConfigureAwait(true);
            await _dispatcher.InvokeAsync(() => _toasts.ShowSuccess("Copied answer text")).ConfigureAwait(true);
        }
        catch (Exception)
        {
            await _dispatcher.InvokeAsync(() => _toasts.ShowError("Could not copy answer")).ConfigureAwait(true);
        }
    }

    public void MarkPlayerProfilePromptDismissed(string profileKey)
    {
        if (string.IsNullOrWhiteSpace(profileKey))
        {
            return;
        }

        if (_dismissedPlayerProfilePrompts.Add(profileKey))
        {
            OnPropertyChanged(nameof(ShowPlayerProfilePrompt));
            OnPropertyChanged(nameof(ShowStarterPrompts));
        }
    }

    public void UndoChange(int rev)
    {
        var key = (IsSoul: false, Rev: rev);
        if (_memory is null || _pendingUndos.Contains(key))
        {
            return;
        }

        _pendingUndos.Add(key);
        SetChipUndoPending(isSoul: false, rev, true);
        NotifyUndoCommand();
        try
        {
            ApplyResult result = _memory.Undo(ActiveProfileKey, rev, MemoryOrigin.Ui);
            foreach (TurnItemViewModel turn in Turns)
            {
                turn.MarkUndone(rev);
            }

            string message = string.IsNullOrWhiteSpace(result.Summary) ? "Undid change" : result.Summary;
            _toasts.ShowSuccess(message);
        }
        catch (Exception ex)
        {
            _toasts.ShowError($"Could not undo change: {RelativeTimeFormatter.ErrorText(ex)}");
        }
        finally
        {
            _pendingUndos.Remove(key);
            SetChipUndoPending(isSoul: false, rev, false);
            NotifyUndoCommand();
        }
    }

    public void UndoSoulChange(int soulRev)
    {
        var key = (IsSoul: true, Rev: soulRev);
        if (_soulStore is null || _pendingUndos.Contains(key))
        {
            return;
        }

        _pendingUndos.Add(key);
        SetChipUndoPending(isSoul: true, soulRev, true);
        NotifyUndoCommand();
        try
        {
            SoulUpdateResult result = _soulStore.Undo(soulRev, MemoryOrigin.Ui);
            foreach (TurnItemViewModel turn in Turns)
            {
                turn.MarkUndone(ChangeKind.Soul, soulRev);
            }

            string message = string.IsNullOrWhiteSpace(result.Summary) ? "Undid Soul change" : result.Summary;
            _toasts.ShowSuccess(message);
        }
        catch (Exception ex)
        {
            _toasts.ShowError($"Could not undo Soul change: {RelativeTimeFormatter.ErrorText(ex)}");
        }
        finally
        {
            _pendingUndos.Remove(key);
            SetChipUndoPending(isSoul: true, soulRev, false);
            NotifyUndoCommand();
        }
    }

    internal void ApplySoulUpdated(UiSoulUpdatedEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);
        if (evt.Change.Undoes is int undoneRev)
        {
            foreach (TurnItemViewModel turn in Turns)
            {
                turn.MarkUndone(ChangeKind.Soul, undoneRev);
            }
        }

        if (!string.IsNullOrEmpty(evt.TurnId))
        {
            TurnItemViewModel? turn = Turns.FirstOrDefault(
                item => string.Equals(item.TurnId, evt.TurnId, StringComparison.Ordinal));
            if (turn is not null)
            {
                bool isPending = _pendingUndos.Contains((evt.Change.Kind == ChangeKind.Soul, evt.Change.Rev));
                turn.AddMemoryChip(evt.Change, isPending);
            }
        }

        NotifyUndoCommand();
    }

    private void HandleChipUndo(ChangeKind kind, int rev)
    {
        if (kind == ChangeKind.Soul)
        {
            UndoSoulChange(rev);
            return;
        }

        UndoChange(rev);
    }

    public void RemoveStagedItem(string itemId)
    {
        if (string.IsNullOrWhiteSpace(itemId))
        {
            return;
        }

        try
        {
            _ = _orchestrator.RemoveStagedItem(itemId);
            Staging.RemoveLocal(itemId);
            _toasts.ShowSuccess("Removed staged item");
        }
        catch (KeyNotFoundException)
        {
            Staging.RemoveLocal(itemId);
        }
        catch (Exception ex)
        {
            _toasts.ShowError($"Could not remove staged item: {RelativeTimeFormatter.ErrorText(ex)}");
        }
    }

    public void ClearStaging()
    {
        try
        {
            _orchestrator.ClearStaging();
            Staging.ClearLocal();
            _toasts.ShowSuccess("Cleared staged items");
        }
        catch (Exception ex)
        {
            _toasts.ShowError($"Could not clear staged items: {RelativeTimeFormatter.ErrorText(ex)}");
        }
    }

    private async Task CompactNowAsync()
    {
        if (_compactPending)
        {
            return;
        }

        _compactPending = true;
        NotifyCompactionProperties();
        try
        {
            await _orchestrator.RequestCompactionAsync(CompactionReason.Manual, "now");
        }
        catch (Exception ex)
        {
            _toasts.ShowError($"Could not compact chat: {RelativeTimeFormatter.ErrorText(ex)}");
        }
        finally
        {
            _compactPending = false;
            NotifyCompactionProperties();
        }
    }

    private async Task ResetSessionAsync()
    {
        try
        {
            await _orchestrator.ResetSessionAsync();
            ApplyLocalReset();
            _toasts.ShowSuccess("Started a new chat");
        }
        catch (Exception ex)
        {
            _toasts.ShowError($"Could not reset session: {RelativeTimeFormatter.ErrorText(ex)}");
        }
    }

    private async Task StopSpeakingAsyncCore()
    {
        if (_isCancelling)
        {
            return;
        }

        bool wasThinking = State == UiState.Thinking;
        IsCancelling = true;
        try
        {
            await _orchestrator.StopSpeakingAsync();
            _toasts.ShowSuccess(wasThinking ? "Cancelled response" : "Stopped speaking");
        }
        catch (Exception ex)
        {
            string action = wasThinking ? "cancel response" : "stop speaking";
            _toasts.ShowError($"Could not {action}: {RelativeTimeFormatter.ErrorText(ex)}");
        }
        finally
        {
            IsCancelling = false;
        }
    }

    private void ApplyLocalReset()
    {
        int autoAt = _compactionState.AutoAtTurns;
        _pendingUndos.Clear();
        _compactPending = false;
        _activePressMode = null;
        ClearReplayTracking();
        _sessionRestored = null;
        ResetTurnWindow();
        foreach (TurnItemViewModel turn in Turns)
        {
            turn.DisableRetry();
        }

        Turns.Clear();
        _markers = [];
        Staging.ClearLocal();
        _errorCard = null;
        _compactionState = new CompactionState { Status = "idle", AutoAtTurns = autoAt };
        _compactionNotice = string.Empty;
        _isCompactionFailed = false;
        _isCompactionCancelled = false;
        _isCompacting = false;
        _canCompact = false;
        _compactTooltip = "Nothing to compact yet";
        _headerSubtitle = string.Empty;
        _hasHeaderSubtitle = false;
        TurnCount = 0;
        State = UiState.Ready;
        Mode = null;
        Detail = string.Empty;
        MicLevel = 0;
        RecordingElapsedS = 0;
        RebuildStream(_lastSnapshot ?? new UiSnapshot { State = UiState.Ready });
        NotifyUndoCommand();
        NotifyPressedState();
        NotifyCompactionProperties();
        NotifySnapshotDerived();
    }

    private void ApplyCompaction(UiSnapshot snapshot)
    {
        CompactionState compaction = snapshot.Compaction ?? new CompactionState();
        _compactionState = compaction;
        AutoAtTurns = compaction.AutoAtTurns;
        bool running = string.Equals(compaction.Status, "running", StringComparison.OrdinalIgnoreCase);
        _isCompacting = running;
        _isCompactionSupported = _supportsCompaction?.Invoke() ?? true;

        bool failed = string.Equals(compaction.Status, "failed", StringComparison.OrdinalIgnoreCase)
            || (string.Equals(compaction.LastOutcome, "failed", StringComparison.OrdinalIgnoreCase)
                && compaction.LastError is not null);
        if (failed)
        {
            string reason = string.IsNullOrWhiteSpace(compaction.LastError) ? "Unknown error" : compaction.LastError;
            _compactionNotice = $"Compaction failed: {reason}";
            _isCompactionFailed = true;
            _isCompactionCancelled = false;
        }
        else if (string.Equals(compaction.LastOutcome, "cancelled", StringComparison.OrdinalIgnoreCase))
        {
            _compactionNotice = "Compaction skipped so Backseat could answer";
            _isCompactionFailed = false;
            _isCompactionCancelled = true;
        }
        else
        {
            _compactionNotice = string.Empty;
            _isCompactionFailed = false;
            _isCompactionCancelled = false;
        }

        string model = (snapshot.Engine?.LlmModel ?? string.Empty).Trim();
        string provider = LlmProviderCatalog.NormalizeKey(snapshot.Engine?.LlmProvider);
        if (running)
        {
            _headerSubtitle = "Compacting chat";
            _hasHeaderSubtitle = true;
        }
        else
        {
            var parts = new List<string>(2);
            if (!string.IsNullOrWhiteSpace(_profileSubtitleName))
            {
                parts.Add(_profileSubtitleName);
            }

            string modelLabel = provider == LlmProviderCatalog.Agy
                ? model
                : model.Length > 0
                    ? $"{provider}/{model}"
                    : provider;
            if (!string.IsNullOrWhiteSpace(modelLabel))
            {
                parts.Add(modelLabel);
            }

            _headerSubtitle = string.Join(" \u00b7 ", parts);
            _hasHeaderSubtitle = _headerSubtitle.Length > 0;
        }

        RecomputeCompactionDerived();
    }

    private void RecomputeCompactionDerived()
    {
        bool idle = string.Equals(_compactionState.Status, "idle", StringComparison.OrdinalIgnoreCase);
        _canCompact = State == UiState.Ready
            && TurnCount >= 2
            && idle
            && !_compactPending
            && _isCompactionSupported;

        if (_isCompacting)
        {
            _compactTooltip = "Compacting chat";
        }
        else if (_canCompact)
        {
            _compactTooltip = "Summarize this chat and continue in a fresh session";
        }
        else if (!_isCompactionSupported)
        {
            _compactTooltip = "Compaction is unavailable";
        }
        else if (TurnCount < 2)
        {
            _compactTooltip = "Nothing to compact yet";
        }
        else if (State == UiState.Starting)
        {
            _compactTooltip = "Available once Backseat has started";
        }
        else if (State == UiState.Error)
        {
            _compactTooltip = "A broken session cannot summarize itself. Use Reset session in the error card.";
        }
        else
        {
            _compactTooltip = "Available when Backseat is ready";
        }
    }

    private void ApplyEngine(UiSnapshot snapshot)
    {
        EngineStatus engine = snapshot.Engine ?? new EngineStatus();
        StartingDescription = string.IsNullOrWhiteSpace(snapshot.Detail)
            ? DefaultStartingDescription
            : snapshot.Detail;

        if (snapshot.Warmup is { Steps.Count: > 0 } warmup)
        {
            ApplyWarmupSteps(warmup.Steps);
            return;
        }

        string provider = LlmProviderCatalog.NormalizeKey(engine.LlmProvider);
        string warmupFallback = provider == LlmProviderCatalog.Agy
            ? "Warming up agy session"
            : $"Warming up {provider} session";
        var rows = new (string Label, string Detail, bool Ready)[]
        {
            ("Client.txt", "Path of Exile 2 zone and character tracking", engine.ClientLogReady),
            (
                "Speech to text",
                string.IsNullOrWhiteSpace(engine.SttModel) ? "Whisper on GPU" : engine.SttModel,
                engine.SttReady),
            (
                "Text to speech",
                string.IsNullOrWhiteSpace(engine.TtsVoice) ? "Kokoro on GPU" : engine.TtsVoice,
                engine.TtsReady),
            (
                "Backseat model",
                string.IsNullOrWhiteSpace(engine.LlmModel) ? warmupFallback : engine.LlmModel,
                engine.LlmReady),
        };

        bool firstPending = true;
        var desired = new List<(string Label, string Detail, bool Ready, bool Running, bool Waiting)>(rows.Length);
        foreach ((string label, string detail, bool ready) in rows)
        {
            bool running = false;
            bool waiting = false;
            if (!ready)
            {
                if (firstPending)
                {
                    running = true;
                    firstPending = false;
                }
                else
                {
                    waiting = true;
                }
            }

            desired.Add((label, detail, ready, running, waiting));
        }

        bool same = WarmupRows.Count == desired.Count;
        if (same)
        {
            for (int index = 0; index < desired.Count; index++)
            {
                if (WarmupRows[index].Id.Length != 0
                    || !string.Equals(WarmupRows[index].Label, desired[index].Label, StringComparison.Ordinal))
                {
                    same = false;
                    break;
                }
            }
        }

        if (!same)
        {
            WarmupRows.Clear();
            foreach ((string label, string detail, bool ready, bool running, bool waiting) in desired)
            {
                WarmupRows.Add(new WarmupRowViewModel
                {
                    Label = label,
                    Detail = detail,
                    IsDone = ready,
                    IsRunning = running,
                    IsWaiting = waiting,
                });
            }

            return;
        }

        for (int index = 0; index < desired.Count; index++)
        {
            (string label, string detail, bool ready, bool running, bool waiting) = desired[index];
            WarmupRows[index].Update(
                id: string.Empty,
                label: label,
                detail: detail,
                isDone: ready,
                isRunning: running,
                isWaiting: waiting,
                isFailed: false,
                progressPercent: null);
        }
    }

    private void ApplyWarmupSteps(IReadOnlyList<WarmupStepInfo> steps)
    {
        bool same = WarmupRows.Count == steps.Count;
        if (same)
        {
            for (int index = 0; index < steps.Count; index++)
            {
                if (!string.Equals(
                        WarmupRows[index].Id,
                        steps[index].Id ?? string.Empty,
                        StringComparison.Ordinal))
                {
                    same = false;
                    break;
                }
            }
        }

        if (!same)
        {
            WarmupRows.Clear();
            foreach (WarmupStepInfo step in steps)
            {
                var row = new WarmupRowViewModel();
                row.Apply(step);
                WarmupRows.Add(row);
            }

            return;
        }

        for (int index = 0; index < steps.Count; index++)
        {
            WarmupRows[index].Apply(steps[index]);
        }
    }

    public void LoadEarlierMessages()
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(LoadEarlierMessages);
            return;
        }

        if (_earlierMessagesCount <= 0 || _allTurnRecords.Count == 0)
        {
            return;
        }

        int previousStart = _earlierMessagesCount;
        int nextLimit = Math.Min(_allTurnRecords.Count, _visibleTurnLimit + LoadEarlierBatchSize);
        if (nextLimit <= _visibleTurnLimit)
        {
            return;
        }

        _visibleTurnLimit = nextLimit;
        int visibleCount = Math.Min(_allTurnRecords.Count, _visibleTurnLimit);
        int startIndex = _allTurnRecords.Count - visibleCount;
        if (startIndex >= previousStart)
        {
            return;
        }

        _earlierLoadScrollRevision++;
        OnPropertyChanged(nameof(EarlierLoadScrollRevision));

        _earlierMessagesCount = startIndex;
        UiSnapshot snapshot = _lastSnapshot ?? new UiSnapshot { State = State, Mode = Mode, Detail = Detail };
        bool hadTurns = Turns.Count > 0;
        int prependCount = previousStart - startIndex;
        for (int offset = 0; offset < prependCount; offset++)
        {
            TurnRecord record = _allTurnRecords[startIndex + offset];
            string turnId = record.TurnId ?? string.Empty;
            var item = new TurnItemViewModel(
                turnId,
                UndoChange,
                CopyAnswer,
                RequestStopSpeaking,
                ReplayAnswer,
                CopyQuestion,
                RaiseOpenImage,
                HandleChipUndo,
                OpenTrade2Uri,
                CopyTrade2Link,
                ReportTrade2Error,
                _dispatcher,
                OpenWikiUri,
                ReportWikiError,
                _wikiIconCacheRoot,
                RetryTurn,
                onOpenAnswerSource: OpenAnswerSource) { SwitchProviderCommand = SwitchProviderCommand };
            item.Apply(record, snapshot, isLast: false, isPending: false, _pendingUndos);
            ApplyAnswerSource(item);
            Turns.Insert(offset, item);
        }

        if (!hadTurns && Turns.Count > 0)
        {
            DismissFirstRunHints();
        }

        RebuildStream(snapshot);
        NotifyEarlierMessagesChanged();
    }

    private void SyncAllTurnRecord(string turnId, Func<TurnRecord, TurnRecord> update)
    {
        if (string.IsNullOrEmpty(turnId) || _allTurnRecords.Count == 0)
        {
            return;
        }

        for (int i = _allTurnRecords.Count - 1; i >= 0; i--)
        {
            if (string.Equals(_allTurnRecords[i].TurnId, turnId, StringComparison.Ordinal))
            {
                _allTurnRecords[i] = update(_allTurnRecords[i]);
                return;
            }
        }
    }

    private void ResetTurnWindow()
    {
        foreach (TurnItemViewModel turn in Turns)
        {
            turn.DisposeTrade2();
        }

        _allTurnRecords.Clear();
        _visibleTurnLimit = DefaultVisibleTurnWindow;
        _earlierMessagesCount = 0;
        NotifyEarlierMessagesChanged();
    }

    private void NotifyEarlierMessagesChanged()
    {
        OnPropertyChanged(nameof(EarlierMessagesCount));
        OnPropertyChanged(nameof(HasEarlierMessages));
        OnPropertyChanged(nameof(EarlierMessagesLabel));
        if (LoadEarlierMessagesCommand is RelayCommand loadEarlier)
        {
            loadEarlier.NotifyCanExecuteChanged();
        }
    }

    private void ApplyTurns(UiSnapshot snapshot, bool resetWindow)
    {
        IReadOnlyList<TurnRecord> incoming = snapshot.Turns ?? [];
        if (incoming.Count == 0)
        {
            bool hadEarlier = _earlierMessagesCount > 0;
            _allTurnRecords.Clear();
            _visibleTurnLimit = DefaultVisibleTurnWindow;
            _earlierMessagesCount = 0;
            MaterializeVisibleTurns(snapshot, []);
            if (hadEarlier)
            {
                NotifyEarlierMessagesChanged();
            }

            return;
        }

        if (resetWindow)
        {
            _visibleTurnLimit = DefaultVisibleTurnWindow;
        }
        else if (_allTurnRecords.Count > 0)
        {
            string lastKnownId = _allTurnRecords[^1].TurnId ?? string.Empty;
            if (!string.IsNullOrEmpty(lastKnownId))
            {
                int foundIndex = -1;
                for (int i = incoming.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(incoming[i].TurnId ?? string.Empty, lastKnownId, StringComparison.Ordinal))
                    {
                        foundIndex = i;
                        break;
                    }
                }

                if (foundIndex >= 0 && foundIndex < incoming.Count - 1)
                {
                    int appended = (incoming.Count - 1) - foundIndex;
                    _visibleTurnLimit += appended;
                }
            }
        }

        _allTurnRecords = [.. incoming];
        int visibleCount = Math.Min(_allTurnRecords.Count, _visibleTurnLimit);
        int startIndex = _allTurnRecords.Count - visibleCount;
        bool earlierChanged = _earlierMessagesCount != startIndex;
        _earlierMessagesCount = startIndex;

        IReadOnlyList<TurnRecord> visible = startIndex == 0
            ? _allTurnRecords
            : _allTurnRecords.GetRange(startIndex, visibleCount);
        MaterializeVisibleTurns(snapshot, visible);
        if (earlierChanged)
        {
            NotifyEarlierMessagesChanged();
        }
    }

    private void MaterializeVisibleTurns(UiSnapshot snapshot, IReadOnlyList<TurnRecord> records)
    {
        bool hadTurns = Turns.Count > 0;
        var existingById = new Dictionary<string, TurnItemViewModel>(StringComparer.Ordinal);
        foreach (TurnItemViewModel item in Turns)
        {
            existingById[item.TurnId] = item;
        }

        var currentIds = new HashSet<string>(
            records.Select(turn => turn.TurnId ?? string.Empty),
            StringComparer.Ordinal);
        for (int index = Turns.Count - 1; index >= 0; index--)
        {
            if (!currentIds.Contains(Turns[index].TurnId))
            {
                Turns[index].DisposeTrade2();
                Turns[index].DisableRetry();
                Turns.RemoveAt(index);
            }
        }

        for (int index = 0; index < records.Count; index++)
        {
            TurnRecord record = records[index];
            string turnId = record.TurnId ?? string.Empty;
            TurnItemViewModel item;
            if (index < Turns.Count && string.Equals(Turns[index].TurnId, turnId, StringComparison.Ordinal))
            {
                item = Turns[index];
            }
            else if (existingById.TryGetValue(turnId, out TurnItemViewModel? existing))
            {
                int oldIndex = Turns.IndexOf(existing);
                if (oldIndex >= 0)
                {
                    Turns.Move(oldIndex, index);
                }
                else
                {
                    Turns.Insert(index, existing);
                }

                item = existing;
            }
            else
            {
                item = new TurnItemViewModel(
                    turnId,
                    UndoChange,
                    CopyAnswer,
                    RequestStopSpeaking,
                    ReplayAnswer,
                    CopyQuestion,
                    RaiseOpenImage,
                    HandleChipUndo,
                    OpenTrade2Uri,
                    CopyTrade2Link,
                    ReportTrade2Error,
                    _dispatcher,
                    OpenWikiUri,
                    ReportWikiError,
                    _wikiIconCacheRoot,
                    RetryTurn,
                    onOpenAnswerSource: OpenAnswerSource) { SwitchProviderCommand = SwitchProviderCommand };
                Turns.Insert(index, item);
            }

            item.Apply(record, snapshot, index == records.Count - 1, isPending: false, _pendingUndos);
            ApplyAnswerSource(item);
        }

        if (!hadTurns && Turns.Count > 0)
        {
            DismissFirstRunHints();
        }
    }

    private void RebuildStream(UiSnapshot snapshot)
    {
        string? errorCardMessage = _errorCard?.Message;
        foreach (TurnItemViewModel turn in Turns)
        {
            turn.SyncInlineErrorSuppression(errorCardMessage);
        }

        if (ShowStarting)
        {
            if (StreamItems.Count > 0)
            {
                StreamItems.Clear();
                BumpStreamRevision();
            }

            return;
        }

        var markersByTurn = new Dictionary<string, CompactionMarker>(StringComparer.Ordinal);
        CompactionMarker? trailingMarker = null;
        var turnIds = new HashSet<string>(Turns.Select(turn => turn.TurnId), StringComparer.Ordinal);
        foreach (CompactionMarker marker in _markers)
        {
            if (!string.IsNullOrEmpty(marker.AfterTurnId))
            {
                if (turnIds.Contains(marker.AfterTurnId))
                {
                    // Consecutive compactions anchored to the same turn collapse
                    // to the latest one; no turn happened between them.
                    markersByTurn[marker.AfterTurnId] = marker;
                }

                // Markers for turns already dropped from the retained history
                // are stale and must not pile up at the end of the stream.
            }
            else
            {
                trailingMarker = marker;
            }
        }

        bool hasListeningTurn = Turns.Any(turn => turn.IsListening);
        bool hasThinkingTurn = Turns.Any(turn => turn.IsThinking);
        bool hasSpeakingTurn = Turns.Any(turn => turn.IsSpeaking);

        var reusableDividers = StreamItems.OfType<CompactionDividerItem>().ToList();
        CompactionDividerItem ResolveDivider(CompactionMarker marker)
        {
            int index = reusableDividers.FindIndex(item => Equals(item.Marker, marker));
            if (index >= 0)
            {
                CompactionDividerItem existing = reusableDividers[index];
                reusableDividers.RemoveAt(index);
                return existing;
            }

            return new CompactionDividerItem(marker, ViewHandoffCommand);
        }

        var existingNotices = StreamItems.OfType<CompactionNoticeItem>().ToList();
        CompactionNoticeItem ResolveNotice(bool failed)
        {
            CompactionNoticeItem? existing = existingNotices.FirstOrDefault(item => item.IsFailed == failed);
            if (existing is not null
                && string.Equals(existing.Message, _compactionNotice, StringComparison.Ordinal))
            {
                return existing;
            }

            return failed
                ? new CompactionNoticeItem
                {
                    IsFailed = true,
                    Message = _compactionNotice,
                    RetryCommand = RetryCompactionCommand,
                    ResetCommand = ResetSessionCommand,
                }
                : new CompactionNoticeItem
                {
                    IsCancelled = true,
                    Message = _compactionNotice,
                };
        }

        var desired = new List<object>();
        if (_sessionRestored is not null && Turns.Count > 0)
        {
            string restoredSessionId = _sessionRestored.SessionId ?? string.Empty;
            SessionRestoreDividerItem? existingDivider = StreamItems
                .OfType<SessionRestoreDividerItem>()
                .FirstOrDefault(item => string.Equals(item.SessionId, restoredSessionId, StringComparison.Ordinal));
            desired.Add(existingDivider ?? new SessionRestoreDividerItem(_sessionRestored));
        }

        void AddDivider(CompactionMarker marker)
        {
            CompactionDividerItem divider = ResolveDivider(marker);
            if (desired.Count > 0 && desired[^1] is CompactionDividerItem)
            {
                desired[^1] = divider;
                return;
            }

            desired.Add(divider);
        }

        foreach (TurnItemViewModel turn in Turns)
        {
            desired.Add(turn);
            if (markersByTurn.TryGetValue(turn.TurnId, out CompactionMarker? attached))
            {
                AddDivider(attached);
            }
        }

        if (_errorCard is not null)
        {
            desired.Add(_errorCard);
        }

        if (trailingMarker is not null)
        {
            AddDivider(trailingMarker);
        }

        if (_isCompactionFailed)
        {
            desired.Add(ResolveNotice(failed: true));
        }
        else if (_isCompactionCancelled)
        {
            desired.Add(ResolveNotice(failed: false));
        }

        if (State == UiState.Listening && !hasListeningTurn)
        {
            desired.Add(ResolvePendingTurn(snapshot, "listening", PttModeOrVision(snapshot)));
        }

        if (State == UiState.Thinking && !hasThinkingTurn)
        {
            desired.Add(ResolvePendingTurn(snapshot, "thinking", PttMode.Vision));
        }

        bool isReplaying = _replayingTurnId is not null
            || string.Equals(Detail, "Replaying", StringComparison.OrdinalIgnoreCase);
        if (State == UiState.Speaking && !hasSpeakingTurn && !isReplaying)
        {
            desired.Add(ResolvePendingTurn(snapshot, "speaking", PttMode.Vision));
        }

        bool same = StreamItems.Count == desired.Count;
        if (same)
        {
            for (int index = 0; index < desired.Count; index++)
            {
                if (!ReferenceEquals(StreamItems[index], desired[index]))
                {
                    same = false;
                    break;
                }
            }
        }

        if (same)
        {
            BumpStreamRevision();
            return;
        }

        StreamItems.Clear();
        foreach (object item in desired)
        {
            StreamItems.Add(item);
        }

        BumpStreamRevision();
    }

    private TurnItemViewModel ResolvePendingTurn(UiSnapshot snapshot, string status, PttMode mode)
    {
        TurnItemViewModel? existing = StreamItems
            .OfType<TurnItemViewModel>()
            .FirstOrDefault(item =>
                item.TurnId.Length == 0
                && string.Equals(item.Status, status, StringComparison.OrdinalIgnoreCase));
        var record = new TurnRecord
        {
            TurnId = string.Empty,
            Question = string.Empty,
            Answer = string.Empty,
            Mode = mode,
            Status = status,
        };
        if (existing is not null)
        {
            existing.Apply(record, snapshot, isLast: true, isPending: true, _pendingUndos);
            return existing;
        }

        return CreatePendingTurn(snapshot, status, mode, isLast: true);
    }

    private TurnItemViewModel CreatePendingTurn(UiSnapshot snapshot, string status, PttMode mode, bool isLast)
    {
        var item = new TurnItemViewModel(
            string.Empty,
            UndoChange,
            CopyAnswer,
            RequestStopSpeaking,
            ReplayAnswer,
            CopyQuestion,
            RaiseOpenImage,
            HandleChipUndo,
            OpenTrade2Uri,
            CopyTrade2Link,
            ReportTrade2Error,
            _dispatcher,
            OpenWikiUri,
            ReportWikiError,
            _wikiIconCacheRoot,
            RetryTurn,
            onOpenAnswerSource: OpenAnswerSource) { SwitchProviderCommand = SwitchProviderCommand };
        var record = new TurnRecord
        {
            TurnId = string.Empty,
            Question = string.Empty,
            Answer = string.Empty,
            Mode = mode,
            Status = status,
        };
        item.Apply(record, snapshot, isLast, isPending: true, _pendingUndos);
        ApplyAnswerSource(item);
        return item;
    }

    private void OpenAnswerSource()
    {
        ProfileSelector.Reveal();
    }

    private void RefreshTurnAnswerSources()
    {
        foreach (TurnItemViewModel turn in Turns)
        {
            ApplyAnswerSource(turn);
        }
    }

    private void ApplyAnswerSource(TurnItemViewModel turn)
    {
        string guide = ProfileSelector.Guide.AnswerSourceGuideName;
        string stage = CompanionProfileSelectorViewModel.ResolveConsultedStage(
            ProfileSelector.Guide.GuideMarkdown,
            turn.Question,
            turn.Answer);
        turn.ApplyAnswerSource(guide, stage);
    }

    private void BumpStreamRevision()
    {
        _streamRevision++;
        OnPropertyChanged(nameof(StreamRevision));
    }

    private static bool SameRestoredSession(
        UiSessionRestoredInfo? left,
        UiSessionRestoredInfo? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null)
        {
            return false;
        }

        return string.Equals(left.SessionId, right.SessionId, StringComparison.Ordinal)
            && string.Equals(left.Title, right.Title, StringComparison.Ordinal)
            && string.Equals(left.UpdatedAt, right.UpdatedAt, StringComparison.Ordinal)
            && left.TurnCount == right.TurnCount;
    }

    private void RequestStopSpeaking()
    {
        StopSpeakingCommand.Execute(null);
    }

    private static bool EndsReplay(UiState state)
    {
        return state is UiState.Ready or UiState.Error or UiState.Listening or UiState.Thinking;
    }

    private void SetReplayingTurn(string turnId)
    {
        _replayingTurnId = turnId;
        foreach (TurnItemViewModel turn in Turns)
        {
            turn.SetReplaying(string.Equals(turn.TurnId, turnId, StringComparison.Ordinal));
        }
    }

    private void ClearReplayTracking()
    {
        if (_replayingTurnId is null)
        {
            return;
        }

        _replayingTurnId = null;
        foreach (TurnItemViewModel turn in Turns)
        {
            turn.SetReplaying(false);
        }
    }

    private void SetChipUndoPending(bool isSoul, int rev, bool pending)
    {
        ChangeKind kind = isSoul ? ChangeKind.Soul : ChangeKind.Notes;
        foreach (TurnItemViewModel turn in Turns)
        {
            turn.SetUndoPending(kind, rev, pending);
        }
    }

    private void NotifyUndoCommand()
    {
        if (UndoChangeCommand is RelayCommand<int> command)
        {
            command.NotifyCanExecuteChanged();
        }
    }

    private void NotifyClearStagingCommand()
    {
        if (ClearStagingCommand is RelayCommand command)
        {
            command.NotifyCanExecuteChanged();
        }
    }

    private void NotifyPressedState()
    {
        OnPropertyChanged(nameof(IsVisionPressed));
        OnPropertyChanged(nameof(IsClipboardPressed));
        OnPropertyChanged(nameof(IsVoicePressed));
        OnPropertyChanged(nameof(VisionButtonName));
        OnPropertyChanged(nameof(VisionButtonTooltip));
        OnPropertyChanged(nameof(ClipboardButtonName));
        OnPropertyChanged(nameof(ClipboardButtonTooltip));
        OnPropertyChanged(nameof(VoiceButtonName));
        OnPropertyChanged(nameof(VoiceButtonTooltip));
    }

    private void NotifyCompactionProperties()
    {
        _isCompacting = string.Equals(_compactionState.Status, "running", StringComparison.OrdinalIgnoreCase);
        RecomputeCompactionDerived();
        OnPropertyChanged(nameof(IsCompacting));
        OnPropertyChanged(nameof(CanCompact));
        OnPropertyChanged(nameof(CompactTooltip));
        OnPropertyChanged(nameof(HeaderSubtitle));
        OnPropertyChanged(nameof(HasHeaderSubtitle));
        OnPropertyChanged(nameof(CompactionState));
        if (CompactCommand is AsyncRelayCommand compact)
        {
            compact.NotifyCanExecuteChanged();
        }

        if (RetryCompactionCommand is AsyncRelayCommand retry)
        {
            retry.NotifyCanExecuteChanged();
        }

        NotifyComposerDerived();
    }

    private void NotifyCancelDerived()
    {
        OnPropertyChanged(nameof(CanCancelTurn));
        OnPropertyChanged(nameof(ShowComposerCancelButton));
        OnPropertyChanged(nameof(ShowComposerSendButton));
        OnPropertyChanged(nameof(ComposerCancelLabel));
        OnPropertyChanged(nameof(ComposerCancelTooltip));
        OnPropertyChanged(nameof(StopSpeakingTooltip));
        if (CancelTurnCommand is AsyncRelayCommand cancel)
        {
            cancel.NotifyCanExecuteChanged();
        }
    }

    private void NotifyComposerDerived()
    {
        OnPropertyChanged(nameof(CanSendComposer));
        if (SendComposerCommand is AsyncRelayCommand send)
        {
            send.NotifyCanExecuteChanged();
        }

        if (UseStarterPromptCommand is { } starter)
        {
            starter.NotifyCanExecuteChanged();
        }

        if (AttachScreenCommand is AsyncRelayCommand attachScreen)
        {
            attachScreen.NotifyCanExecuteChanged();
        }

        if (AttachClipboardCommand is AsyncRelayCommand attachClipboard)
        {
            attachClipboard.NotifyCanExecuteChanged();
        }

        NotifyCancelDerived();
    }

    private bool IsTurnInProgress =>
        _isSending || State is UiState.Listening or UiState.Thinking or UiState.Speaking;

    private void UpdateTurnRetryAvailability()
    {
        bool inProgress = IsTurnInProgress;
        foreach (TurnItemViewModel turn in Turns)
        {
            turn.SetTurnInProgress(inProgress);
        }

        foreach (TurnItemViewModel turn in StreamItems.OfType<TurnItemViewModel>())
        {
            turn.SetTurnInProgress(inProgress);
        }
    }

    private void NotifySnapshotDerived()
    {
        string[] names =
        [
            nameof(State),
            nameof(Mode),
            nameof(Detail),
            nameof(TurnCount),
            nameof(MaxTurns),
            nameof(AutoAtTurns),
            nameof(Markers),
            nameof(CompactionState),
            nameof(CompactionNotice),
            nameof(HasCompactionNotice),
            nameof(IsCompactionFailed),
            nameof(IsCompactionCancelled),
            nameof(IsCompactionSupported),
            nameof(IsCompanionVisible),
            nameof(IsCompanionOverlay),
            nameof(IsCompanionInlineVisible),
            nameof(IsCompanionDrawerVisible),
            nameof(ShowCompanionToggle),
            nameof(CompanionMaxWidth),
            nameof(CompanionDrawerWidth),
            nameof(ShowTurnCounterText),
            nameof(ShowProfileLabel),
            nameof(HeaderSubtitle),
            nameof(HasHeaderSubtitle),
            nameof(IsCompacting),
            nameof(CanCompact),
            nameof(CompactTooltip),
            nameof(IsEmpty),
            nameof(ErrorCard),
            nameof(HasError),
            nameof(IsStarting),
            nameof(IsReady),
            nameof(IsListening),
            nameof(IsThinking),
            nameof(IsSpeaking),
            nameof(IsErrorState),
            nameof(IsConversationActive),
            nameof(IsMicMuted),
            nameof(IsOpenMicActive),
            nameof(IsOpenMicMode),
            nameof(IsMicPaused),
            nameof(MicMuteKey),
            nameof(ConversationKey),
            nameof(HasConversationKey),
            nameof(ConversationPillText),
            nameof(ConversationPillTooltip),
            nameof(IsTapMode),
            nameof(RecordingMode),
            nameof(PttVerb),
            nameof(PttPressedText),
            nameof(ReadyHint),
            nameof(TalkHintText),
            nameof(WelcomeFooterHint),
            nameof(VisionHintText),
            nameof(ClipboardHintText),
            nameof(VoiceHintText),
            nameof(SpeakTypedReplies),
            nameof(SpeakTypedRepliesIcon),
            nameof(IsSending),
            nameof(CanSendComposer),
            nameof(IsCancelling),
            nameof(CanCancelTurn),
            nameof(ShowComposerCancelButton),
            nameof(ShowComposerSendButton),
            nameof(ComposerCancelLabel),
            nameof(ComposerCancelTooltip),
            nameof(ContextUsage),
            nameof(ContextUsagePercent),
            nameof(ContextUsageBand),
            nameof(ShowHeaderContextWarningPill),
            nameof(ShowHeaderContextUsage),
            nameof(HeaderContextText),
            nameof(HeaderContextPercentText),
            nameof(HeaderContextPillText),
            nameof(HeaderContextAutomationName),
            nameof(ContextUsageTooltip),
            nameof(HeaderContextColumnWidth),
            nameof(ShowStarting),
            nameof(ShowWelcome),
            nameof(ShowStream),
            nameof(IsFirstRunHintsDismissed),
            nameof(ShowStarterPrompts),
            nameof(IsStateless),
            nameof(SupportsMemory),
            nameof(ShowStatelessQuickAddCard),
            nameof(ShowPlayerProfilePrompt),
            nameof(PlayerProfilePromptTitle),
            nameof(IsPttEnabled),
            nameof(StartingDescription),
            nameof(WelcomeDescription),
            nameof(ActiveProfileKey),
            nameof(ActiveProfileDisplayName),
            nameof(ProfileIcon),
            nameof(TurnCounterText),
            nameof(TurnCounterTooltip),
            nameof(VisionKey),
            nameof(ClipboardKey),
            nameof(HasClipboardKey),
            nameof(VoiceOnlyKey),
            nameof(VoiceButtonKey),
            nameof(SnapVisionKey),
            nameof(SnapClipboardKey),
            nameof(SaveGearKey),
            nameof(StopSpeakingKey),
            nameof(ResetMemoryKey),
            nameof(StopSpeakingTooltip),
            nameof(NewChatTooltip),
            nameof(CompanionWidth),
            nameof(IsVoiceOnlyHintVisible),
            nameof(MicLevel),
            nameof(RecordingElapsedS),
            nameof(StatusHeadline),
            nameof(DockHeadline),
            nameof(StatusDetail),
            nameof(HasStagedItems),
            nameof(EarlierMessagesCount),
            nameof(HasEarlierMessages),
            nameof(EarlierMessagesLabel),
            nameof(SaveGearHint),
            nameof(VisionButtonName),
            nameof(VisionButtonTooltip),
            nameof(ClipboardButtonName),
            nameof(ClipboardButtonTooltip),
            nameof(VoiceButtonName),
            nameof(VoiceButtonTooltip),
        ];

        foreach (string name in names)
        {
            OnPropertyChanged(name);
        }

        if (CompactCommand is AsyncRelayCommand compact)
        {
            compact.NotifyCanExecuteChanged();
        }

        if (RetryCompactionCommand is AsyncRelayCommand retry)
        {
            retry.NotifyCanExecuteChanged();
        }

        if (CopyAnswerCommand is RelayCommand<string> copy)
        {
            copy.NotifyCanExecuteChanged();
        }

        if (ResetSessionCommand is AsyncRelayCommand reset)
        {
            reset.NotifyCanExecuteChanged();
        }

        if (StartPlayerProfileInterviewCommand is { } startInterview)
        {
            startInterview.NotifyCanExecuteChanged();
        }

        if (LoadEarlierMessagesCommand is RelayCommand loadEarlier)
        {
            loadEarlier.NotifyCanExecuteChanged();
        }

        NotifyComposerDerived();
        NotifyUndoCommand();
        UpdateTurnRetryAvailability();
    }

    private bool HasPlayerProfileBullets()
    {
        MemoryView? memory = _lastSnapshot?.Memory;
        if (memory is null)
        {
            return false;
        }

        return memory.MemoryFacts is { Count: > 0 };
    }

    private bool IsPlayerProfilePromptDismissed(string? profileKey)
    {
        if (string.IsNullOrWhiteSpace(profileKey))
        {
            return false;
        }

        return _dismissedPlayerProfilePrompts.Contains(profileKey)
            || (_isPlayerProfilePromptDismissed?.Invoke(profileKey) ?? false);
    }

    private async Task StartPlayerProfileInterviewAsync()
    {
        if (!SupportsMemory)
        {
            return;
        }

        try
        {
            await _orchestrator.StartPlayerProfileInterviewAsync(SpeakTypedReplies).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _toasts.ShowError(
                $"Could not start player profile interview: {RelativeTimeFormatter.ErrorText(ex)}");
        }
    }

    private void OpenHandoffInCompanion()
    {
        IsCompanionOpen = true;
        Companion.NavigateTo(CompanionSubView.Handoff);
    }

    private void SkipPlayerProfilePrompt()
    {
        string key = ActiveProfileKey;
        if (string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        MarkPlayerProfilePromptDismissed(key);
        _onDismissPlayerProfilePrompt?.Invoke(key);
    }

    private void DismissFirstRunHints()
    {
        if (_firstRunHintsDismissed)
        {
            return;
        }

        _firstRunHintsDismissed = true;
        OnPropertyChanged(nameof(IsFirstRunHintsDismissed));
        OnPropertyChanged(nameof(ShowStarterPrompts));
        _onFirstRunHintsDismissed?.Invoke();
    }

    private void UpdateStarterPrompts(string profileKey, string displayName, ProfileSummary? profile = null)
    {
        IReadOnlyList<string>? customStarters = null;
        bool resolvedFromPackStore = false;
        if (_packStore is not null
            && !string.IsNullOrWhiteSpace(profile?.PackId)
            && _packStore.TryGetInstalled(profile!.PackId, out InstalledGamePack? pack))
        {
            resolvedFromPackStore = true;
            customStarters = pack.Manifest.StarterPrompts is { Count: > 0 }
                ? pack.Manifest.StarterPrompts
                : null;
        }

        if (!resolvedFromPackStore)
        {
            customStarters = profile?.StarterPrompts;
        }

        IReadOnlyList<string> next = BuildStarterPrompts(profileKey, displayName, customStarters);
        if (_starterPrompts.SequenceEqual(next, StringComparer.Ordinal))
        {
            return;
        }

        _starterPrompts = next;
        OnPropertyChanged(nameof(StarterPrompts));
    }

    private static IReadOnlyList<string> BuildStarterPrompts(
        string? profileKey,
        string? displayName,
        IReadOnlyList<string>? customStarterPrompts = null)
    {
        if (customStarterPrompts is { Count: > 0 })
        {
            var filtered = customStarterPrompts
                .Where(static prompt => !string.IsNullOrWhiteSpace(prompt))
                .Select(static prompt => prompt.Trim())
                .Take(4)
                .ToList();
            if (filtered.Count > 0)
            {
                return filtered;
            }
        }

        if (string.Equals(profileKey, "poe2", StringComparison.OrdinalIgnoreCase))
        {
            return
            [
                "Review my current build goals",
                "How do I check an item with Ctrl+C?",
                "What should I prioritize early in the campaign?",
            ];
        }

        if (string.Equals(profileKey, "general", StringComparison.OrdinalIgnoreCase))
        {
            return
            [
                "How do voice and screenshot hotkeys work?",
                "Give me a quick tip on using Backseat while playing",
                "How do I set up a profile for my favorite game?",
            ];
        }

        string gameName = !string.IsNullOrWhiteSpace(displayName)
            ? displayName.Trim()
            : !string.IsNullOrWhiteSpace(profileKey)
                ? profileKey.Trim()
                : "this game";

        return
        [
            $"What can you help me with in {gameName}?",
            "How do I ask about what is on my screen?",
            $"Save a starter goal for my {gameName} run",
        ];
    }

    private void UpdateTurnCounterProperties()
    {
        TurnCounterText = $"{TurnCount} / {MaxTurns} turns";
        TurnCounterTooltip = AutoAtTurns > 0
            ? $"Compacts automatically after {AutoAtTurns} turns"
            : $"Chat memory resets after {MaxTurns} turns";
    }

    private static PttMode PttModeOrVision(UiSnapshot snapshot) => snapshot.Mode ?? PttMode.Vision;

    private static string ProfileIconFor(string key)
    {
        if (string.Equals(key, "poe2", StringComparison.OrdinalIgnoreCase))
        {
            return "IconSwords";
        }

        if (string.Equals(key, "general", StringComparison.OrdinalIgnoreCase))
        {
            return "IconGamepad";
        }

        return "IconSpark";
    }

}
