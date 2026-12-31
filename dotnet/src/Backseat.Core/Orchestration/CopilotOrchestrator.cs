using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Backseat.Core.Audio;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Imaging;
using Backseat.Core.Knowledge;
using Backseat.Core.Memory;
using Backseat.Core.Packs.Runtime;
using Backseat.Core.Poe2;
using Backseat.Core.Poe2.Trade;
using Backseat.Core.Sessions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Orchestration;

/// <summary>
/// Coordinates push-to-talk input, capture, STT, memory, LLM streaming, TTS
/// playback, compaction, and UI events. Mirrors Python
/// <c>game_copilot.orchestrator.CopilotOrchestrator</c>.
/// </summary>
public sealed class CopilotOrchestrator : IOrchestrator, IUiNoticeSource
{
    public const string F10ClipboardSkippedWarning =
        "Clipboard skipped on F10: text didn't look like a PoE2 item. Copy an item in-game with Ctrl+C first, or turn this check off in Settings > Path of Exile 2.";

    public const int OpenMicEchoCooldownMs = 300;

    private const double ReapTimeoutSeconds = 6.0;
    private const double SessionFlushTimeoutSeconds = 2.0;
    private const int ConversationEchoCooldownMs = 250;
    private const int ConversationVadWarmupRetryCooldownSeconds = 30;
    private const int EarlyVisionCaptureTimeoutMs = 1500;
    private const int ConversationIdleTimeoutSeconds = 60;
    private const int ConversationMinSilenceStopMs = 1400;
    private const int ConversationMaxConsecutiveEmptyStt = 3;
    private const int MaxRetryPayloadEntries = 8;
    private const int MaxRetiredRetryTurnIds = 64;
    private const int MaxRetryPromptChars = 32 * 1024;
    private const int MaxRetryCacheBytes = 64 * 1024 * 1024;

    internal enum ConversationPhase
    {
        Off,
        Listening,
        Thinking,
        Speaking,
        Cooldown,
    }

    private readonly AppConfig _cfg;
    private readonly ISpeechToText _stt;
    private readonly ITextToSpeech _tts;
    private readonly ILlmBackend _llm;
    private readonly IAudioRecorder _recorder;
    private readonly IAudioPlayer _player;
    private readonly IScreenCapture _screenCapture;
    private readonly IClipboard _clipboard;
    private readonly IImageImporter? _imageImporter;
    private readonly IVoiceActivityDetector? _vad;
    private readonly ChimePlayer? _chimes;
    private readonly IStagingManager _staging;
    private readonly IMemoryService? _memory;
    private readonly SoulStore? _soulStore;
    private readonly GameCoachingStore? _coachingStore;
    private readonly TrustedResourceLinksStore? _resourceLinksStore;
    private readonly IUiEventSink? _eventSink;
    private readonly ClientLogTracker? _clientLog;
    private readonly GamePackRuntimeCoordinator? _packRuntime;
    private readonly GearLocker? _gearLocker;
    private readonly Func<string, GearLocker>? _gearLockerFactory;
    private readonly Dictionary<string, GearLocker> _gearLockers = new(StringComparer.Ordinal);
    private readonly object _gearLockGate = new();
    private readonly object _dispatchGate = new();
    private Task _dispatchTail = Task.CompletedTask;
    private readonly Func<string>? _compactionRequestProvider;
    private readonly Func<string, ApplyResult>? _compactionAcceptor;
    private readonly IClock _clock;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _sessionLock = new(1, 1);
    private readonly object _stateGate = new();
    private readonly IChatSessionStore? _sessions;
    private readonly object _sessionStateGate = new();
    private readonly object _sessionWriteGate = new();
    private Task _sessionWriteTail = Task.CompletedTask;
    private readonly object _autoRefineGate = new();
    private Task _autoRefineTail = Task.CompletedTask;
    private readonly HashSet<Task> _backgroundPolishTasks = [];
    private readonly CancellationTokenSource _lifecycleCts = new();
    private bool _lifecycleClosed;
    private readonly IPlaythroughBriefPolisher? _briefPolisher;
    private readonly IPoe2TradeLinkBuilder _tradeLinkBuilder;
    private readonly Poe2TradeQueryParser _tradeQueryParser = new();
    private readonly IGameKnowledgeTool? _gameKnowledgeTool;
    private readonly string? _wikiIconCacheRoot;
    private string? _lastInjectedBriefKey;
    private readonly PendingContextBuffer _context = new();
    private readonly IPob2BuildService? _pob2BuildService;
    private readonly object _pob2Gate = new();
    private string? _pendingPob2Context;
    private int _pob2ContextVersion;
    private readonly CompactionController _compaction;
    private readonly HashSet<Task> _retiring = [];
    private readonly HashSet<TaskCompletionSource<bool>> _turnCompletions = [];
    private readonly object _retryPayloadGate = new();
    private readonly Dictionary<string, RetryPayload> _retryPayloads = new(StringComparer.Ordinal);
    private readonly List<string> _retryPayloadOrder = [];
    private long _retryPayloadBytes;
    private readonly HashSet<string> _retiredRetryTurnIds = new(StringComparer.Ordinal);
    private readonly Queue<string> _retiredRetryTurnOrder = new();

    private bool _closed;
    private bool _started;
    private bool _ready;
    private bool _loggedVadFallback;
    private bool _loggedVadError;
    private string _recordingMode = "hold";
    private SilenceDetector? _silenceDetector;
    private CancellationTokenSource? _tapWatchdogCts;
    private UiState _uiState = UiState.Starting;
    private CopilotState _state = CopilotState.Idle;
    private PttMode? _activeMode;
    private int _generation;
    private double _pressTimestamp;
    private string? _activeTurnId;
    private string? _lastCompletedTurnId;
    private string? _suppressAgentEchoTurnId;
    private int _turnCount;
    private int _uncompactedTurnCount;
    private string? _activeSessionId;
    private string? _activeSessionProfileKey;
    private bool _activeSessionHasTurns;
    private bool _sessionHasVisibleTurns;
    private int _turnsSinceCompaction;
    private Task? _activeTask;
    private CancellationTokenSource? _activeTurnCts;
    private bool _conversationActive;
    private ConversationPhase _conversationPhase = ConversationPhase.Off;
    private double _conversationIdleDeadlineMono;
    private int _consecutiveEmptyStt;
    private bool _loggedConversationVadFallback;
    private bool _loggedConversationVadUnavailable;
    private bool _conversationVadWarmupInFlight;
    private bool _conversationVadWarmupFailed;
    private double _conversationVadWarmupRetryAfterMono;
    private CancellationTokenSource? _conversationVadWarmupCts;
    private Task? _conversationVadWarmupTask;
    private CancellationTokenSource? _conversationCooldownCts;
    private Task? _conversationCooldownTask;
    private OpenMicOnsetDetector? _openMicDetector;
    private float[]? _openMicPrependAudio;
    private bool _openMicMonitoringEnabled;
    private bool _openMicResetPending;
    private bool _openMicGateBlocking;
    private bool _micMuted;
    private bool _ttsPlaybackActive;
    private double _echoGateUntilMono;
    private bool _micStatePublished;
    private bool _lastPublishedMicMuted;
    private bool _lastPublishedOpenMicActive;
    private string? _lastError;
    private bool _loggedOpenMicVadFallback;
    private EarlyVisionCapture? _earlyVisionCapture;

    public CopilotOrchestrator(
        AppConfig cfg,
        ISpeechToText stt,
        ITextToSpeech tts,
        ILlmBackend llm,
        IAudioRecorder recorder,
        IAudioPlayer player,
        IScreenCapture screenCapture,
        IClipboard clipboard,
        ChimePlayer? chimes = null,
        IStagingManager? staging = null,
        IMemoryService? memory = null,
        IUiEventSink? eventSink = null,
        ClientLogTracker? clientLog = null,
        GearLocker? gearLocker = null,
        Func<string, GearLocker>? gearLockerFactory = null,
        Func<string>? compactionRequestProvider = null,
        Func<string, ApplyResult>? compactionAcceptor = null,
        IClock? clock = null,
        ILogger? logger = null,
        IImageImporter? imageImporter = null,
        IVoiceActivityDetector? vad = null,
        IChatSessionStore? sessions = null,
        IPob2BuildService? pob2BuildService = null,
        SoulStore? soulStore = null,
        TrustedResourceLinksStore? resourceLinksStore = null,
        GamePackRuntimeCoordinator? packRuntime = null,
        IPlaythroughBriefPolisher? briefPolisher = null,
        IPoe2TradeLinkBuilder? tradeLinkBuilder = null,
        IGameKnowledgeTool? gameKnowledgeTool = null,
        GameCoachingStore? coachingStore = null)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        ArgumentNullException.ThrowIfNull(stt);
        ArgumentNullException.ThrowIfNull(tts);
        ArgumentNullException.ThrowIfNull(llm);
        ArgumentNullException.ThrowIfNull(recorder);
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(screenCapture);
        ArgumentNullException.ThrowIfNull(clipboard);

        _cfg = cfg;
        _stt = stt;
        _tts = tts;
        _llm = llm;
        _recorder = recorder;
        _player = player;
        _screenCapture = screenCapture;
        _clipboard = clipboard;
        _imageImporter = imageImporter;
        _vad = vad;
        _sessions = sessions;
        _pob2BuildService = pob2BuildService;
        _chimes = chimes;
        _clock = clock ?? new SystemClock();
        _logger = logger ?? NullLogger.Instance;
        _staging = staging ?? new StagingManager(cfg.Screen, _clock);
        _memory = memory;
        _soulStore = soulStore;
        _coachingStore = coachingStore ?? soulStore?.CoachingStore;
        _resourceLinksStore = resourceLinksStore;
        _eventSink = eventSink;
        _clientLog = clientLog;
        _packRuntime = packRuntime;
        _briefPolisher = briefPolisher;
        _tradeLinkBuilder = tradeLinkBuilder ?? new Poe2TradeLinkBuilder();
        _gameKnowledgeTool = gameKnowledgeTool;
        _wikiIconCacheRoot = (gameKnowledgeTool as Poe2WikiKnowledgeTool)?.IconCacheDirectory;
        _gearLocker = gearLocker;
        _gearLockerFactory = gearLockerFactory;
        _compactionRequestProvider = compactionRequestProvider;
        _compactionAcceptor = compactionAcceptor;
        _compaction = new CompactionController(this, _sessionLock);

        if (_memory is not null)
        {
            try
            {
                _memory.AddListener(OnMemoryEvent);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to register memory listener");
            }
        }

        if (_soulStore is not null)
        {
            try
            {
                _soulStore.SoulChanged += OnSoulChanged;
                _soulStore.SoulUpdated += OnSoulUpdated;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to subscribe to SOUL.md changes");
            }
        }

        if (_coachingStore is not null)
        {
            try
            {
                _coachingStore.CoachingChanged += OnCoachingChanged;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to subscribe to coaching.md changes");
            }
        }

        if (_resourceLinksStore is not null)
        {
            try
            {
                _resourceLinksStore.ResourceLinksChanged += OnResourceLinksChanged;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to subscribe to RESOURCES.md changes");
            }
        }

        try
        {
            _recorder.LevelChanged += OnRecorderLevelChanged;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to subscribe to recorder level changes");
        }

        try
        {
            if (_recorder is IAudioFrameSource frameSource)
            {
                frameSource.FrameCaptured += OnAudioFrameCaptured;
                frameSource.IdleFrameCaptured += OnIdleFrameCaptured;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to subscribe to recorder audio frames");
        }

        lock (_stateGate)
        {
            SyncOpenMicArmingLocked();
        }
    }

    public event Action<UiNotice>? NoticeRaised;

    public CopilotState State
    {
        get
        {
            lock (_stateGate)
            {
                return _state;
            }
        }
    }

    public PttMode? ActiveMode
    {
        get
        {
            lock (_stateGate)
            {
                return _activeMode;
            }
        }
    }

    public int TurnCount => Volatile.Read(ref _turnCount);

    internal int UncompactedTurnCount => Volatile.Read(ref _uncompactedTurnCount);

    public string? ActiveTurnId
    {
        get
        {
            lock (_stateGate)
            {
                return _activeTurnId;
            }
        }
    }

    public string? LastCompletedTurnId
    {
        get
        {
            lock (_stateGate)
            {
                return _lastCompletedTurnId;
            }
        }
    }

    public PendingContextBuffer Context => _context;

    public int ContextEpoch => _context.Epoch;

    public IReadOnlyList<string> PendingContextUpdates => _context.Snapshot();

    public Task? ActiveTurnTask
    {
        get
        {
            lock (_stateGate)
            {
                return _activeTask;
            }
        }
    }

    public Task? CurrentCompactionTask => _compaction.CurrentTask;

    public bool CompactionRunning => _compaction.IsRunning;

    public bool IdleCompactionArmed => _compaction.IdleArmed;

    public CompactionReason? ScheduledCompactionReason => _compaction.ScheduledReason;

    public bool TurnInProgress
    {
        get
        {
            lock (_stateGate)
            {
                return IsTurnInProgressLocked();
            }
        }
    }

    public bool ConversationActive
    {
        get
        {
            lock (_stateGate)
            {
                return _conversationActive;
            }
        }
    }

    public bool IsMicMuted
    {
        get
        {
            lock (_stateGate)
            {
                return _micMuted;
            }
        }
    }

    public bool IsOpenMicActive
    {
        get
        {
            lock (_stateGate)
            {
                return IsOpenMicActiveLocked();
            }
        }
    }

    public string? LastError
    {
        get
        {
            lock (_stateGate)
            {
                return _lastError;
            }
        }
    }

    public bool Closed
    {
        get
        {
            lock (_stateGate)
            {
                return _closed;
            }
        }
    }

    public CopilotOrchestratorSnapshot Snapshot
    {
        get
        {
            bool closed;
            UiState uiState;
            bool turnInProgress;
            int turnCount;
            lock (_stateGate)
            {
                closed = _closed;
                uiState = _uiState;
                turnInProgress = IsTurnInProgressLocked();
                turnCount = Volatile.Read(ref _turnCount);
            }

            return new CopilotOrchestratorSnapshot
            {
                ActiveProfileKey = _cfg.ActiveProfileKey,
                State = uiState,
                TurnCount = turnCount,
                MaxTurns = _cfg.Llm.MaxTurns,
                TurnInProgress = turnInProgress,
                CompactionRunning = _compaction.IsRunning,
                Closed = closed,
                IsMicMuted = IsMicMuted,
                IsOpenMicActive = IsOpenMicActive,
            };
        }
    }

    internal AppConfig Config => _cfg;

    internal ILlmBackend Backend => _llm;

    internal IMemoryService? Memory => _memory;

    internal IClock Clock => _clock;

    internal ILogger Logger => _logger;

    internal IPob2BuildService? Pob2BuildService => _pob2BuildService;

    internal bool IsClosed => Closed;

    internal bool IsTurnInProgress => TurnInProgress;

    internal CopilotState CurrentState => State;

    internal Func<string>? CompactionRequestProvider => _compactionRequestProvider;

    internal Func<string, ApplyResult>? CompactionAcceptorProvider => _compactionAcceptor;

    public async Task StartAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_stateGate)
        {
            if (_closed || _started)
            {
                return;
            }

            _started = true;
        }

        try
        {
            _recorder.StartStream();
            _player.Start();
        }
        catch
        {
            lock (_stateGate)
            {
                _started = false;
            }

            throw;
        }

        RestoreActiveSession(_cfg.ActiveProfileKey);
        if (_packRuntime is not null)
        {
            try
            {
                GameProfile active = _cfg.ActiveProfile();
                await _packRuntime.ActivateProfileAsync(active.Key, active.PackId, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "Failed to activate game pack runtime on start");
            }
        }
    }

    public void MarkReady()
    {
        lock (_stateGate)
        {
            if (_closed)
            {
                return;
            }

            _ready = true;
            if (_uiState == UiState.Starting)
            {
                _uiState = UiState.Ready;
            }

            SyncOpenMicArmingLocked();
        }
    }

    public async Task HandlePttAsync(PttEvent evt)
    {
        if (Closed)
        {
            return;
        }

        DispatchLease lease = await EnterDispatchAsync().ConfigureAwait(false);
        try
        {
            if (Closed)
            {
                return;
            }

            switch (evt.Action)
            {
                case PttAction.Press:
                    await HandlePressAsync(evt, lease).ConfigureAwait(false);
                    break;
                case PttAction.Release:
                    await HandleReleaseAsync(evt, lease).ConfigureAwait(false);
                    break;
                default:
                    _logger.LogDebug("Ignoring unknown PTT action: {Action}", evt.Action);
                    break;
            }
        }
        finally
        {
            lease.Dispose();
        }
    }

    public async Task HandleActionAsync(ActionEvent evt)
    {
        if (Closed)
        {
            return;
        }

        DispatchLease lease = await EnterDispatchAsync().ConfigureAwait(false);
        try
        {
            if (Closed)
            {
                return;
            }

            switch (evt.Action)
            {
                case HotkeyActionKind.StopSpeaking:
                    await StopSpeakingCoreUnleasedAsync().ConfigureAwait(false);
                    break;
                case HotkeyActionKind.ToggleConversation:
                    await ToggleConversationCoreAsync().ConfigureAwait(false);
                    break;
                case HotkeyActionKind.SnapVision:
                    await SnapVisionAsync().ConfigureAwait(false);
                    break;
                case HotkeyActionKind.SnapClipboard:
                    await SnapClipboardAsync().ConfigureAwait(false);
                    break;
                case HotkeyActionKind.SwitchProfile:
                    await SwitchProfileCycleAsync(lease).ConfigureAwait(false);
                    break;
                case HotkeyActionKind.ResetMemory:
                    await ResetMemoryCoreAsync().ConfigureAwait(false);
                    break;
                case HotkeyActionKind.SaveGear:
                    await SaveGearHotkeyAsync(lease).ConfigureAwait(false);
                    break;
                case HotkeyActionKind.CompactSession:
                    await RequestCompactionAsync(CompactionReason.Manual, "now")
                        .ConfigureAwait(false);
                    break;
                case HotkeyActionKind.ToggleMicMute:
                    await ToggleMicMuteCoreAsync().ConfigureAwait(false);
                    break;
                default:
                    _logger.LogDebug("Ignoring action event: {Action}", evt.Action);
                    break;
            }
        }
        finally
        {
            lease.Dispose();
        }
    }

    /// <summary>
    /// Handles a controller-sourced hotkey action. Controller stop-speaking adds
    /// an audible acknowledgement cue and a brief status detail on top of the
    /// shared action path; all other actions use the keyboard semantics.
    /// </summary>
    public async Task HandleControllerActionAsync(ActionEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);
        if (evt.Action == HotkeyActionKind.StopSpeaking)
        {
            await StopSpeakingCoreAsync().ConfigureAwait(false);
            PlayControllerChime(ChimeKind.ControllerAck);
            PublishControllerDetail("Controller: Stopped speaking");
            return;
        }

        await HandleActionAsync(evt).ConfigureAwait(false);
    }

    /// <summary>
    /// Plays a controller feedback chime when audio cues are enabled.
    /// </summary>
    public void PlayControllerChime(ChimeKind kind)
    {
        if (!_cfg.Audio.ChimesEnabled)
        {
            return;
        }

        PlayChime(kind);
    }

    /// <summary>
    /// Publishes a short status detail line without changing the current
    /// orchestrator state or active recording mode.
    /// </summary>
    public void PublishControllerDetail(string detail)
    {
        if (Closed || string.IsNullOrWhiteSpace(detail))
        {
            return;
        }

        lock (_stateGate)
        {
            if (_closed)
            {
                return;
            }

            UiState state = _uiState == UiState.Starting ? UiState.Ready : _uiState;
            double? startedAt = state == UiState.Listening ? _clock.UnixSeconds : null;
            EmitStateLocked(state, _activeMode, detail, startedAt);
        }
    }

    public Task<bool> SubmitTextTurnAsync(
        string text,
        bool speakReply,
        CancellationToken ct = default) =>
        SubmitTextTurnCoreAsync(text, speakReply, hiddenContext: null, ct);

    public async Task<bool> RetryTurnAsync(
        RetryTurnRequest request,
        CancellationToken ct = default)
    {
        if (request is null)
        {
            return false;
        }

        DispatchLease lease = await EnterDispatchAsync().ConfigureAwait(false);
        try
        {
            if (Closed || ct.IsCancellationRequested || _compaction.IsRunning)
            {
                return false;
            }

            if (!TryResolveRetryPayload(request, out RetryPayload payload))
            {
                return false;
            }

            if (IsConversationCooldown())
            {
                await ExitConversationForActionAsync("retry").ConfigureAwait(false);
                if (Closed || ct.IsCancellationRequested)
                {
                    return false;
                }
            }

            _compaction.CancelIdleTimer();
            _compaction.ClearScheduledReason();

            lock (_stateGate)
            {
                if (_closed || !_ready)
                {
                    return false;
                }

                if (_state is CopilotState.Recording or CopilotState.Processing or CopilotState.Speaking)
                {
                    return false;
                }

                if (_activeTask is { IsCompleted: false })
                {
                    return false;
                }

                try
                {
                    int gen = _generation;
                    _activeMode = payload.Mode;
                    _state = CopilotState.Processing;
                    EmitStateLocked(UiState.Thinking, payload.Mode, "Thinking");
                    StartTurnLocked(
                        gen,
                        [],
                        payload.Mode,
                        payload.Images,
                        payload.Clips,
                        releaseAt: _clock.MonotonicSeconds,
                        precomputedTranscript: payload.Prompt,
                        speakReply: request.SpeakReply);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to start retry turn");
                    _activeMode = null;
                    _state = CopilotState.Idle;
                    if (!_closed)
                    {
                        EmitStateLocked(UiState.Ready);
                    }

                    return false;
                }
            }

            return true;
        }
        finally
        {
            lease.Dispose();
        }
    }

    private async Task<bool> SubmitTextTurnCoreAsync(
        string text,
        bool speakReply,
        string? hiddenContext,
        CancellationToken ct)
    {
        string trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0 || Closed || ct.IsCancellationRequested)
        {
            return false;
        }

        DispatchLease lease = await EnterDispatchAsync().ConfigureAwait(false);
        try
        {
            if (Closed || ct.IsCancellationRequested)
            {
                return false;
            }

            if (_compaction.IsRunning)
            {
                return false;
            }

            _compaction.CancelIdleTimer();
            _compaction.ClearScheduledReason();

            lock (_stateGate)
            {
                if (_closed || !_ready)
                {
                    return false;
                }

                bool conversationListening = _conversationActive
                    && _state == CopilotState.Recording
                    && _recordingMode == "conversation";
                if (!conversationListening)
                {
                    if (_state is CopilotState.Recording or CopilotState.Processing)
                    {
                        return false;
                    }

                    if (_activeTask is { IsCompleted: false } && _state != CopilotState.Speaking)
                    {
                        return false;
                    }
                }

                SupersedeLocked();
                if (conversationListening && _state == CopilotState.Recording)
                {
                    DiscardRecordingLocked();
                }

                try
                {
                    int gen = _generation;
                    IReadOnlyList<CapturedImage> images = _staging.DrainImages(null);
                    IReadOnlyList<string> clips = _staging.DrainClips(null);
                    EmitStagingState();
                    _activeMode = PttMode.Typed;
                    _state = CopilotState.Processing;
                    EmitStateLocked(UiState.Thinking, PttMode.Typed, "Thinking");
                    if (!string.IsNullOrWhiteSpace(hiddenContext))
                    {
                        _context.Enqueue(hiddenContext);
                    }

                    StartTurnLocked(
                        gen,
                        [],
                        PttMode.Typed,
                        images,
                        clips,
                        releaseAt: _clock.MonotonicSeconds,
                        precomputedTranscript: trimmed,
                        speakReply: speakReply);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to start typed turn");
                    _activeMode = null;
                    _state = CopilotState.Idle;
                    if (!_closed)
                    {
                        EmitStateLocked(UiState.Ready);
                    }

                    return false;
                }
            }

            return true;
        }
        finally
        {
            lease.Dispose();
        }
    }

    public Task<bool> StartPlayerProfileInterviewAsync(
        bool speakReply,
        CancellationToken ct = default)
    {
        if (Closed || ct.IsCancellationRequested)
        {
            return Task.FromResult(false);
        }

        GameProfile activeProfile = _cfg.ActiveProfile();
        if (ProfilePolicies.IsStateless(activeProfile.Key))
        {
            _logger.LogInformation(
                "Skipping player profile interview for stateless profile '{Key}'",
                activeProfile.Key);
            return Task.FromResult(false);
        }

        string displayName = string.IsNullOrWhiteSpace(activeProfile.DisplayName)
            ? activeProfile.Key
            : activeProfile.DisplayName.Trim();
        string visibleMessage =
            $"Let's personalize my coaching profile for {displayName} with a quick 3 to 4 question interview.";
        string hiddenHint = BuildPlayerProfileInterviewHint(displayName);
        return SubmitTextTurnCoreAsync(visibleMessage, speakReply, hiddenHint, ct);
    }

    private static string BuildPlayerProfileInterviewHint(string displayName)
    {
        return "[PLAYER PROFILE INTERVIEW]\n"
            + $"The player just started the optional 3 to 4 question adaptive coaching profile interview for {displayName}.\n"
            + $"Ask exactly one short spoken-friendly question per turn, tailored to {displayName}, grounded in Backseat's real input channels: on-demand screenshots the player shares, copied text or game items, voice or typed questions, and saved context.\n"
            + $"Cover only relevant ground: experience with {displayName}, build and progression approach, spoiler sensitivity, and preferred explanation depth. Never ask about or promise live gameplay video, real-time screen watching, or real-time tactical callouts such as enemy positions during a shootout.\n"
            + "Follow the player-profile and memory skills. When the player finishes or skips, save 3 to 6 lasting facts with memory.add via one <backseat-mem> side-channel tag, then confirm briefly.\n"
            + "[/PLAYER PROFILE INTERVIEW]";
    }

    public async Task<bool> StageClipboardImageAsync(CancellationToken ct = default)
    {
        if (Closed)
        {
            return false;
        }

        CapturedImage? image;
        try
        {
            image = await RunCancellableAsync(
                    () => _clipboard.ReadImage(_cfg.Screen),
                    ct,
                    "clipboard image")
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read clipboard image");
            return false;
        }

        if (image is null || Closed)
        {
            return false;
        }

        int count = _staging.AddImage(image);
        _logger.LogInformation("Staged clipboard image ({Count} staged)", count);
        PlaySnapChime(count);
        EmitStagingState();
        return true;
    }

    public async Task<bool> ReplayTurnAudioAsync(
        string text,
        CancellationToken ct = default)
    {
        if (Closed || ct.IsCancellationRequested)
        {
            _logger.LogDebug("Replay rejected: orchestrator closed or cancellation requested");
            return false;
        }

        bool eligible;
        lock (_stateGate)
        {
            eligible = ReplayEligibleLocked(ct);
        }

        if (!eligible)
        {
            _logger.LogDebug(
                "Replay rejected in state {State} with UI state {UiState}",
                State,
                Snapshot.State);
            return false;
        }

        string cleaned = SpeechTextCleaner.CleanForSpeech(text).Trim();
        if (!SpeechTextCleaner.IsSpeakable(cleaned))
        {
            _logger.LogDebug("Replay rejected: text has nothing speakable");
            return false;
        }

        var chunker = new SentenceChunker();
        var sentences = new List<string>();
        sentences.AddRange(chunker.Feed(cleaned));
        sentences.AddRange(chunker.Flush());
        if (sentences.Count == 0)
        {
            _logger.LogDebug("Replay rejected: no speakable sentences");
            return false;
        }

        TaskCompletionSource<bool>? startGate = null;
        Task? oldTask = null;
        try
        {
            using (DispatchLease lease = await EnterDispatchAsync(ct).ConfigureAwait(false))
            {
                lock (_stateGate)
                {
                    if (!ReplayEligibleLocked(ct))
                    {
                        _logger.LogDebug(
                            "Replay rejected after dispatch in state {State} with UI state {UiState}",
                            _state,
                            _uiState);
                        return false;
                    }

                    if (_state == CopilotState.Speaking)
                    {
                        oldTask = SupersedeLocked();
                    }

                    if (_activeTask is { IsCompleted: false })
                    {
                        _logger.LogDebug("Replay rejected: another task is still active");
                        return false;
                    }

                    int gen = _generation;
                    var cts = new CancellationTokenSource();
                    var gate = new TaskCompletionSource<bool>(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                    startGate = gate;
                    Task task = RunReplayRootAsync(gate.Task, gen, sentences, cts);
                    _activeTurnCts = cts;
                    _activeTask = task;
                    _activeMode = null;
                    _state = CopilotState.Speaking;
                    EmitStateLocked(UiState.Speaking, null, "Replaying");
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _logger.LogDebug("Replay rejected: cancellation requested");
            return false;
        }

        if (startGate is null)
        {
            return false;
        }

        startGate.TrySetResult(true);
        if (oldTask is not null)
        {
            _ = ReapAsync(oldTask);
        }

        return true;
    }

    public async Task<bool> StageImageBytesAsync(
        byte[] imageBytes,
        string mimeType,
        string? label,
        CancellationToken ct = default)
    {
        if (Closed
            || ct.IsCancellationRequested
            || imageBytes is null
            || imageBytes.Length == 0
            || imageBytes.Length > ImageImportLimits.MaxStageImageBytes)
        {
            _logger.LogDebug(
                "Rejected image staging request ({Bytes} bytes, mime {Mime})",
                imageBytes?.Length ?? 0,
                mimeType ?? "");
            return false;
        }

        IImageImporter? importer = _imageImporter;
        if (importer is null)
        {
            _logger.LogWarning("Image import is not configured; cannot stage image bytes");
            return false;
        }

        CapturedImage? image;
        try
        {
            image = await RunCancellableAsync(
                    () => importer.Import(imageBytes, _cfg.Screen, _clock.UnixSeconds),
                    ct,
                    "image import")
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to import staged image bytes");
            return false;
        }

        if (image is null || Closed)
        {
            _logger.LogDebug("Image import returned no image or orchestrator closed");
            return false;
        }

        string? normalizedLabel = string.IsNullOrWhiteSpace(label)
            ? null
            : TruncateRunes(label.Trim(), 60);
        int count = _staging.AddImage(image, normalizedLabel);
        _logger.LogInformation("Staged image bytes ({Count} staged)", count);
        PlaySnapChime(count);
        EmitStagingState();
        return true;
    }

    public int StageClipboardText(string text)
    {
        int count = _staging.AddClipboard(text);
        EmitStagingState();
        return count;
    }

    public Task<int> AutoStageClipboardTextAsync(string text, CancellationToken ct = default)
    {
        if (Closed || ct.IsCancellationRequested || !ItemParser.IsPoe2ItemText(text))
        {
            return Task.FromResult(-1);
        }

        int count = _staging.AddClipboard(text);
        if (count >= _cfg.Screen.MaxStagedClips)
        {
            _logger.LogDebug(
                "Auto-staged PoE2 item at cap ({Cap}); oldest clip evicted",
                _cfg.Screen.MaxStagedClips);
        }

        if (_cfg.Audio.ChimesEnabled && !_cfg.Audio.TtsMuted && !ConversationActive)
        {
            PlaySnapChime(count);
        }

        EmitStagingState();
        return Task.FromResult(count);
    }

    public Task<int> AutoStageClipboardTextAsync(
        string text,
        string? label,
        string? detail,
        CancellationToken ct = default)
    {
        if (Closed || ct.IsCancellationRequested || string.IsNullOrWhiteSpace(text))
        {
            return Task.FromResult(-1);
        }

        int count = _staging.AddClipboard(text, label, detail);
        if (count >= _cfg.Screen.MaxStagedClips)
        {
            _logger.LogDebug(
                "Auto-staged pack clipboard item at cap ({Cap}); oldest clip evicted",
                _cfg.Screen.MaxStagedClips);
        }

        if (_cfg.Audio.ChimesEnabled && !_cfg.Audio.TtsMuted && !ConversationActive)
        {
            PlaySnapChime(count);
        }

        EmitStagingState();
        return Task.FromResult(count);
    }

    public void NotifyPob2BuildChanged(Pob2BuildSnapshot? snapshot)
    {
        if (!ActiveProfileIsPoe2())
        {
            return;
        }

        string context;
        try
        {
            BuildSnapshotStaleness? staleness = null;
            if (snapshot is not null && _clientLog is not null)
            {
                try
                {
                    Poe2LiveState liveState = _clientLog.Poll();
                    int? pob2Level = snapshot.Build is { Level: > 0 } build
                        ? build.Level
                        : null;
                    staleness = BuildSnapshotReconciler.EvaluateSnapshotStaleness(
                        pob2Level,
                        liveState.Level);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _logger.LogDebug(ex, "Could not read live level for PoB2 staleness");
                }
            }

            context = snapshot is not null
                ? Pob2PromptFormatter.Format(snapshot, _clock.UtcNow, staleness)
                : Pob2PromptFormatter.FormatClearedNotice();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Failed to format PoB2 build context");
            return;
        }

        if (string.IsNullOrWhiteSpace(context))
        {
            return;
        }

        lock (_pob2Gate)
        {
            _pendingPob2Context = context;
            _pob2ContextVersion++;
        }
    }

    public bool RemoveStagedItem(string itemId)
    {
        bool removed = _staging.RemoveItem(itemId);
        if (removed)
        {
            EmitStagingState();
        }

        return removed;
    }

    public void ClearStaging()
    {
        _staging.Clear();
        EmitStagingState();
    }

    public StagingState GetStagingState()
    {
        (IReadOnlyList<StagedItemInfo> images, IReadOnlyList<StagedItemInfo> clips) =
            _staging.ListItems();
        return new StagingState
        {
            Images = images,
            Clips = clips,
            TtlSeconds = _cfg.Screen.StagingTtlSeconds,
        };
    }

    public IReadOnlyList<GearSlotInfo> GetGearSlots()
    {
        if (_memory is not null)
        {
            try
            {
                GameProfile profile = _cfg.ActiveProfile();
                return _memory.GearSlots(profile.Key);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to read gear slots from memory");
                return [];
            }
        }

        lock (_gearLockGate)
        {
            GearLocker? locker = ResolveActiveGearLocker();
            return locker is null ? [] : locker.ListSlotDetails();
        }
    }

    public async Task<GearSaveResult> SaveGearFromClipboardAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (Closed)
        {
            return GearSaveFailure("Orchestrator is closed.");
        }

        string? clip = await CaptureClipboardAsync(ct).ConfigureAwait(false);
        return await SaveGearTextCoreAsync(clip, "Gear UI save", ct).ConfigureAwait(false);
    }

    public async Task<GearSaveResult> SaveGearFromTextAsync(string itemText, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (Closed)
        {
            return GearSaveFailure("Orchestrator is closed.");
        }

        return await SaveGearTextCoreAsync(itemText, "Gear diff save", ct).ConfigureAwait(false);
    }

    private async Task<GearSaveResult> SaveGearTextCoreAsync(
        string? clip,
        string reason,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Closed)
        {
            return GearSaveFailure("Orchestrator is closed.");
        }

        GameProfile profile;
        try
        {
            profile = _cfg.ActiveProfile();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to resolve active profile for gear save");
            return GearSaveFailure("No active game profile is configured.");
        }

        if (string.IsNullOrWhiteSpace(clip))
        {
            _logger.LogWarning("Clipboard is empty; copy a Path of Exile 2 item first");
            return GearSaveFailure("Clipboard is empty; copy a Path of Exile 2 item first.");
        }

        ParsedPoe2Item parsed;
        try
        {
            parsed = ItemParser.Parse(clip);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            _logger.LogWarning("Clipboard is not a Path of Exile 2 item: {Message}", ex.Message);
            return new GearSaveResult
            {
                Saved = false,
                ItemName = "",
                Error = ex.Message,
            };
        }

        if (_memory is not null)
        {
            IReadOnlyList<GearSlotInfo> before = ReadMemoryGearSlots(profile.Key);
            ApplyResult result;
            try
            {
                var op = new JsonObject
                {
                    ["op"] = "gear.set",
                    ["item_text"] = clip,
                };
                var request = new OpsRequest
                {
                    Ops = [op],
                    Reason = reason,
                };
                result = await RunCancellableAsync(
                        () => _memory.Apply(profile.Key, request, MemoryOrigin.Ui),
                        ct,
                        "gear save")
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (MemoryOpError ex)
            {
                _logger.LogWarning("Gear save rejected by memory: {Message}", ex.Message);
                return new GearSaveResult
                {
                    Saved = false,
                    ItemName = parsed.Name,
                    Error = ex.Message,
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to save gear via memory");
                return new GearSaveResult
                {
                    Saved = false,
                    ItemName = parsed.Name,
                    Error = ex.Message,
                };
            }

            IReadOnlyList<GearSlotInfo> after = ReadMemoryGearSlots(profile.Key);
            GearSlotInfo? matched = after.FirstOrDefault(slot =>
                slot.Occupied
                && parsed.Name.Length > 0
                && string.Equals(slot.Name, parsed.Name, StringComparison.OrdinalIgnoreCase));
            string slotName = matched?.Slot
                ?? before.FirstOrDefault(slot =>
                        slot.Occupied
                        && parsed.Name.Length > 0
                        && string.Equals(slot.Name, parsed.Name, StringComparison.OrdinalIgnoreCase))?.Slot
                ?? parsed.Slot;
            bool replaced = before.Any(slot =>
                slot.Occupied
                && string.Equals(slot.Slot, slotName, StringComparison.Ordinal));
            _logger.LogInformation(
                "Saved equipped gear via memory [{Key}]: {Summary}",
                profile.Key,
                result?.Summary ?? "");
            return new GearSaveResult
            {
                Saved = result is null || !result.NoOp,
                Slot = slotName,
                ItemName = parsed.Name,
                Replaced = replaced,
            };
        }

        GearSaveResult saveResult;
        string updateContext;
        int epoch = _context.Epoch;
        lock (_gearLockGate)
        {
            GearLocker? locker = ResolveActiveGearLocker(profile);
            if (locker is null)
            {
                _logger.LogWarning(
                    "No gear locker for profile '{Key}' (set gear_file in its config)",
                    profile.Key);
                return GearSaveFailure("No gear locker is configured for this profile.");
            }

            try
            {
                Dictionary<string, string> before = locker.Slots();
                ParsedPoe2Item saved = locker.SaveFromClipboard(clip);
                bool replaced = before.ContainsKey(saved.Slot);
                saveResult = new GearSaveResult
                {
                    Saved = true,
                    Slot = saved.Slot,
                    ItemName = saved.Name,
                    Replaced = replaced,
                };
                updateContext = locker.FormatUpdateContext(saved);
            }
            catch (FormatException ex)
            {
                _logger.LogWarning("Clipboard is not a gear item: {Message}", ex.Message);
                return new GearSaveResult
                {
                    Saved = false,
                    ItemName = parsed.Name,
                    Error = ex.Message,
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to save gear");
                return new GearSaveResult
                {
                    Saved = false,
                    ItemName = parsed.Name,
                    Error = ex.Message,
                };
            }
        }

        _context.Enqueue(updateContext, epoch);
        _logger.LogInformation(
            "Saved equipped gear [{Slot}]: {Name}",
            saveResult.Slot,
            saveResult.ItemName);
        EmitGearUpdated(savedSlot: saveResult.Slot);
        return saveResult;
    }

    public async Task<bool> RemoveGearSlotAsync(string slot, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (Closed || string.IsNullOrWhiteSpace(slot))
        {
            return false;
        }

        GameProfile profile;
        try
        {
            profile = _cfg.ActiveProfile();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to resolve active profile for gear remove");
            return false;
        }

        if (_memory is not null)
        {
            try
            {
                var op = new JsonObject
                {
                    ["op"] = "gear.remove",
                    ["slot"] = slot,
                };
                var request = new OpsRequest
                {
                    Ops = [op],
                    Reason = "Gear UI remove",
                };
                ApplyResult result = await RunCancellableAsync(
                        () => _memory.Apply(profile.Key, request, MemoryOrigin.Ui),
                        ct,
                        "gear remove")
                    .ConfigureAwait(false);
                return result is null || !result.NoOp;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (MemoryOpError ex)
            {
                _logger.LogWarning("Gear remove rejected by memory: {Message}", ex.Message);
                return false;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to remove gear slot via memory");
                return false;
            }
        }

        bool removed;
        lock (_gearLockGate)
        {
            GearLocker? locker = ResolveActiveGearLocker(profile);
            if (locker is null)
            {
                return false;
            }

            try
            {
                removed = locker.RemoveSlot(slot);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to remove gear slot '{Slot}'", slot);
                return false;
            }
        }

        if (removed)
        {
            _logger.LogInformation("Removed gear slot [{Slot}]", slot);
            EmitGearUpdated(savedSlot: slot);
        }

        return removed;
    }

    private static GearSaveResult GearSaveFailure(string error) => new()
    {
        Saved = false,
        Error = error,
    };

    private IReadOnlyList<GearSlotInfo> ReadMemoryGearSlots(string profileKey)
    {
        if (_memory is null)
        {
            return [];
        }

        try
        {
            return _memory.GearSlots(profileKey);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read gear slots for profile '{Key}'", profileKey);
            return [];
        }
    }

    public async Task<string> RequestCompactionAsync(CompactionReason reason, string when = "now")
    {
        if (reason == CompactionReason.Manual)
        {
            await ExitConversationForActionAsync("compaction").ConfigureAwait(false);
        }

        return await _compaction.RequestCompactionAsync(reason, when).ConfigureAwait(false);
    }

    public async Task<GameProfile> SwitchProfileToAsync(string key)
    {
        if (!_cfg.Profiles.ContainsKey(key))
        {
            throw new KeyNotFoundException($"Unknown profile: {key}");
        }

        using DispatchLease lease = await EnterDispatchAsync().ConfigureAwait(false);
        return await SwitchProfileCoreAsync(key).ConfigureAwait(false);
    }

    private async Task<GameProfile> SwitchProfileCoreAsync(string key)
    {
        await ExitConversationForActionAsync("profile_switch").ConfigureAwait(false);
        await _compaction.CancelForSessionChangeAsync().ConfigureAwait(false);
        await _sessionLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (IsClosedNow())
            {
                return _cfg.ActiveProfile();
            }

            await CancelCurrentTurnCoreAsync().ConfigureAwait(false);
            await FlushSessionWritesBoundedAsync("profile switch").ConfigureAwait(false);
            GameProfile outgoingProfile = _cfg.ActiveProfile();
            await RunAutoRefinementAsync(outgoingProfile.Key, "auto-session-refine").ConfigureAwait(false);
            ScheduleBackgroundBriefPolish(outgoingProfile);
            DiscardSessionContext();
            GameProfile candidate = _cfg.Profiles[key];
            await _llm.ResetAsync(candidate).ConfigureAwait(false);
            _cfg.ActiveProfileKey = key;
            ClearRetryPayloads(retireTurnIds: true);
            GameProfile profile = _cfg.ActiveProfile();
            EmitProfileChanged(profile);
            if (_packRuntime is not null)
            {
                try
                {
                    await _packRuntime.ActivateProfileAsync(profile.Key, profile.PackId).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _logger.LogWarning(ex, "Failed to activate game pack runtime for profile '{Key}'", profile.Key);
                }
            }

            RestoreActiveSession(profile.Key);
            EmitProfileMemoryState(profile.Key);
            EmitGearUpdated();
            return profile;
        }
        finally
        {
            _sessionLock.Release();
        }
    }

    public async Task ReloadLlmConfigurationAsync(CancellationToken ct = default)
    {
        using DispatchLease lease = await EnterDispatchAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        await _compaction.CancelForSessionChangeAsync().ConfigureAwait(false);
        await _sessionLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            if (IsClosedNow())
            {
                return;
            }

            await CancelCurrentTurnCoreAsync().ConfigureAwait(false);
            GameProfile profile = _cfg.ActiveProfile();
            try
            {
                await _llm.ResetAsync(profile).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Failed to reload LLM session for provider '{Provider}' model '{Model}'",
                    _cfg.Llm.Provider,
                    _cfg.Llm.Model);
                PlayChime(ChimeKind.Error);
                lock (_stateGate)
                {
                    _state = CopilotState.Idle;
                }

                EmitError(new UiErrorInfo
                {
                    Code = "llm_reload_failed",
                    Title = "Could not switch models",
                    Message = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message,
                    Hint = "Check the selected provider CLI (agy, claude, codex, or pi) and its login, then retry or reset the session.",
                    Recoverable = true,
                });
                throw;
            }

            _context.Reset();
            ClearPendingPob2Context();
            ClearLastInjectedBriefKey();
            Interlocked.Exchange(ref _turnCount, 0);
            Interlocked.Exchange(ref _uncompactedTurnCount, 0);
            if (IsClosedNow())
            {
                return;
            }

            string model = (_cfg.Llm.Model ?? string.Empty).Trim();
            string effort = (_cfg.Llm.Effort ?? string.Empty).Trim().ToLowerInvariant();
            _logger.LogInformation(
                "Reloaded {Provider} session for model '{Model}' (effort '{Effort}')",
                _cfg.Llm.Provider,
                model,
                effort);
            EmitToSink(sink => sink.EmitLlmConfig(
                model,
                effort,
                0,
                _cfg.Llm.MaxTurns,
                _cfg.Llm.Provider));
        }
        finally
        {
            _sessionLock.Release();
        }
    }

    public void ReloadAudioDevices(string? inputDevice, string? outputDevice)
    {
        if (inputDevice is null && outputDevice is null)
        {
            return;
        }

        if (inputDevice is not null)
        {
            lock (_stateGate)
            {
                if (_closed)
                {
                    return;
                }

                if (_state == CopilotState.Recording)
                {
                    _logger.LogWarning(
                        "Input audio device changed while recording; discarding active recording before reload");
                    DiscardRecordingLocked();
                    _generation++;
                    _silenceDetector = null;
                    _recordingMode = "hold";
                    _activeMode = null;
                    _state = CopilotState.Idle;
                    EmitStateLocked(UiState.Ready);
                }

                _cfg.Audio.InputDevice = inputDevice;
            }

            string inputDisplay = DescribeAudioDevice(inputDevice);
            try
            {
                _logger.LogInformation(
                    "Reloading input audio device to '{Device}'",
                    inputDisplay);
                _recorder.ReloadInputDevice(inputDevice);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogError(
                    ex,
                    "Failed to reload input audio device to '{Device}'",
                    inputDisplay);
            }
        }

        if (outputDevice is not null)
        {
            lock (_stateGate)
            {
                if (_closed)
                {
                    return;
                }

                _cfg.Audio.OutputDevice = outputDevice;
            }

            string outputDisplay = DescribeAudioDevice(outputDevice);
            try
            {
                _logger.LogInformation(
                    "Reloading output audio device to '{Device}'",
                    outputDisplay);
                _player.ReloadOutputDevice(outputDevice);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogError(
                    ex,
                    "Failed to reload output audio device to '{Device}'",
                    outputDisplay);
            }
        }
    }

    private static string DescribeAudioDevice(string? device)
    {
        string trimmed = (device ?? string.Empty).Trim();
        return trimmed.Length == 0 ? "Default" : trimmed;
    }

    public async Task ResetSessionAsync()
    {
        using DispatchLease lease = await EnterDispatchAsync().ConfigureAwait(false);
        await ResetMemoryCoreAsync().ConfigureAwait(false);
    }

    public Task StopSpeakingAsync() => StopSpeakingCoreAsync();

    public async Task ToggleConversationAsync(CancellationToken ct = default)
    {
        if (Closed)
        {
            return;
        }

        using DispatchLease lease = await EnterDispatchAsync(ct).ConfigureAwait(false);
        if (Closed)
        {
            return;
        }

        await ToggleConversationCoreAsync().ConfigureAwait(false);
    }

    public async Task ExitConversationAsync(string reason = "external", CancellationToken ct = default)
    {
        if (Closed)
        {
            return;
        }

        using DispatchLease lease = await EnterDispatchAsync(ct).ConfigureAwait(false);
        if (Closed)
        {
            return;
        }

        await ExitConversationForActionAsync(
                reason,
                rearmCompaction: ShouldRearmCompactionOnExit(reason))
            .ConfigureAwait(false);
    }

    public async Task ToggleMicMuteAsync(CancellationToken ct = default)
    {
        bool targetMuted;
        lock (_stateGate)
        {
            targetMuted = !_micMuted;
        }

        await SetMicMutedAsync(targetMuted, ct).ConfigureAwait(false);
    }

    public async Task SetMicMutedAsync(bool muted, CancellationToken ct = default)
    {
        if (Closed)
        {
            return;
        }

        using DispatchLease lease = await EnterDispatchAsync(ct).ConfigureAwait(false);
        try
        {
            if (Closed)
            {
                return;
            }

            lock (_stateGate)
            {
                ApplyMicMutedStateLocked(muted);
            }
        }
        finally
        {
            lease.Dispose();
        }
    }

    public async Task RetryVadWarmupAsync(CancellationToken ct = default)
    {
        IVoiceActivityDetector? vad = _vad;
        if (vad is null || Closed)
        {
            return;
        }

        lock (_stateGate)
        {
            if (_closed)
            {
                return;
            }

            _conversationVadWarmupFailed = false;
            _conversationVadWarmupRetryAfterMono = 0;
            _lastError = null;
        }

        bool ok = false;
        string? error = null;
        try
        {
            ok = await vad.EnsureReadyAsync(null, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
            _logger.LogWarning(ex, "Silero VAD retry warmup failed");
        }

        lock (_stateGate)
        {
            if (_closed)
            {
                return;
            }

            if (ok)
            {
                _conversationVadWarmupFailed = false;
                _conversationVadWarmupRetryAfterMono = 0;
                _lastError = null;
                _openMicResetPending = true;
                SyncOpenMicArmingLocked();
            }
            else
            {
                _conversationVadWarmupFailed = true;
                _conversationVadWarmupRetryAfterMono =
                    _clock.MonotonicSeconds + ConversationVadWarmupRetryCooldownSeconds;
                _lastError = error ?? "Silero VAD could not be loaded; using RMS volume fallback.";
            }
        }
    }

    public void ReloadAudioConfiguration()
    {
        lock (_stateGate)
        {
            if (_closed)
            {
                return;
            }

            bool configuredOpenMic = IsOpenMicConfiguredLocked();
            if (!configuredOpenMic && _state == CopilotState.Recording && _recordingMode == "open_mic")
            {
                DiscardRecordingLocked();
                _activeMode = null;
                _state = CopilotState.Idle;
                _openMicResetPending = true;
                EmitStateLocked(UiState.Ready, null, "Open Mic disabled");
                return;
            }

            _openMicResetPending = true;
            SyncOpenMicArmingLocked(resetDetection: true);
        }
    }

    public void ReportVadWarmupStatus(bool ready, string? error)
    {
        lock (_stateGate)
        {
            if (_closed)
            {
                return;
            }

            if (ready)
            {
                _conversationVadWarmupFailed = false;
                _conversationVadWarmupRetryAfterMono = 0;
                _lastError = null;
            }
            else
            {
                _conversationVadWarmupFailed = true;
                _conversationVadWarmupRetryAfterMono =
                    _clock.MonotonicSeconds + ConversationVadWarmupRetryCooldownSeconds;
                _lastError = string.IsNullOrWhiteSpace(error)
                    ? "Silero VAD could not be loaded; using RMS volume fallback."
                    : error;
            }
        }
    }

    public Task CancelCurrentTurnAsync() => CancelCurrentTurnSerializedAsync();

    public async Task ReloadProfilePromptAsync(string key, string content)
    {
        if (!_cfg.Profiles.TryGetValue(key, out GameProfile? profile))
        {
            return;
        }

        profile.SystemPrompt = content;
        if (!string.Equals(key, _cfg.ActiveProfileKey, StringComparison.Ordinal))
        {
            return;
        }

        using DispatchLease lease = await EnterDispatchAsync().ConfigureAwait(false);
        await _compaction.CancelForSessionChangeAsync().ConfigureAwait(false);
        await _sessionLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (IsClosedNow())
            {
                return;
            }

            await CancelCurrentTurnCoreAsync().ConfigureAwait(false);
            DiscardSessionContext();
            try
            {
                await _llm.ResetAsync(profile).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Failed to reset LLM session for reloaded profile '{Key}'",
                    key);
                PlayChime(ChimeKind.Error);
                return;
            }

            if (IsClosedNow())
            {
                return;
            }

            bool hasVisibleTurns;
            bool hasPersistedTurns;
            string? activeSessionId;
            lock (_sessionStateGate)
            {
                hasVisibleTurns = _sessionHasVisibleTurns || _activeSessionHasTurns;
                hasPersistedTurns = _activeSessionHasTurns && !string.IsNullOrEmpty(_activeSessionId);
                activeSessionId = _activeSessionId;
                _turnsSinceCompaction = 0;
            }

            if (!hasVisibleTurns)
            {
                await ArchiveActiveSessionAsync(key).ConfigureAwait(false);
                EmitSessionReset();
                return;
            }

            string label = CompactionMarker.DefaultContextReloadLabel;
            if (hasPersistedTurns && activeSessionId is not null)
            {
                var divider = new ChatSessionCompactionRecord
                {
                    Id = "cmp-" + Guid.NewGuid().ToString("N")[..10],
                    Kind = CompactionMarker.ContextReloadKind,
                    Label = label,
                    Summary = label,
                    CreatedAt = ChatSessionPath.FormatTimestamp(_clock.UtcNow),
                    TurnsCompacted = 0,
                };
                EnqueueSessionWrite(store => store.AppendCompaction(key, activeSessionId, divider));
            }

            EmitContextReloaded(
                CompactionMarker.BuildGuideUpdatedReason,
                label,
                0,
                _cfg.Llm.MaxTurns);
        }
        finally
        {
            _sessionLock.Release();
        }
    }

    public void HandleBackendRecycle(string reason)
    {
        _compaction.HandleBackendRecycle(reason);
    }

    public async Task CloseAsync()
    {
        lock (_stateGate)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            _openMicMonitoringEnabled = false;
            _ttsPlaybackActive = false;
            _openMicPrependAudio = null;
            DiscardEarlyVisionCaptureLocked();
            try
            {
                if (_recorder is IAudioFrameSource source)
                {
                    source.SetIdleFrameMonitoring(false);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogDebug(ex, "Failed to disable idle microphone monitoring during close");
            }

            CancelTapWatchdogLocked();
            CancelConversationCooldownLocked();
            CancelConversationVadWarmupLocked();
            _conversationActive = false;
            _conversationPhase = ConversationPhase.Off;
            _conversationIdleDeadlineMono = 0;
            _consecutiveEmptyStt = 0;
        }

        lock (_autoRefineGate)
        {
            _lifecycleClosed = true;
            ClearRetryPayloads(retireTurnIds: false);
            try
            {
                _lifecycleCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        if (_packRuntime is not null)
        {
            try
            {
                await _packRuntime.StopAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "Failed to stop game pack runtime during close");
            }
        }

        if (_soulStore is not null)
        {
            try
            {
                _soulStore.SoulChanged -= OnSoulChanged;
                _soulStore.SoulUpdated -= OnSoulUpdated;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to unsubscribe SOUL.md changes");
            }
        }

        if (_coachingStore is not null)
        {
            try
            {
                _coachingStore.CoachingChanged -= OnCoachingChanged;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to unsubscribe coaching.md changes");
            }
        }

        if (_resourceLinksStore is not null)
        {
            try
            {
                _resourceLinksStore.ResourceLinksChanged -= OnResourceLinksChanged;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to unsubscribe RESOURCES.md changes");
            }
        }

        try
        {
            _recorder.LevelChanged -= OnRecorderLevelChanged;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to unsubscribe recorder level changes");
        }

        try
        {
            if (_recorder is IAudioFrameSource frameSource)
            {
                frameSource.FrameCaptured -= OnAudioFrameCaptured;
                frameSource.IdleFrameCaptured -= OnIdleFrameCaptured;
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to unsubscribe recorder audio frames");
        }

        await _compaction.CancelForSessionChangeAsync().ConfigureAwait(false);
        await CancelCurrentTurnCoreAsync().ConfigureAwait(false);

        Task[] retiring;
        lock (_stateGate)
        {
            retiring = [.. _retiring];
        }

        if (retiring.Length > 0)
        {
            try
            {
                await Task.WhenAll(retiring)
                    .WaitAsync(TimeSpan.FromSeconds(ReapTimeoutSeconds))
                    .ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                _logger.LogWarning(
                    "Cancelled turn is still unwinding after {Seconds}s",
                    ReapTimeoutSeconds);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Turn task failed");
            }
        }

        Task? warmupTask;
        Task? cooldownTask;
        lock (_stateGate)
        {
            warmupTask = _conversationVadWarmupTask;
            cooldownTask = _conversationCooldownTask;
        }

        await WaitBackgroundTaskAsync(warmupTask, "Silero VAD warmup").ConfigureAwait(false);
        await WaitBackgroundTaskAsync(cooldownTask, "Conversation cooldown").ConfigureAwait(false);
        await FlushSessionWritesBoundedAsync("orchestrator close").ConfigureAwait(false);
        await _sessionLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await RunAutoRefinementBoundedOnCloseAsync().ConfigureAwait(false);
            bool allPolishFinished = await WaitBackgroundPolishTasksBoundedAsync().ConfigureAwait(false);
            if (allPolishFinished)
            {
                lock (_autoRefineGate)
                {
                    _lifecycleCts.Dispose();
                }
            }

            try
            {
                await _llm.CloseAsync().ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    _recorder.Dispose();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to close audio recorder");
                }
                finally
                {
                    try
                    {
                        _player.Close();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to close audio player");
                    }
                    finally
                    {
                        try
                        {
                            _player.Dispose();
                        }
                        catch (Exception ex)
                        {
                            _logger.LogDebug(ex, "Failed to dispose audio player");
                        }
                    }
                }
            }
        }
        finally
        {
            _sessionLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync().ConfigureAwait(false);
    }

    public async Task WaitForTurnIdleAsync()
    {
        while (true)
        {
            Task[] waits;
            lock (_stateGate)
            {
                bool active = _activeTask is { IsCompleted: false };
                waits = new Task[_turnCompletions.Count + (active ? 1 : 0)];
                int index = 0;
                foreach (TaskCompletionSource<bool> completion in _turnCompletions)
                {
                    waits[index++] = completion.Task;
                }

                if (active && _activeTask is not null)
                {
                    waits[index] = _activeTask;
                }
            }

            if (waits.Length == 0)
            {
                return;
            }

            try
            {
                await Task.WhenAll(waits).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Turn failures are surfaced through error events.
            }

            lock (_stateGate)
            {
                if (_turnCompletions.Count == 0
                    && (_activeTask is null || _activeTask.IsCompleted))
                {
                    return;
                }
            }
        }
    }

    public Task WaitForCompactionIdleAsync() => _compaction.WaitForIdleAsync();

    internal void ResetTurnCountAndContext()
    {
        _context.Reset();
        ClearPendingPob2Context();
        ClearLastInjectedBriefKey();
        Interlocked.Exchange(ref _turnCount, 0);
        Interlocked.Exchange(ref _uncompactedTurnCount, 0);
    }

    internal void ResetAfterCompaction()
    {
        _context.Reset();
        ClearPendingPob2Context();
        ClearLastInjectedBriefKey();
        Interlocked.Exchange(ref _turnCount, 0);
        Interlocked.Exchange(ref _uncompactedTurnCount, 0);
    }

    internal void ClearIdleCompactionTrigger()
    {
        Interlocked.Exchange(ref _uncompactedTurnCount, 0);
    }

    internal void RecordCompactionCompleted(CompactionReason reason, HandoffInfo? handoff)
    {
        if (_sessions is null)
        {
            return;
        }

        string profileKey;
        string sessionId;
        int turnsCompacted;
        lock (_sessionStateGate)
        {
            if (string.IsNullOrEmpty(_activeSessionId) || !_activeSessionHasTurns)
            {
                return;
            }

            profileKey = _activeSessionProfileKey ?? _cfg.ActiveProfileKey;
            sessionId = _activeSessionId;
            turnsCompacted = Math.Max(0, _turnsSinceCompaction);
            _turnsSinceCompaction = 0;
        }

        var compaction = new ChatSessionCompactionRecord
        {
            Id = "cmp-" + Guid.NewGuid().ToString("N")[..10],
            Summary = BuildCompactionSummary(handoff),
            CreatedAt = ChatSessionPath.FormatTimestamp(_clock.UtcNow),
            TurnsCompacted = turnsCompacted,
        };
        EnqueueSessionWrite(store => store.AppendCompaction(profileKey, sessionId, compaction));
    }

    private void RestoreActiveSession(string profileKey)
    {
        IChatSessionStore? store = _sessions;
        if (store is null)
        {
            return;
        }

        ChatSessionRecord? record;
        try
        {
            record = store.LoadLatestActiveSession(profileKey);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(
                ex,
                "Failed to load latest chat session for profile '{Profile}'",
                profileKey);
            record = null;
        }

        if (record is null || record.TurnCount == 0)
        {
            lock (_sessionStateGate)
            {
                _activeSessionId = ChatSessionPath.NewSessionId(_clock.UtcNow);
                _activeSessionProfileKey = profileKey;
                _activeSessionHasTurns = false;
                _turnsSinceCompaction = 0;
            }

            Interlocked.Exchange(ref _uncompactedTurnCount, 0);
            return;
        }

        int totalTurns = record.TurnCount;
        int skip = Math.Max(0, totalTurns - ChatSessionLimits.MaxRestoredTurns);
        var restoredTurns = new List<TurnRecord>();
        var restoredMarkers = new List<CompactionMarker>();
        string? lastRetainedTurnId = null;
        int seenTurns = 0;
        foreach (ChatSessionEntry entry in record.Entries)
        {
            if (entry is ChatSessionTurnEntry turnEntry)
            {
                seenTurns++;
                if (seenTurns <= skip)
                {
                    continue;
                }

                ChatSessionTurnRecord turn = turnEntry.Turn;
                restoredTurns.Add(new TurnRecord
                {
                    TurnId = turn.TurnId,
                    Question = turn.Question,
                    Answer = turn.Answer,
                    Mode = ParseWireMode(turn.Mode),
                    Attachments = turn.Attachments
                        .Select(static attachment => new AttachmentSummary
                        {
                            Kind = attachment.Kind,
                            Label = attachment.Label,
                            Detail = attachment.Detail,
                            Preview = null,
                        })
                        .ToArray(),
                    ToolSteps = [],
                    SttMs = null,
                    TtftMs = turn.TtftMs,
                    TtsMs = null,
                    TotalMs = turn.TotalMs,
                    Model = string.IsNullOrWhiteSpace(turn.Model) ? record.Meta.Model : turn.Model,
                    CreatedAt = ToUnixSeconds(turn.CreatedAt),
                    Status = string.Equals(turn.Status, "error", StringComparison.OrdinalIgnoreCase)
                        ? "error"
                        : "done",
                    ErrorMessage = null,
                    MemoryChanges = [],
                    Trade2Search = SnapshotBuilder.TrySanitizeTrade2Search(turn.Trade2Search),
                    WikiKnowledge = SnapshotBuilder.TrySanitizeWikiKnowledge(turn.WikiKnowledge, _wikiIconCacheRoot),
                });
                lastRetainedTurnId = turn.TurnId;
            }
            else if (entry is ChatSessionCompactionEntry compactionEntry)
            {
                if (lastRetainedTurnId is null)
                {
                    continue;
                }

                ChatSessionCompactionRecord rec = compactionEntry.Compaction;
                string kind = string.IsNullOrWhiteSpace(rec.Kind)
                    ? CompactionMarker.CompactionKind
                    : rec.Kind;
                bool isContextReload = string.Equals(
                    kind,
                    CompactionMarker.ContextReloadKind,
                    StringComparison.Ordinal);
                restoredMarkers.Add(new CompactionMarker
                {
                    AfterTurnId = lastRetainedTurnId,
                    At = ToUnixSeconds(rec.CreatedAt),
                    Reason = isContextReload ? CompactionMarker.ContextReloadKind : "compaction",
                    Kind = isContextReload ? CompactionMarker.ContextReloadKind : CompactionMarker.CompactionKind,
                    Label = isContextReload
                        ? (string.IsNullOrWhiteSpace(rec.Label)
                            ? CompactionMarker.DefaultContextReloadLabel
                            : rec.Label)
                        : "",
                });
            }
        }

        int turnsSinceCompaction = CountTurnsAfterLastCompaction(record.Entries);
        lock (_sessionStateGate)
        {
            _activeSessionId = record.Meta.Id;
            _activeSessionProfileKey = profileKey;
            _activeSessionHasTurns = true;
            _sessionHasVisibleTurns = true;
            _turnsSinceCompaction = turnsSinceCompaction;
        }

        Interlocked.Exchange(ref _uncompactedTurnCount, 0);

        string updatedAt = record.Meta.UpdatedAt;
        EmitToSink(sink => sink.EmitSessionRestored(
            record.Meta.Id,
            record.Meta.Title,
            updatedAt,
            restoredTurns,
            restoredMarkers));
    }

    private void PersistFinishedTurn(
        string profileKey,
        string turnId,
        string question,
        string answer,
        PttMode mode,
        string status,
        string model,
        string createdAt,
        int? ttftMs,
        int? totalMs,
        IReadOnlyList<AttachmentSummary> attachments,
        Trade2SearchOffer? trade2Search = null,
        WikiKnowledgeCardInfo? wikiKnowledge = null)
    {
        if (_sessions is null)
        {
            return;
        }

        string sessionId;
        lock (_sessionStateGate)
        {
            if (string.IsNullOrEmpty(_activeSessionId)
                || !string.Equals(_activeSessionProfileKey, profileKey, StringComparison.Ordinal))
            {
                _activeSessionId = ChatSessionPath.NewSessionId(_clock.UtcNow);
                _activeSessionProfileKey = profileKey;
            }

            sessionId = _activeSessionId!;
            _activeSessionHasTurns = true;
            _sessionHasVisibleTurns = true;
            _turnsSinceCompaction++;
        }

        var record = new ChatSessionTurnRecord
        {
            TurnId = turnId,
            Question = question ?? "",
            Answer = answer ?? "",
            Mode = ModeToWire(mode),
            Status = status,
            Model = model ?? "",
            CreatedAt = createdAt,
            TtftMs = ttftMs,
            TotalMs = totalMs,
            Attachments = attachments
                .Select(static attachment => new ChatSessionAttachmentRecord
                {
                    Kind = string.IsNullOrWhiteSpace(attachment.Kind) ? "image" : attachment.Kind,
                    Label = attachment.Label ?? "",
                    Detail = attachment.Detail ?? "",
                })
                .ToArray(),
            Trade2Search = SnapshotBuilder.TrySanitizeTrade2Search(trade2Search),
            WikiKnowledge = SnapshotBuilder.TrySanitizeWikiKnowledge(wikiKnowledge, _wikiIconCacheRoot),
        };

        EnqueueSessionWrite(store => store.AppendTurn(profileKey, sessionId, record));
    }

    private async Task ArchiveActiveSessionAsync(string profileKey)
    {
        IChatSessionStore? store = _sessions;
        if (store is null)
        {
            return;
        }

        await FlushSessionWritesBoundedAsync("session reset").ConfigureAwait(false);

        string? oldId;
        bool hadTurns;
        lock (_sessionStateGate)
        {
            oldId = _activeSessionId;
            hadTurns = _activeSessionHasTurns;
            _activeSessionId = ChatSessionPath.NewSessionId(_clock.UtcNow);
            _activeSessionProfileKey = profileKey;
            _activeSessionHasTurns = false;
            _sessionHasVisibleTurns = false;
            _turnsSinceCompaction = 0;
        }

        if (string.IsNullOrEmpty(oldId) || !hadTurns)
        {
            return;
        }

        try
        {
            if (!store.CloseSession(profileKey, oldId))
            {
                _logger.LogWarning("Could not close chat session {SessionId}", oldId);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Failed to close chat session {SessionId}", oldId);
        }
    }

    private void EnqueueSessionWrite(Action<IChatSessionStore> write)
    {
        IChatSessionStore? store = _sessions;
        if (store is null)
        {
            return;
        }

        lock (_sessionWriteGate)
        {
            _sessionWriteTail = _sessionWriteTail.ContinueWith(
                _ => RunSessionWrite(store, write),
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
        }
    }

    private void RunSessionWrite(IChatSessionStore store, Action<IChatSessionStore> write)
    {
        try
        {
            write(store);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist chat session data");
        }
    }

    private Task FlushSessionWritesAsync()
    {
        lock (_sessionWriteGate)
        {
            return _sessionWriteTail;
        }
    }

    private async Task FlushSessionWritesBoundedAsync(string reason)
    {
        try
        {
            await FlushSessionWritesAsync()
                .WaitAsync(TimeSpan.FromSeconds(SessionFlushTimeoutSeconds))
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _logger.LogWarning(
                "Chat session writes did not flush within {Seconds}s ({Reason})",
                SessionFlushTimeoutSeconds,
                reason);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Chat session write flush failed ({Reason})", reason);
        }
    }

    private static int CountTurnsAfterLastCompaction(IReadOnlyList<ChatSessionEntry> entries)
    {
        int lastCompaction = -1;
        for (int index = 0; index < entries.Count; index++)
        {
            if (entries[index] is ChatSessionCompactionEntry)
            {
                lastCompaction = index;
            }
        }

        int count = 0;
        for (int index = lastCompaction + 1; index < entries.Count; index++)
        {
            if (entries[index] is ChatSessionTurnEntry)
            {
                count++;
            }
        }

        return count;
    }

    private static string BuildCompactionSummary(HandoffInfo? handoff)
    {
        if (handoff is null)
        {
            return "Session compacted";
        }

        var parts = new List<string>(4);
        AddCompactionPart(parts, "Goal", handoff.CurrentGoal);
        AddCompactionPart(parts, "Decisions", handoff.RecentDecisions);
        AddCompactionPart(parts, "Open questions", handoff.OpenQuestions);
        AddCompactionPart(parts, "Warnings", handoff.ActiveWarnings);
        if (parts.Count == 0)
        {
            return "Session compacted";
        }

        string summary = string.Join(" \u00b7 ", parts);
        return summary.Length > 500 ? summary[..500] : summary;
    }

    private static void AddCompactionPart(List<string> parts, string label, IReadOnlyList<string>? items)
    {
        if (items is null || items.Count == 0)
        {
            return;
        }

        var values = new List<string>(items.Count);
        foreach (string item in items)
        {
            if (!string.IsNullOrWhiteSpace(item))
            {
                values.Add(item);
            }
        }

        if (values.Count == 0)
        {
            return;
        }

        parts.Add(label + ": " + string.Join("; ", values));
    }

    private static double ToUnixSeconds(string? createdAt)
    {
        DateTimeOffset? parsed = ChatSessionPath.ParseTimestamp(createdAt);
        return parsed is null ? 0.0 : parsed.Value.ToUnixTimeMilliseconds() / 1000.0;
    }

    private static PttMode ParseWireMode(string? mode)
    {
        if (string.Equals(mode, "clipboard", StringComparison.OrdinalIgnoreCase))
        {
            return PttMode.Clipboard;
        }

        if (string.Equals(mode, "voice", StringComparison.OrdinalIgnoreCase))
        {
            return PttMode.Voice;
        }

        if (string.Equals(mode, "typed", StringComparison.OrdinalIgnoreCase))
        {
            return PttMode.Typed;
        }

        return PttMode.Vision;
    }

    private static string ModeToWire(PttMode mode) => mode switch
    {
        PttMode.Vision => "vision",
        PttMode.Clipboard => "clipboard",
        PttMode.Voice => "voice",
        PttMode.Typed => "typed",
        _ => "vision",
    };

    internal string LiveCharacterName()
    {
        if (_clientLog is null)
        {
            return "";
        }

        try
        {
            return _clientLog.Poll().Character ?? "";
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not read live character name");
            return "";
        }
    }

    internal HandoffInfo? ReadHandoffInfo(string profileKey)
    {
        if (_memory is null)
        {
            return null;
        }

        try
        {
            return _memory.GetHandoff(profileKey);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read handoff for profile '{Key}'", profileKey);
            return null;
        }
    }

    internal void EmitCompactionEvent(
        CompactionState state,
        HandoffInfo? handoff = null,
        int? turnCount = null,
        int? maxTurns = null,
        CompactionMarker? marker = null)
    {
        EmitToSink(sink => sink.EmitCompaction(state, handoff, turnCount, maxTurns, marker));
    }

    internal void PlayChime(ChimeKind kind)
    {
        if (_chimes is null)
        {
            return;
        }

        try
        {
            _chimes.Play(kind);
            NoteChimePlayback(kind);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to play chime '{Cue}'", kind.ToCueName());
        }
    }

    private bool IsClosedNow() => Closed;

    private bool IsTurnInProgressLocked()
    {
        if (_activeTask is { IsCompleted: false })
        {
            return true;
        }

        return _state is CopilotState.Processing or CopilotState.Speaking;
    }

    private void EmitToSink(Action<IUiEventSink> emit)
    {
        if (_eventSink is null)
        {
            return;
        }

        try
        {
            emit(_eventSink);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "UI event sink failed");
        }
    }

    private void EmitNotice(UiNotice notice)
    {
        Action<UiNotice>? handlers = NoticeRaised;
        if (handlers is null)
        {
            return;
        }

        try
        {
            handlers.Invoke(notice);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "UI notice listener failed");
        }
    }

    private bool ShouldRequirePoe2ItemOnF10()
    {
        if (!_cfg.Poe2.Enabled || !_cfg.Poe2.RequirePoe2ItemOnF10)
        {
            return false;
        }

        try
        {
            return Poe2ProfileHelper.IsPoe2Profile(_cfg.ActiveProfile());
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private void EmitStateLocked(
        UiState state,
        PttMode? mode = null,
        string detail = "",
        double? startedAt = null)
    {
        _uiState = state;
        EmitToSink(sink => sink.EmitState(state, mode, detail, startedAt));
        SyncOpenMicArmingLocked();
    }

    private void EmitError(UiErrorInfo? error)
    {
        lock (_stateGate)
        {
            if (error is not null)
            {
                _uiState = UiState.Error;
            }

            EmitToSink(sink => sink.EmitError(error));
        }
    }

    private void EmitSessionReset()
    {
        lock (_sessionStateGate)
        {
            _sessionHasVisibleTurns = false;
        }

        lock (_stateGate)
        {
            if (_uiState == UiState.Error)
            {
                _uiState = UiState.Ready;
            }

            EmitToSink(sink => sink.EmitSessionReset(0, _cfg.Llm.MaxTurns));
        }
    }

    private bool TryResolveRetryPayload(RetryTurnRequest request, out RetryPayload payload)
    {
        lock (_retryPayloadGate)
        {
            if (!string.IsNullOrWhiteSpace(request.TurnId)
                && _retiredRetryTurnIds.Contains(request.TurnId))
            {
                payload = null!;
                return false;
            }

            if (!string.IsNullOrWhiteSpace(request.TurnId)
                && _retryPayloads.TryGetValue(request.TurnId, out RetryPayload? cached)
                && string.Equals(cached.ProfileKey, _cfg.ActiveProfileKey, StringComparison.Ordinal))
            {
                payload = cached;
                return true;
            }
        }

        string prompt = request.Prompt ?? string.Empty;
        if (string.IsNullOrWhiteSpace(prompt))
        {
            payload = null!;
            return false;
        }

        payload = BuildRetryPayload(
            _cfg.ActiveProfileKey,
            prompt,
            request.Mode,
            request.Images is null ? [] : request.Images,
            request.ClipboardItems is null ? [] : request.ClipboardItems);
        return true;
    }

    private RetryPayload BuildRetryPayload(
        string profileKey,
        string prompt,
        PttMode mode,
        IReadOnlyList<CapturedImage> images,
        IReadOnlyList<string> clips)
    {
        int maxImages = Math.Max(1, _cfg.Screen.MaxStagedImages) + 1;
        int maxClips = Math.Max(1, _cfg.Screen.MaxStagedClips) + 1;
        var keptImages = new List<CapturedImage>();
        var keptClips = new List<string>();
        long totalBytes = 0;
        foreach (CapturedImage image in images)
        {
            if (keptImages.Count >= maxImages)
            {
                break;
            }

            if (image is null || image.Data is null || image.Data.Length == 0)
            {
                continue;
            }

            if (image.Data.Length > ImageImportLimits.MaxStageImageBytes)
            {
                continue;
            }

            if (totalBytes + image.Data.Length > MaxRetryCacheBytes)
            {
                break;
            }

            totalBytes += image.Data.Length;
            keptImages.Add(image);
        }

        foreach (string clip in clips)
        {
            if (keptClips.Count >= maxClips)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(clip))
            {
                continue;
            }

            int byteCount = Encoding.UTF8.GetByteCount(clip);
            if (byteCount > StagingManager.MaxItemTextBytes)
            {
                continue;
            }

            if (totalBytes + byteCount > MaxRetryCacheBytes)
            {
                break;
            }

            totalBytes += byteCount;
            keptClips.Add(clip);
        }

        return new RetryPayload(
            profileKey,
            prompt,
            mode,
            keptImages.ToArray(),
            keptClips.ToArray(),
            totalBytes);
    }

    private void RememberRetryPayload(
        string turnId,
        string profileKey,
        string prompt,
        PttMode mode,
        IReadOnlyList<CapturedImage> images,
        IReadOnlyList<string> clips)
    {
        if (string.IsNullOrWhiteSpace(turnId)
            || string.IsNullOrWhiteSpace(prompt)
            || prompt.Length > MaxRetryPromptChars)
        {
            return;
        }

        RetryPayload payload = BuildRetryPayload(profileKey, prompt, mode, images, clips);
        lock (_retryPayloadGate)
        {
            if (_retryPayloads.Remove(turnId, out RetryPayload? replaced))
            {
                _retryPayloadBytes = Math.Max(0, _retryPayloadBytes - replaced.ByteSize);
            }

            _retryPayloads[turnId] = payload;
            _retryPayloadOrder.Remove(turnId);
            _retryPayloadOrder.Add(turnId);
            _retryPayloadBytes += payload.ByteSize;
            while ((_retryPayloads.Count > MaxRetryPayloadEntries
                    || _retryPayloadBytes > MaxRetryCacheBytes)
                && _retryPayloadOrder.Count > 1)
            {
                string oldest = _retryPayloadOrder[0];
                _retryPayloadOrder.RemoveAt(0);
                if (_retryPayloads.Remove(oldest, out RetryPayload? evicted))
                {
                    _retryPayloadBytes = Math.Max(0, _retryPayloadBytes - evicted.ByteSize);
                }
            }
        }
    }

    private void ClearRetryPayloads(bool retireTurnIds)
    {
        lock (_retryPayloadGate)
        {
            if (retireTurnIds)
            {
                foreach (string turnId in _retryPayloadOrder)
                {
                    if (_retiredRetryTurnIds.Add(turnId))
                    {
                        _retiredRetryTurnOrder.Enqueue(turnId);
                    }
                }

                while (_retiredRetryTurnOrder.Count > MaxRetiredRetryTurnIds)
                {
                    string oldest = _retiredRetryTurnOrder.Dequeue();
                    _retiredRetryTurnIds.Remove(oldest);
                }
            }

            _retryPayloads.Clear();
            _retryPayloadOrder.Clear();
            _retryPayloadBytes = 0;
        }
    }

    private void EmitContextReloaded(
        string reason,
        string label,
        int turnCount,
        int maxTurns)
    {
        lock (_stateGate)
        {
            if (_uiState == UiState.Error)
            {
                _uiState = UiState.Ready;
            }

            EmitToSink(sink => sink.EmitContextReloaded(reason, label, turnCount, maxTurns));
        }
    }

    private void EmitStagingState()
    {
        if (_eventSink is null)
        {
            return;
        }

        StagingState state = GetStagingState();
        EmitToSink(sink => sink.EmitStaging(state));
    }

    private void EmitGearUpdated(string? savedSlot = null)
    {
        if (_eventSink is null)
        {
            return;
        }

        IReadOnlyList<GearSlotInfo> slots = GetGearSlots();
        EmitToSink(sink => sink.EmitGearUpdated(slots, savedSlot));
    }

    private void EmitProfileChanged(GameProfile profile)
    {
        lock (_sessionStateGate)
        {
            _sessionHasVisibleTurns = false;
        }

        EmitToSink(sink => sink.EmitProfileChanged(
            profile.Key,
            SnapshotBuilder.ProfileSummaries(_cfg),
            0,
            _cfg.Llm.MaxTurns));
    }

    private void EmitProfileMemoryState(string profileKey)
    {
        if (_memory is null || _eventSink is null)
        {
            return;
        }

        MemoryView view;
        try
        {
            view = _memory.View(profileKey);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read memory for profile '{Key}'", profileKey);
            return;
        }

        HandoffInfo? handoff = ReadHandoffInfo(profileKey);
        EmitToSink(sink => sink.EmitMemoryUpdated(
            view,
            [],
            turnId: null,
            handoffProvided: true,
            handoff: handoff));
    }

    private void PlaySnapChime(int count)
    {
        if (_chimes is null)
        {
            return;
        }

        try
        {
            _chimes.PlaySnap(count);
            NoteSnapChimePlayback();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to play snap chime ({Count} staged)", count);
        }
    }

    private void PlayModeStartCue(PttMode mode)
    {
        ChimeKind? cue = mode switch
        {
            PttMode.Vision => ChimeKind.Start,
            PttMode.Clipboard => ChimeKind.Send,
            PttMode.Voice => ChimeKind.Stage,
            _ => null,
        };
        if (cue.HasValue)
        {
            PlayChime(cue.Value);
        }
    }

    private void OnRecorderLevelChanged(double level, double elapsedSeconds)
    {
        if (IsClosedNow())
        {
            return;
        }

        EmitToSink(sink => sink.EmitMicLevel(level, elapsedSeconds));
    }

    private void OnMemoryEvent(MemoryEvent evt)
    {
        if (IsClosedNow() || _memory is null || evt is null)
        {
            return;
        }

        GameProfile activeProfile;
        try
        {
            activeProfile = _cfg.ActiveProfile();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to resolve active profile for memory event");
            return;
        }

        if (!string.Equals(evt.ProfileKey, activeProfile.Key, StringComparison.Ordinal))
        {
            return;
        }

        int epoch = _context.Epoch;
        if (evt.Kinds.Contains(ChangeKind.Memory)
            || evt.Kinds.Contains(ChangeKind.MemoryJournal)
            || evt.Kinds.Contains(ChangeKind.Character)
            || evt.Kinds.Contains(ChangeKind.Goals))
        {
            lock (_sessionStateGate)
            {
                _lastInjectedBriefKey = null;
            }
        }

        if (_eventSink is not null)
        {
            try
            {
                EmitMemoryEventUi(evt);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Failed to emit memory UI update for profile '{Key}'",
                    evt.ProfileKey);
            }
        }

        try
        {
            QueueMemoryEventContext(evt, epoch);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Failed to queue memory context update for profile '{Key}'",
                evt.ProfileKey);
        }
    }

    private void OnSoulChanged(SoulDocument document)
    {
        if (IsClosedNow())
        {
            return;
        }

        try
        {
            int epoch = _context.Epoch;
            _context.Enqueue(MemoryRender.RenderSoulUpdateContext(document.Content), epoch);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to queue SOUL.md context update");
        }
    }

    private void OnSoulUpdated(SoulUpdateEvent evt)
    {
        if (IsClosedNow() || evt is null)
        {
            return;
        }

        try
        {
            ChangeSummary change = evt.Change;
            var info = new MemoryChangeInfo
            {
                Kind = ChangeKind.Soul,
                Label = change.Label,
                Rev = change.Rev,
                Origin = change.Origin,
                Undoable = change.Undoable,
                Undone = false,
                Undoes = change.Undoes,
            };
            EmitToSink(sink => sink.EmitSoulUpdated(evt.Document.Content, info, evt.TurnId));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to emit Soul UI update");
        }

        if (!string.IsNullOrWhiteSpace(evt.ProfileKey)
            && evt.CombinedState is not null
            && string.Equals(evt.ProfileKey, _cfg.ActiveProfileKey, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var coaching = new GameCoachingState(
                    evt.CombinedState.SpoilerGuard,
                    evt.CombinedState.FocusAreas,
                    evt.CombinedState.CustomInstructions);
                string combined = MemoryRender.RenderSoulUpdateContext(
                    evt.Document.Content,
                    coaching,
                    ResolveProfileDisplayName(evt.ProfileKey));
                int epoch = _context.Epoch;
                _context.Enqueue(combined, epoch);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to queue scoped Soul context update");
            }
        }
    }

    private void OnCoachingChanged(GameCoachingDocument document)
    {
        if (IsClosedNow() || document is null)
        {
            return;
        }

        if (!string.Equals(
                document.ProfileKey,
                _cfg.ActiveProfileKey,
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            string globalContent = "";
            if (_soulStore is not null)
            {
                globalContent = _soulStore.Read().Content;
            }

            string combined = MemoryRender.RenderSoulUpdateContext(
                globalContent,
                document.State,
                ResolveProfileDisplayName(document.ProfileKey));
            int epoch = _context.Epoch;
            _context.Enqueue(combined, epoch);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to queue coaching.md context update");
        }
    }

    private string ResolveProfileDisplayName(string profileKey)
    {
        if (_cfg.Profiles.TryGetValue(profileKey, out GameProfile? profile)
            && !string.IsNullOrWhiteSpace(profile.DisplayName))
        {
            return profile.DisplayName;
        }

        return Backseat.Core.Profiles.GameCoachingFocusCatalog.ResolveDisplayName(profileKey);
    }

    private void OnResourceLinksChanged(TrustedResourceLinksDocument document)
    {
        if (IsClosedNow() || document is null)
        {
            return;
        }

        if (!string.Equals(document.ProfileKey, _cfg.ActiveProfileKey, StringComparison.OrdinalIgnoreCase)
            || ProfilePolicies.IsStateless(document.ProfileKey))
        {
            return;
        }

        try
        {
            int epoch = _context.Epoch;
            _context.Enqueue(MemoryRender.RenderResourceLinksUpdateContext(document.Content), epoch);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to queue RESOURCES.md context update");
        }
    }

    private void EmitMemoryEventUi(MemoryEvent evt)
    {
        if (_memory is null)
        {
            return;
        }

        MemoryView view = _memory.View(evt.ProfileKey);
        var changes = new List<MemoryChangeInfo>(evt.Changes.Count);
        foreach (ChangeSummary change in evt.Changes)
        {
            changes.Add(new MemoryChangeInfo
            {
                Kind = change.Kind,
                Label = change.Label,
                Rev = change.Rev,
                Origin = change.Origin,
                Undoable = change.Undoable,
                Undone = false,
                Undoes = change.Undoes,
            });
        }

        if (evt.Kinds.Contains(ChangeKind.Handoff))
        {
            HandoffInfo? handoff = ReadHandoffInfo(evt.ProfileKey);
            EmitToSink(sink => sink.EmitMemoryUpdated(
                view,
                changes,
                turnId: evt.TurnId,
                handoffProvided: true,
                handoff: handoff));
        }
        else
        {
            EmitToSink(sink => sink.EmitMemoryUpdated(
                view,
                changes,
                turnId: evt.TurnId));
        }

        if (evt.Kinds.Contains(ChangeKind.Gear))
        {
            IReadOnlyList<GearSlotInfo> slots = _memory.GearSlots(evt.ProfileKey);
            string? savedSlot = GearSavedSlot(evt, slots);
            EmitToSink(sink => sink.EmitGearUpdated(slots, savedSlot));
        }
    }

    private static string SideChannelStatusText(SideChannelApplyStatus status) => status switch
    {
        SideChannelApplyStatus.Applied => "applied",
        SideChannelApplyStatus.NoOp => "noop",
        SideChannelApplyStatus.NeedsConfirmation => "needs_confirmation",
        SideChannelApplyStatus.Rejected => "rejected",
        SideChannelApplyStatus.ParseError => "parse_error",
        _ => "none",
    };

    private void HandleSideChannelApplyResult(SideChannelApplyResult result, string turnId)
    {
        switch (result.Status)
        {
            case SideChannelApplyStatus.NeedsConfirmation:
                if (!string.IsNullOrWhiteSpace(result.PendingContextNote))
                {
                    _context.Enqueue(result.PendingContextNote, _context.Epoch);
                }

                _logger.LogWarning(
                    "Side-channel memory update held for confirmation for {TurnId}: {Summary}",
                    turnId,
                    result.Summary ?? result.ErrorMessage ?? "large change");
                break;

            case SideChannelApplyStatus.Rejected:
            case SideChannelApplyStatus.ParseError:
                _logger.LogWarning(
                    "Side-channel memory update not applied for {TurnId}: code={Code} message={Message}",
                    turnId,
                    result.ErrorCode ?? "unknown",
                    result.ErrorMessage ?? "rejected");
                break;

            case SideChannelApplyStatus.Applied:
                _logger.LogDebug(
                    "Side-channel memory update applied for {TurnId}: rev={Rev} ops={Ops}",
                    turnId,
                    result.Revision ?? 0,
                    result.OpsCount);
                break;
        }
    }

    private void QueueMemoryEventContext(MemoryEvent evt, int epoch)
    {
        if (_memory is null || ProfilePolicies.IsStateless(evt.ProfileKey))
        {
            return;
        }

        if (evt.Origin == MemoryOrigin.Hotkey)
        {
            return;
        }

        if (evt.Origin == MemoryOrigin.Agent
            && (evt.FromCurrentSession
                || (_suppressAgentEchoTurnId is not null
                    && string.Equals(evt.TurnId, _suppressAgentEchoTurnId, StringComparison.Ordinal))))
        {
            return;
        }

        var otherKinds = new HashSet<ChangeKind>();
        foreach (ChangeKind kind in evt.Kinds)
        {
            if (kind is ChangeKind.Memory or ChangeKind.MemoryTopic or ChangeKind.MemoryJournal)
            {
                continue;
            }

            otherKinds.Add(kind);
        }

        var blocks = new List<string>();
        if (otherKinds.Count > 0)
        {
            string otherText = _memory.RenderUpdateContext(evt.ProfileKey, otherKinds);
            if (!string.IsNullOrWhiteSpace(otherText))
            {
                blocks.Add(otherText);
            }
        }

        if (evt.Kinds.Contains(ChangeKind.Memory))
        {
            IReadOnlyList<MemoryFactLine> facts;
            try
            {
                facts = ObservationRefiner.RefineForPrompt(_memory.GetMemoryFacts(evt.ProfileKey));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to read MEMORY.md facts for hot-reload");
                facts = [];
            }

            blocks.Add(MemoryRender.RenderDurableMemoryUpdateContext(facts, evt.Rev));
        }

        if (evt.Kinds.Contains(ChangeKind.MemoryTopic)
            || evt.Kinds.Contains(ChangeKind.MemoryJournal))
        {
            blocks.Add(RenderMemoryFilesPointerNote(evt));
        }

        if (blocks.Count == 0)
        {
            return;
        }

        _context.Enqueue(string.Join("\n\n", blocks), epoch);
    }

    private static string RenderMemoryFilesPointerNote(MemoryEvent evt)
    {
        string rev = evt.Rev.ToString(CultureInfo.InvariantCulture);
        foreach (ChangeSummary change in evt.Changes)
        {
            if (change.Kind is not (ChangeKind.MemoryTopic or ChangeKind.MemoryJournal))
            {
                continue;
            }

            string label = change.Label ?? "";
            int arrow = label.IndexOf("->", StringComparison.Ordinal);
            if (arrow < 0)
            {
                continue;
            }

            string detail = label[(arrow + 2)..]
                .Replace('\r', ' ')
                .Replace('\n', ' ')
                .Trim();
            if (detail.Length > 0)
            {
                return $"[MEMORY FILES UPDATED rev {rev}: topic '{detail}' changed; read on demand if needed]";
            }
        }

        return $"[MEMORY FILES UPDATED rev {rev}: memory files changed; read on demand if needed]";
    }

    private static string? GearSavedSlot(
        MemoryEvent evt,
        IReadOnlyList<GearSlotInfo> slots)
    {
        List<string> slotNames = slots
            .Select(slot => slot.Slot ?? "")
            .Where(slot => slot.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(slot => slot.Length)
            .ToList();

        foreach (ChangeSummary change in evt.Changes)
        {
            if (change.Kind != ChangeKind.Gear)
            {
                continue;
            }

            string label = change.Label ?? "";
            foreach (GearSlotInfo item in slots)
            {
                string slot = item.Slot ?? "";
                string name = item.Name ?? "";
                if (slot.Length > 0
                    && name.Length > 0
                    && label.Contains(name, StringComparison.Ordinal))
                {
                    return slot;
                }
            }

            foreach (string slot in slotNames)
            {
                if (label.Contains(slot, StringComparison.Ordinal))
                {
                    return slot;
                }
            }

            int arrow = label.IndexOf("->", StringComparison.Ordinal);
            string head = (arrow >= 0 ? label[..arrow] : label).Trim();
            foreach (string verb in new[]
                     {
                         "Updated ", "Saved ", "Equipped ", "Replaced ",
                         "Removed ", "Added ", "Cleared ", "Set ",
                     })
            {
                if (head.StartsWith(verb, StringComparison.Ordinal))
                {
                    string candidate = head[verb.Length..].Trim();
                    if (candidate.Length > 0)
                    {
                        return candidate;
                    }
                }
            }
        }

        return null;
    }

    private static string NormalizeRecordingMode(string? mode)
    {
        string normalized = (mode ?? string.Empty).Trim().ToLowerInvariant();
        return normalized switch
        {
            "tap_silence" => "tap_silence",
            "open_mic" => "open_mic",
            _ => "hold",
        };
    }

    private static string NormalizeSilenceDetector(string? detector)
    {
        string normalized = (detector ?? string.Empty).Trim().ToLowerInvariant();
        return normalized == "vad" ? "vad" : "rms";
    }

    private bool IsOpenMicConfiguredLocked()
    {
        return NormalizeRecordingMode(_cfg.Audio.RecordingMode) == "open_mic";
    }

    private bool IsOpenMicActiveLocked()
    {
        return !_closed
            && _ready
            && IsOpenMicConfiguredLocked()
            && !_micMuted
            && !_conversationActive;
    }

    private bool IsOpenMicEchoGateActiveLocked()
    {
        return _ttsPlaybackActive || _clock.MonotonicSeconds < _echoGateUntilMono;
    }

    private void ApplyMicMutedStateLocked(bool muted)
    {
        _micMuted = muted;
        if (muted)
        {
            if (_state == CopilotState.Recording && _recordingMode == "open_mic")
            {
                DiscardRecordingLocked();
                _activeMode = null;
                _state = CopilotState.Idle;
                _openMicResetPending = true;
                EmitStateLocked(UiState.Ready, null, "Microphone paused");
            }
            else
            {
                SyncOpenMicArmingLocked();
            }
        }
        else
        {
            _openMicResetPending = true;
            SyncOpenMicArmingLocked(resetDetection: true);
        }
    }

    private Task ToggleMicMuteCoreAsync()
    {
        lock (_stateGate)
        {
            if (_closed)
            {
                return Task.CompletedTask;
            }

            ApplyMicMutedStateLocked(!_micMuted);
        }

        return Task.CompletedTask;
    }

    private void SyncOpenMicArmingLocked(bool resetDetection = false)
    {
        bool openMicActive = IsOpenMicActiveLocked();
        bool desired = openMicActive
            && _ready
            && _state == CopilotState.Idle
            && !_ttsPlaybackActive
            && !_closed;
        if (resetDetection)
        {
            _openMicResetPending = true;
        }

        if (desired != _openMicMonitoringEnabled)
        {
            _openMicMonitoringEnabled = desired;
            try
            {
                if (_recorder is IAudioFrameSource source)
                {
                    source.SetIdleFrameMonitoring(desired);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "Failed to toggle idle microphone monitoring");
            }

            if (desired)
            {
                _openMicResetPending = true;
            }
        }

        if (desired
            && resetDetection
            && !IsOpenMicEchoGateActiveLocked())
        {
            ResetOpenMicDetectionLocked();
        }

        PublishMicStateLocked();
    }

    private void PublishMicStateLocked()
    {
        bool openMicActive = IsOpenMicActiveLocked();
        if (_micStatePublished
            && _lastPublishedMicMuted == _micMuted
            && _lastPublishedOpenMicActive == openMicActive)
        {
            return;
        }

        _micStatePublished = true;
        _lastPublishedMicMuted = _micMuted;
        _lastPublishedOpenMicActive = openMicActive;
        EmitToSink(sink => sink.EmitMicState(_micMuted, openMicActive));
    }

    private void ResetOpenMicDetectionLocked()
    {
        _openMicDetector = new OpenMicOnsetDetector(_cfg.Audio, _vad);
        _openMicResetPending = false;
        _openMicGateBlocking = false;
        if (_vad is not null)
        {
            try
            {
                _vad.Reset();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "Failed to reset Silero VAD for Open Mic");
            }
        }
    }

    private void StartOpenMicTakeLocked(OpenMicOnsetResult onset)
    {
        if (_closed || !_ready)
        {
            return;
        }

        int gen = _generation;
        _pressTimestamp = _clock.MonotonicSeconds;
        _activeMode = PttMode.Voice;
        _state = CopilotState.Recording;
        _recordingMode = "open_mic";
        _openMicPrependAudio = onset.Audio;
        _openMicResetPending = false;
        try
        {
            string detectorMode = NormalizeSilenceDetector(_cfg.Audio.SilenceDetector);
            bool useVad = detectorMode == "vad" && _vad is { IsReady: true };
            if (detectorMode == "vad" && !useVad && !_loggedOpenMicVadFallback)
            {
                _loggedOpenMicVadFallback = true;
                _logger.LogInformation(
                    "Silero VAD is selected but not ready; Open Mic will use RMS fallback.");
            }

            SilenceDetectorOptions options = SilenceDetectorOptions.FromConfig(_cfg.Audio) with
            {
                Mode = useVad ? SilenceDetectorMode.Vad : SilenceDetectorMode.Rms,
            };
            if (useVad)
            {
                _vad!.Reset();
            }

            var detector = new SilenceDetector(options, useVad ? _vad : null);
            detector.PrimeSpeech(options.MinSpeechMs);
            _silenceDetector = detector;
            _recorder.BeginRecordingWithoutPreroll();
            StartTapWatchdogLocked(PttMode.Voice, gen, detector, options);
            SyncOpenMicArmingLocked();
            EmitStateLocked(
                UiState.Listening,
                PttMode.Voice,
                "Listening",
                _clock.UnixSeconds);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start Open Mic recording");
            CancelTapWatchdogLocked();
            _activeMode = null;
            _silenceDetector = null;
            _recordingMode = "hold";
            _state = CopilotState.Idle;
            _openMicPrependAudio = null;
            _openMicResetPending = true;
            PlayChime(ChimeKind.Error);
            EmitStateLocked(UiState.Ready, null, "Open Mic audio error");
        }
    }

    private void OnIdleFrameCaptured(ReadOnlyMemory<short> frame)
    {
        try
        {
            lock (_stateGate)
            {
                if (_closed || !_ready || _state != CopilotState.Idle)
                {
                    return;
                }

                if (!IsOpenMicConfiguredLocked() || _micMuted || _conversationActive)
                {
                    SyncOpenMicArmingLocked();
                    return;
                }

                if (_ttsPlaybackActive)
                {
                    return;
                }

                if (_clock.MonotonicSeconds < _echoGateUntilMono)
                {
                    _openMicGateBlocking = true;
                    _openMicResetPending = true;
                    return;
                }

                if (_openMicGateBlocking || _openMicResetPending || _openMicDetector is null)
                {
                    ResetOpenMicDetectionLocked();
                }

                OpenMicOnsetResult? onset = _openMicDetector!.Process(frame);
                if (onset is null || _state != CopilotState.Idle)
                {
                    return;
                }

                StartOpenMicTakeLocked(onset);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to process idle Open Mic audio frame");
        }
    }

    private void MarkTtsPlaybackStartedLocked()
    {
        _ttsPlaybackActive = true;
        _echoGateUntilMono = 0.0;
        _openMicResetPending = true;
        _openMicGateBlocking = true;
    }

    private void EndTtsPlaybackLocked()
    {
        if (!_ttsPlaybackActive)
        {
            return;
        }

        _ttsPlaybackActive = false;
        _echoGateUntilMono =
            _clock.MonotonicSeconds + (OpenMicEchoCooldownMs / 1000.0);
        _openMicResetPending = true;
        _openMicGateBlocking = true;
    }

    private void NotePlaybackWindowLocked(double durationSeconds)
    {
        if (!double.IsFinite(durationSeconds) || durationSeconds < 0.0)
        {
            durationSeconds = 0.0;
        }

        double until = _clock.MonotonicSeconds
            + durationSeconds
            + (OpenMicEchoCooldownMs / 1000.0);
        if (until > _echoGateUntilMono)
        {
            _echoGateUntilMono = until;
        }

        _openMicResetPending = true;
        _openMicGateBlocking = true;
    }

    private void NoteChimePlayback(ChimeKind kind)
    {
        if (!_cfg.Audio.ChimesEnabled)
        {
            return;
        }

        double durationSeconds = _chimes?.DurationOf(kind).TotalSeconds ?? 0.0;
        lock (_stateGate)
        {
            NotePlaybackWindowLocked(durationSeconds);
        }
    }

    private void NoteSnapChimePlayback()
    {
        if (!_cfg.Audio.ChimesEnabled)
        {
            return;
        }

        double durationSeconds = _chimes?.SnapDuration.TotalSeconds ?? 0.0;
        lock (_stateGate)
        {
            NotePlaybackWindowLocked(durationSeconds);
        }
    }

    private void StartEarlyVisionCaptureLocked()
    {
        DiscardEarlyVisionCaptureLocked();
        var capture = new EarlyVisionCapture(
            () => CaptureScreenForTakeAsync());
        _earlyVisionCapture = capture;
    }

    private Task<CapturedImage?> CaptureScreenForTakeAsync()
    {
        return Task.Run(() =>
        {
            try
            {
                return _screenCapture.Capture(_cfg.Screen);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogError(ex, "Capture via screen capture failed");
                return (CapturedImage?)null;
            }
        });
    }

    private void DiscardEarlyVisionCaptureLocked()
    {
        EarlyVisionCapture? capture = _earlyVisionCapture;
        _earlyVisionCapture = null;
        capture?.Cancel();
    }

    private async Task<CapturedImage?> AwaitEarlyVisionCaptureAsync(EarlyVisionCapture capture)
    {
        try
        {
            return await capture.Task
                .WaitAsync(TimeSpan.FromMilliseconds(EarlyVisionCaptureTimeoutMs))
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            capture.Cancel();
            _logger.LogWarning(
                "Early screenshot capture did not finish within {TimeoutMs} ms; continuing without a live screenshot",
                EarlyVisionCaptureTimeoutMs);
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Early screenshot capture failed");
            return null;
        }
    }

    private void OnAudioFrameCaptured(ReadOnlySpan<float> frame)
    {
        try
        {
            PttMode mode;
            int generation;
            SilenceStopReason reason;
            bool hasSpeech;
            double elapsedMs;
            lock (_stateGate)
            {
                if (_closed
                    || _state != CopilotState.Recording
                    || _recordingMode is not ("tap_silence" or "conversation" or "open_mic")
                    || _silenceDetector is null
                    || _activeMode is not PttMode active)
                {
                    return;
                }

                if (_recordingMode == "open_mic" && !IsOpenMicConfiguredLocked())
                {
                    DiscardRecordingLocked();
                    _activeMode = null;
                    _state = CopilotState.Idle;
                    EmitStateLocked(UiState.Ready, null, "Open Mic disabled");
                    return;
                }

                try
                {
                    reason = _silenceDetector.ProcessFrame(frame);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    if (!_loggedVadError)
                    {
                        _loggedVadError = true;
                        _logger.LogWarning(
                            ex,
                            "Voice activity detection failed mid-take; falling back to RMS");
                    }

                    double rms = AudioLevelMeter.ComputeRms(frame);
                    double frameMs = frame.Length * 1000.0 / SilenceDetector.SampleRate;
                    reason = _silenceDetector.ProcessRms(rms, frameMs);
                }

                if (reason == SilenceStopReason.None)
                {
                    return;
                }

                mode = active;
                generation = _generation;
                hasSpeech = _silenceDetector.HasSpeech;
                elapsedMs = _silenceDetector.ElapsedMs;
                _silenceDetector = null;
                CancelTapWatchdogLocked();
            }

            _ = Task.Run(() => HandleTapRecordingStopAsync(
                mode,
                generation,
                reason,
                hasSpeech,
                elapsedMs));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to process tap recording audio frame");
        }
    }

    private async Task HandleTapRecordingStopAsync(
        PttMode mode,
        int generation,
        SilenceStopReason reason,
        bool hasSpeech = false,
        double elapsedMs = 0.0)
    {
        DispatchLease lease = await EnterDispatchAsync().ConfigureAwait(false);
        PttTake take = default;
        bool skipPost = false;
        bool rearmCompaction = false;
        try
        {
            lock (_stateGate)
            {
                if (_closed
                    || _state != CopilotState.Recording
                    || _activeMode != mode
                    || _generation != generation
                    || _recordingMode is not ("tap_silence" or "conversation" or "open_mic"))
                {
                    skipPost = true;
                }
                else if (_recordingMode == "conversation")
                {
                    if (reason == SilenceStopReason.NoSpeechTimeout)
                    {
                        ExitConversationLocked(
                            "idle_timeout",
                            ChimeKind.NoSpeech,
                            "Conversation ended (idle timeout)",
                            emitReady: true);
                        rearmCompaction = true;
                        skipPost = true;
                    }
                    else if (reason == SilenceStopReason.MaxDuration && !hasSpeech)
                    {
                        double windowMs = elapsedMs > 0.0
                            ? elapsedMs
                            : Math.Max(1, _cfg.Audio.MaxRecordS) * 1000.0;
                        double remainingDeadline = _conversationIdleDeadlineMono
                            - (windowMs / 1000.0);
                        if (remainingDeadline <= _clock.MonotonicSeconds)
                        {
                            ExitConversationLocked(
                                "idle_timeout",
                                ChimeKind.NoSpeech,
                                "Conversation ended (idle timeout)",
                                emitReady: true);
                            rearmCompaction = true;
                        }
                        else
                        {
                            bool discarded = true;
                            try
                            {
                                _recorder.EndRecording();
                            }
                            catch (Exception ex)
                            {
                                _logger.LogError(ex, "Failed to discard conversation recording");
                                discarded = false;
                            }

                            if (!discarded)
                            {
                                _state = CopilotState.Idle;
                                ExitConversationLocked(
                                    "audio_error",
                                    ChimeKind.Error,
                                    "Conversation ended (audio error)",
                                    emitReady: true);
                                rearmCompaction = true;
                            }
                            else
                            {
                                _silenceDetector = null;
                                CancelTapWatchdogLocked();
                                _generation++;
                                _recordingMode = "hold";
                                _activeMode = null;
                                _state = CopilotState.Idle;
                                _conversationIdleDeadlineMono = remainingDeadline;
                                StartConversationListeningLocked();
                            }
                        }

                        skipPost = true;
                    }
                    else
                    {
                        take = BeginFinalizeLocked(mode, generation, _clock.MonotonicSeconds);
                        if (take.Proceed)
                        {
                            _conversationPhase = ConversationPhase.Thinking;
                        }
                    }
                }
                else if (_recordingMode == "open_mic")
                {
                    if (reason == SilenceStopReason.NoSpeechTimeout)
                    {
                        DiscardRecordingLocked();
                        _generation++;
                        _silenceDetector = null;
                        _recordingMode = "hold";
                        _activeMode = null;
                        _state = CopilotState.Idle;
                        PlayChime(ChimeKind.NoSpeech);
                        EmitStateLocked(UiState.Ready, null, "No speech detected");
                        skipPost = true;
                    }
                    else
                    {
                        take = BeginFinalizeLocked(mode, generation, _clock.MonotonicSeconds);
                    }
                }
                else if (reason == SilenceStopReason.NoSpeechTimeout)
                {
                    DiscardRecordingLocked();
                    _generation++;
                    _silenceDetector = null;
                    _recordingMode = "hold";
                    _activeMode = null;
                    _state = CopilotState.Idle;
                    PlayChime(ChimeKind.NoSpeech);
                    EmitStateLocked(UiState.Ready, null, "No speech detected");
                    if (_conversationActive)
                    {
                        ScheduleConversationCooldownLocked();
                    }

                    skipPost = true;
                }
                else
                {
                    take = BeginFinalizeLocked(mode, generation, _clock.MonotonicSeconds);
                }
            }
        }
        finally
        {
            lease.Dispose();
        }

        if (rearmCompaction)
        {
            RearmCompactionAfterConversationExit();
        }

        if (!skipPost)
        {
            await ContinueFinalizeAsync(take).ConfigureAwait(false);
        }
    }

    private void StartTapWatchdogLocked(
        PttMode mode,
        int generation,
        SilenceDetector detector,
        SilenceDetectorOptions options)
    {
        CancelTapWatchdogLocked();
        var cts = new CancellationTokenSource();
        CancellationToken token = cts.Token;
        _tapWatchdogCts = cts;
        _ = Task.Run(
            () => RunTapWatchdogAsync(mode, generation, detector, options, token),
            CancellationToken.None);
    }

    private void CancelTapWatchdogLocked()
    {
        CancellationTokenSource? cts = _tapWatchdogCts;
        _tapWatchdogCts = null;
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

        cts.Dispose();
    }

    private async Task RunTapWatchdogAsync(
        PttMode mode,
        int generation,
        SilenceDetector detector,
        SilenceDetectorOptions options,
        CancellationToken token)
    {
        try
        {
            long started = Stopwatch.GetTimestamp();
            long noSpeechTicks = MillisecondsToStopwatchTicks(Math.Max(1, options.NoSpeechTimeoutMs));
            long maxRecordTicks = MillisecondsToStopwatchTicks(Math.Max(1, options.MaxRecordMs));
            bool hasSpeech = false;
            double elapsedMs = 0.0;
            while (true)
            {
                long elapsed = Stopwatch.GetTimestamp() - started;
                bool waiting = detector.State == SilenceDetectorState.WaitingForSpeech;
                long deadline = waiting
                    ? Math.Min(noSpeechTicks, maxRecordTicks)
                    : maxRecordTicks;
                long remaining = deadline - elapsed;
                if (remaining > 0)
                {
                    try
                    {
                        await Task.Delay(StopwatchTicksToTimeSpan(remaining), token)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }

                    continue;
                }

                SilenceStopReason? reason = null;
                lock (_stateGate)
                {
                    if (_closed
                        || _state != CopilotState.Recording
                        || _recordingMode is not ("tap_silence" or "conversation" or "open_mic")
                        || _activeMode != mode
                        || _generation != generation
                        || !ReferenceEquals(_silenceDetector, detector))
                    {
                        return;
                    }

                    elapsed = Stopwatch.GetTimestamp() - started;
                    waiting = detector.State == SilenceDetectorState.WaitingForSpeech;
                    if (waiting && noSpeechTicks < maxRecordTicks && elapsed >= noSpeechTicks)
                    {
                        reason = SilenceStopReason.NoSpeechTimeout;
                    }
                    else if (elapsed >= maxRecordTicks)
                    {
                        reason = SilenceStopReason.MaxDuration;
                    }

                    if (reason is not null)
                    {
                        hasSpeech = detector.HasSpeech;
                        elapsedMs = detector.ElapsedMs;
                        _silenceDetector = null;
                        CancelTapWatchdogLocked();
                    }
                }

                if (reason is null)
                {
                    continue;
                }

                await HandleTapRecordingStopAsync(
                        mode,
                        generation,
                        reason.Value,
                        hasSpeech,
                        elapsedMs)
                    .ConfigureAwait(false);
                return;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Tap recording watchdog failed");
        }
    }

    private async Task HandlePressAsync(PttEvent evt, DispatchLease lease)
    {
        _compaction.CancelIdleTimer();
        _compaction.ClearScheduledReason();

        Task? oldTask = null;
        PttTake secondPress = default;
        bool isSecondPress = false;
        try
        {
            lock (_stateGate)
            {
                if (_closed)
                {
                    return;
                }

                string mode = evt.ForceTapMode
                    ? "tap_silence"
                    : NormalizeRecordingMode(_cfg.Audio.RecordingMode);
                if (mode == "open_mic")
                {
                    mode = "hold";
                }

                if (_state == CopilotState.Recording
                    && _recordingMode == "tap_silence"
                    && _activeMode is PttMode active)
                {
                    int gen = _generation;
                    secondPress = BeginFinalizeLocked(active, gen, evt.Timestamp);
                    isSecondPress = true;
                }
                else
                {
                    oldTask = SupersedeLocked();
                    if (_state == CopilotState.Recording)
                    {
                        DiscardRecordingLocked();
                    }

                    if (_conversationActive)
                    {
                        _conversationPhase = ConversationPhase.Thinking;
                    }

                    _pressTimestamp = evt.Timestamp;
                    _activeMode = evt.Mode;
                    _state = CopilotState.Recording;
                    _recordingMode = mode;
                    if (evt.Mode == PttMode.Vision)
                    {
                        StartEarlyVisionCaptureLocked();
                    }

                    try
                    {
                        SilenceDetectorOptions? tapOptions = null;
                        if (mode == "tap_silence")
                        {
                            string detectorMode = NormalizeSilenceDetector(_cfg.Audio.SilenceDetector);
                            bool useVad = detectorMode == "vad" && _vad is { IsReady: true };
                            if (detectorMode == "vad" && !useVad && !_loggedVadFallback)
                            {
                                _loggedVadFallback = true;
                                _logger.LogInformation(
                                    "Silero VAD is selected but not ready; tap mode will use RMS fallback.");
                            }

                            tapOptions = SilenceDetectorOptions.FromConfig(_cfg.Audio) with
                            {
                                Mode = useVad ? SilenceDetectorMode.Vad : SilenceDetectorMode.Rms,
                            };
                            if (useVad)
                            {
                                _vad!.Reset();
                            }

                            _silenceDetector = new SilenceDetector(
                                tapOptions,
                                useVad ? _vad : null);
                        }
                        else
                        {
                            _silenceDetector = null;
                        }

                        _recorder.BeginRecording();
                        if (tapOptions is not null && _silenceDetector is not null)
                        {
                            StartTapWatchdogLocked(
                                evt.Mode,
                                _generation,
                                _silenceDetector,
                                tapOptions);
                        }

                        string detail = mode == "tap_silence"
                            ? "Pause to send or tap to finish"
                            : $"Hold {evt.Mode.ToWire()} PTT";
                        EmitStateLocked(
                            UiState.Listening,
                            evt.Mode,
                            detail,
                            _clock.UnixSeconds);
                        PlayModeStartCue(evt.Mode);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to start recording");
                        CancelTapWatchdogLocked();
                        DiscardEarlyVisionCaptureLocked();
                        _activeMode = null;
                        _silenceDetector = null;
                        _recordingMode = "hold";
                        _state = CopilotState.Idle;
                        PlayChime(ChimeKind.Error);
                        if (_conversationActive)
                        {
                            _conversationActive = false;
                            _conversationPhase = ConversationPhase.Off;
                            CancelConversationCooldownLocked();
                            _conversationIdleDeadlineMono = 0;
                            _consecutiveEmptyStt = 0;
                            EmitConversation(false, "audio_error");
                            EmitStateLocked(
                                UiState.Ready,
                                null,
                                "Conversation ended (audio error)");
                        }
                        else
                        {
                            EmitStateLocked(UiState.Ready);
                        }
                    }
                }
            }
        }
        finally
        {
            lease.Dispose();
        }

        if (isSecondPress)
        {
            await ContinueFinalizeAsync(secondPress).ConfigureAwait(false);
            return;
        }

        await ReapAsync(oldTask).ConfigureAwait(false);
    }

    private async Task HandleReleaseAsync(PttEvent evt, DispatchLease lease)
    {
        PttTake take = default;
        try
        {
            lock (_stateGate)
            {
                if (_closed)
                {
                    return;
                }

                if (_state == CopilotState.Recording
                    && _recordingMode is "tap_silence" or "open_mic")
                {
                    if (_recordingMode == "open_mic" && !IsOpenMicConfiguredLocked())
                    {
                        DiscardRecordingLocked();
                        _activeMode = null;
                        _state = CopilotState.Idle;
                        EmitStateLocked(UiState.Ready, null, "Open Mic disabled");
                    }

                    return;
                }

                if (_state != CopilotState.Recording || _activeMode != evt.Mode)
                {
                    return;
                }

                take = BeginFinalizeLocked(_activeMode!.Value, _generation, evt.Timestamp);
            }
        }
        finally
        {
            lease.Dispose();
        }

        await ContinueFinalizeAsync(take).ConfigureAwait(false);
    }

    private PttTake BeginFinalizeLocked(
        PttMode expectedMode,
        int expectedGeneration,
        double finishTimestamp)
    {
        if (_closed
            || _state != CopilotState.Recording
            || _activeMode != expectedMode
            || _generation != expectedGeneration)
        {
            return default;
        }

        bool conversation = _recordingMode == "conversation";
        bool openMic = _recordingMode == "open_mic";
        double releaseAt = _clock.MonotonicSeconds;
        double durationMs = Math.Max(0.0, (finishTimestamp - _pressTimestamp) * 1000.0);
        _activeMode = null;
        float[] audio;
        try
        {
            audio = _recorder.EndRecording();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to stop recording");
            ClearRecordingMetadataLocked();
            _state = CopilotState.Idle;
            PlayChime(ChimeKind.Error);
            if (conversation && _conversationActive)
            {
                _conversationActive = false;
                _conversationPhase = ConversationPhase.Off;
                CancelConversationCooldownLocked();
                _conversationIdleDeadlineMono = 0;
                _consecutiveEmptyStt = 0;
                EmitConversation(false, "audio_error");
                EmitStateLocked(UiState.Ready, null, "Conversation ended (audio error)");
            }
            else
            {
                EmitStateLocked(UiState.Ready);
            }

            return default;
        }

        if (openMic && _openMicPrependAudio is { Length: > 0 } prepend)
        {
            long cap = (long)Math.Max(1, _cfg.Audio.MaxRecordS) * SilenceDetector.SampleRate;
            int total = (int)Math.Min(cap, (long)prepend.Length + audio.Length);
            var combined = new float[total];
            int prependTake = Math.Min(prepend.Length, total);
            Array.Copy(prepend, 0, combined, 0, prependTake);
            int remaining = total - prependTake;
            if (remaining > 0 && audio.Length > 0)
            {
                Array.Copy(audio, 0, combined, prependTake, Math.Min(audio.Length, remaining));
            }

            audio = combined;
        }

        if (!conversation && !openMic && durationMs < _cfg.Audio.MinHoldMs)
        {
            ClearRecordingMetadataLocked();
            _state = CopilotState.Idle;
            EmitStateLocked(UiState.Ready);
            if (_conversationActive)
            {
                ScheduleConversationCooldownLocked();
            }

            return default;
        }

        if (expectedMode is not (PttMode.Vision or PttMode.Clipboard or PttMode.Voice))
        {
            _logger.LogWarning(
                "Unknown PTT mode '{Mode}'; ignoring release",
                expectedMode);
            ClearRecordingMetadataLocked();
            _state = CopilotState.Idle;
            EmitStateLocked(UiState.Ready);
            return default;
        }

        EarlyVisionCapture? earlyVision = null;
        if (expectedMode == PttMode.Vision)
        {
            earlyVision = _earlyVisionCapture;
            _earlyVisionCapture = null;
        }

        ClearRecordingMetadataLocked();
        _state = CopilotState.Processing;
        EmitStateLocked(UiState.Thinking, expectedMode, "Transcribing audio");
        PlayChime(ChimeKind.Compact);
        return new PttTake(
            true,
            expectedGeneration,
            expectedMode,
            audio,
            releaseAt,
            conversation,
            earlyVision);
    }

    private void ClearRecordingMetadataLocked()
    {
        _silenceDetector = null;
        _recordingMode = "hold";
        _openMicPrependAudio = null;
        CancelTapWatchdogLocked();
        DiscardEarlyVisionCaptureLocked();
    }

    private async Task ContinueFinalizeAsync(PttTake take)
    {
        if (!take.Proceed)
        {
            return;
        }

        PttMode mode = take.Mode;
        int gen = take.Generation;
        float[] audio = take.Audio ?? [];
        double releaseAt = take.ReleaseAt;

        if (mode == PttMode.Vision)
        {
            CapturedImage? liveImage = take.EarlyVision is not null
                ? await AwaitEarlyVisionCaptureAsync(take.EarlyVision).ConfigureAwait(false)
                : await CaptureScreenAsync().ConfigureAwait(false);
            lock (_stateGate)
            {
                if (gen != _generation)
                {
                    return;
                }

                if (liveImage is null)
                {
                    _logger.LogWarning("Screen capture failed; using staged screenshots only");
                }

                IReadOnlyList<CapturedImage> images = _staging.DrainImages(liveImage);
                IReadOnlyList<string> clips = _staging.DrainClips(null);
                EmitStagingState();
                if (images.Count == 0)
                {
                    _logger.LogWarning("No screenshot available; asking without one");
                }

                StartTurnLocked(gen, audio, mode, images, clips, releaseAt);
            }

            return;
        }

        if (mode == PttMode.Clipboard)
        {
            string? liveClip = await CaptureClipboardAsync().ConfigureAwait(false);
            bool clipboardSkipped = false;
            if (!string.IsNullOrWhiteSpace(liveClip)
                && ShouldRequirePoe2ItemOnF10()
                && !ItemParser.IsPoe2ItemText(liveClip))
            {
                liveClip = null;
                clipboardSkipped = true;
            }

            CapturedImage? liveImage = null;
            if (string.IsNullOrWhiteSpace(liveClip)
                && _staging.ImageCount == 0
                && _staging.ClipCount == 0
                && !clipboardSkipped)
            {
                liveImage = await CaptureClipboardImageAsync().ConfigureAwait(false);
            }

            bool notifyClipboardSkipped = false;
            lock (_stateGate)
            {
                if (gen != _generation)
                {
                    return;
                }

                notifyClipboardSkipped = clipboardSkipped;

                IReadOnlyList<string> clips = _staging.DrainClips(liveClip);
                IReadOnlyList<CapturedImage> images = _staging.DrainImages(liveImage);
                EmitStagingState();
                if (clips.Count == 0 && images.Count == 0 && !clipboardSkipped)
                {
                    _logger.LogWarning(
                        "Clipboard is empty and nothing is staged; ignoring clipboard PTT");
                    PlayChime(ChimeKind.Error);
                    _state = CopilotState.Idle;
                    EmitStateLocked(UiState.Ready);
                    if (_conversationActive)
                    {
                        ScheduleConversationCooldownLocked();
                    }

                    return;
                }

                StartTurnLocked(gen, audio, mode, images, clips, releaseAt);
            }

            if (notifyClipboardSkipped)
            {
                _logger.LogWarning(
                    "Clipboard skipped on F10 because the text does not look like a PoE2 item");
                EmitNotice(new UiNotice(F10ClipboardSkippedWarning));
            }

            return;
        }

        lock (_stateGate)
        {
            if (gen != _generation)
            {
                return;
            }

            IReadOnlyList<CapturedImage> images = _staging.DrainImages(null);
            IReadOnlyList<string> clips = _staging.DrainClips(null);
            EmitStagingState();

            StartTurnLocked(gen, audio, mode, images, clips, releaseAt);
        }
    }

    private readonly record struct PttTake(
        bool Proceed,
        int Generation,
        PttMode Mode,
        float[]? Audio,
        double ReleaseAt,
        bool Conversation = false,
        EarlyVisionCapture? EarlyVision = null);

    private void StartTurnLocked(
        int gen,
        float[] audio,
        PttMode mode,
        IReadOnlyList<CapturedImage> images,
        IReadOnlyList<string> clips,
        double releaseAt,
        string? precomputedTranscript = null,
        bool speakReply = true)
    {
        var cts = new CancellationTokenSource();
        var startGate = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var done = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Task task = RunTurnRootAsync(
            startGate.Task,
            done,
            gen,
            audio,
            mode,
            images,
            clips,
            cts,
            releaseAt,
            precomputedTranscript,
            speakReply);
        _activeTurnCts = cts;
        _activeTask = task;
        _turnCompletions.Add(done);
        startGate.TrySetResult(true);
    }

    private async Task RunTurnRootAsync(
        Task startGate,
        TaskCompletionSource<bool> done,
        int gen,
        float[] audio,
        PttMode mode,
        IReadOnlyList<CapturedImage> images,
        IReadOnlyList<string> clips,
        CancellationTokenSource cts,
        double releaseAt,
        string? precomputedTranscript,
        bool speakReply)
    {
        try
        {
            await startGate.ConfigureAwait(false);
            await RunTurnAsync(
                    gen,
                    audio,
                    mode,
                    images,
                    clips,
                    cts,
                    releaseAt,
                    precomputedTranscript,
                    speakReply)
                .ConfigureAwait(false);
        }
        finally
        {
            lock (_stateGate)
            {
                _turnCompletions.Remove(done);
            }

            done.TrySetResult(true);
        }
    }

    private async Task RunTurnAsync(
        int gen,
        float[] audio,
        PttMode mode,
        IReadOnlyList<CapturedImage> images,
        IReadOnlyList<string> clips,
        CancellationTokenSource cts,
        double releaseAt,
        string? precomputedTranscript = null,
        bool speakReply = true)
    {
        CancellationToken token = cts.Token;
        string turnId = "turn-" + Guid.NewGuid().ToString("N")[..10];
        double tStart = _clock.MonotonicSeconds;
        int? sttMs = null;
        int? ttftMs = null;
        int? ttsMs = null;
        double? firstTokenTs = null;
        double? firstTtsTs = null;
        var answer = new StringBuilder();
        bool answered = false;
        bool hadError = false;
        bool emptyTranscript = false;
        bool transcriptEmitted = false;
        bool turnDoneEmitted = false;
        double spokenAudioSeconds = 0.0;
        GameProfile? profile = null;
        IReadOnlyList<string> gearUpdates = [];
        int gearEpoch = _context.Epoch;
        string? pob2Context = null;
        int pob2Version = 0;
        bool pob2Taken = false;
        bool briefInjected = false;
        string? injectedBriefKey = null;
        string? previousBriefKey = null;
        string? currentBriefText = null;
        string transcript = "";
        IReadOnlyList<AttachmentSummary> turnAttachments = [];
        DateTimeOffset turnStartedUtc = _clock.UtcNow;
        bool turnPersisted = false;

        try
        {
            SetStateForGeneration(gen, CopilotState.Processing);
            lock (_stateGate)
            {
                if (gen == _generation && _conversationActive)
                {
                    _conversationPhase = ConversationPhase.Thinking;
                }
            }

            profile = _cfg.ActiveProfile();

            if (precomputedTranscript is not null)
            {
                transcript = precomputedTranscript;
                sttMs = null;
            }
            else
            {
                double tStt = _clock.MonotonicSeconds;
                transcript = await RunCancellableAsync(
                        () => _stt.Transcribe(audio, profile.WhisperPrompt),
                        token,
                        "STT")
                    .ConfigureAwait(false);
                sttMs = ToMilliseconds(_clock.MonotonicSeconds - tStt);
            }

            if (token.IsCancellationRequested)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(transcript))
            {
                emptyTranscript = true;
                return;
            }

            lock (_stateGate)
            {
                if (gen == _generation && _conversationActive)
                {
                    _conversationIdleDeadlineMono =
                        _clock.MonotonicSeconds + ConversationIdleTimeoutSeconds;
                    _consecutiveEmptyStt = 0;
                    _conversationPhase = ConversationPhase.Thinking;
                }
            }

            await _compaction
                .WaitForCompactionBeforeTurnAsync(releaseAt, token)
                .ConfigureAwait(false);
            if (token.IsCancellationRequested)
            {
                return;
            }

            turnAttachments = BuildAttachments(images, clips);
            if (_eventSink is not null)
            {
                EmitToSink(sink => sink.EmitTranscript(
                    turnId,
                    transcript,
                    mode,
                    turnAttachments));
                lock (_sessionStateGate)
                {
                    _sessionHasVisibleTurns = true;
                }
            }

            transcriptEmitted = true;

            if (_memory is not null)
            {
                try
                {
                    _memory.BeginTurn(new TurnContext
                    {
                        TurnId = turnId,
                        ProfileKey = profile.Key,
                        Mode = mode,
                        ClipboardItems = clips,
                        ImageCount = images.Count,
                        StartedAt = _clock.UnixSeconds,
                    });
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Memory begin_turn failed for {TurnId}", turnId);
                }

                lock (_stateGate)
                {
                    _activeTurnId = turnId;
                }
            }

            var extraParts = new List<string>();
            string liveState = await LiveGameStateAsync(profile, token).ConfigureAwait(false);
            if (token.IsCancellationRequested)
            {
                return;
            }

            if (liveState.Length > 0)
            {
                extraParts.Add(liveState);
            }

            if (_soulStore is not null)
            {
                try
                {
                    _soulStore.RefreshIfChanged();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to refresh SOUL.md before assembling the turn");
                }
            }

            (gearUpdates, gearEpoch) = _context.Take();
            bool hasDurableMemoryDelta = false;
            foreach (string update in gearUpdates)
            {
                if (update.Contains("[DURABLE MEMORY UPDATED", StringComparison.Ordinal))
                {
                    hasDurableMemoryDelta = true;
                }

                extraParts.Add(update);
            }

            if (!hasDurableMemoryDelta)
            {
                string briefBlock = BuildPlaythroughBriefPromptBlock(profile);
                if (briefBlock.Length > 0)
                {
                    currentBriefText = briefBlock;
                    string briefKey = $"{profile.Key}|{briefBlock}";
                    lock (_sessionStateGate)
                    {
                        if (!string.Equals(_lastInjectedBriefKey, briefKey, StringComparison.Ordinal))
                        {
                            previousBriefKey = _lastInjectedBriefKey;
                            injectedBriefKey = briefKey;
                            _lastInjectedBriefKey = briefKey;
                            briefInjected = true;
                        }
                    }

                    if (briefInjected)
                    {
                        extraParts.Add(briefBlock);
                    }
                }
            }

            if (Poe2ProfileHelper.IsPoe2Profile(profile))
            {
                lock (_pob2Gate)
                {
                    if (_pendingPob2Context is not null)
                    {
                        pob2Context = _pendingPob2Context;
                        pob2Version = _pob2ContextVersion;
                        _pendingPob2Context = null;
                        pob2Taken = true;
                    }
                }
            }

            if (pob2Taken && !string.IsNullOrEmpty(pob2Context))
            {
                extraParts.Add(pob2Context);
            }

            Trade2SearchOffer? trade2SearchOffer = null;
            WikiKnowledgeCardInfo? wikiKnowledgeCard = null;
            if (Poe2ProfileHelper.IsPoe2Profile(profile))
            {
                trade2SearchOffer = TryBuildTrade2SearchOffer(transcript);
                if (trade2SearchOffer is not null)
                {
                    extraParts.Add(BuildTrade2SearchPromptNote(trade2SearchOffer));
                }
                else if (_cfg.Poe2.Enabled && _cfg.Poe2.WikiLookupEnabled && _gameKnowledgeTool is not null)
                {
                    (wikiKnowledgeCard, string? wikiPromptBlock) =
                        await TryLookupWikiKnowledgeAsync(transcript, token).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(wikiPromptBlock))
                    {
                        extraParts.Add(wikiPromptBlock);
                    }
                }
            }

            if (_memory is not null
                && _cfg.Memory.Enabled
                && !string.IsNullOrWhiteSpace(transcript))
            {
                try
                {
                    string? recallBrief = currentBriefText;
                    if (recallBrief is null)
                    {
                        string fallbackBrief = BuildPlaythroughBriefPromptBlock(profile);
                        if (fallbackBrief.Length > 0)
                        {
                            recallBrief = fallbackBrief;
                        }
                    }

                    MemoryRecallResult recall = _memory.RecallForPrompt(
                        profile.Key,
                        transcript,
                        recallBrief);
                    if (!string.IsNullOrWhiteSpace(recall.PromptBlock))
                    {
                        extraParts.Add(recall.PromptBlock);
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _logger.LogWarning(
                        ex,
                        "Memory recall failed for profile '{Key}'; continuing the turn without recalled memory",
                        profile.Key);
                }
            }

            var request = new CopilotRequest(
                transcript,
                mode,
                images,
                clips,
                string.Join("\n\n", extraParts));
            bool useTts = speakReply && !_cfg.Audio.TtsMuted;
            SentenceChunker? chunker = useTts ? new SentenceChunker() : null;
            var sideChannel = new MemorySideChannelFilter();
            SideChannelApplyStatus sideChannelStatus = SideChannelApplyStatus.None;
            int sideChannelBlocks = 0;
            int sideChannelOps = 0;
            int? sideChannelRev = null;
            double tLlm = _clock.MonotonicSeconds;

            async Task EmitCleanAsync(string cleanText)
            {
                if (cleanText.Length == 0)
                {
                    return;
                }

                answer.Append(cleanText);
                EmitToSink(sink => sink.EmitToken(turnId, cleanText));
                if (chunker is null)
                {
                    return;
                }

                foreach (string sentence in chunker.Feed(cleanText))
                {
                    if (token.IsCancellationRequested)
                    {
                        break;
                    }

                    if (firstTtsTs is null)
                    {
                        double tTts = _clock.MonotonicSeconds;
                        spokenAudioSeconds += await SpeakSentenceAsync(gen, sentence, token)
                            .ConfigureAwait(false);
                        firstTtsTs = _clock.MonotonicSeconds;
                        ttsMs = ToMilliseconds(firstTtsTs.Value - tTts);
                    }
                    else
                    {
                        spokenAudioSeconds += await SpeakSentenceAsync(gen, sentence, token)
                            .ConfigureAwait(false);
                    }
                }
            }

            IAsyncEnumerable<string> stream = _llm.AskStreamAsync(request, token);
            await using (IAsyncEnumerator<string> enumerator =
                         stream.GetAsyncEnumerator(token))
            {
                while (await enumerator.MoveNextAsync().ConfigureAwait(false))
                {
                    string delta = enumerator.Current ?? "";
                    answered = true;
                    if (firstTokenTs is null)
                    {
                        firstTokenTs = _clock.MonotonicSeconds;
                        ttftMs = ToMilliseconds(firstTokenTs.Value - tLlm);
                    }

                    if (token.IsCancellationRequested)
                    {
                        break;
                    }

                    await EmitCleanAsync(sideChannel.Feed(delta)).ConfigureAwait(false);
                    if (token.IsCancellationRequested)
                    {
                        break;
                    }
                }
            }

            if (!token.IsCancellationRequested)
            {
                await EmitCleanAsync(sideChannel.Flush()).ConfigureAwait(false);
            }

            if (sideChannel.HadUnclosedTag || sideChannel.HadOversizedPayload)
            {
                _logger.LogWarning(
                    "Memory side-channel anomaly for {TurnId}: unclosed_tag={Unclosed} oversized_payload={Oversized}",
                    turnId,
                    sideChannel.HadUnclosedTag,
                    sideChannel.HadOversizedPayload);
            }

            sideChannelBlocks = sideChannel.CapturedPayloads.Count;
            if (!token.IsCancellationRequested && answered && sideChannelBlocks > 0)
            {
                (
                    IReadOnlyList<string> memoryPayloads,
                    IReadOnlyList<SoulUpdateRequest> soulUpdates,
                    IReadOnlyList<string> partitionErrors) =
                    MemorySideChannelApplier.PartitionCapturedPayloads(
                        sideChannel.CapturedPayloads);
                foreach (string partitionError in partitionErrors)
                {
                    _logger.LogWarning(
                        "Side-channel Soul update not applied for {TurnId}: {Error}",
                        turnId,
                        partitionError);
                }

                if (_memory is not null
                    && _cfg.Memory.Enabled
                    && ProfilePolicies.SupportsMemory(profile.Key)
                    && memoryPayloads.Count > 0)
                {
                    string? activeSessionId;
                    lock (_sessionStateGate)
                    {
                        activeSessionId = _activeSessionId;
                    }

                    string? previousEchoSuppression = _suppressAgentEchoTurnId;
                    _suppressAgentEchoTurnId = turnId;
                    try
                    {
                        SideChannelApplyResult result = await MemorySideChannelApplier
                            .ApplyCapturedAsync(
                                _memory,
                                profile.Key,
                                activeSessionId,
                                turnId,
                                memoryPayloads,
                                token)
                            .ConfigureAwait(false);
                        sideChannelStatus = result.Status;
                        sideChannelBlocks = result.BlocksCount;
                        sideChannelOps = result.OpsCount;
                        sideChannelRev = result.Revision;
                        HandleSideChannelApplyResult(result, turnId);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        sideChannelStatus = SideChannelApplyStatus.Rejected;
                        _logger.LogWarning(
                            ex,
                            "Side-channel memory apply failed for {TurnId}",
                            turnId);
                    }
                    finally
                    {
                        _suppressAgentEchoTurnId = previousEchoSuppression;
                    }
                }

                if (_soulStore is not null)
                {
                    foreach (SoulUpdateRequest soulRequest in soulUpdates)
                    {
                        try
                        {
                            SoulUpdateResult soulResult = _soulStore.ApplyStructuredUpdate(
                                soulRequest,
                                MemoryOrigin.Agent,
                                turnId,
                                profileKey: profile.Key);
                            if (!soulResult.NoOp)
                            {
                                sideChannelStatus = SideChannelApplyStatus.Applied;
                                sideChannelRev = soulResult.SoulRev;
                            }
                            else if (sideChannelStatus == SideChannelApplyStatus.None)
                            {
                                sideChannelStatus = SideChannelApplyStatus.NoOp;
                            }
                        }
                        catch (MemoryOpError error)
                        {
                            sideChannelStatus = SideChannelApplyStatus.Rejected;
                            _logger.LogWarning(
                                "Side-channel Soul update not applied for {TurnId}: code={Code} message={Message}",
                                turnId,
                                error.Code,
                                error.Message);
                        }
                        catch (Exception ex)
                        {
                            sideChannelStatus = SideChannelApplyStatus.Rejected;
                            _logger.LogWarning(
                                ex,
                                "Side-channel Soul update failed for {TurnId}",
                                turnId);
                        }
                    }
                }
            }

            if (!token.IsCancellationRequested)
            {
                ContextUsageInfo? usage = _llm.LastContextUsage;
                if (usage is not null)
                {
                    EmitToSink(sink => sink.EmitContextUsage(usage));
                }
            }

            if (!token.IsCancellationRequested && !answered)
            {
                throw new InvalidOperationException("The model returned no visible response.");
            }

            if (chunker is not null && !token.IsCancellationRequested)
            {
                foreach (string sentence in chunker.Flush())
                {
                    if (token.IsCancellationRequested)
                    {
                        break;
                    }

                    if (firstTtsTs is null)
                    {
                        double tTts = _clock.MonotonicSeconds;
                        spokenAudioSeconds += await SpeakSentenceAsync(gen, sentence, token)
                            .ConfigureAwait(false);
                        firstTtsTs = _clock.MonotonicSeconds;
                        ttsMs = ToMilliseconds(firstTtsTs.Value - tTts);
                    }
                    else
                    {
                        spokenAudioSeconds += await SpeakSentenceAsync(gen, sentence, token)
                            .ConfigureAwait(false);
                    }
                }
            }

            if (useTts && !token.IsCancellationRequested)
            {
                TimeSpan playbackTimeout = ComputePlaybackTimeout(spokenAudioSeconds);
                try
                {
                    await _player.WaitUntilDoneAsync(playbackTimeout, token)
                        .WaitAsync(playbackTimeout, token)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        ex,
                        "TTS playback failed or timed out for {TurnId}",
                        turnId);
                }
            }

            if (!token.IsCancellationRequested
                && answered
                && gen == Volatile.Read(ref _generation))
            {
                int turnCount = Interlocked.Increment(ref _turnCount);
                Interlocked.Increment(ref _uncompactedTurnCount);
                lock (_stateGate)
                {
                    _lastCompletedTurnId = turnId;
                }

                int totalMs = ToMilliseconds(_clock.MonotonicSeconds - tStart);
                var timings = new TurnTimings
                {
                    SttMs = sttMs,
                    TtftMs = ttftMs,
                    TtsMs = ttsMs,
                    TotalMs = totalMs,
                };
                _logger.LogInformation(
                    "Turn {TurnId} completed ttft_ms={TtftMs} total_ms={TotalMs} side_channel_blocks={Blocks} side_channel_ops={Ops} side_channel_status={Status} side_channel_rev={Rev}",
                    turnId,
                    ttftMs ?? 0,
                    timings.TotalMs,
                    sideChannelBlocks,
                    sideChannelOps,
                    SideChannelStatusText(sideChannelStatus),
                    sideChannelRev ?? 0);
                string finalAnswer = answer.ToString().Trim();
                if (trade2SearchOffer is not null)
                {
                    EmitToSink(sink => sink.EmitTrade2Search(turnId, trade2SearchOffer));
                }

                if (wikiKnowledgeCard is not null)
                {
                    EmitToSink(sink => sink.EmitWikiKnowledge(turnId, wikiKnowledgeCard));
                }

                EmitToSink(sink => sink.EmitTurnDone(
                    turnId,
                    finalAnswer,
                    timings,
                    _cfg.Llm.Model,
                    turnCount,
                    _cfg.Llm.MaxTurns));
                turnDoneEmitted = true;
                PersistFinishedTurn(
                    profile.Key,
                    turnId,
                    transcript,
                    finalAnswer,
                    mode,
                    "done",
                    _cfg.Llm.Model,
                    ChatSessionPath.FormatTimestamp(turnStartedUtc),
                    ttftMs,
                    timings.TotalMs,
                    turnAttachments,
                    trade2SearchOffer,
                    wikiKnowledgeCard);
                turnPersisted = true;
                _compaction.NotifyTurnCompleted();
                if (ConversationActive)
                {
                    _compaction.CancelIdleTimer();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _logger.LogDebug("Turn task cancelled");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Turn failed");
            hadError = true;
            if (gen == Volatile.Read(ref _generation))
            {
                if (!turnDoneEmitted
                    && transcriptEmitted
                    && !token.IsCancellationRequested
                    && profile is not null
                    && !string.IsNullOrWhiteSpace(transcript))
                {
                    RememberRetryPayload(
                        turnId,
                        profile.Key,
                        transcript,
                        mode,
                        images,
                        clips);
                }

                PlayChime(ChimeKind.Error);
                EmitError(new UiErrorInfo
                {
                    Code = "turn_failed",
                    Title = "Backseat could not respond",
                    Message = string.IsNullOrEmpty(ex.Message)
                        ? ex.GetType().Name
                        : ex.Message,
                    Hint = "Check agy auth or retry your question.",
                    Recoverable = true,
                });
            }

            string partial = answer.ToString().Trim();
            if (!turnPersisted
                && transcriptEmitted
                && !token.IsCancellationRequested
                && profile is not null
                && partial.Length > 0
                && gen == Volatile.Read(ref _generation))
            {
                int totalMs = ToMilliseconds(_clock.MonotonicSeconds - tStart);
                PersistFinishedTurn(
                    profile.Key,
                    turnId,
                    transcript,
                    partial,
                    mode,
                    "error",
                    _cfg.Llm.Model,
                    ChatSessionPath.FormatTimestamp(turnStartedUtc),
                    ttftMs,
                    totalMs,
                    turnAttachments);
                turnPersisted = true;
            }
        }
        finally
        {
            if (transcriptEmitted && !turnDoneEmitted && token.IsCancellationRequested)
            {
                int cancelledTotalMs = ToMilliseconds(_clock.MonotonicSeconds - tStart);
                var cancelledTimings = new TurnTimings
                {
                    SttMs = sttMs,
                    TtftMs = ttftMs,
                    TtsMs = ttsMs,
                    TotalMs = cancelledTotalMs,
                };
                string partialAnswer = answer.ToString().Trim();
                int currentTurnCount = Volatile.Read(ref _turnCount);
                EmitToSink(sink => sink.EmitTurnCancelled(
                    turnId,
                    partialAnswer,
                    cancelledTimings,
                    _cfg.Llm.Model,
                    currentTurnCount,
                    _cfg.Llm.MaxTurns));
            }

            if (gearUpdates.Count > 0 && !answered)
            {
                _context.Restore(gearUpdates, gearEpoch);
            }

            if (pob2Taken && !answered && !string.IsNullOrEmpty(pob2Context))
            {
                lock (_pob2Gate)
                {
                    if (_pob2ContextVersion == pob2Version && _pendingPob2Context is null)
                    {
                        _pendingPob2Context = pob2Context;
                    }
                }
            }

            if (briefInjected && !answered)
            {
                lock (_sessionStateGate)
                {
                    if (string.Equals(_lastInjectedBriefKey, injectedBriefKey, StringComparison.Ordinal))
                    {
                        _lastInjectedBriefKey = previousBriefKey;
                    }
                }
            }

            lock (_stateGate)
            {
                if (string.Equals(_activeTurnId, turnId, StringComparison.Ordinal))
                {
                    _activeTurnId = null;
                }
            }

            if (_memory is not null)
            {
                try
                {
                    _memory.EndTurn(turnId);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Memory end_turn failed for {TurnId}", turnId);
                }
            }

            bool scheduleConversationWait = false;
            lock (_stateGate)
            {
                if (gen == _generation)
                {
                    EndTtsPlaybackLocked();
                    _activeTask = null;
                    _activeTurnCts = null;
                    _state = CopilotState.Idle;
                    if (!hadError)
                    {
                        EmitStateLocked(UiState.Ready);
                    }

                    if (_conversationActive && !_closed)
                    {
                        if (hadError)
                        {
                            _conversationActive = false;
                            _conversationPhase = ConversationPhase.Off;
                            CancelConversationCooldownLocked();
                            _conversationIdleDeadlineMono = 0;
                            _consecutiveEmptyStt = 0;
                            EmitConversation(false, "error");
                        }
                        else if (emptyTranscript)
                        {
                            _consecutiveEmptyStt++;
                            if (_consecutiveEmptyStt == ConversationMaxConsecutiveEmptyStt)
                            {
                                _logger.LogInformation(
                                    "Conversation mode received {Count} consecutive empty transcripts",
                                    ConversationMaxConsecutiveEmptyStt);
                            }

                            scheduleConversationWait = true;
                        }
                        else
                        {
                            _consecutiveEmptyStt = 0;
                            scheduleConversationWait = true;
                        }
                    }
                }

                SyncOpenMicArmingLocked();
            }

            if (scheduleConversationWait)
            {
                lock (_stateGate)
                {
                    if (gen == _generation && _conversationActive && !_closed)
                    {
                        ScheduleConversationCooldownLocked();
                    }
                }
            }

            if (_memory is not null && profile is not null && _cfg.Memory.Enabled)
            {
                try
                {
                    await Task.Run(() => _memory.Reconcile(profile.Key)).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Memory reconcile failed for profile '{Key}'", profile.Key);
                }
            }

            try
            {
                cts.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private void SetStateForGeneration(int gen, CopilotState state)
    {
        lock (_stateGate)
        {
            if (gen != _generation)
            {
                return;
            }

            _state = state;
            PttMode? mode = _activeMode;
            EmitStateLocked(state.ToUiState(), mode);
        }
    }

    private bool ReplayEligibleLocked(CancellationToken ct)
    {
        if (_closed || !_ready || ct.IsCancellationRequested)
        {
            return false;
        }

        if (_uiState is UiState.Starting or UiState.Listening or UiState.Thinking)
        {
            return false;
        }

        return _state is not (CopilotState.Recording or CopilotState.Processing);
    }

    private async Task RunReplayRootAsync(
        Task startGate,
        int gen,
        IReadOnlyList<string> sentences,
        CancellationTokenSource cts)
    {
        try
        {
            await startGate.ConfigureAwait(false);
            await RunReplayAsync(gen, sentences, cts).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Replay task failed");
        }
    }

    private async Task RunReplayAsync(
        int gen,
        IReadOnlyList<string> sentences,
        CancellationTokenSource cts)
    {
        CancellationToken token = cts.Token;
        double spokenAudioSeconds = 0.0;
        try
        {
            foreach (string sentence in sentences)
            {
                if (token.IsCancellationRequested)
                {
                    break;
                }

                spokenAudioSeconds += await SpeakSentenceAsync(gen, sentence, token, isReplay: true)
                    .ConfigureAwait(false);
            }

            if (!token.IsCancellationRequested)
            {
                TimeSpan playbackTimeout = ComputePlaybackTimeout(spokenAudioSeconds);
                try
                {
                    await _player.WaitUntilDoneAsync(playbackTimeout, token)
                        .WaitAsync(playbackTimeout, token)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        ex,
                        "TTS playback failed or timed out for replay");
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _logger.LogDebug("Replay cancelled");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Replay failed");
        }
        finally
        {
            lock (_stateGate)
            {
                if (gen == _generation && !_closed)
                {
                    EndTtsPlaybackLocked();
                    _activeTask = null;
                    _activeTurnCts = null;
                    _activeMode = null;
                    _state = CopilotState.Idle;
                    EmitStateLocked(UiState.Ready);
                }

                SyncOpenMicArmingLocked();
            }

            try
            {
                cts.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private async Task<double> SpeakSentenceAsync(
        int gen,
        string sentence,
        CancellationToken token,
        bool isReplay = false)
    {
        if (token.IsCancellationRequested)
        {
            return 0.0;
        }

        if (_tts is IStreamingTextToSpeech streaming)
        {
            double streamedSeconds = 0.0;
            bool spoke = false;
            string voice = ResolveActiveTtsVoice();
            try
            {
                await RunCancellableAsync(
                        () =>
                        {
                            streaming.SynthesizeStream(
                                sentence,
                                voice,
                                _cfg.Tts.Speed,
                                chunk =>
                                {
                                    double seconds = EnqueueStreamedChunk(
                                        gen,
                                        chunk,
                                        isReplay,
                                        token,
                                        announce: !spoke);
                                    if (seconds > 0.0)
                                    {
                                        streamedSeconds += seconds;
                                        spoke = true;
                                    }
                                },
                                token);
                            return true;
                        },
                        token,
                        "TTS")
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogError(ex, "Streaming TTS failed; skipping sentence");
                return streamedSeconds;
            }

            return streamedSeconds;
        }

        SpeechPcm pcm;
        try
        {
            pcm = await RunCancellableAsync(
                    () => _tts.Synthesize(sentence),
                    token,
                    "TTS")
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "TTS failed; skipping sentence");
            return 0.0;
        }

        if (token.IsCancellationRequested)
        {
            return 0.0;
        }

        if (pcm is null || pcm.Samples is null || pcm.Samples.Length == 0)
        {
            return 0.0;
        }

        double durationSeconds = pcm.SampleRate > 0
            ? (double)pcm.Samples.Length / pcm.SampleRate
            : 0.0;
        lock (_stateGate)
        {
            if (gen != _generation || _closed || token.IsCancellationRequested)
            {
                return 0.0;
            }

            MarkTtsPlaybackStartedLocked();
            _state = CopilotState.Speaking;
            if (_conversationActive)
            {
                _conversationPhase = ConversationPhase.Speaking;
            }

            _player.Enqueue(pcm);
            PttMode? mode = _activeMode;
            if (isReplay)
            {
                EmitStateLocked(UiState.Speaking, mode, "Replaying");
            }
            else
            {
                EmitStateLocked(UiState.Speaking, mode);
            }
        }

        return durationSeconds;
    }

    private string ResolveActiveTtsVoice()
    {
        if (TtsEngineCatalog.IsPocketTts(_cfg.Tts.Engine))
        {
            string pocketVoice = (_cfg.Tts.PocketVoice ?? string.Empty).Trim();
            return pocketVoice.Length > 0 ? pocketVoice : TtsEngineCatalog.DefaultPocketVoice;
        }

        if (TtsEngineCatalog.IsSupertonic(_cfg.Tts.Engine))
        {
            return TtsEngineCatalog.NormalizeSupertonicVoice(_cfg.Tts.SupertonicVoice);
        }

        if (TtsEngineCatalog.IsZonos(_cfg.Tts.Engine))
        {
            return TtsEngineCatalog.NormalizeZonosVoice(_cfg.Tts.ZonosVoice);
        }

        return _cfg.Tts.Voice;
    }

    private double EnqueueStreamedChunk(
        int gen,
        SpeechPcm? chunk,
        bool isReplay,
        CancellationToken token,
        bool announce)
    {
        if (chunk is null || chunk.Samples is null || chunk.Samples.Length == 0)
        {
            return 0.0;
        }

        if (token.IsCancellationRequested)
        {
            return 0.0;
        }

        double durationSeconds = chunk.SampleRate > 0
            ? (double)chunk.Samples.Length / chunk.SampleRate
            : 0.0;
        lock (_stateGate)
        {
            if (gen != _generation || _closed || token.IsCancellationRequested)
            {
                return 0.0;
            }

            MarkTtsPlaybackStartedLocked();
            _state = CopilotState.Speaking;
            if (_conversationActive)
            {
                _conversationPhase = ConversationPhase.Speaking;
            }

            _player.Enqueue(chunk);
            if (announce)
            {
                PttMode? mode = _activeMode;
                if (isReplay)
                {
                    EmitStateLocked(UiState.Speaking, mode, "Replaying");
                }
                else
                {
                    EmitStateLocked(UiState.Speaking, mode);
                }
            }
        }

        return durationSeconds;
    }

    private static IReadOnlyList<AttachmentSummary> BuildAttachments(
        IReadOnlyList<CapturedImage> images,
        IReadOnlyList<string> clips)
    {
        var attachments = new List<AttachmentSummary>(images.Count + clips.Count);
        for (int index = 0; index < images.Count; index++)
        {
            CapturedImage image = images[index];
            int kb = Math.Max(1, image.Data.Length / 1024);
            string detail = image.Width > 0 && image.Height > 0
                ? $"{image.Width}x{image.Height}"
                : $"{kb} KB";
            attachments.Add(new AttachmentSummary
            {
                Kind = "image",
                Label = $"Screenshot {index + 1}",
                Detail = detail,
                Preview = ImagePreview.FromCapturedImage(image),
            });
        }

        for (int index = 0; index < clips.Count; index++)
        {
            string clip = clips[index];
            string firstLine = "";
            using (var reader = new StringReader(clip))
            {
                while (reader.ReadLine() is { } line)
                {
                    string trimmed = line.Trim();
                    if (trimmed.Length > 0)
                    {
                        firstLine = trimmed;
                        break;
                    }
                }
            }

            if (firstLine.Length == 0)
            {
                firstLine = $"Clipboard {index + 1}";
            }

            attachments.Add(new AttachmentSummary
            {
                Kind = "clipboard",
                Label = TruncateRunes(firstLine, 60),
                Detail = $"{CountRunes(clip)} chars",
            });
        }

        return attachments;
    }

    private async Task<string> LiveGameStateAsync(GameProfile profile, CancellationToken token)
    {
        bool isPoe2Profile = string.Equals(profile.Key, "poe2", StringComparison.Ordinal)
            || string.Equals(profile.MemorySchema, "poe2", StringComparison.OrdinalIgnoreCase);
        if (!isPoe2Profile
            && !string.IsNullOrWhiteSpace(profile.PackId)
            && _packRuntime is not null)
        {
            try
            {
                string? packState = await RunCancellableAsync(
                        () => _packRuntime.FormatLiveContext() ?? "",
                        token,
                        "pack live game state")
                    .ConfigureAwait(false);
                return string.IsNullOrEmpty(packState) ? "" : packState.Trim();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Capture via game pack live state failed");
                return "";
            }
        }

        if (_clientLog is null || !_cfg.Poe2.Enabled)
        {
            return "";
        }

        if (!isPoe2Profile
            && string.IsNullOrWhiteSpace(profile.GearFile))
        {
            return "";
        }

        try
        {
            string? state = await RunCancellableAsync(
                    () => _clientLog.FormatContext(),
                    token,
                    "live game state")
                .ConfigureAwait(false);
            return string.IsNullOrEmpty(state) ? "" : state.Trim();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Capture via ClientLog format failed");
            return "";
        }
    }

    private async Task<CapturedImage?> CaptureScreenAsync()
    {
        try
        {
            return await Task.Run(() => _screenCapture.Capture(_cfg.Screen))
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Capture via screen capture failed");
            return null;
        }
    }

    private async Task<string?> CaptureClipboardAsync(CancellationToken ct = default)
    {
        try
        {
            return await RunCancellableAsync(
                    () => _clipboard.ReadText(),
                    ct,
                    "clipboard read")
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Capture via clipboard read failed");
            return null;
        }
    }

    private async Task<CapturedImage?> CaptureClipboardImageAsync(CancellationToken ct = default)
    {
        try
        {
            return await RunCancellableAsync(
                    () => _clipboard.ReadImage(_cfg.Screen),
                    ct,
                    "clipboard image read")
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Capture via clipboard image read failed");
            return null;
        }
    }

    private async Task SnapVisionAsync()
    {
        CapturedImage? image = await CaptureScreenAsync().ConfigureAwait(false);
        if (IsClosedNow())
        {
            return;
        }

        if (image is null)
        {
            PlayChime(ChimeKind.Error);
            return;
        }

        int count = _staging.AddImage(image);
        _logger.LogInformation("Staged screenshot ({Count} staged)", count);
        PlaySnapChime(count);
        EmitStagingState();
    }

    private async Task SnapClipboardAsync()
    {
        string? clip = await CaptureClipboardAsync().ConfigureAwait(false);
        if (IsClosedNow())
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(clip))
        {
            if (await StageClipboardImageAsync().ConfigureAwait(false))
            {
                return;
            }

            if (IsClosedNow())
            {
                return;
            }

            _logger.LogWarning("Clipboard is empty; nothing to stage");
            PlayChime(ChimeKind.Error);
            return;
        }

        int count = _staging.AddClipboard(clip);
        _logger.LogInformation("Staged clipboard item ({Count} staged)", count);
        PlaySnapChime(count);
        EmitStagingState();
    }

    private void EmitConversation(bool active, string reason)
    {
        EmitToSink(sink => sink.EmitConversation(active, reason));
    }

    private static bool ShouldRearmCompactionOnExit(string reason) =>
        reason is "manual" or "muted" or "external" or "idle_timeout" or "audio_error";

    private void RearmCompactionAfterConversationExit()
    {
        if (Closed || ConversationActive)
        {
            return;
        }

        try
        {
            _compaction.NotifyTurnCompleted();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to re-arm compaction after conversation exit");
        }
    }

    private async Task ToggleConversationCoreAsync()
    {
        _compaction.CancelIdleTimer();
        _compaction.ClearScheduledReason();

        Task? oldTask = null;
        bool exiting = false;
        bool starting = false;
        lock (_stateGate)
        {
            if (_closed || _uiState == UiState.Starting)
            {
                return;
            }

            if (_conversationActive)
            {
                oldTask = ExitConversationLocked(
                    "manual",
                    ChimeKind.Compact,
                    "",
                    emitReady: true);
                exiting = true;
            }
            else if (_cfg.Audio.TtsMuted)
            {
                PlayChime(ChimeKind.NoSpeech);
                EmitConversation(false, "muted");
                EmitStateLocked(
                    UiState.Ready,
                    null,
                    "Unmute voice replies to start conversation mode");
                return;
            }
            else
            {
                oldTask = SupersedeLocked();
                if (_state == CopilotState.Recording)
                {
                    DiscardRecordingLocked();
                }

                _conversationActive = true;
                _conversationPhase = ConversationPhase.Listening;
                _conversationIdleDeadlineMono =
                    _clock.MonotonicSeconds + ConversationIdleTimeoutSeconds;
                _consecutiveEmptyStt = 0;
                _activeMode = null;
                _state = CopilotState.Idle;
                SyncOpenMicArmingLocked();
                starting = true;
            }
        }

        if (exiting)
        {
            await ReapAsync(oldTask).ConfigureAwait(false);
            RearmCompactionAfterConversationExit();
            return;
        }

        if (!starting)
        {
            return;
        }

        await ReapAsync(oldTask).ConfigureAwait(false);
        lock (_stateGate)
        {
            if (_closed || !_conversationActive)
            {
                return;
            }

            PlayChime(ChimeKind.Stage);
            EmitConversation(true, "started");
            StartConversationListeningLocked();
        }
    }

    private bool IsConversationCooldown()
    {
        lock (_stateGate)
        {
            return _conversationActive && _conversationPhase == ConversationPhase.Cooldown;
        }
    }

    private async Task<bool> ExitConversationForActionAsync(
        string reason,
        bool rearmCompaction = false)
    {
        Task? oldTask = null;
        lock (_stateGate)
        {
            if (_closed || !_conversationActive)
            {
                return false;
            }

            oldTask = ExitConversationLocked(
                reason,
                ChimeKind.Compact,
                reason == "muted"
                    ? "Unmute voice replies to start conversation mode"
                    : "",
                emitReady: true);
        }

        await ReapAsync(oldTask).ConfigureAwait(false);
        if (rearmCompaction)
        {
            RearmCompactionAfterConversationExit();
        }

        return true;
    }

    private Task? ExitConversationLocked(
        string reason,
        ChimeKind chime,
        string readyDetail,
        bool emitReady)
    {
        Task? oldTask = SupersedeLocked();
        if (_state == CopilotState.Recording)
        {
            DiscardRecordingLocked();
        }

        CancelConversationCooldownLocked();
        _conversationActive = false;
        _conversationPhase = ConversationPhase.Off;
        _conversationIdleDeadlineMono = 0;
        _consecutiveEmptyStt = 0;
        _activeMode = null;
        _state = CopilotState.Idle;
        PlayChime(chime);
        EmitConversation(false, reason);
        if (emitReady)
        {
            EmitStateLocked(UiState.Ready, null, readyDetail);
        }

        SyncOpenMicArmingLocked();
        return oldTask;
    }

    private void StartConversationListeningLocked()
    {
        if (_closed || !_conversationActive)
        {
            return;
        }

        if (_cfg.Audio.TtsMuted)
        {
            ExitConversationLocked(
                "muted",
                ChimeKind.Compact,
                "Unmute voice replies to start conversation mode",
                emitReady: true);
            return;
        }

        double remainingMs = (_conversationIdleDeadlineMono - _clock.MonotonicSeconds) * 1000.0;
        if (remainingMs < 1.0)
        {
            ExitConversationLocked(
                "idle_timeout",
                ChimeKind.NoSpeech,
                "Conversation ended (idle timeout)",
                emitReady: true);
            return;
        }

        int noSpeechTimeoutMs = (int)Math.Clamp(
            Math.Ceiling(remainingMs),
            1.0,
            ConversationIdleTimeoutSeconds * 1000.0);
        string detectorMode = NormalizeSilenceDetector(_cfg.Audio.SilenceDetector);
        bool useVad = detectorMode == "vad" && _vad is { IsReady: true };
        string detail = "Listening";
        if (detectorMode == "vad" && !useVad)
        {
            bool retryDue = _conversationVadWarmupFailed
                && _clock.MonotonicSeconds >= _conversationVadWarmupRetryAfterMono;
            bool unavailable = _vad is null || (_conversationVadWarmupFailed && !retryDue);
            if (unavailable)
            {
                if (!_loggedConversationVadUnavailable)
                {
                    _loggedConversationVadUnavailable = true;
                    _logger.LogWarning(
                        "Silero VAD is unavailable; conversation mode will use volume detection.");
                }

                detail = "Silero VAD unavailable; using volume detection";
            }
            else
            {
                if (!_loggedConversationVadFallback)
                {
                    _loggedConversationVadFallback = true;
                    _logger.LogInformation(
                        "Silero VAD is not ready; conversation mode will use volume detection while it loads.");
                }

                detail = "Using volume detection while Silero VAD loads";
                StartConversationVadWarmupLocked();
            }
        }

        int effectiveSilenceStopMs = Math.Max(
            _cfg.Audio.SilenceStopMs,
            ConversationMinSilenceStopMs);
        SilenceDetectorOptions options = SilenceDetectorOptions.FromConfig(_cfg.Audio) with
        {
            Mode = useVad ? SilenceDetectorMode.Vad : SilenceDetectorMode.Rms,
            SilenceStopMs = effectiveSilenceStopMs,
            NoSpeechTimeoutMs = noSpeechTimeoutMs,
        };

        try
        {
            if (useVad)
            {
                _vad!.Reset();
            }

            var detector = new SilenceDetector(options, useVad ? _vad : null);
            _silenceDetector = detector;
            _recordingMode = "conversation";
            _activeMode = PttMode.Voice;
            _pressTimestamp = _clock.MonotonicSeconds;
            _state = CopilotState.Recording;
            _conversationPhase = ConversationPhase.Listening;
            _recorder.BeginRecording();
            StartTapWatchdogLocked(PttMode.Voice, _generation, detector, options);
            EmitStateLocked(UiState.Listening, PttMode.Voice, detail, _clock.UnixSeconds);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start conversation recording");
            CancelTapWatchdogLocked();
            _silenceDetector = null;
            _activeMode = null;
            _recordingMode = "hold";
            _state = CopilotState.Idle;
            ExitConversationLocked(
                "audio_error",
                ChimeKind.Error,
                "Conversation ended (audio error)",
                emitReady: true);
        }
    }

    private void StartConversationVadWarmupLocked()
    {
        if (_conversationVadWarmupInFlight
            || _vad is null
            || _vad.IsReady)
        {
            return;
        }

        if (_conversationVadWarmupFailed)
        {
            if (_clock.MonotonicSeconds < _conversationVadWarmupRetryAfterMono)
            {
                return;
            }

            _conversationVadWarmupFailed = false;
        }

        IVoiceActivityDetector vad = _vad;
        _conversationVadWarmupInFlight = true;
        var cts = new CancellationTokenSource();
        _conversationVadWarmupCts = cts;
        _conversationVadWarmupTask = Task.Run(
            () => RunConversationVadWarmupAsync(vad, cts),
            CancellationToken.None);
    }

    private async Task RunConversationVadWarmupAsync(
        IVoiceActivityDetector vad,
        CancellationTokenSource cts)
    {
        bool ok = false;
        bool cancelled = false;
        try
        {
            ok = await vad.EnsureReadyAsync(null, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            cancelled = true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Silero VAD warmup failed");
        }

        cancelled = cancelled || cts.IsCancellationRequested;
        if (cancelled)
        {
            lock (_stateGate)
            {
                _conversationVadWarmupInFlight = false;
                if (ReferenceEquals(_conversationVadWarmupCts, cts))
                {
                    _conversationVadWarmupCts = null;
                }
            }

            try
            {
                cts.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }

            return;
        }

        if (!ok)
        {
            lock (_stateGate)
            {
                _conversationVadWarmupInFlight = false;
                if (ReferenceEquals(_conversationVadWarmupCts, cts))
                {
                    _conversationVadWarmupCts = null;
                }

                _conversationVadWarmupFailed = true;
                _conversationVadWarmupRetryAfterMono =
                    _clock.MonotonicSeconds + ConversationVadWarmupRetryCooldownSeconds;
                _lastError = "Silero VAD could not be loaded; using RMS volume fallback.";
                if (!_closed && _conversationActive && !_loggedConversationVadUnavailable)
                {
                    _loggedConversationVadUnavailable = true;
                    _logger.LogWarning(
                        "Silero VAD could not be loaded; conversation mode will use volume detection.");
                    if (_conversationPhase == ConversationPhase.Listening)
                    {
                        EmitStateLocked(
                            UiState.Listening,
                            PttMode.Voice,
                            "Silero VAD unavailable; using volume detection",
                            _clock.UnixSeconds);
                    }
                }
            }
        }
        else
        {
            lock (_stateGate)
            {
                _conversationVadWarmupInFlight = false;
                if (ReferenceEquals(_conversationVadWarmupCts, cts))
                {
                    _conversationVadWarmupCts = null;
                }

                _conversationVadWarmupFailed = false;
                _conversationVadWarmupRetryAfterMono = 0;
                _lastError = null;
            }
        }

        try
        {
            cts.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void CancelConversationVadWarmupLocked()
    {
        CancellationTokenSource? cts = _conversationVadWarmupCts;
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

    private void CancelConversationCooldownLocked()
    {
        CancellationTokenSource? cts = _conversationCooldownCts;
        _conversationCooldownCts = null;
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

        try
        {
            cts.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void ScheduleConversationCooldownLocked()
    {
        if (_closed || !_conversationActive)
        {
            return;
        }

        CancelConversationCooldownLocked();
        var cts = new CancellationTokenSource();
        _conversationCooldownCts = cts;
        _conversationPhase = ConversationPhase.Cooldown;
        CancellationToken token = cts.Token;
        _conversationCooldownTask = Task.Run(
            () => RunConversationCooldownAsync(cts, token),
            CancellationToken.None);
    }

    private async Task RunConversationCooldownAsync(
        CancellationTokenSource cts,
        CancellationToken token)
    {
        try
        {
            await Task.Delay(ConversationEchoCooldownMs, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                cts.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }

            return;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Conversation cooldown delay failed");
        }

        bool shouldRearm = false;
        bool mutedExit = false;
        lock (_stateGate)
        {
            if (ReferenceEquals(_conversationCooldownCts, cts))
            {
                _conversationCooldownCts = null;
            }

            if (!_closed
                && _conversationActive
                && _conversationPhase == ConversationPhase.Cooldown)
            {
                if (_cfg.Audio.TtsMuted)
                {
                    mutedExit = true;
                }
                else if (_state != CopilotState.Recording
                    && (_activeTask is null || _activeTask.IsCompleted))
                {
                    shouldRearm = true;
                }
            }
        }

        try
        {
            cts.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }

        if (mutedExit)
        {
            using DispatchLease lease = await EnterDispatchAsync().ConfigureAwait(false);
            await ExitConversationForActionAsync(
                    "muted",
                    rearmCompaction: ShouldRearmCompactionOnExit("muted"))
                .ConfigureAwait(false);
            return;
        }

        if (!shouldRearm)
        {
            return;
        }

        bool exitedToReady = false;
        using (DispatchLease lease = await EnterDispatchAsync().ConfigureAwait(false))
        {
            lock (_stateGate)
            {
                if (_closed
                    || !_conversationActive
                    || _cfg.Audio.TtsMuted
                    || _conversationPhase != ConversationPhase.Cooldown
                    || _state == CopilotState.Recording
                    || _activeTask is { IsCompleted: false })
                {
                    return;
                }

                if ((_conversationIdleDeadlineMono - _clock.MonotonicSeconds) <= 0.0)
                {
                    ExitConversationLocked(
                        "idle_timeout",
                        ChimeKind.NoSpeech,
                        "Conversation ended (idle timeout)",
                        emitReady: true);
                    exitedToReady = true;
                }
                else
                {
                    StartConversationListeningLocked();
                }
            }
        }

        if (exitedToReady)
        {
            RearmCompactionAfterConversationExit();
        }
    }

    private async Task StopSpeakingCoreAsync()
    {
        using DispatchLease lease = await EnterDispatchAsync().ConfigureAwait(false);
        await StopSpeakingCoreUnleasedAsync().ConfigureAwait(false);
    }

    private async Task StopSpeakingCoreUnleasedAsync()
    {
        bool conversationActive;
        Task? oldTask;
        lock (_stateGate)
        {
            if (_closed)
            {
                return;
            }

            conversationActive = _conversationActive;
            oldTask = SupersedeLocked();
            if (_state == CopilotState.Recording)
            {
                DiscardRecordingLocked();
            }

            _activeMode = null;
            _state = CopilotState.Idle;
        }

        await ReapAsync(oldTask).ConfigureAwait(false);

        lock (_stateGate)
        {
            if (_closed)
            {
                return;
            }

            if (conversationActive && _conversationActive)
            {
                EmitStateLocked(UiState.Ready, null, "Stopped");
                ScheduleConversationCooldownLocked();
            }
            else
            {
                EmitStateLocked(UiState.Ready);
            }
        }
    }

    private async Task WaitBackgroundTaskAsync(Task? task, string label)
    {
        if (task is null || task.IsCompleted)
        {
            return;
        }

        try
        {
            await task.WaitAsync(TimeSpan.FromSeconds(ReapTimeoutSeconds)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _logger.LogWarning(
                "{Label} task is still unwinding after {Seconds}s",
                label,
                ReapTimeoutSeconds);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{Label} task failed", label);
        }
    }

    private void DiscardRecordingLocked()
    {
        try
        {
            _recorder.EndRecording();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to stop recording");
        }

        _silenceDetector = null;
        _recordingMode = "hold";
        _openMicPrependAudio = null;
        CancelTapWatchdogLocked();
        CancelConversationCooldownLocked();
        DiscardEarlyVisionCaptureLocked();
    }

    private Task? SupersedeLocked()
    {
        _generation++;
        _silenceDetector = null;
        _recordingMode = "hold";
        _openMicPrependAudio = null;
        CancelTapWatchdogLocked();
        CancelConversationCooldownLocked();
        DiscardEarlyVisionCaptureLocked();
        CancellationTokenSource? cts = _activeTurnCts;
        _activeTurnCts = null;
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

        try
        {
            _player.Cancel();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error while canceling playback");
        }

        EndTtsPlaybackLocked();

        Task? task = _activeTask;
        _activeTask = null;
        if (task is null || task.IsCompleted)
        {
            return null;
        }

        _retiring.Add(task);
        _ = task.ContinueWith(
            t =>
            {
                lock (_stateGate)
                {
                    _retiring.Remove(t);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default);
        return task;
    }

    private async Task ReapAsync(Task? task)
    {
        if (task is null)
        {
            return;
        }

        bool completed = false;
        try
        {
            await task.WaitAsync(TimeSpan.FromSeconds(ReapTimeoutSeconds))
                .ConfigureAwait(false);
            completed = true;
        }
        catch (TimeoutException)
        {
            _logger.LogWarning(
                "Cancelled turn is still unwinding after {Seconds}s",
                ReapTimeoutSeconds);
        }
        catch (OperationCanceledException)
        {
            completed = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Turn task failed");
            completed = true;
        }

        if (completed)
        {
            lock (_stateGate)
            {
                _retiring.Remove(task);
            }
        }
    }

    private async Task CancelCurrentTurnSerializedAsync()
    {
        using (await EnterDispatchAsync().ConfigureAwait(false))
        {
            await CancelCurrentTurnCoreAsync().ConfigureAwait(false);
        }
    }

    private async Task CancelCurrentTurnCoreAsync()
    {
        Task? oldTask;
        int gen;
        lock (_stateGate)
        {
            oldTask = SupersedeLocked();
            if (_state == CopilotState.Recording)
            {
                DiscardRecordingLocked();
            }

            _activeMode = null;
            _state = CopilotState.Idle;
            gen = _generation;
        }

        await ReapAsync(oldTask).ConfigureAwait(false);

        lock (_stateGate)
        {
            if (!_closed && gen == _generation)
            {
                EmitStateLocked(UiState.Ready);
            }
        }
    }

    private void ClearLastInjectedBriefKey()
    {
        lock (_sessionStateGate)
        {
            _lastInjectedBriefKey = null;
        }
    }

    private void DiscardSessionContext()
    {
        _context.Reset();
        ClearPendingPob2Context();
        ClearLastInjectedBriefKey();

        Interlocked.Exchange(ref _turnCount, 0);
        Interlocked.Exchange(ref _uncompactedTurnCount, 0);
        _staging.Clear();
        EmitStagingState();
    }

    internal PlaythroughSnapshot? BuildPlaythroughSnapshot(GameProfile profile)
    {
        if (!Poe2ProfileHelper.IsPoe2Profile(profile) || !_cfg.Poe2.Enabled || _clientLog is null)
        {
            return null;
        }

        try
        {
            Poe2LiveState state = _clientLog.Poll();
            if (string.IsNullOrWhiteSpace(state.Character)
                && string.IsNullOrWhiteSpace(state.CharacterClass)
                && state.Level is null
                && string.IsNullOrWhiteSpace(state.Zone))
            {
                return null;
            }

            return new PlaythroughSnapshot
            {
                CharacterName = string.IsNullOrWhiteSpace(state.Character) ? null : state.Character,
                CharacterClass = string.IsNullOrWhiteSpace(state.CharacterClass) ? null : state.CharacterClass,
                Level = state.Level,
                Zone = string.IsNullOrWhiteSpace(state.Zone) ? null : state.Zone,
            };
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to read live PoE2 state for playthrough brief");
            return null;
        }
    }

    internal string BuildPlaythroughBriefPromptBlock(GameProfile profile)
    {
        if (_memory is null || !_cfg.Memory.Enabled || ProfilePolicies.IsStateless(profile.Key))
        {
            return "";
        }

        try
        {
            PlaythroughBriefResult? result = _memory.GetPlaythroughBrief(
                profile.Key,
                BuildPlaythroughSnapshot(profile));
            return MemoryRender.RenderPlaythroughBriefBlock(result?.Text);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(
                ex,
                "Failed to build playthrough brief for profile '{Key}'",
                profile.Key);
            return "";
        }
    }

    private Task RunAutoRefinementAsync(string profileKey, string reason)
    {
        if (_memory is null
            || !_cfg.Memory.Enabled
            || string.IsNullOrWhiteSpace(profileKey)
            || ProfilePolicies.IsStateless(profileKey))
        {
            return Task.CompletedTask;
        }

        Task chained;
        lock (_autoRefineGate)
        {
            Task previous = _autoRefineTail;
            chained = RunAutoRefinementAfterAsync(previous, profileKey, reason);
            _autoRefineTail = chained;
        }

        return chained;
    }

    private async Task RunAutoRefinementAfterAsync(Task previous, string profileKey, string reason)
    {
        try
        {
            await previous.ConfigureAwait(false);
        }
        catch
        {
            // Previous step already logged any recoverable failure.
        }

        if (_memory is null || !_cfg.Memory.Enabled || ProfilePolicies.IsStateless(profileKey))
        {
            return;
        }

        try
        {
            await Task.Run(() =>
                {
                    MemoryRefinementReport preview = _memory.PreviewRefinement(profileKey);
                    if (preview.Changes.Count == 0)
                    {
                        return;
                    }

                    MemoryRefinementReport report = _memory.RefineMemory(profileKey, reason: reason);
                    if (report.Applied)
                    {
                        _logger.LogInformation(
                            "Auto-refined memory for '{Key}' ({Reason}): merged {Merged}, superseded {Superseded}, archived {Archived}",
                            profileKey,
                            reason,
                            report.MergedDuplicateCount,
                            report.SupersededCount,
                            report.ArchivedCount);
                    }
                })
                .ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(
                ex,
                "Auto-refinement failed for profile '{Key}' ({Reason})",
                profileKey,
                reason);
        }
    }

    private void ScheduleBackgroundBriefPolish(GameProfile profile)
    {
        if (_briefPolisher is null
            || _memory is null
            || !_cfg.Memory.Enabled
            || ProfilePolicies.IsStateless(profile.Key))
        {
            return;
        }

        PlaythroughSnapshot? snapshot = BuildPlaythroughSnapshot(profile);
        string profileKey = profile.Key;
        CancellationToken ct;
        var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task trackedTask = completed.Task;
        lock (_autoRefineGate)
        {
            if (_lifecycleClosed || IsClosedNow())
            {
                return;
            }

            ct = _lifecycleCts.Token;
            if (ct.IsCancellationRequested)
            {
                return;
            }

            _backgroundPolishTasks.Add(trackedTask);
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await _memory.CompilePlaythroughBriefAsync(profileKey, snapshot, _briefPolisher, ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogDebug(
                    ex,
                    "Background playthrough brief polish failed for profile '{Key}'",
                    profileKey);
            }
            finally
            {
                lock (_autoRefineGate)
                {
                    _backgroundPolishTasks.Remove(trackedTask);
                }

                completed.TrySetResult(true);
            }
        }, CancellationToken.None);
    }

    private async Task RunAutoRefinementBoundedOnCloseAsync()
    {
        string activeKey = _cfg.ActiveProfileKey;
        Task refineTask = RunAutoRefinementAsync(activeKey, "auto-session-refine");
        try
        {
            await refineTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _logger.LogWarning("Auto-refinement on close did not finish within 2s");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogDebug(ex, "Auto-refinement on close failed");
        }
    }

    private async Task<bool> WaitBackgroundPolishTasksBoundedAsync()
    {
        Task[] tasks;
        lock (_autoRefineGate)
        {
            tasks = [.. _backgroundPolishTasks];
        }

        if (tasks.Length == 0)
        {
            return true;
        }

        try
        {
            await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            _logger.LogWarning("Background playthrough brief polish tasks still unwinding after 2s");
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogDebug(ex, "Background playthrough brief polish task faulted during close");
            return true;
        }
    }

    private bool ActiveProfileIsPoe2()
    {
        try
        {
            return Poe2ProfileHelper.IsPoe2Profile(_cfg.ActiveProfile());
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private async Task<(WikiKnowledgeCardInfo? Card, string? PromptBlock)> TryLookupWikiKnowledgeAsync(
        string userText,
        CancellationToken token)
    {
        IGameKnowledgeTool? tool = _gameKnowledgeTool;
        if (tool is null || !_cfg.Poe2.Enabled || !_cfg.Poe2.WikiLookupEnabled)
        {
            return (null, null);
        }

        try
        {
            if (!tool.CanAnswer(userText, out _, out _))
            {
                return (null, null);
            }

            bool includeIcon = _cfg.Poe2.WikiCacheIcons;
            GameKnowledgeResult result = await tool
                .TryLookupFromQuestionAsync(userText, includeIcon: includeIcon, token)
                .ConfigureAwait(false);
            if (!result.Found || result.Entry is null)
            {
                return (null, null);
            }

            GameKnowledgeEntry entry = result.Entry;
            WikiKnowledgeCardInfo? card = SnapshotBuilder.TrySanitizeWikiKnowledge(
                new WikiKnowledgeCardInfo
                {
                    Title = entry.Title,
                    KindLabel = MapKnowledgeKindLabel(entry.Kind),
                    Summary = entry.Summary,
                    KeyFacts = entry.KeyFacts ?? [],
                    SourceUri = entry.SourceUri?.AbsoluteUri ?? string.Empty,
                    CachedIconPath = includeIcon ? (entry.CachedIconPath ?? string.Empty) : string.Empty,
                    FromCache = result.FromCache || entry.FromCache,
                },
                _wikiIconCacheRoot);
            if (card is null)
            {
                return (null, null);
            }

            string? promptBlock = SanitizeWikiPromptBlock(result.PromptBlock);
            return (card, promptBlock);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "PoE2 wiki knowledge lookup failed; continuing turn without wiki grounding");
            return (null, null);
        }
    }

    private static string MapKnowledgeKindLabel(GameKnowledgeKind kind) => kind switch
    {
        GameKnowledgeKind.Item => "Item",
        GameKnowledgeKind.SkillGem => "Skill Gem",
        GameKnowledgeKind.Boss => "Boss",
        GameKnowledgeKind.Mechanic => "Mechanic",
        _ => "Wiki",
    };

    private static string? SanitizeWikiPromptBlock(string? rawBlock)
    {
        if (string.IsNullOrWhiteSpace(rawBlock))
        {
            return null;
        }

        string trimmed = rawBlock.Trim();
        int bodyBudget = Poe2WikiKnowledgeTool.MaxPromptBlockChars
            - Poe2WikiKnowledgeTool.PromptBlockOpening.Length
            - Poe2WikiKnowledgeTool.PromptBlockClosing.Length
            - 2;
        if (bodyBudget < 1)
        {
            return null;
        }

        string body = trimmed;
        if (body.StartsWith(Poe2WikiKnowledgeTool.PromptBlockOpening, StringComparison.OrdinalIgnoreCase))
        {
            body = body[Poe2WikiKnowledgeTool.PromptBlockOpening.Length..];
        }

        if (body.EndsWith(Poe2WikiKnowledgeTool.PromptBlockClosing, StringComparison.OrdinalIgnoreCase))
        {
            body = body[..^Poe2WikiKnowledgeTool.PromptBlockClosing.Length];
        }

        string safeBody = MemoryDefenseFilter.Shared.SanitizeForPromptBlock(body, bodyBudget);
        if (string.IsNullOrWhiteSpace(safeBody))
        {
            return null;
        }

        if (safeBody.Length > bodyBudget)
        {
            safeBody = Poe2WikiTextSanitizer.TruncateRunes(safeBody, bodyBudget).TrimEnd();
        }

        return string.Concat(
            Poe2WikiKnowledgeTool.PromptBlockOpening,
            "\n",
            safeBody,
            "\n",
            Poe2WikiKnowledgeTool.PromptBlockClosing);
    }

    private Trade2SearchOffer? TryBuildTrade2SearchOffer(string userText)
    {
        try
        {
            if (!_tradeQueryParser.LooksLikeTradeSearchRequest(userText))
            {
                return null;
            }

            string activeLeague = _cfg.Poe2.TradeLeague;
            Poe2TradeLinkResult result = _tradeLinkBuilder.BuildFromNaturalLanguage(userText, activeLeague);
            if (!result.Success
                || result.SearchUri is null
                || !Poe2TradeLinkBuilder.IsAllowedTrade2Uri(result.SearchUri))
            {
                return null;
            }

            string resolvedLeague = result.Spec?.League ?? activeLeague;
            return SnapshotBuilder.TrySanitizeTrade2Search(new Trade2SearchOffer
            {
                Uri = result.SearchUri.OriginalString,
                League = resolvedLeague,
                Summary = result.Summary ?? string.Empty,
                SummaryPills = result.Spec?.SummaryPills is { Count: > 0 } pills ? [.. pills] : [],
                Warnings = result.Warnings is { Count: > 0 } warnings ? [.. warnings] : [],
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Failed to build PoE2 Trade2 search offer");
            return null;
        }
    }

    private static string BuildTrade2SearchPromptNote(Trade2SearchOffer offer)
    {
        string league = SanitizePromptNoteField(offer.League, 64);
        var safePills = new List<string>(offer.SummaryPills.Count);
        foreach (string rawPill in offer.SummaryPills)
        {
            string safePill = SanitizePromptNoteField(rawPill, 64);
            if (safePill.Length > 0)
            {
                safePills.Add(safePill);
            }
        }

        string filters = safePills.Count > 0
            ? string.Join(", ", safePills)
            : SanitizePromptNoteField(offer.Summary, 160);
        var builder = new StringBuilder();
        builder.AppendLine("[TRADE2 SEARCH READY]");
        if (league.Length > 0)
        {
            builder.Append("A pre-filtered PoE2 Trade2 search button is already attached for the player in league \"");
            builder.Append(league);
            builder.AppendLine("\".");
        }
        else
        {
            builder.AppendLine("A pre-filtered PoE2 Trade2 search button is already attached for the player.");
        }

        if (filters.Length > 0)
        {
            builder.Append("Active filters: ");
            builder.Append(filters);
            builder.AppendLine(".");
        }

        builder.AppendLine("Answer naturally and concisely without inventing or reading out any raw URL.");
        builder.Append("[/TRADE2 SEARCH READY]");
        return builder.ToString();
    }

    private static string SanitizePromptNoteField(string? text, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(text) || maxChars < 1)
        {
            return string.Empty;
        }

        MemoryDefenseResult fact = MemoryDefenseFilter.Shared.SanitizeFact(text);
        if (!fact.Accepted || fact.WasRedacted)
        {
            return string.Empty;
        }

        string blockSafe = MemoryDefenseFilter.Shared.SanitizeForPromptBlock(fact.SanitizedText, maxChars);
        if (string.IsNullOrWhiteSpace(blockSafe))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(Math.Min(blockSafe.Length, maxChars));
        foreach (Rune rune in blockSafe.EnumerateRunes())
        {
            int value = rune.Value;
            if (value is '\r' or '\n' or '\t')
            {
                if (builder.Length > 0 && builder[^1] != ' ')
                {
                    builder.Append(' ');
                }

                continue;
            }

            if (value is < 0x20 or 0x2014 or '[' or ']' or 0xFFFD)
            {
                continue;
            }

            if (builder.Length + rune.Utf16SequenceLength > maxChars)
            {
                break;
            }

            builder.Append(rune.ToString());
        }

        return builder.ToString().Trim();
    }

    private void ClearPendingPob2Context()
    {
        lock (_pob2Gate)
        {
            _pendingPob2Context = null;
            _pob2ContextVersion++;
        }
    }

    private async Task SwitchProfileCycleAsync(DispatchLease lease)
    {
        await ExitConversationForActionAsync("profile_switch").ConfigureAwait(false);
        await _compaction.CancelForSessionChangeAsync().ConfigureAwait(false);
        await _sessionLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (IsClosedNow())
            {
                return;
            }

            await CancelCurrentTurnCoreAsync().ConfigureAwait(false);
            await FlushSessionWritesBoundedAsync("profile switch").ConfigureAwait(false);
            GameProfile outgoingProfile = _cfg.ActiveProfile();
            await RunAutoRefinementAsync(outgoingProfile.Key, "auto-session-refine").ConfigureAwait(false);
            ScheduleBackgroundBriefPolish(outgoingProfile);
            DiscardSessionContext();
            List<string> keys = [.. _cfg.Profiles.Keys];
            if (keys.Count == 0)
            {
                _logger.LogError("Cannot switch profile: no profiles configured");
                PlayChime(ChimeKind.Error);
                return;
            }

            int idx = keys.IndexOf(_cfg.ActiveProfileKey);
            GameProfile candidate = _cfg.Profiles[keys[(idx + 1) % keys.Count]];
            _logger.LogInformation(
                "Switching to profile {DisplayName} ({Key})",
                candidate.DisplayName,
                candidate.Key);
            try
            {
                await _llm.ResetAsync(candidate).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Failed to reset LLM session for profile '{Key}'",
                    candidate.Key);
                PlayChime(ChimeKind.Error);
                return;
            }

            if (IsClosedNow())
            {
                return;
            }

            _cfg.ActiveProfileKey = candidate.Key;
            ClearRetryPayloads(retireTurnIds: true);
            GameProfile profile = _cfg.ActiveProfile();
            EmitProfileChanged(profile);
            RestoreActiveSession(profile.Key);
            EmitProfileMemoryState(profile.Key);
            EmitGearUpdated();
            PlayChime(ChimeKind.Profile);
            lease.Dispose();
            await AnnounceAsync($"Switched to {profile.DisplayName}.").ConfigureAwait(false);
        }
        finally
        {
            lease.Dispose();
            _sessionLock.Release();
        }
    }

    private async Task ResetMemoryCoreAsync()
    {
        await ExitConversationForActionAsync("reset").ConfigureAwait(false);
        await _compaction.CancelForSessionChangeAsync().ConfigureAwait(false);
        await _sessionLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (IsClosedNow())
            {
                return;
            }

            await CancelCurrentTurnCoreAsync().ConfigureAwait(false);
            GameProfile profile = _cfg.ActiveProfile();
            await RunAutoRefinementAsync(profile.Key, "auto-session-refine").ConfigureAwait(false);
            ScheduleBackgroundBriefPolish(profile);
            if (_memory is not null)
            {
                try
                {
                    await Task.Run(() => _memory.ClearHandoff(profile.Key, MemoryOrigin.Reset))
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogError(
                        ex,
                        "Failed to clear session handoff for profile '{Key}'",
                        profile.Key);
                }
            }

            DiscardSessionContext();
            try
            {
                await _llm.ResetAsync(profile).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to reset LLM session");
                PlayChime(ChimeKind.Error);
                return;
            }

            if (IsClosedNow())
            {
                return;
            }

            _logger.LogInformation("Memory reset for profile {DisplayName}", profile.DisplayName);
            await ArchiveActiveSessionAsync(profile.Key).ConfigureAwait(false);
            ClearRetryPayloads(retireTurnIds: true);
            EmitSessionReset();
            PlayChime(ChimeKind.Reset);
        }
        finally
        {
            _sessionLock.Release();
        }
    }

    private async Task AnnounceAsync(string text)
    {
        if (_cfg.Audio.TtsMuted)
        {
            _logger.LogDebug("Skipping spoken announcement because TTS is muted");
            return;
        }

        int gen;
        lock (_stateGate)
        {
            gen = _generation;
        }

        SpeechPcm pcm;
        try
        {
            pcm = await Task.Run(() => _tts.Synthesize(text)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "TTS failed for announcement");
            return;
        }

        lock (_stateGate)
        {
            if (gen != _generation || _closed)
            {
                return;
            }
        }

        if (pcm is null || pcm.Samples is null || pcm.Samples.Length == 0)
        {
            return;
        }

        try
        {
            _player.Enqueue(pcm);
            double durationSeconds = pcm.SampleRate > 0
                ? (double)pcm.Samples.Length / pcm.SampleRate
                : 0.0;
            lock (_stateGate)
            {
                NotePlaybackWindowLocked(durationSeconds);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to play announcement");
        }
    }

    private GearLocker? ResolveActiveGearLocker()
    {
        try
        {
            return ResolveActiveGearLocker(_cfg.ActiveProfile());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to resolve active gear locker");
            return null;
        }
    }

    private GearLocker? ResolveActiveGearLocker(GameProfile profile)
    {
        try
        {
            if (_memory is MemoryService memoryService)
            {
                GearLocker? memoryLocker = memoryService.GetGearLocker(profile.Key);
                if (memoryLocker is not null)
                {
                    return memoryLocker;
                }
            }

            if (_gearLocker is not null)
            {
                return _gearLocker;
            }

            if (_gearLockerFactory is null || string.IsNullOrWhiteSpace(profile.GearFile))
            {
                return null;
            }

            lock (_gearLockGate)
            {
                if (!_gearLockers.TryGetValue(profile.GearFile, out GearLocker? locker))
                {
                    locker = _gearLockerFactory(profile.GearFile);
                    _gearLockers[profile.GearFile] = locker;
                }

                return locker;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to resolve active gear locker");
            return null;
        }
    }

    private async Task SaveGearHotkeyAsync(DispatchLease lease)
    {
        GameProfile profile;
        try
        {
            profile = _cfg.ActiveProfile();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to resolve active profile for gear save");
            return;
        }

        if (_memory is not null)
        {
            lease.Dispose();
            await SaveGearViaMemoryAsync(profile).ConfigureAwait(false);
            return;
        }

        GearLocker? locker;
        lock (_gearLockGate)
        {
            locker = ResolveActiveGearLocker(profile);
        }

        if (locker is null)
        {
            _logger.LogWarning(
                "No gear locker for profile '{Key}' (set gear_file in its config)",
                profile.Key);
            PlayChime(ChimeKind.Error);
            return;
        }

        int epoch = _context.Epoch;
        lease.Dispose();
        string? clip = await CaptureClipboardAsync().ConfigureAwait(false);
        if (IsClosedNow())
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(clip))
        {
            _logger.LogWarning("Clipboard is empty; copy an item with Ctrl+C first");
            PlayChime(ChimeKind.Error);
            return;
        }

        ParsedPoe2Item item;
        string update;
        try
        {
            (item, update) = await Task.Run(() =>
            {
                lock (_gearLockGate)
                {
                    ParsedPoe2Item saved = locker.SaveFromClipboard(clip);
                    return (saved, locker.FormatUpdateContext(saved));
                }
            }).ConfigureAwait(false);
        }
        catch (FormatException ex)
        {
            _logger.LogWarning("Clipboard is not a gear item: {Message}", ex.Message);
            PlayChime(ChimeKind.Error);
            return;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save gear");
            PlayChime(ChimeKind.Error);
            return;
        }

        _context.Enqueue(update, epoch);
        _logger.LogInformation("Saved equipped gear [{Slot}]: {Name}", item.Slot, item.Name);
        PlayChime(ChimeKind.Save);
        EmitGearUpdated(savedSlot: item.Slot);
    }

    private async Task SaveGearViaMemoryAsync(GameProfile profile)
    {
        IMemoryService memory = _memory!;
        int epoch = _context.Epoch;
        string? clip = await CaptureClipboardAsync().ConfigureAwait(false);
        if (IsClosedNow())
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(clip))
        {
            _logger.LogWarning("Clipboard is empty; copy an item with Ctrl+C first");
            PlayChime(ChimeKind.Error);
            return;
        }

        ApplyResult result;
        try
        {
            var op = new JsonObject
            {
                ["op"] = "gear.set",
                ["item_text"] = clip,
            };
            var request = new OpsRequest
            {
                Ops = [op],
                Reason = "Ctrl+Shift+G hotkey",
            };
            result = await Task.Run(() =>
                memory.Apply(profile.Key, request, MemoryOrigin.Hotkey)).ConfigureAwait(false);
        }
        catch (MemoryOpError ex)
        {
            _logger.LogWarning("Gear save rejected by memory: {Message}", ex.Message);
            PlayChime(ChimeKind.Error);
            EmitError(new UiErrorInfo
            {
                Code = ex.Code,
                Title = "Gear not saved",
                Message = ex.Message,
                Hint = ex.Hint,
                Recoverable = true,
            });
            return;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save gear via memory");
            PlayChime(ChimeKind.Error);
            return;
        }

        string update = FormatHotkeyGearUpdate(profile, clip);
        _context.Enqueue(update, epoch);
        _logger.LogInformation(
            "Saved equipped gear via memory [{Key}]: {Summary}",
            profile.Key,
            result?.Summary ?? "");
        PlayChime(ChimeKind.Save);
    }

    private string FormatHotkeyGearUpdate(GameProfile profile, string clip)
    {
        if (_memory is null)
        {
            return "";
        }

        try
        {
            GearLocker? locker = ResolveActiveGearLocker(profile);
            if (locker is not null)
            {
                ParsedPoe2Item item = ItemParser.Parse(clip);
                string text = locker.FormatUpdateContext(item);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return text.Trim();
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to format hotkey gear update");
        }

        try
        {
            string text = _memory.RenderUpdateContext(
                profile.Key,
                new HashSet<ChangeKind> { ChangeKind.Gear });
            if (!string.IsNullOrWhiteSpace(text))
            {
                return text.Trim();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to render hotkey gear update context");
        }

        return "";
    }

    private const double PlaybackTimeoutMarginSeconds = 2.0;
    private const double MinPlaybackTimeoutSeconds = 2.0;
    private const double MaxPlaybackTimeoutSeconds = 600.0;

    internal static TimeSpan ComputePlaybackTimeout(double audioSeconds)
    {
        double clampedAudio = double.IsFinite(audioSeconds) && audioSeconds > 0.0
            ? audioSeconds
            : 0.0;
        double seconds = Math.Clamp(
            clampedAudio + PlaybackTimeoutMarginSeconds,
            MinPlaybackTimeoutSeconds,
            MaxPlaybackTimeoutSeconds);
        return TimeSpan.FromSeconds(seconds);
    }

    private async Task<T> RunCancellableAsync<T>(
        Func<T> work,
        CancellationToken ct,
        string opName)
    {
        Task<T> task = Task.Run(work);
        try
        {
            return await task.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _ = task.ContinueWith(
                completed =>
                {
                    if (completed.IsFaulted && completed.Exception is not null)
                    {
                        _logger.LogWarning(
                            completed.Exception,
                            "Background {Operation} failed after cancellation",
                            opName);
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted
                    | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            throw;
        }
    }

    private async Task<DispatchLease> EnterDispatchAsync(CancellationToken ct = default)
    {
        var mine = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Task previous;
        lock (_dispatchGate)
        {
            previous = _dispatchTail;
            _dispatchTail = mine.Task;
        }

        try
        {
            await previous.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Previous serialized input handler faulted");
        }

        var lease = new DispatchLease(mine);
        try
        {
            ct.ThrowIfCancellationRequested();
        }
        catch
        {
            lease.Dispose();
            throw;
        }

        return lease;
    }

    private sealed record RetryPayload(
        string ProfileKey,
        string Prompt,
        PttMode Mode,
        IReadOnlyList<CapturedImage> Images,
        IReadOnlyList<string> Clips,
        long ByteSize);

    private sealed class EarlyVisionCapture
    {
        private readonly CancellationTokenSource _cts = new();
        private int _disposed;

        public EarlyVisionCapture(Func<Task<CapturedImage?>> capture)
        {
            Task = RunAsync(capture);
        }

        public Task<CapturedImage?> Task { get; }

        public void Cancel()
        {
            try
            {
                _cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private async Task<CapturedImage?> RunAsync(Func<Task<CapturedImage?>> capture)
        {
            try
            {
                return await capture().ConfigureAwait(false);
            }
            finally
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    try
                    {
                        _cts.Dispose();
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                }
            }
        }
    }

    private sealed class DispatchLease : IDisposable
    {
        private TaskCompletionSource<bool>? _completion;

        public DispatchLease(TaskCompletionSource<bool> completion)
        {
            _completion = completion;
        }

        public void Dispose()
        {
            TaskCompletionSource<bool>? completion =
                Interlocked.Exchange(ref _completion, null);
            completion?.TrySetResult(true);
        }
    }

    private static int ToMilliseconds(double seconds) =>
        (int)Math.Truncate(seconds * 1000.0);

    private static long MillisecondsToStopwatchTicks(int milliseconds) =>
        Math.Max(1L, (long)Math.Ceiling(milliseconds * (double)Stopwatch.Frequency / 1000.0));

    private static TimeSpan StopwatchTicksToTimeSpan(long ticks) =>
        TimeSpan.FromMilliseconds(Math.Max(1.0, ticks * 1000.0 / Stopwatch.Frequency));

    private static int CountRunes(string value)
    {
        int count = 0;
        foreach (System.Text.Rune _ in value.EnumerateRunes())
        {
            count++;
        }

        return count;
    }

    private static string TruncateRunes(string value, int maxRunes)
    {
        int count = 0;
        int index = 0;
        foreach (System.Text.Rune rune in value.EnumerateRunes())
        {
            if (count >= maxRunes)
            {
                break;
            }

            index += rune.Utf16SequenceLength;
            count++;
        }

        return value[..index];
    }
}
