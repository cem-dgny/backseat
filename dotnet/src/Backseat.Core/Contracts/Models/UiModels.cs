using Backseat.Core.Poe2;
using Backseat.Core.Packs;

namespace Backseat.Core.Contracts;

public sealed record AttachmentSummary
{
    public string Kind { get; init; } = "image";

    public string Label { get; init; } = "";

    public string Detail { get; init; } = "";

    public ImagePreview? Preview { get; init; }
}

public sealed record ToolStep
{
    public string Label { get; init; } = "";

    public bool Done { get; init; }
}

public sealed record TurnTimings
{
    public int? SttMs { get; init; }

    public int? TtftMs { get; init; }

    public int? TtsMs { get; init; }

    public int? TotalMs { get; init; }
}

public sealed record Trade2SearchOffer
{
    public string Uri { get; init; } = "";

    public string League { get; init; } = "";

    public string Summary { get; init; } = "";

    public IReadOnlyList<string> SummaryPills { get; init; } = [];

    public IReadOnlyList<string> Warnings { get; init; } = [];
}

public sealed record WikiKnowledgeCardInfo
{
    public string Title { get; init; } = "";

    public string KindLabel { get; init; } = "Wiki";

    public string Summary { get; init; } = "";

    public IReadOnlyList<string> KeyFacts { get; init; } = [];

    public string SourceUri { get; init; } = "";

    public string CachedIconPath { get; init; } = "";

    public bool FromCache { get; init; }
}

public sealed record TurnRecord
{
    public string TurnId { get; init; } = "";

    public string Question { get; init; } = "";

    public string Answer { get; init; } = "";

    public PttMode Mode { get; init; } = PttMode.Vision;

    public string CaptureMode { get; init; } = "";

    public IReadOnlyList<AttachmentSummary> Attachments { get; init; } = [];

    public IReadOnlyList<ToolStep> ToolSteps { get; init; } = [];

    public int? SttMs { get; init; }

    public int? TtftMs { get; init; }

    public int? TtsMs { get; init; }

    public int? TotalMs { get; init; }

    public string Model { get; init; } = "";

    public double CreatedAt { get; init; }

    public string Status { get; init; } = "thinking";

    public string? ErrorMessage { get; init; }

    public IReadOnlyList<MemoryChangeInfo> MemoryChanges { get; init; } = [];

    public Trade2SearchOffer? Trade2Search { get; init; }

    public WikiKnowledgeCardInfo? WikiKnowledge { get; init; }
}

public sealed record StagedItemInfo
{
    public string Id { get; init; } = "";

    public string Kind { get; init; } = "image";

    public string Label { get; init; } = "";

    public string Detail { get; init; } = "";

    public double TtlRemainingS { get; init; }

    public double CreatedAt { get; init; }

    public DateTimeOffset? ExpiresAtUtc { get; init; }

    /// <summary>Raw PoE2 item text when Kind == "clipboard" and the text parses as an equippable PoE2 item; otherwise empty.</summary>
    public string ItemText { get; init; } = "";

    public ImagePreview? Preview { get; init; }
}

public sealed record StagingState
{
    public IReadOnlyList<StagedItemInfo> Images { get; init; } = [];

    public IReadOnlyList<StagedItemInfo> Clips { get; init; } = [];

    public double TtlSeconds { get; init; } = 90.0;

    public int MaxStagedClips { get; init; } = 10;

    public string EvictionNotice { get; init; } = "";
}

public sealed record ClientLogState
{
    public string Zone { get; init; } = "";

    public int? AreaLevel { get; init; }

    public string Character { get; init; } = "";

    public string CharacterClass { get; init; } = "";

    public int? Level { get; init; }

    public int Deaths { get; init; }

    public bool Connected { get; init; }

    public string Path { get; init; } = "";
}

public sealed record ProfileSummary
{
    public string Key { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public string PromptFile { get; init; } = "";

    public string GearFile { get; init; } = "";

    public string PackId { get; init; } = "";

    public IReadOnlyList<string>? StarterPrompts { get; init; } = null;
}

public sealed record EngineStatus
{
    public bool SttReady { get; init; }

    public bool TtsReady { get; init; }

    public bool LlmReady { get; init; }

    public bool ClientLogReady { get; init; }

    public string SttModel { get; init; } = "";

    public string TtsVoice { get; init; } = "";

    public string TtsEngine { get; init; } = TtsEngineCatalog.Kokoro;

    public string TtsDevice { get; init; } = "cuda";

    public string TtsWarmupError { get; init; } = "";

    public string LlmModel { get; init; } = "";

    public string LlmEffort { get; init; } = "";

    public string LlmProvider { get; init; } = "agy";

    public string Device { get; init; } = "cuda";
}

public sealed record UiErrorInfo
{
    public string Code { get; init; } = "";

    public string Title { get; init; } = "";

    public string Message { get; init; } = "";

    public string Hint { get; init; } = "";

    public bool Recoverable { get; init; } = true;
}

public sealed record CompactionState
{
    public string Status { get; init; } = "idle";

    public CompactionReason? Reason { get; init; }

    public double? StartedAt { get; init; }

    public double? LastCompletedAt { get; init; }

    public string? LastOutcome { get; init; }

    public string? LastError { get; init; }

    public int AutoAtTurns { get; init; } = 16;
}

public sealed record CompactionMarker
{
    public const string CompactionKind = "compaction";

    public const string ContextReloadKind = "context_reload";

    public const string BuildGuideUpdatedReason = "build_guide_updated";

    public const string DefaultContextReloadLabel = "Build guide updated \u00b7 fresh model context";

    public const string DefaultProfileReloadLabel = "Profile updated \u00b7 fresh model context";

    public string? AfterTurnId { get; init; }

    public double At { get; init; }

    public string Reason { get; init; } = "";

    /// <summary>
    /// Divider kind: <see cref="CompactionKind"/> for compaction markers or
    /// <see cref="ContextReloadKind"/> for fresh-context reload markers.
    /// </summary>
    public string Kind { get; init; } = CompactionKind;

    /// <summary>Optional human-readable divider label for non-compaction markers.</summary>
    public string Label { get; init; } = "";

    public bool IsContextReload =>
        string.Equals(Kind, ContextReloadKind, StringComparison.Ordinal);
}

public sealed record UiSessionRestoredInfo
{
    public string SessionId { get; init; } = "";

    public string Title { get; init; } = "";

    public string UpdatedAt { get; init; } = "";

    public int TurnCount { get; init; }
}

public sealed record ContextUsageInfo
{
    public long InputTokens { get; init; }

    public long OutputTokens { get; init; }

    public long CacheReadTokens { get; init; }

    public long CacheCreationTokens { get; init; }

    public long ThinkingTokens { get; init; }

    public long TotalTokens { get; init; }

    public long? ContextWindowTokens { get; init; }

    public bool IsEstimatedWindow { get; init; }

    public string Model { get; init; } = "";
}

public sealed record UiSettingsView
{
    public string RecordingMode { get; init; } = "hold";

    public bool SpeakTypedReplies { get; init; }

    public bool MinimizeToTray { get; init; }

    public bool CloseToTray { get; init; }

    public bool TtsMuted { get; init; }

    public string SilenceDetector { get; init; } = "vad";

    public double VadThreshold { get; init; } = 0.5;
}

public sealed record UiSnapshot
{
    public UiState State { get; init; } = UiState.Starting;

    public PttMode? Mode { get; init; }

    public string Detail { get; init; } = "";

    public double? StartedAt { get; init; }

    public double MicLevel { get; init; }

    public double RecordingElapsedS { get; init; }

    public string ActiveProfile { get; init; } = "poe2";

    public IReadOnlyList<ProfileSummary> Profiles { get; init; } = [];

    public int TurnCount { get; init; }

    public int MaxTurns { get; init; } = 20;

    public IReadOnlyList<TurnRecord> Turns { get; init; } = [];

    public StagingState Staging { get; init; } = new();

    public ClientLogState ClientLog { get; init; } = new();

    public IReadOnlyList<GearSlotInfo> GearSlots { get; init; } = [];

    public EngineStatus Engine { get; init; } = new();

    public UiErrorInfo? Error { get; init; }

    public HotkeysConfigView Hotkeys { get; init; } = new();

    public MemoryView? Memory { get; init; }

    public HandoffInfo? Handoff { get; init; }

    public CompactionState Compaction { get; init; } = new();

    public IReadOnlyList<CompactionMarker> CompactionMarkers { get; init; } = [];

    public ContextUsageInfo? ContextUsage { get; init; }

    public UiSettingsView Ui { get; init; } = new();

    public WarmupProgress? Warmup { get; init; }

    public UiSessionRestoredInfo? SessionRestored { get; init; }

    public bool ConversationActive { get; init; }

    public bool IsMicMuted { get; init; }

    public bool IsOpenMicActive { get; init; }

    public Pob2BuildSummary? Pob2Build { get; init; }

    public PackLiveState? PackLiveState { get; init; }
}

public abstract record UiEvent;

public sealed record UiSnapshotEvent(UiSnapshot Snapshot) : UiEvent;

public sealed record UiStateEvent(
    UiState State,
    PttMode? Mode,
    string Detail,
    double? StartedAt) : UiEvent;

public sealed record UiMicStateEvent(bool IsMicMuted, bool IsOpenMicActive) : UiEvent;

public sealed record UiMicLevelEvent(double Level, double ElapsedSeconds) : UiEvent;

public sealed record UiTranscriptEvent(
    string TurnId,
    string Text,
    PttMode Mode,
    IReadOnlyList<AttachmentSummary> Attachments) : UiEvent;

public sealed record UiToolStepEvent(string TurnId, string Label, bool Done) : UiEvent;

public sealed record UiTokenEvent(string TurnId, string Text) : UiEvent;

public sealed record UiTurnDoneEvent(
    string TurnId,
    string Answer,
    TurnTimings Timings,
    string Model,
    int TurnCount,
    int MaxTurns,
    bool Cancelled = false) : UiEvent;

public sealed record UiStagingEvent(StagingState Staging) : UiEvent;

public sealed record UiClientLogEvent(ClientLogState State) : UiEvent;

public sealed record UiGearUpdatedEvent(IReadOnlyList<GearSlotInfo> Slots, string? SavedSlot) : UiEvent;

public sealed record UiProfileChangedEvent(
    string ActiveKey,
    IReadOnlyList<ProfileSummary> Profiles,
    int TurnCount,
    int MaxTurns) : UiEvent;

public sealed record UiProfilesUpdatedEvent(IReadOnlyList<ProfileSummary> Profiles) : UiEvent;

public sealed record UiEngineEvent(EngineStatus Engine) : UiEvent;

public sealed record UiErrorEvent(UiErrorInfo? Error) : UiEvent;

public sealed record UiSessionResetEvent(int TurnCount, int MaxTurns) : UiEvent;

public sealed record UiSessionRestoredEvent(UiSessionRestoredInfo Restored) : UiEvent;

public sealed record UiMemoryUpdatedEvent(
    MemoryView Memory,
    IReadOnlyList<MemoryChangeInfo> Changes,
    string? TurnId,
    bool HandoffProvided,
    HandoffInfo? Handoff) : UiEvent;

public sealed record UiSoulUpdatedEvent(
    string Content,
    MemoryChangeInfo Change,
    string? TurnId) : UiEvent;

public sealed record UiCompactionEvent(
    CompactionState State,
    HandoffInfo? Handoff,
    int? TurnCount,
    int? MaxTurns,
    CompactionMarker? Marker) : UiEvent;

public sealed record UiContextReloadedEvent(
    string Reason,
    string Label,
    int TurnCount,
    int MaxTurns,
    CompactionMarker? Marker) : UiEvent;

public sealed record UiContextUsageEvent(ContextUsageInfo? Usage) : UiEvent;

public sealed record UiSettingsEvent(UiSettingsView Settings) : UiEvent;

public sealed record UiLlmConfigEvent(
    string Model,
    string Effort,
    ContextUsageInfo? ContextUsage,
    int TurnCount,
    int MaxTurns,
    string Provider = "agy") : UiEvent;

public sealed record UiWarmupEvent(WarmupProgress Progress) : UiEvent;

public sealed record UiConversationEvent(bool Active, string Reason) : UiEvent;

public sealed record UiPob2BuildEvent(Pob2BuildSummary? Build) : UiEvent;

public sealed record UiPackLiveStateEvent(PackLiveState? State) : UiEvent;

public sealed record UiTrade2SearchEvent(string TurnId, Trade2SearchOffer Offer) : UiEvent;

public sealed record UiWikiKnowledgeEvent(string TurnId, WikiKnowledgeCardInfo Knowledge) : UiEvent;
