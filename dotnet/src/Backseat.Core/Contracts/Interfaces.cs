using Backseat.Core.Memory;
using Backseat.Core.Packs;
using Backseat.Core.Poe2;

namespace Backseat.Core.Contracts;

public interface IHotkeyService : IDisposable
{
    event Action<PttEvent>? PttReceived;

    event Action<ActionEvent>? ActionReceived;

    void Start();

    void Stop();

    void Reload(HotkeysConfig cfg); // validates first; throws ArgumentException on invalid config
}

public interface IAudioRecorder : IDisposable
{
    event Action<double, double>? LevelChanged; // clamped RMS 0..1, elapsed seconds

    void StartStream();

    void BeginRecording();

    /// <summary>
    /// Starts a take without carrying the recorder's own pre-roll ring into
    /// the buffered audio. Used by Open Mic, where the onset detector already
    /// supplies the complete pre-roll plus onset PCM.
    /// </summary>
    void BeginRecordingWithoutPreroll() => BeginRecording();

    float[] EndRecording();

    /// <summary>
    /// Switches capture to the requested input device name (empty selects the
    /// Windows default). Implementations must treat this as best effort and
    /// keep safe state when the device is unavailable.
    /// </summary>
    void ReloadInputDevice(string inputDevice) { }
}

public delegate void AudioFrameHandler(ReadOnlySpan<float> frame16kMono);

public interface IAudioFrameSource
{
    /// <summary>Raised on the capture thread for each 480-sample (30 ms) 16 kHz mono block while recording.</summary>
    event AudioFrameHandler? FrameCaptured;

    /// <summary>
    /// Opt-in idle monitoring stream. Emits 480-sample (30 ms) 16 kHz mono PCM16
    /// blocks while idle only after <see cref="SetIdleFrameMonitoring"/> enables it.
    /// </summary>
    event Action<ReadOnlyMemory<short>>? IdleFrameCaptured
    {
        add { }
        remove { }
    }

    void SetIdleFrameMonitoring(bool enabled) { }
}

public interface IVoiceActivityDetector
{
    bool IsReady { get; }

    /// <summary>"silero_vad" when Silero inference is ready, otherwise "rms".</summary>
    string ActiveEngine { get; }

    /// <summary>
    /// Evaluate one arbitrary-length 16 kHz mono PCM16 chunk. Returns a speech
    /// probability in 0.0f..1.0f, or null when the detector is not ready or has
    /// not yet accumulated a complete 512-sample window since Reset.
    /// Implementations must never throw for invalid input or disposal races.
    /// </summary>
    float? EvaluateFrame(ReadOnlySpan<short> pcm16k);

    /// <summary>Clears RNN state, 64-sample context, pending accumulator, and last probability.</summary>
    void Reset();

    /// <summary>
    /// Downloads/verifies the model if needed and creates the inference session.
    /// Never throws for download, verification, or session failures; logs and returns false.
    /// </summary>
    Task<bool> EnsureReadyAsync(IProgress<double>? progress = null, CancellationToken ct = default);
}

public interface IAudioPlayer : IDisposable
{
    /// <summary>
    /// Linear playback gain applied to TTS speech chunks. Implementations that
    /// do not support gain leave this at unity. Chime chunks bypass the gain.
    /// </summary>
    double Volume
    {
        get => 1.0;
        set { }
    }

    /// <summary>Sets the playback gain, clamped by implementations to 0.0..2.0.</summary>
    void SetVolume(double volume) => Volume = volume;

    void Start();

    void Enqueue(SpeechPcm pcm);

    void Cancel();

    Task<bool> WaitUntilDoneAsync(TimeSpan? timeout = null, CancellationToken ct = default);

    void Close();

    /// <summary>
    /// Switches playback to the requested output device name (empty selects the
    /// Windows default). Implementations recreate their sink on the worker
    /// thread without dropping queued chunks when possible.
    /// </summary>
    void ReloadOutputDevice(string outputDevice) { }
}

public interface ISpeechToText
{
    string ModelName { get; }

    string ConfiguredDevice { get; }

    string ActiveDevice { get; }

    void Warmup();

    void Warmup(IProgress<double>? progress) => Warmup();

    string Transcribe(float[] audio16kMono, string initialPrompt);
}

public interface ITextToSpeech
{
    string Voice { get; }

    string ConfiguredDevice { get; }

    string ActiveDevice { get; }

    void Warmup();

    void Warmup(IProgress<double>? progress) => Warmup();

    SpeechPcm Synthesize(string text);

    bool IsReady => false;

    IReadOnlyList<VoiceOption> ListVoices() => [];

    SpeechPcm SynthesizeWith(string text, string voice, double speed) => Synthesize(text);
}

public interface IStreamingTextToSpeech : ITextToSpeech
{
    void SynthesizeStream(
        string text,
        string voice,
        double speed,
        Action<SpeechPcm> onChunk,
        CancellationToken cancellationToken);
}

public interface IPocketTtsModelManager
{
    PocketTtsModelStatus GetStatus();

    Task<PocketTtsModelStatus> EnsureCoreModelsAsync(IProgress<double>? progress = null, CancellationToken ct = default);

    Task<string> EnsureVoiceAsync(string voiceId, IProgress<double>? progress = null, CancellationToken ct = default);

    void CancelActiveDownload();
}

/// <summary>
/// Engine-agnostic model manager contract for downloadable TTS engines. It is
/// additive to <see cref="IPocketTtsModelManager"/> so existing Batch N callers
/// stay source compatible while Settings can drive every downloadable engine
/// through one reusable row view model.
/// </summary>
public interface ITtsModelManager
{
    string EngineKey { get; }

    TtsEngineDownloadStatus GetStatus();

    Task<TtsEngineDownloadStatus> EnsureCoreModelsAsync(IProgress<double>? progress = null, CancellationToken ct = default);

    Task<string> EnsureVoiceAsync(string voiceId, IProgress<double>? progress = null, CancellationToken ct = default);

    void CancelActiveDownload();
}

/// <summary>
/// Marker contract for the Supertonic 3 model manager. Consumers that only need
/// the generic download lifecycle can depend on <see cref="ITtsModelManager"/>.
/// </summary>
public interface ISupertonicModelManager : ITtsModelManager
{
}

/// <summary>
/// Model manager contract for the ZONOS3-Mini local TTS engine. Extends
/// <see cref="ITtsModelManager"/> with sidecar binary and weight readiness
/// inspection so the UI can distinguish missing weights from a missing
/// <c>zonos3-server.exe</c> executable without referencing Backseat.Speech.
/// </summary>
public interface IZonosModelManager : ITtsModelManager
{
    bool IsServerBinaryInstalled { get; }

    bool AreWeightsInstalled { get; }

    string ServerExecutablePath { get; }

    string ModelsDirectory { get; }
}

public interface IVoiceCatalog
{
    IReadOnlyList<VoiceOption> ListVoices(string? includeVoiceId = null);
}

public interface IVoicePreviewService : IDisposable
{
    bool CanPreview { get; }

    Task<VoicePreviewResult> PlayPreviewAsync(VoicePreviewRequest request, CancellationToken ct = default);

    void StopPreview();
}

public interface IImageImporter
{
    /// <summary>Decode arbitrary image bytes into a bounded CapturedImage, or null when invalid.</summary>
    CapturedImage? Import(byte[] bytes, ScreenConfig config, double capturedAt);
}

public interface IScreenCapture
{
    CapturedImage? Capture(ScreenConfig cfg);
}

public interface IClipboard
{
    string? ReadText(int maxChars = 12000);

    void WriteText(string text);

    CapturedImage? ReadImage(ScreenConfig config) => null;
}

/// <summary>Event raised when Backseat itself writes text to the Windows clipboard.</summary>
public readonly record struct ClipboardWriteRecord(
    uint SequenceNumber,
    string NormalizedText,
    double MonotonicSeconds);

/// <summary>Optional interface implemented by clipboard writers so auto-staging suppresses self-copies.</summary>
public interface IClipboardWriteNotifier
{
    event Action<ClipboardWriteRecord>? TextWritten;
}

/// <summary>Low-level platform clipboard change notification watcher (no polling).</summary>
public interface IClipboardWatcher : IDisposable
{
    /// <summary>Raised on a background thread when the clipboard contents change.</summary>
    event Action<uint>? ClipboardUpdated;

    bool IsRunning { get; }

    void Start();

    void Stop();
}

public interface ILlmBackend : IAsyncDisposable
{
    bool SupportsCompaction { get; }

    /// <summary>
    /// True when the backend keeps an editable conversation session across turns
    /// and only receives refreshed state through extra turn context.
    /// </summary>
    bool UsesWarmConversation => false;

    ContextUsageInfo? LastContextUsage => null;

    Task StartAsync(GameProfile profile, CancellationToken ct = default);

    IAsyncEnumerable<string> AskStreamAsync(CopilotRequest request, CancellationToken ct);

    Task ResetAsync(GameProfile profile, CancellationToken ct = default);

    Task<CompactResult> CompactAsync(
        string requestText,
        Func<string, ApplyResult> accept,
        CancellationToken ct,
        double timeoutSeconds);

    Task CloseAsync();
}

public interface IMemoryService : IDisposable
{
    MemoryView View(string profileKey);

    IReadOnlyList<GearSlotInfo> GearSlots(string profileKey);

    ApplyResult Apply(string profileKey, OpsRequest request, MemoryOrigin origin, string? sessionId = null);

    IReadOnlyList<string> GetPlayerProfile(string profileKey) => [];

    ApplyResult SetPlayerProfile(
        string profileKey,
        IReadOnlyList<string> bullets,
        MemoryOrigin origin = MemoryOrigin.Ui,
        string? sessionId = null) =>
        throw new NotSupportedException("Player profile updates are not supported by this memory service.");

    IReadOnlyList<string> FindSkillsWithSupport(string profileKey, string supportGem) => [];

    SkillSupportMutationResult MutateSkillSupport(
        string profileKey,
        string? skillName,
        SkillSupportMutationKind kind,
        string supportGem,
        string? replacementGem = null,
        string? reason = null,
        FactConfidence confidence = FactConfidence.Confirmed,
        string source = "chat",
        IntentOrigin? reasonOrigin = null,
        MemoryOrigin origin = MemoryOrigin.Ui,
        string? sessionId = null,
        bool dryRun = false) =>
        throw new NotSupportedException("Scoped skill support mutations are not supported by this memory service.");

    Pob2SnapshotSyncResult SyncPob2Snapshot(
        string profileKey,
        Pob2BuildSnapshot snapshot,
        DateTimeOffset? snapshotTimestampUtc = null,
        MemoryOrigin origin = MemoryOrigin.Agent,
        string? sessionId = null) =>
        new();

    IReadOnlyList<MemoryFactLine> GetMemoryFacts(string profileKey) => [];

    IReadOnlyList<MemoryFileEntry> ListMemoryFiles(string profileKey) => [];

    string ReadMemoryFile(string profileKey, string target) => string.Empty;

    IReadOnlyList<MemorySearchHit> SearchMemory(string profileKey, string query, int limit = 20) => [];

    IReadOnlyList<MemorySearchHit> Search(
        string profileKey,
        string query,
        int maxResults = 20) =>
        SearchMemory(profileKey, query, maxResults);

    IReadOnlyList<MemorySearchHit> Search(
        string profileKey,
        string query,
        MemorySearchFilter filter) =>
        SearchMemory(profileKey, query, filter?.MaxResults ?? 20);

    MemoryRecallResult RecallForPrompt(
        string profileKey,
        string userText,
        string? currentBriefText = null,
        int maxHits = 3,
        int maxChars = 700) =>
        new([], "", false);

    ApplyResult AddMemoryFact(
        string profileKey,
        string fact,
        string? date = null,
        MemoryOrigin origin = MemoryOrigin.Ui,
        string? sessionId = null) =>
        throw new NotSupportedException("Memory facts are not supported by this memory service.");

    ApplyResult ForgetMemoryFact(
        string profileKey,
        string match,
        MemoryOrigin origin = MemoryOrigin.Ui,
        string? sessionId = null) =>
        throw new NotSupportedException("Memory facts are not supported by this memory service.");

    ApplyResult ReplaceMemoryFact(
        string profileKey,
        string match,
        string fact,
        string? date = null,
        MemoryOrigin origin = MemoryOrigin.Ui,
        string? sessionId = null) =>
        throw new NotSupportedException("Memory facts are not supported by this memory service.");

    ApplyResult WriteMemoryTopic(
        string profileKey,
        string slug,
        string content,
        MemoryOrigin origin = MemoryOrigin.Ui,
        string? sessionId = null) =>
        throw new NotSupportedException("Memory topics are not supported by this memory service.");

    ApplyResult RemoveMemoryTopic(
        string profileKey,
        string slug,
        MemoryOrigin origin = MemoryOrigin.Ui,
        string? sessionId = null) =>
        throw new NotSupportedException("Memory topics are not supported by this memory service.");

    ApplyResult AppendJournalEntry(
        string profileKey,
        string entry,
        string? date = null,
        MemoryOrigin origin = MemoryOrigin.Ui,
        string? sessionId = null) =>
        throw new NotSupportedException("Memory journal is not supported by this memory service.");

    PlaythroughBriefResult? GetPlaythroughBrief(
        string profileKey,
        PlaythroughSnapshot? snapshot = null) => null;

    Task<PlaythroughBriefResult?> CompilePlaythroughBriefAsync(
        string profileKey,
        PlaythroughSnapshot? snapshot = null,
        IPlaythroughBriefPolisher? polisher = null,
        CancellationToken ct = default) => Task.FromResult<PlaythroughBriefResult?>(null);

    MemoryRefinementReport PreviewRefinement(
        string profileKey,
        int? maxActiveFacts = null,
        DateOnly? today = null) =>
        new(0, 0, 0, 0, 0, [], Applied: false);

    MemoryRefinementReport RefineMemory(
        string profileKey,
        int? maxActiveFacts = null,
        DateOnly? today = null,
        string? reason = null) =>
        new(0, 0, 0, 0, 0, [], Applied: false);

    ApplyResult Undo(string profileKey, int? rev = null, MemoryOrigin origin = MemoryOrigin.Undo);

    IReadOnlyList<MemoryHistoryEntry> History(string profileKey, int limit = 20);

    HandoffInfo? GetHandoff(string profileKey);

    ApplyResult WriteHandoff(
        string profileKey,
        Handoff handoff,
        MemoryOrigin origin = MemoryOrigin.Compaction);

    ApplyResult? ClearHandoff(string profileKey, MemoryOrigin origin);

    IReadOnlyList<string> RenderPromptParts(string profileKey, string liveCharacter = "");

    string RenderUpdateContext(string profileKey, IReadOnlySet<ChangeKind> kinds);

    void BeginTurn(TurnContext ctx);

    void EndTurn(string turnId);

    void BindSession(string sessionId, string profileKey);

    string? SessionProfile(string sessionId);

    MemoryEvent? Reconcile(string profileKey);

    void AddListener(Action<MemoryEvent> listener);

    void Close();

    void RegisterProfile(GameProfile profile) { }

    void UnregisterProfile(string profileKey) { }
}

public interface IChatSessionStore
{
    /// <summary>Latest unclosed session for the profile that has at least one valid turn, or null.</summary>
    ChatSessionRecord? LoadLatestActiveSession(string profileKey);

    /// <summary>Lightweight summaries sorted by effective updated_at descending, optionally filtered by searchQuery.</summary>
    IReadOnlyList<ChatSessionSummary> ListSessions(
        string profileKey,
        string? searchQuery = null,
        int limit = 50);

    /// <summary>Full record (meta plus ordered turns and compaction dividers), or null when missing/invalid.</summary>
    ChatSessionRecord? LoadSession(string profileKey, string sessionId);

    /// <summary>Creates the session file on the first turn, otherwise appends one turn line.</summary>
    bool AppendTurn(string profileKey, string sessionId, ChatSessionTurnRecord turn);

    /// <summary>Appends one compaction divider line to an existing session file.</summary>
    bool AppendCompaction(string profileKey, string sessionId, ChatSessionCompactionRecord compaction);

    /// <summary>Atomically marks the session closed and refreshes meta.updated_at. Missing file returns true (no-op).</summary>
    bool CloseSession(string profileKey, string sessionId);

    /// <summary>Deletes a session file. Rejects invalid IDs and path traversal. Missing file returns false.</summary>
    bool DeleteSession(string profileKey, string sessionId);

    /// <summary>Pure Markdown export of a loaded session. Never adds U+2014.</summary>
    string ExportSessionMarkdown(ChatSessionRecord session);
}

public interface IUiEventSink
{
    void EmitState(UiState state, PttMode? mode = null, string detail = "", double? startedAt = null);

    void EmitMicLevel(double level, double elapsedSeconds);

    void EmitTranscript(
        string turnId,
        string text,
        PttMode mode,
        IReadOnlyList<AttachmentSummary> attachments);

    void EmitTranscript(
        string turnId,
        string text,
        PttMode mode,
        IReadOnlyList<AttachmentSummary> attachments,
        string captureMode) =>
        EmitTranscript(turnId, text, mode, attachments);

    void EmitToolStep(string turnId, string label, bool done);

    void EmitToken(string turnId, string text);

    void EmitTurnDone(
        string turnId,
        string answer,
        TurnTimings timings,
        string model,
        int turnCount,
        int maxTurns);

    void EmitTurnCancelled(
        string turnId,
        string partialAnswer,
        TurnTimings timings,
        string model,
        int turnCount,
        int maxTurns) =>
        EmitTurnDone(turnId, partialAnswer, timings, model, turnCount, maxTurns);

    void EmitStaging(StagingState staging);

    void EmitClientLog(ClientLogState state);

    void EmitGearUpdated(IReadOnlyList<GearSlotInfo> slots, string? savedSlot = null);

    void EmitProfileChanged(
        string activeKey,
        IReadOnlyList<ProfileSummary> profiles,
        int turnCount,
        int maxTurns);

    void EmitEngine(EngineStatus engine);

    void EmitError(UiErrorInfo? error);

    void EmitSessionReset(int turnCount, int maxTurns);

    void EmitMemoryUpdated(
        MemoryView memory,
        IReadOnlyList<MemoryChangeInfo> changes,
        string? turnId = null,
        bool handoffProvided = false,
        HandoffInfo? handoff = null);

    void EmitSoulUpdated(string content, MemoryChangeInfo change, string? turnId = null) { }

    void EmitCompaction(
        CompactionState state,
        HandoffInfo? handoff = null,
        int? turnCount = null,
        int? maxTurns = null,
        CompactionMarker? marker = null);

    /// <summary>
    /// Keeps the visible chat transcript on screen while marking a fresh model
    /// context boundary (for example after a build guide or profile prompt
    /// reload). Implementations must anchor the divider after the latest
    /// visible turn and reset context usage without clearing existing turns.
    /// </summary>
    void EmitContextReloaded(
        string reason,
        string? label = null,
        int? turnCount = null,
        int? maxTurns = null) { }

    void EmitContextUsage(ContextUsageInfo? usage) { }

    void EmitLlmConfig(string model, string effort, int? turnCount = null, int? maxTurns = null, string provider = "agy") { }

    void EmitWarmup(WarmupProgress progress) { }

    void EmitSessionRestored(
        string sessionId,
        string title,
        string updatedAt,
        IReadOnlyList<TurnRecord> turns,
        IReadOnlyList<CompactionMarker> markers)
    {
    }

    void EmitProfilesUpdated(IReadOnlyList<ProfileSummary> profiles) { }

    void EmitConversation(bool active, string reason = "") { }

    void EmitMicState(bool micMuted, bool openMicActive) { }

    void EmitPob2Build(Pob2BuildSummary? build) { }

    void EmitPackLiveState(PackLiveState? state) { }

    void EmitTrade2Search(string turnId, Trade2SearchOffer offer) { }

    void EmitWikiKnowledge(string turnId, WikiKnowledgeCardInfo knowledge) { }
}

/// <summary>
/// Read-only subscription surface over the in-process UI event bus for WPF ViewModels.
/// On subscription the handler receives a UiSnapshotEvent with the current snapshot first,
/// followed by live UiEvent values in emission order. Handlers must never block emitters.
/// </summary>
public interface IUiEventSource
{
    UiSnapshot Snapshot { get; }

    IDisposable Subscribe(Action<UiEvent> onEvent, SynchronizationContext? context = null);
}

public interface IOrchestrator : IAsyncDisposable
{
    CopilotOrchestratorSnapshot Snapshot { get; }

    bool IsMicMuted => false;

    bool IsOpenMicActive => false;

    string? LastError => null;

    Task StartAsync(CancellationToken ct);

    Task HandlePttAsync(PttEvent evt);

    Task HandleActionAsync(ActionEvent evt);

    int StageClipboardText(string text);

    bool RemoveStagedItem(string itemId);

    /// <summary>
    /// Removes staged clipboard clips matching the given text after line-ending
    /// normalization and trimming. Returns the number of removed clips.
    /// </summary>
    int RemoveStagedClipboardByText(string text) => 0;

    void ClearStaging();

    StagingState GetStagingState();

    IReadOnlyList<GearSlotInfo> GetGearSlots();

    Task<GearSaveResult> SaveGearFromClipboardAsync(CancellationToken ct = default) =>
        Task.FromResult(new GearSaveResult
        {
            Saved = false,
            Error = "Gear save is not supported by this orchestrator.",
        });

    Task<GearSaveResult> SaveGearFromTextAsync(string itemText, CancellationToken ct = default) =>
        Task.FromResult(new GearSaveResult
        {
            Saved = false,
            Error = "Gear save is not supported by this orchestrator.",
        });

    Task<bool> RemoveGearSlotAsync(string slot, CancellationToken ct = default) =>
        Task.FromResult(false);

    Task<string> RequestCompactionAsync(CompactionReason reason, string when = "now");

    Task<GameProfile> SwitchProfileToAsync(string key);

    Task ResetSessionAsync();

    Task StopSpeakingAsync();

    Task ToggleConversationAsync(CancellationToken ct = default) => Task.CompletedTask;

    Task ExitConversationAsync(string reason = "external", CancellationToken ct = default) => Task.CompletedTask;

    Task ToggleMicMuteAsync(CancellationToken ct = default) => Task.CompletedTask;

    Task SetMicMutedAsync(bool muted, CancellationToken ct = default) => Task.CompletedTask;

    Task RetryVadWarmupAsync(CancellationToken ct = default) => Task.CompletedTask;

    void ReloadAudioConfiguration() { }

    void ReportVadWarmupStatus(bool ready, string? error) { }

    Task CancelCurrentTurnAsync();

    Task ReloadProfilePromptAsync(string key, string content);

    void HandleBackendRecycle(string reason);

    Task<bool> SubmitTextTurnAsync(string text, bool speakReply, CancellationToken ct = default) =>
        Task.FromResult(false);

    Task<bool> RetryTurnAsync(RetryTurnRequest request, CancellationToken ct = default) =>
        Task.FromResult(false);

    Task<bool> StartPlayerProfileInterviewAsync(bool speakReply, CancellationToken ct = default) =>
        Task.FromResult(false);

    Task<bool> StageClipboardImageAsync(CancellationToken ct = default) =>
        Task.FromResult(false);

    Task<bool> ReplayTurnAudioAsync(string text, CancellationToken ct = default) =>
        Task.FromResult(false);

    Task<bool> StageImageBytesAsync(
        byte[] imageBytes,
        string mimeType,
        string? label,
        CancellationToken ct = default) =>
        Task.FromResult(false);

    void MarkReady() { }

    /// <summary>
    /// Reloads live audio devices after a settings save. Null arguments leave
    /// the corresponding device unchanged; empty strings select the default.
    /// </summary>
    void ReloadAudioDevices(string? inputDevice, string? outputDevice) { }

    Task ReloadLlmConfigurationAsync(CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>
    /// Stage a validated PoE2 clipboard item triggered by the passive auto-stage watcher.
    /// Respects StagingManager FIFO cap and plays an optional subtle chime when audio allows.
    /// Returns the resulting staged clip count, or -1 if rejected/closed.
    /// </summary>
    Task<int> AutoStageClipboardTextAsync(string text, CancellationToken ct = default) =>
        Task.FromResult(StageClipboardText(text));

    /// <summary>
    /// Stage clipboard text matched by a Game Pack clipboard rule with its
    /// resolved display label and detail.
    /// </summary>
    Task<int> AutoStageClipboardTextAsync(
        string text,
        string? label,
        string? detail,
        CancellationToken ct = default) =>
        AutoStageClipboardTextAsync(text, ct);

    /// <summary>
    /// Update the live PoB2 build snapshot context injected into the active PoE2 session.
    /// Passing null clears any pending snapshot update and notifies the model on the next turn.
    /// </summary>
    void NotifyPob2BuildChanged(Pob2BuildSnapshot? snapshot) { }

    Task CloseAsync();
}

public interface IAudioDeviceService
{
    Task<DevicesResponse> GetAsync();
}

public interface IConfigService
{
    AppConfig Config { get; }

    ConfigView GetView();

    Task<ConfigPatchResult> PatchAsync(ConfigPatch patch); // validates, atomic-writes, mutates cfg, returns view + restart_required
}

public interface IConfigLoader
{
    AppConfig Load(string configPath, bool createIfMissing = true);
}

public interface IProfileDocumentService
{
    Task<ProfileDocument> GetAsync(string profileKey);

    // Atomically writes prompt_file, syncs the active guide file when present, then asks the orchestrator to reload the prompt (session reset) for the active profile.
    Task SaveAsync(string profileKey, string content);

    Task ActivateProfileAsync(string profileKey);
}

public interface IGuideService
{
    IReadOnlyList<GuideSummary> List(string profileKey);

    Task<GuideMutation> CreateAsync(string profileKey, GuideWritePayload payload);

    Task<GuideMutation> UpdateAsync(string profileKey, string guideId, GuideWritePayload payload);

    Task<GuideMutation> ActivateAsync(string profileKey, string guideId);

    Task<GuideMutation> DeleteAsync(string profileKey, string guideId);

    void SyncManualPrompt(string profileKey, string content) { }
}

public interface IStagingManager
{
    int AddImage(CapturedImage image);

    int AddImage(CapturedImage image, string? label) => AddImage(image);

    int AddClipboard(string? text);

    int AddClipboard(string? text, string? label, string? detail) => AddClipboard(text);

    int AddClipboard(
        string? text,
        string? label,
        string? detail,
        out IReadOnlyList<string> evictedLabels)
    {
        evictedLabels = [];
        return AddClipboard(text, label, detail);
    }

    bool RemoveItem(string itemId);

    int RemoveClipboardByText(string? text) => 0;

    (IReadOnlyList<StagedItemInfo> Images, IReadOnlyList<StagedItemInfo> Clips) ListItems();

    IReadOnlyList<CapturedImage> DrainImages(CapturedImage? live);

    IReadOnlyList<string> DrainClips(string? live);

    void Clear();

    int ImageCount { get; }

    int ClipCount { get; }
}

public interface IClock
{
    double MonotonicSeconds { get; }

    double UnixSeconds { get; }

    DateTimeOffset UtcNow { get; }
}

public interface IAtomicFileStore
{
    void WriteText(string path, string content);
}
