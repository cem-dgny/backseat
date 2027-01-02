using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Packs;
using Backseat.Core.Poe2;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Events;

/// <summary>
/// Maintains the canonical UI snapshot and fans out typed events without ever
/// blocking or throwing into the orchestrator, audio, or hotkey threads.
/// Mirrors Python <c>game_copilot.ui.events.UiEventBus</c>.
/// </summary>
public sealed class UiEventBus : IUiEventSink, IUiEventSource
{
    public const int MaxTurnPreviews = 8;

    private const int MarkerHistoryLimit = 10;

    private readonly object _lock = new();
    private readonly ILogger _logger;
    private readonly IClock _clock;
    private readonly int _maxTurnsHistory;
    private readonly int _subscriberQueueSize;
    private readonly string? _wikiIconCacheRoot;
    private readonly List<Subscriber> _subscribers = [];
    private UiSnapshot _snapshot;

    public UiEventBus(
        UiSnapshot? initial = null,
        int maxTurnsHistory = 50,
        int subscriberQueueSize = 128,
        ILogger? logger = null,
        IClock? clock = null,
        string? wikiIconCacheRoot = null)
    {
        _maxTurnsHistory = Math.Max(1, maxTurnsHistory);
        _subscriberQueueSize = Math.Max(8, subscriberQueueSize);
        _logger = logger ?? NullLogger.Instance;
        _clock = clock ?? new SystemClock();
        _wikiIconCacheRoot = string.IsNullOrWhiteSpace(wikiIconCacheRoot) ? null : wikiIconCacheRoot;
        _snapshot = initial is null ? new UiSnapshot() : SnapshotBuilder.Clone(initial, _wikiIconCacheRoot);
        _snapshot = _snapshot with
        {
            Staging = ProjectStaging(_snapshot.Staging, _clock.UtcNow),
        };
    }

    public UiSnapshot Snapshot => GetSnapshot();

    public UiSnapshot GetSnapshot()
    {
        lock (_lock)
        {
            UiSnapshot snapshot = SnapshotBuilder.Clone(_snapshot, _wikiIconCacheRoot);
            return snapshot with
            {
                Staging = ProjectStaging(snapshot.Staging, _clock.UtcNow),
            };
        }
    }

    private static StagingState ProjectStaging(StagingState staging, DateTimeOffset now)
    {
        return new StagingState
        {
            Images = ProjectStagedItems(staging.Images, now),
            Clips = ProjectStagedItems(staging.Clips, now),
            TtlSeconds = staging.TtlSeconds,
            MaxStagedClips = staging.MaxStagedClips,
            EvictionNotice = staging.EvictionNotice,
        };
    }

    private static IReadOnlyList<StagedItemInfo> ProjectStagedItems(
        IReadOnlyList<StagedItemInfo>? items,
        DateTimeOffset now)
    {
        if (items is null || items.Count == 0)
        {
            return [];
        }

        var projected = new List<StagedItemInfo>(items.Count);
        foreach (StagedItemInfo item in items)
        {
            double initialRemaining = double.IsFinite(item.TtlRemainingS)
                ? Math.Max(0.0, item.TtlRemainingS)
                : 0.0;
            DateTimeOffset deadline = item.ExpiresAtUtc ?? now.AddSeconds(initialRemaining);
            double remaining = (deadline - now).TotalSeconds;
            if (remaining <= 0.0)
            {
                continue;
            }

            projected.Add(new StagedItemInfo
            {
                Id = item.Id,
                Kind = item.Kind,
                Label = item.Label,
                Detail = item.Detail,
                TtlRemainingS = remaining,
                CreatedAt = item.CreatedAt,
                ExpiresAtUtc = deadline,
                ItemText = item.ItemText,
                Preview = item.Preview,
            });
        }

        return projected;
    }

    public void SetHotkeys(HotkeysConfigView hotkeys)
    {
        ArgumentNullException.ThrowIfNull(hotkeys);
        HotkeysConfigView copy = SnapshotBuilder.CloneHotkeys(hotkeys);
        lock (_lock)
        {
            _snapshot = _snapshot with { Hotkeys = copy };
        }
    }

    public void SetUiSettings(UiSettingsView settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        UiSettingsView copy = SnapshotBuilder.CloneUiSettings(settings);
        List<Subscriber> starts = [];
        lock (_lock)
        {
            _snapshot = _snapshot with { Ui = copy };
            BroadcastLocked(new UiSettingsEvent(SnapshotBuilder.CloneUiSettings(copy)), starts);
        }

        StartSubscribers(starts);
    }

    public void EmitLlmConfig(
        string model,
        string effort,
        int? turnCount = null,
        int? maxTurns = null,
        string provider = "agy")
    {
        string nextModel = (model ?? string.Empty).Trim();
        string nextEffort = (effort ?? string.Empty).Trim().ToLowerInvariant();
        string nextProvider = LlmProviderCatalog.NormalizeKey(provider);
        List<Subscriber> starts = [];
        lock (_lock)
        {
            EngineStatus engine = SnapshotBuilder.CloneEngine(_snapshot.Engine) with
            {
                LlmModel = nextModel,
                LlmEffort = nextEffort,
                LlmProvider = nextProvider,
                LlmReady = true,
            };
            ContextUsageInfo? usage = SnapshotBuilder.CloneContextUsage(
                ModelContextWindows.Retarget(_snapshot.ContextUsage, nextModel));
            int nextTurnCount = turnCount ?? _snapshot.TurnCount;
            int nextMaxTurns = maxTurns ?? _snapshot.MaxTurns;
            _snapshot = _snapshot with
            {
                Engine = engine,
                ContextUsage = usage,
                TurnCount = nextTurnCount,
                MaxTurns = nextMaxTurns,
            };
            BroadcastLocked(
                new UiLlmConfigEvent(
                    nextModel,
                    nextEffort,
                    SnapshotBuilder.CloneContextUsage(usage),
                    nextTurnCount,
                    nextMaxTurns,
                    nextProvider),
                starts);
        }

        StartSubscribers(starts);
    }

    public void EmitWarmup(WarmupProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        WarmupProgress stored = SnapshotBuilder.CloneWarmup(progress)!;
        WarmupProgress payload = SnapshotBuilder.CloneWarmup(progress)!;
        List<Subscriber> starts = [];
        lock (_lock)
        {
            _snapshot = _snapshot with { Warmup = stored };
            BroadcastLocked(new UiWarmupEvent(payload), starts);
        }

        StartSubscribers(starts);
    }

    public void EmitContextUsage(ContextUsageInfo? usage)
    {
        ContextUsageInfo? stored = SnapshotBuilder.CloneContextUsage(usage);
        ContextUsageInfo? payload = SnapshotBuilder.CloneContextUsage(usage);
        List<Subscriber> starts = [];
        lock (_lock)
        {
            _snapshot = _snapshot with { ContextUsage = stored };
            BroadcastLocked(new UiContextUsageEvent(payload), starts);
        }

        StartSubscribers(starts);
    }

    public void SetCompactionAutoAtTurns(int value)
    {
        List<Subscriber> starts = [];
        UiCompactionEvent evt;
        lock (_lock)
        {
            CompactionState updated = SnapshotBuilder.CloneCompactionState(_snapshot.Compaction);
            updated = updated with { AutoAtTurns = value };
            _snapshot = _snapshot with { Compaction = updated };
            evt = new UiCompactionEvent(
                SnapshotBuilder.CloneCompactionState(updated),
                null,
                null,
                null,
                null);
            BroadcastLocked(evt, starts);
        }

        StartSubscribers(starts);
    }

    public void EmitConversation(bool active, string reason = "")
    {
        List<Subscriber> starts = [];
        lock (_lock)
        {
            _snapshot = _snapshot with { ConversationActive = active };
            BroadcastLocked(new UiConversationEvent(active, reason ?? string.Empty), starts);
        }

        StartSubscribers(starts);
    }

    public void EmitMicState(bool micMuted, bool openMicActive)
    {
        List<Subscriber> starts = [];
        lock (_lock)
        {
            _snapshot = _snapshot with
            {
                IsMicMuted = micMuted,
                IsOpenMicActive = openMicActive,
            };
            BroadcastLocked(new UiMicStateEvent(micMuted, openMicActive), starts);
        }

        StartSubscribers(starts);
    }

    public void EmitPob2Build(Pob2BuildSummary? build)
    {
        Pob2BuildSummary? stored = SnapshotBuilder.ClonePob2Build(build);
        Pob2BuildSummary? payload = SnapshotBuilder.ClonePob2Build(build);
        List<Subscriber> starts = [];
        lock (_lock)
        {
            _snapshot = _snapshot with { Pob2Build = stored };
            BroadcastLocked(new UiPob2BuildEvent(payload), starts);
        }

        StartSubscribers(starts);
    }

    public void EmitPackLiveState(PackLiveState? state)
    {
        PackLiveState? stored = SnapshotBuilder.ClonePackLiveState(state);
        PackLiveState? payload = SnapshotBuilder.ClonePackLiveState(state);
        List<Subscriber> starts = [];
        lock (_lock)
        {
            _snapshot = _snapshot with { PackLiveState = stored };
            BroadcastLocked(new UiPackLiveStateEvent(payload), starts);
        }

        StartSubscribers(starts);
    }

    public void EmitTrade2Search(string turnId, Trade2SearchOffer offer)
    {
        if (string.IsNullOrWhiteSpace(turnId))
        {
            return;
        }

        Trade2SearchOffer? sanitized = SnapshotBuilder.TrySanitizeTrade2Search(offer);
        if (sanitized is null)
        {
            _logger.LogWarning("Rejected invalid Trade2 search offer for {TurnId}", turnId);
            return;
        }

        Trade2SearchOffer payload = SnapshotBuilder.TrySanitizeTrade2Search(sanitized)!;
        List<Subscriber> starts = [];
        lock (_lock)
        {
            int index = FindTurnIndex(_snapshot, turnId);
            if (index >= 0)
            {
                TurnRecord turn = _snapshot.Turns[index];
                TurnRecord updated = turn with { Trade2Search = sanitized };
                _snapshot = _snapshot with { Turns = ReplaceTurn(_snapshot, index, updated) };
            }

            BroadcastLocked(new UiTrade2SearchEvent(turnId, payload), starts);
        }

        StartSubscribers(starts);
    }

    public void EmitWikiKnowledge(string turnId, WikiKnowledgeCardInfo knowledge)
    {
        if (string.IsNullOrWhiteSpace(turnId))
        {
            return;
        }

        WikiKnowledgeCardInfo? sanitized = SnapshotBuilder.TrySanitizeWikiKnowledge(knowledge, _wikiIconCacheRoot);
        if (sanitized is null)
        {
            _logger.LogWarning("Rejected invalid wiki knowledge card for {TurnId}", turnId);
            return;
        }

        WikiKnowledgeCardInfo payload = SnapshotBuilder.TrySanitizeWikiKnowledge(sanitized, _wikiIconCacheRoot)!;
        List<Subscriber> starts = [];
        lock (_lock)
        {
            int index = FindTurnIndex(_snapshot, turnId);
            if (index >= 0)
            {
                TurnRecord turn = _snapshot.Turns[index];
                TurnRecord updated = turn with { WikiKnowledge = sanitized };
                _snapshot = _snapshot with { Turns = ReplaceTurn(_snapshot, index, updated) };
            }

            BroadcastLocked(new UiWikiKnowledgeEvent(turnId, payload), starts);
        }

        StartSubscribers(starts);
    }

    public IDisposable Subscribe(Action<UiEvent> onEvent, SynchronizationContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(onEvent);
        var subscriber = new Subscriber(
            onEvent,
            context,
            _logger,
            _subscriberQueueSize);
        lock (_lock)
        {
            UiSnapshot snapshotCopy = SnapshotBuilder.Clone(_snapshot, _wikiIconCacheRoot);
            snapshotCopy = snapshotCopy with
            {
                Staging = ProjectStaging(snapshotCopy.Staging, _clock.UtcNow),
            };
            subscriber.Initialize(new UiSnapshotEvent(snapshotCopy));
            _subscribers.Add(subscriber);
        }

        subscriber.StartInitial();
        return new Subscription(this, subscriber);
    }

    private void Unsubscribe(Subscriber subscriber)
    {
        lock (_lock)
        {
            _subscribers.Remove(subscriber);
        }

        subscriber.Dispose();
    }

    private void BroadcastLocked(UiEvent evt, List<Subscriber> starts)
    {
        foreach (Subscriber subscriber in _subscribers)
        {
            if (subscriber.EnqueueDeferred(evt))
            {
                starts.Add(subscriber);
            }
        }
    }

    private static void StartSubscribers(List<Subscriber> subscribers)
    {
        foreach (Subscriber subscriber in subscribers)
        {
            subscriber.Start();
        }
    }

    private static int FindTurnIndex(UiSnapshot snapshot, string turnId)
    {
        for (int i = snapshot.Turns.Count - 1; i >= 0; i--)
        {
            if (string.Equals(snapshot.Turns[i].TurnId, turnId, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    public static void TrimTurnPreviews(List<TurnRecord> turns)
    {
        ArgumentNullException.ThrowIfNull(turns);
        int kept = 0;
        for (int i = turns.Count - 1; i >= 0; i--)
        {
            TurnRecord turn = turns[i];
            if (turn.Attachments is null || turn.Attachments.Count == 0)
            {
                continue;
            }

            bool hasPreview = false;
            foreach (AttachmentSummary attachment in turn.Attachments)
            {
                if (attachment.Preview is not null)
                {
                    hasPreview = true;
                    break;
                }
            }

            if (!hasPreview)
            {
                continue;
            }

            if (kept < MaxTurnPreviews)
            {
                kept++;
                continue;
            }

            var stripped = new List<AttachmentSummary>(turn.Attachments.Count);
            foreach (AttachmentSummary attachment in turn.Attachments)
            {
                stripped.Add(new AttachmentSummary
                {
                    Kind = attachment.Kind,
                    Label = attachment.Label,
                    Detail = attachment.Detail,
                    Preview = null,
                });
            }

            turns[i] = turn with { Attachments = stripped };
        }
    }

    private static List<TurnRecord> ReplaceTurn(UiSnapshot snapshot, int index, TurnRecord updated)
    {
        var turns = new List<TurnRecord>(snapshot.Turns);
        turns[index] = updated;
        return turns;
    }

    public void EmitState(
        UiState state,
        PttMode? mode = null,
        string detail = "",
        double? startedAt = null)
    {
        List<Subscriber> starts = [];
        lock (_lock)
        {
            UiSnapshot next = _snapshot with
            {
                State = state,
                Mode = mode,
                Detail = detail ?? "",
                StartedAt = startedAt,
            };
            if (state != UiState.Listening)
            {
                next = next with { MicLevel = 0.0, RecordingElapsedS = 0.0 };
            }

            if (state != UiState.Error)
            {
                next = next with { Error = null };
            }

            if (state != UiState.Starting)
            {
                next = next with { Warmup = null };
            }

            _snapshot = next;
            BroadcastLocked(
                new UiStateEvent(state, mode, next.Detail, startedAt),
                starts);
        }

        StartSubscribers(starts);
    }

    public void EmitMicLevel(double level, double elapsedSeconds)
    {
        double clamped = double.IsFinite(level) ? Math.Clamp(level, 0.0, 1.0) : 0.0;
        double elapsed = double.IsFinite(elapsedSeconds) ? Math.Max(0.0, elapsedSeconds) : 0.0;
        List<Subscriber> starts = [];
        lock (_lock)
        {
            _snapshot = _snapshot with
            {
                MicLevel = clamped,
                RecordingElapsedS = elapsed,
            };
            BroadcastLocked(new UiMicLevelEvent(clamped, elapsed), starts);
        }

        StartSubscribers(starts);
    }

    public void EmitTranscript(
        string turnId,
        string text,
        PttMode mode,
        IReadOnlyList<AttachmentSummary> attachments)
        => EmitTranscript(turnId, text, mode, attachments, string.Empty);

    public void EmitTranscript(
        string turnId,
        string text,
        PttMode mode,
        IReadOnlyList<AttachmentSummary> attachments,
        string captureMode)
    {
        IReadOnlyList<AttachmentSummary> attachmentsCopy =
            SnapshotBuilder.CloneAttachments(attachments);
        string normalizedCaptureMode = TurnCaptureModes.Normalize(captureMode);
        List<Subscriber> starts = [];
        lock (_lock)
        {
            int index = FindTurnIndex(_snapshot, turnId);
            List<TurnRecord> turns;
            if (index >= 0)
            {
                TurnRecord existing = _snapshot.Turns[index];
                TurnRecord updated = existing with
                {
                    Question = text,
                    Mode = mode,
                    CaptureMode = normalizedCaptureMode.Length > 0
                        ? normalizedCaptureMode
                        : existing.CaptureMode,
                    Attachments = SnapshotBuilder.CloneAttachments(attachmentsCopy),
                };
                turns = ReplaceTurn(_snapshot, index, updated);
            }
            else
            {
                turns = [.. _snapshot.Turns];
                turns.Add(new TurnRecord
                {
                    TurnId = turnId,
                    Question = text,
                    Mode = mode,
                    CaptureMode = normalizedCaptureMode,
                    Attachments = SnapshotBuilder.CloneAttachments(attachmentsCopy),
                    Model = _snapshot.Engine.LlmModel,
                    CreatedAt = _clock.UnixSeconds,
                    Status = "thinking",
                });
            }

            if (turns.Count > _maxTurnsHistory)
            {
                turns.RemoveRange(0, turns.Count - _maxTurnsHistory);
            }

            TrimTurnPreviews(turns);
            _snapshot = _snapshot with { Turns = turns };
            BroadcastLocked(
                new UiTranscriptEvent(
                    turnId,
                    text,
                    mode,
                    SnapshotBuilder.CloneAttachments(attachmentsCopy)),
                starts);
        }

        StartSubscribers(starts);
    }

    public void EmitToolStep(string turnId, string label, bool done)
    {
        List<Subscriber> starts = [];
        lock (_lock)
        {
            int index = FindTurnIndex(_snapshot, turnId);
            if (index >= 0)
            {
                TurnRecord turn = _snapshot.Turns[index];
                var steps = new List<ToolStep>(turn.ToolSteps);
                int existingIndex = -1;
                for (int i = 0; i < steps.Count; i++)
                {
                    if (string.Equals(steps[i].Label, label, StringComparison.Ordinal))
                    {
                        existingIndex = i;
                        break;
                    }
                }

                if (existingIndex >= 0)
                {
                    steps[existingIndex] = steps[existingIndex] with { Done = done };
                }
                else
                {
                    steps.Add(new ToolStep { Label = label, Done = done });
                }

                TurnRecord updated = turn with { ToolSteps = steps };
                _snapshot = _snapshot with { Turns = ReplaceTurn(_snapshot, index, updated) };
            }

            BroadcastLocked(new UiToolStepEvent(turnId, label, done), starts);
        }

        StartSubscribers(starts);
    }

    public void EmitToken(string turnId, string text)
    {
        List<Subscriber> starts = [];
        lock (_lock)
        {
            int index = FindTurnIndex(_snapshot, turnId);
            if (index >= 0)
            {
                TurnRecord turn = _snapshot.Turns[index];
                TurnRecord updated = turn with
                {
                    Answer = turn.Answer + text,
                    Status = "speaking",
                };
                _snapshot = _snapshot with { Turns = ReplaceTurn(_snapshot, index, updated) };
            }

            BroadcastLocked(new UiTokenEvent(turnId, text), starts);
        }

        StartSubscribers(starts);
    }

    public void EmitTurnDone(
        string turnId,
        string answer,
        TurnTimings timings,
        string model,
        int turnCount,
        int maxTurns) =>
        CommitTurnDone(turnId, answer, timings, model, turnCount, maxTurns, "done", cancelled: false);

    public void EmitTurnCancelled(
        string turnId,
        string partialAnswer,
        TurnTimings timings,
        string model,
        int turnCount,
        int maxTurns) =>
        CommitTurnDone(
            turnId,
            partialAnswer,
            timings,
            model,
            turnCount,
            maxTurns,
            "cancelled",
            cancelled: true);

    private void CommitTurnDone(
        string turnId,
        string answer,
        TurnTimings timings,
        string model,
        int turnCount,
        int maxTurns,
        string status,
        bool cancelled)
    {
        TurnTimings timingsCopy = new()
        {
            SttMs = timings.SttMs,
            TtftMs = timings.TtftMs,
            TtsMs = timings.TtsMs,
            TotalMs = timings.TotalMs,
        };
        List<Subscriber> starts = [];
        lock (_lock)
        {
            int index = FindTurnIndex(_snapshot, turnId);
            List<TurnRecord> turns = [.. _snapshot.Turns];
            if (index >= 0)
            {
                TurnRecord turn = turns[index];
                TurnRecord updated = turn with
                {
                    Answer = answer,
                    SttMs = timingsCopy.SttMs,
                    TtftMs = timingsCopy.TtftMs,
                    TtsMs = timingsCopy.TtsMs,
                    TotalMs = timingsCopy.TotalMs,
                    Model = string.IsNullOrEmpty(model) ? turn.Model : model,
                    Status = status,
                };
                turns[index] = updated;
            }

            TrimTurnPreviews(turns);
            _snapshot = _snapshot with
            {
                Turns = turns,
                TurnCount = turnCount,
                MaxTurns = maxTurns,
            };
            BroadcastLocked(
                new UiTurnDoneEvent(
                    turnId,
                    answer,
                    timingsCopy,
                    model,
                    turnCount,
                    maxTurns,
                    cancelled),
                starts);
        }

        StartSubscribers(starts);
    }

    public void EmitStaging(StagingState staging)
    {
        DateTimeOffset now = _clock.UtcNow;
        StagingState stored = ProjectStaging(SnapshotBuilder.CloneStaging(staging), now);
        StagingState payload = SnapshotBuilder.CloneStaging(stored);
        List<Subscriber> starts = [];
        lock (_lock)
        {
            _snapshot = _snapshot with { Staging = stored };
            BroadcastLocked(new UiStagingEvent(payload), starts);
        }

        StartSubscribers(starts);
    }

    public void EmitClientLog(ClientLogState state)
    {
        ClientLogState stored = SnapshotBuilder.CloneClientLog(state);
        ClientLogState payload = SnapshotBuilder.CloneClientLog(state);
        List<Subscriber> starts = [];
        lock (_lock)
        {
            _snapshot = _snapshot with { ClientLog = stored };
            BroadcastLocked(new UiClientLogEvent(payload), starts);
        }

        StartSubscribers(starts);
    }

    public void EmitGearUpdated(IReadOnlyList<GearSlotInfo> slots, string? savedSlot = null)
    {
        IReadOnlyList<GearSlotInfo> stored = SnapshotBuilder.CloneGearSlots(slots);
        IReadOnlyList<GearSlotInfo> payload = SnapshotBuilder.CloneGearSlots(slots);
        List<Subscriber> starts = [];
        lock (_lock)
        {
            _snapshot = _snapshot with { GearSlots = stored };
            BroadcastLocked(new UiGearUpdatedEvent(payload, savedSlot), starts);
        }

        StartSubscribers(starts);
    }

    public void EmitProfileChanged(
        string activeKey,
        IReadOnlyList<ProfileSummary> profiles,
        int turnCount,
        int maxTurns)
    {
        IReadOnlyList<ProfileSummary> stored = SnapshotBuilder.CloneProfiles(profiles);
        IReadOnlyList<ProfileSummary> payload = SnapshotBuilder.CloneProfiles(profiles);
        List<Subscriber> starts = [];
        lock (_lock)
        {
            _snapshot = _snapshot with
            {
                ActiveProfile = activeKey,
                Profiles = stored,
                TurnCount = turnCount,
                MaxTurns = maxTurns,
                Turns = [],
                CompactionMarkers = [],
                ContextUsage = null,
                Warmup = null,
                SessionRestored = null,
                PackLiveState = null,
            };
            BroadcastLocked(
                new UiProfileChangedEvent(activeKey, payload, turnCount, maxTurns),
                starts);
        }

        StartSubscribers(starts);
    }

    public void EmitProfilesUpdated(IReadOnlyList<ProfileSummary> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        IReadOnlyList<ProfileSummary> stored = SnapshotBuilder.CloneProfiles(profiles);
        IReadOnlyList<ProfileSummary> payload = SnapshotBuilder.CloneProfiles(profiles);
        List<Subscriber> starts = [];
        lock (_lock)
        {
            _snapshot = _snapshot with { Profiles = stored };
            BroadcastLocked(new UiProfilesUpdatedEvent(payload), starts);
        }

        StartSubscribers(starts);
    }

    public void EmitEngine(EngineStatus engine)
    {
        EngineStatus stored = SnapshotBuilder.CloneEngine(engine);
        EngineStatus payload = SnapshotBuilder.CloneEngine(engine);
        List<Subscriber> starts = [];
        lock (_lock)
        {
            _snapshot = _snapshot with { Engine = stored };
            BroadcastLocked(new UiEngineEvent(payload), starts);
        }

        StartSubscribers(starts);
    }

    /// <summary>
    /// Atomically transforms the latest engine status under the bus lock so a
    /// partial update never overwrites a newer readiness value written
    /// concurrently by another producer.
    /// </summary>
    public void PatchEngine(Func<EngineStatus, EngineStatus> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        List<Subscriber> starts = [];
        lock (_lock)
        {
            EngineStatus current = SnapshotBuilder.CloneEngine(_snapshot.Engine);
            EngineStatus next = update(current) ?? current;
            EngineStatus stored = SnapshotBuilder.CloneEngine(next);
            EngineStatus payload = SnapshotBuilder.CloneEngine(next);
            _snapshot = _snapshot with { Engine = stored };
            BroadcastLocked(new UiEngineEvent(payload), starts);
        }

        StartSubscribers(starts);
    }

    public void EmitError(UiErrorInfo? error)
    {
        UiErrorInfo? stored = SnapshotBuilder.CloneError(error);
        UiErrorInfo? payload = SnapshotBuilder.CloneError(error);
        List<Subscriber> starts = [];
        lock (_lock)
        {
            UiSnapshot next = _snapshot with { Error = stored };
            if (stored is not null)
            {
                next = next with { State = UiState.Error, Warmup = null };
                if (next.Turns.Count > 0)
                {
                    int lastIndex = next.Turns.Count - 1;
                    TurnRecord last = next.Turns[lastIndex];
                    if (last.Status is "listening" or "thinking" or "speaking")
                    {
                        TurnRecord updated = last with
                        {
                            Status = "error",
                            ErrorMessage = stored.Message,
                        };
                        next = next with
                        {
                            Turns = ReplaceTurn(next, lastIndex, updated),
                        };
                    }
                }
            }

            _snapshot = next;
            BroadcastLocked(new UiErrorEvent(payload), starts);
        }

        StartSubscribers(starts);
    }

    public void EmitSessionReset(int turnCount, int maxTurns)
    {
        List<Subscriber> starts = [];
        lock (_lock)
        {
            UiSnapshot next = _snapshot with
            {
                Turns = [],
                TurnCount = turnCount,
                MaxTurns = maxTurns,
                Error = null,
                CompactionMarkers = [],
                Compaction = new CompactionState
                {
                    AutoAtTurns = _snapshot.Compaction.AutoAtTurns,
                },
                Staging = new StagingState
                {
                    TtlSeconds = _snapshot.Staging.TtlSeconds,
                },
                ContextUsage = null,
                Warmup = null,
                SessionRestored = null,
            };
            if (_snapshot.State == UiState.Error)
            {
                next = next with { State = UiState.Ready };
            }

            _snapshot = next;
            BroadcastLocked(new UiSessionResetEvent(turnCount, maxTurns), starts);
        }

        StartSubscribers(starts);
    }

    public void EmitSessionRestored(
        string sessionId,
        string title,
        string updatedAt,
        IReadOnlyList<TurnRecord> turns,
        IReadOnlyList<CompactionMarker> markers)
    {
        List<TurnRecord> turnsCopy = [.. SnapshotBuilder.CloneTurns(turns, _wikiIconCacheRoot)];
        if (turnsCopy.Count > _maxTurnsHistory)
        {
            turnsCopy.RemoveRange(0, turnsCopy.Count - _maxTurnsHistory);
        }

        List<CompactionMarker> markersCopy = [.. SnapshotBuilder.CloneMarkers(markers)];
        if (markersCopy.Count > MarkerHistoryLimit)
        {
            markersCopy.RemoveRange(0, markersCopy.Count - MarkerHistoryLimit);
        }

        for (int i = 0; i < turnsCopy.Count; i++)
        {
            TurnRecord turn = turnsCopy[i];
            if (turn.Attachments is null || turn.Attachments.Count == 0)
            {
                continue;
            }

            bool hasPreview = false;
            foreach (AttachmentSummary attachment in turn.Attachments)
            {
                if (attachment.Preview is not null)
                {
                    hasPreview = true;
                    break;
                }
            }

            if (!hasPreview)
            {
                continue;
            }

            var stripped = new List<AttachmentSummary>(turn.Attachments.Count);
            foreach (AttachmentSummary attachment in turn.Attachments)
            {
                stripped.Add(new AttachmentSummary
                {
                    Kind = attachment.Kind,
                    Label = attachment.Label,
                    Detail = attachment.Detail,
                    Preview = null,
                });
            }

            turnsCopy[i] = turn with { Attachments = stripped };
        }

        TrimTurnPreviews(turnsCopy);

        var info = new UiSessionRestoredInfo
        {
            SessionId = sessionId ?? "",
            Title = string.IsNullOrWhiteSpace(title) ? "Previous session" : title,
            UpdatedAt = updatedAt ?? "",
            TurnCount = turnsCopy.Count,
        };

        List<Subscriber> starts = [];
        lock (_lock)
        {
            _snapshot = _snapshot with
            {
                Turns = turnsCopy,
                TurnCount = 0,
                CompactionMarkers = markersCopy,
                ContextUsage = null,
                SessionRestored = info,
            };
            BroadcastLocked(
                new UiSessionRestoredEvent(SnapshotBuilder.CloneSessionRestored(info)!),
                starts);
        }

        StartSubscribers(starts);
    }

    public void EmitMemoryUpdated(
        MemoryView memory,
        IReadOnlyList<MemoryChangeInfo> changes,
        string? turnId = null,
        bool handoffProvided = false,
        HandoffInfo? handoff = null)
    {
        MemoryView storedMemory = SnapshotBuilder.CloneMemory(memory);
        IReadOnlyList<MemoryChangeInfo> storedChanges = SnapshotBuilder.CloneChanges(changes);
        HandoffInfo? storedHandoff = handoffProvided
            ? (handoff is null ? null : SnapshotBuilder.CloneHandoff(handoff))
            : null;
        MemoryView payloadMemory = SnapshotBuilder.CloneMemory(memory);
        IReadOnlyList<MemoryChangeInfo> payloadChanges = SnapshotBuilder.CloneChanges(changes);
        HandoffInfo? payloadHandoff = handoffProvided
            ? (handoff is null ? null : SnapshotBuilder.CloneHandoff(handoff))
            : null;

        List<Subscriber> starts = [];
        lock (_lock)
        {
            UiSnapshot next = _snapshot with { Memory = storedMemory };
            if (handoffProvided)
            {
                next = next with { Handoff = storedHandoff };
            }

            foreach (MemoryChangeInfo change in storedChanges)
            {
                if (!change.Undoes.HasValue)
                {
                    continue;
                }

                int targetRev = change.Undoes.Value;
                var turns = new List<TurnRecord>(next.Turns);
                for (int t = 0; t < turns.Count; t++)
                {
                    TurnRecord turn = turns[t];
                    if (turn.MemoryChanges.Count == 0)
                    {
                        continue;
                    }

                    List<MemoryChangeInfo>? updatedChanges = null;
                    for (int c = 0; c < turn.MemoryChanges.Count; c++)
                    {
                        MemoryChangeInfo existing = turn.MemoryChanges[c];
                        if (existing.Kind != ChangeKind.Soul
                            && existing.Rev == targetRev
                            && !existing.Undone)
                        {
                            updatedChanges ??= [.. turn.MemoryChanges];
                            updatedChanges[c] = existing with { Undone = true };
                        }
                    }

                    if (updatedChanges is not null)
                    {
                        turns[t] = turn with { MemoryChanges = updatedChanges };
                    }
                }

                next = next with { Turns = turns };
            }

            if (turnId is not null)
            {
                int index = FindTurnIndex(next, turnId);
                if (index >= 0)
                {
                    TurnRecord turn = next.Turns[index];
                    var merged = new List<MemoryChangeInfo>(
                        turn.MemoryChanges.Count + storedChanges.Count);
                    merged.AddRange(turn.MemoryChanges);
                    foreach (MemoryChangeInfo change in storedChanges)
                    {
                        merged.Add(SnapshotBuilder.CloneChange(change));
                    }

                    TurnRecord updated = turn with { MemoryChanges = merged };
                    next = next with { Turns = ReplaceTurn(next, index, updated) };
                }
            }

            _snapshot = next;
            BroadcastLocked(
                new UiMemoryUpdatedEvent(
                    payloadMemory,
                    payloadChanges,
                    turnId,
                    handoffProvided,
                    payloadHandoff),
                starts);
        }

        StartSubscribers(starts);
    }

    public void EmitSoulUpdated(
        string content,
        MemoryChangeInfo change,
        string? turnId = null)
    {
        ArgumentNullException.ThrowIfNull(change);
        MemoryChangeInfo storedChange = SnapshotBuilder.CloneChange(change);
        MemoryChangeInfo payloadChange = SnapshotBuilder.CloneChange(change);
        string payloadContent = content ?? string.Empty;

        List<Subscriber> starts = [];
        lock (_lock)
        {
            UiSnapshot next = _snapshot;
            if (storedChange.Undoes.HasValue)
            {
                int targetRev = storedChange.Undoes.Value;
                var turns = new List<TurnRecord>(next.Turns);
                for (int t = 0; t < turns.Count; t++)
                {
                    TurnRecord turn = turns[t];
                    if (turn.MemoryChanges.Count == 0)
                    {
                        continue;
                    }

                    List<MemoryChangeInfo>? updatedChanges = null;
                    for (int c = 0; c < turn.MemoryChanges.Count; c++)
                    {
                        MemoryChangeInfo existing = turn.MemoryChanges[c];
                        if (existing.Kind == ChangeKind.Soul
                            && existing.Rev == targetRev
                            && !existing.Undone)
                        {
                            updatedChanges ??= [.. turn.MemoryChanges];
                            updatedChanges[c] = existing with { Undone = true };
                        }
                    }

                    if (updatedChanges is not null)
                    {
                        turns[t] = turn with { MemoryChanges = updatedChanges };
                    }
                }

                next = next with { Turns = turns };
            }

            if (turnId is not null)
            {
                int index = FindTurnIndex(next, turnId);
                if (index >= 0)
                {
                    TurnRecord turn = next.Turns[index];
                    bool alreadyPresent = false;
                    foreach (MemoryChangeInfo existing in turn.MemoryChanges)
                    {
                        if (existing.Kind == storedChange.Kind && existing.Rev == storedChange.Rev)
                        {
                            alreadyPresent = true;
                            break;
                        }
                    }

                    if (!alreadyPresent)
                    {
                        var merged = new List<MemoryChangeInfo>(turn.MemoryChanges.Count + 1);
                        merged.AddRange(turn.MemoryChanges);
                        merged.Add(SnapshotBuilder.CloneChange(storedChange));
                        TurnRecord updated = turn with { MemoryChanges = merged };
                        next = next with { Turns = ReplaceTurn(next, index, updated) };
                    }
                }
            }

            _snapshot = next;
            BroadcastLocked(
                new UiSoulUpdatedEvent(payloadContent, payloadChange, turnId),
                starts);
        }

        StartSubscribers(starts);
    }

    public void EmitCompaction(
        CompactionState state,
        HandoffInfo? handoff = null,
        int? turnCount = null,
        int? maxTurns = null,
        CompactionMarker? marker = null)
    {
        CompactionState storedState = SnapshotBuilder.CloneCompactionState(state);
        CompactionState payloadState = SnapshotBuilder.CloneCompactionState(state);
        HandoffInfo? storedHandoff = handoff is null ? null : SnapshotBuilder.CloneHandoff(handoff);
        HandoffInfo? payloadHandoff = handoff is null ? null : SnapshotBuilder.CloneHandoff(handoff);
        CompactionMarker? storedMarker = marker is null ? null : SnapshotBuilder.CloneMarker(marker);
        CompactionMarker? payloadMarker = marker is null ? null : SnapshotBuilder.CloneMarker(marker);

        List<Subscriber> starts = [];
        lock (_lock)
        {
            UiSnapshot next = _snapshot with { Compaction = storedState };
            if (storedHandoff is not null)
            {
                next = next with { Handoff = storedHandoff };
            }

            if (turnCount.HasValue)
            {
                next = next with { TurnCount = turnCount.Value };
                if (turnCount.Value == 0)
                {
                    next = next with { ContextUsage = null };
                }
            }

            if (maxTurns.HasValue)
            {
                next = next with { MaxTurns = maxTurns.Value };
            }

            if (storedMarker is not null)
            {
                var markers = new List<CompactionMarker>(next.CompactionMarkers)
                {
                    storedMarker,
                };
                if (markers.Count > MarkerHistoryLimit)
                {
                    markers.RemoveRange(0, markers.Count - MarkerHistoryLimit);
                }

                next = next with { CompactionMarkers = markers };
            }

            _snapshot = next;
            BroadcastLocked(
                new UiCompactionEvent(
                    payloadState,
                    payloadHandoff,
                    turnCount,
                    maxTurns,
                    payloadMarker),
                starts);
        }

        StartSubscribers(starts);
    }

    public void EmitContextReloaded(
        string reason,
        string? label = null,
        int? turnCount = null,
        int? maxTurns = null)
    {
        string normalizedReason = string.IsNullOrWhiteSpace(reason)
            ? CompactionMarker.ContextReloadKind
            : reason.Trim();
        string normalizedLabel = string.IsNullOrWhiteSpace(label)
            ? DefaultContextReloadLabel(normalizedReason)
            : label.Trim();
        int nextTurnCount = Math.Max(0, turnCount ?? 0);
        int nextMaxTurns = maxTurns ?? _snapshot.MaxTurns;

        List<Subscriber> starts = [];
        lock (_lock)
        {
            UiSnapshot next = _snapshot with
            {
                TurnCount = nextTurnCount,
                MaxTurns = nextMaxTurns,
                ContextUsage = null,
            };

            CompactionMarker? storedMarker = null;
            if (_snapshot.Turns.Count > 0)
            {
                string? afterTurnId = _snapshot.Turns[^1].TurnId;
                storedMarker = new CompactionMarker
                {
                    AfterTurnId = string.IsNullOrEmpty(afterTurnId) ? null : afterTurnId,
                    At = _clock.UnixSeconds,
                    Reason = normalizedReason,
                    Kind = CompactionMarker.ContextReloadKind,
                    Label = normalizedLabel,
                };
                var markers = new List<CompactionMarker>(next.CompactionMarkers)
                {
                    storedMarker,
                };
                if (markers.Count > MarkerHistoryLimit)
                {
                    markers.RemoveRange(0, markers.Count - MarkerHistoryLimit);
                }

                next = next with { CompactionMarkers = markers };
            }

            _snapshot = next;
            CompactionMarker? payloadMarker = storedMarker is null
                ? null
                : SnapshotBuilder.CloneMarker(storedMarker);
            BroadcastLocked(
                new UiContextReloadedEvent(
                    normalizedReason,
                    normalizedLabel,
                    nextTurnCount,
                    nextMaxTurns,
                    payloadMarker),
                starts);
        }

        StartSubscribers(starts);
    }

    private static string DefaultContextReloadLabel(string reason) =>
        reason.Contains("profile", StringComparison.OrdinalIgnoreCase)
            ? CompactionMarker.DefaultProfileReloadLabel
            : CompactionMarker.DefaultContextReloadLabel;

    private sealed class Subscription : IDisposable
    {
        private readonly UiEventBus _bus;
        private Subscriber? _subscriber;

        public Subscription(UiEventBus bus, Subscriber subscriber)
        {
            _bus = bus;
            _subscriber = subscriber;
        }

        public void Dispose()
        {
            Subscriber? subscriber = Interlocked.Exchange(ref _subscriber, null);
            if (subscriber is not null)
            {
                _bus.Unsubscribe(subscriber);
            }
        }
    }

    private sealed class Subscriber : IDisposable
    {
        private readonly Action<UiEvent> _onEvent;
        private readonly SynchronizationContext? _context;
        private readonly ILogger _logger;
        private readonly int _capacity;
        private readonly object _gate = new();
        private readonly Queue<UiEvent> _queue = [];
        private bool _draining;
        private bool _disposed;

        public Subscriber(
            Action<UiEvent> onEvent,
            SynchronizationContext? context,
            ILogger logger,
            int capacity)
        {
            _onEvent = onEvent;
            _context = context;
            _logger = logger;
            _capacity = capacity;
        }

        public void Initialize(UiEvent initial)
        {
            lock (_gate)
            {
                _queue.Enqueue(initial);
                _draining = true;
            }
        }

        public void StartInitial()
        {
            if (_context is null)
            {
                UiEvent? first = null;
                lock (_gate)
                {
                    if (!_disposed && _queue.Count > 0)
                    {
                        first = _queue.Dequeue();
                    }
                }

                if (first is not null)
                {
                    Deliver(first);
                }

                bool hasMore;
                lock (_gate)
                {
                    hasMore = !_disposed && _queue.Count > 0;
                    if (!hasMore)
                    {
                        _draining = false;
                    }
                }

                if (hasMore)
                {
                    ThreadPool.QueueUserWorkItem(_ => Drain());
                }
            }
            else
            {
                PostDrain();
            }
        }

        public bool EnqueueDeferred(UiEvent evt)
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return false;
                }

                if (_queue.Count >= _capacity)
                {
                    _queue.Dequeue();
                }

                _queue.Enqueue(evt);
                if (_draining)
                {
                    return false;
                }

                _draining = true;
                return true;
            }
        }

        public void Start()
        {
            if (_context is not null)
            {
                PostDrain();
            }
            else
            {
                ThreadPool.QueueUserWorkItem(_ => Drain());
            }
        }

        private void PostDrain()
        {
            try
            {
                _context!.Post(_ => Drain(), null);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to schedule UI event subscriber drain");
                lock (_gate)
                {
                    _draining = false;
                }
            }
        }

        private void Drain()
        {
            while (true)
            {
                UiEvent? evt;
                lock (_gate)
                {
                    if (_disposed)
                    {
                        _draining = false;
                        return;
                    }

                    if (_queue.Count == 0)
                    {
                        _draining = false;
                        return;
                    }

                    evt = _queue.Dequeue();
                }

                Deliver(evt);
            }
        }

        private void Deliver(UiEvent evt)
        {
            try
            {
                _onEvent(evt);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "UI event subscriber failed on {EventType}", evt.GetType().Name);
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _disposed = true;
                _queue.Clear();
            }
        }
    }
}
