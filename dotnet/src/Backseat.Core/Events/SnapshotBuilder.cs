using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Packs;
using Backseat.Core.Poe2;

namespace Backseat.Core.Events;

/// <summary>
/// Builds the initial UI snapshot from runtime configuration and produces deep
/// copies of snapshot/event models so callers can never mutate bus state.
/// </summary>
public static class SnapshotBuilder
{
    public static IReadOnlyList<ProfileSummary> ProfileSummaries(
        AppConfig config,
        IGamePackStore? packStore = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        var summaries = new List<ProfileSummary>(config.Profiles.Count);
        foreach (GameProfile profile in config.Profiles.Values)
        {
            IReadOnlyList<string>? starterPrompts = null;
            string packId = (profile.PackId ?? "").Trim();
            if (packStore is not null
                && packId.Length > 0
                && packStore.TryGetInstalled(packId, out InstalledGamePack? pack)
                && pack.Manifest.StarterPrompts is { Count: > 0 })
            {
                starterPrompts = [.. pack.Manifest.StarterPrompts];
            }

            summaries.Add(new ProfileSummary
            {
                Key = profile.Key,
                DisplayName = profile.DisplayName,
                PromptFile = profile.PromptFile,
                GearFile = profile.GearFile,
                PackId = packId,
                StarterPrompts = starterPrompts,
            });
        }

        return summaries;
    }

    public static HotkeysConfigView HotkeysView(HotkeysConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new HotkeysConfigView
        {
            PttVision = config.PttVision,
            PttClipboard = config.PttClipboard,
            PttVoiceOnly = config.PttVoiceOnly,
            Conversation = config.Conversation,
            StopSpeaking = config.StopSpeaking,
            SnapVision = config.SnapVision,
            SnapClipboard = config.SnapClipboard,
            SwitchProfile = config.SwitchProfile,
            ResetMemory = config.ResetMemory,
            SaveGear = config.SaveGear,
            CompactSession = config.CompactSession,
        };
    }

    public static HotkeysConfigView CloneHotkeys(HotkeysConfigView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        return new HotkeysConfigView
        {
            PttVision = view.PttVision,
            PttClipboard = view.PttClipboard,
            PttVoiceOnly = view.PttVoiceOnly,
            Conversation = view.Conversation,
            StopSpeaking = view.StopSpeaking,
            SnapVision = view.SnapVision,
            SnapClipboard = view.SnapClipboard,
            SwitchProfile = view.SwitchProfile,
            ResetMemory = view.ResetMemory,
            SaveGear = view.SaveGear,
            CompactSession = view.CompactSession,
        };
    }

    public static UiSettingsView UiSettingsView(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        string mode = (config.Audio.RecordingMode ?? string.Empty).Trim().ToLowerInvariant();
        string detector = (config.Audio.SilenceDetector ?? string.Empty).Trim().ToLowerInvariant();
        return new UiSettingsView
        {
            RecordingMode = mode is "tap_silence" ? "tap_silence" : "hold",
            SpeakTypedReplies = config.Ui.SpeakTypedReplies,
            MinimizeToTray = config.Ui.MinimizeToTray,
            CloseToTray = config.Ui.CloseToTray,
            TtsMuted = config.Audio.TtsMuted,
            SilenceDetector = detector is "vad" ? "vad" : "rms",
            VadThreshold = config.Audio.VadThreshold,
        };
    }

    public static UiSettingsView CloneUiSettings(UiSettingsView? view) => view is null
        ? new UiSettingsView()
        : new UiSettingsView
        {
            RecordingMode = view.RecordingMode,
            SpeakTypedReplies = view.SpeakTypedReplies,
            MinimizeToTray = view.MinimizeToTray,
            CloseToTray = view.CloseToTray,
            TtsMuted = view.TtsMuted,
            SilenceDetector = view.SilenceDetector,
            VadThreshold = view.VadThreshold,
        };

    public static ContextUsageInfo? CloneContextUsage(ContextUsageInfo? usage) => usage is null
        ? null
        : new ContextUsageInfo
        {
            InputTokens = usage.InputTokens,
            OutputTokens = usage.OutputTokens,
            CacheReadTokens = usage.CacheReadTokens,
            CacheCreationTokens = usage.CacheCreationTokens,
            ThinkingTokens = usage.ThinkingTokens,
            TotalTokens = usage.TotalTokens,
            ContextWindowTokens = usage.ContextWindowTokens,
            IsEstimatedWindow = usage.IsEstimatedWindow,
            Model = usage.Model,
        };

    public static Pob2BuildStats ClonePob2BuildStats(Pob2BuildStats? stats)
    {
        if (stats is null)
        {
            return new Pob2BuildStats();
        }

        return new Pob2BuildStats
        {
            Life = stats.Life,
            EnergyShield = stats.EnergyShield,
            Mana = stats.Mana,
            Spirit = stats.Spirit,
            Armour = stats.Armour,
            Evasion = stats.Evasion,
            BlockChance = stats.BlockChance,
            FireResist = stats.FireResist,
            ColdResist = stats.ColdResist,
            LightningResist = stats.LightningResist,
            ChaosResist = stats.ChaosResist,
            CombinedDps = stats.CombinedDps,
            TotalDps = stats.TotalDps,
            FullDps = stats.FullDps,
            Str = stats.Str,
            Dex = stats.Dex,
            Int = stats.Int,
        };
    }

    public static Pob2BuildSummary? ClonePob2Build(Pob2BuildSummary? build) => build is null
        ? null
        : new Pob2BuildSummary
        {
            ProfileKey = build.ProfileKey,
            SourceKind = build.SourceKind,
            SourcePath = build.SourcePath,
            SourceLabel = build.SourceLabel,
            SyncedAtUtc = build.SyncedAtUtc,
            Level = build.Level,
            ClassName = build.ClassName,
            AscendClassName = build.AscendClassName,
            Stats = ClonePob2BuildStats(build.Stats),
            ActiveSkillCount = build.ActiveSkillCount,
            EquippedItemCount = build.EquippedItemCount,
            AllocatedNodeCount = build.AllocatedNodeCount,
            TreeVersion = build.TreeVersion,
            ActiveSpecTitle = build.ActiveSpecTitle,
        };

    public static EngineStatus DefaultEngine(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        string ttsEngine = TtsEngineCatalog.NormalizeKey(config.Tts.Engine);
        return new EngineStatus
        {
            SttReady = false,
            TtsReady = false,
            LlmReady = false,
            ClientLogReady = false,
            SttModel = config.Stt.Model,
            TtsVoice = config.Tts.Voice,
            TtsEngine = ttsEngine,
            TtsDevice = TtsEngineCatalog.IsCpuOnly(ttsEngine) ? "cpu" : config.Tts.Device,
            LlmModel = config.Llm.Model,
            LlmEffort = config.Llm.Effort,
            LlmProvider = LlmProviderCatalog.NormalizeKey(config.Llm.Provider),
            Device = config.Stt.Device,
        };
    }

    public static UiSnapshot CreateInitial(
        AppConfig config,
        EngineStatus? engine = null,
        MemoryView? memory = null,
        HandoffInfo? handoff = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new UiSnapshot
        {
            State = UiState.Starting,
            Mode = null,
            Detail = "Initializing local models",
            StartedAt = null,
            MicLevel = 0.0,
            RecordingElapsedS = 0.0,
            ActiveProfile = config.ActiveProfile().Key,
            Profiles = ProfileSummaries(config),
            TurnCount = 0,
            MaxTurns = config.Llm.MaxTurns,
            Turns = [],
            Staging = new StagingState { TtlSeconds = config.Screen.StagingTtlSeconds },
            ClientLog = new ClientLogState(),
            GearSlots = [],
            Engine = CloneEngine(engine ?? DefaultEngine(config)),
            Error = null,
            ConversationActive = false,
            Hotkeys = HotkeysView(config.Hotkeys),
            Memory = memory is null ? null : CloneMemory(memory),
            Handoff = handoff is null ? null : CloneHandoff(handoff),
            Compaction = new CompactionState { AutoAtTurns = config.Llm.CompactAtTurns },
            CompactionMarkers = [],
            ContextUsage = null,
            Ui = UiSettingsView(config),
            Warmup = null,
            SessionRestored = null,
            Pob2Build = null,
        };
    }

    public static UiSnapshot Clone(UiSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new UiSnapshot
        {
            State = snapshot.State,
            Mode = snapshot.Mode,
            Detail = snapshot.Detail,
            StartedAt = snapshot.StartedAt,
            MicLevel = snapshot.MicLevel,
            RecordingElapsedS = snapshot.RecordingElapsedS,
            ActiveProfile = snapshot.ActiveProfile,
            Profiles = CloneProfiles(snapshot.Profiles),
            TurnCount = snapshot.TurnCount,
            MaxTurns = snapshot.MaxTurns,
            Turns = CloneTurns(snapshot.Turns),
            Staging = CloneStaging(snapshot.Staging),
            ClientLog = CloneClientLog(snapshot.ClientLog),
            GearSlots = CloneGearSlots(snapshot.GearSlots),
            Engine = CloneEngine(snapshot.Engine),
            Error = CloneError(snapshot.Error),
            ConversationActive = snapshot.ConversationActive,
            Hotkeys = CloneHotkeys(snapshot.Hotkeys),
            Memory = snapshot.Memory is null ? null : CloneMemory(snapshot.Memory),
            Handoff = snapshot.Handoff is null ? null : CloneHandoff(snapshot.Handoff),
            Compaction = CloneCompactionState(snapshot.Compaction),
            CompactionMarkers = CloneMarkers(snapshot.CompactionMarkers),
            ContextUsage = CloneContextUsage(snapshot.ContextUsage),
            Ui = CloneUiSettings(snapshot.Ui),
            Warmup = CloneWarmup(snapshot.Warmup),
            SessionRestored = CloneSessionRestored(snapshot.SessionRestored),
            Pob2Build = ClonePob2Build(snapshot.Pob2Build),
            PackLiveState = ClonePackLiveState(snapshot.PackLiveState),
        };
    }

    public static AttachmentSummary CloneAttachment(AttachmentSummary attachment) => new()
    {
        Kind = attachment.Kind,
        Label = attachment.Label,
        Detail = attachment.Detail,
        Preview = attachment.Preview,
    };

    public static IReadOnlyList<AttachmentSummary> CloneAttachments(
        IReadOnlyList<AttachmentSummary>? attachments)
    {
        if (attachments is null || attachments.Count == 0)
        {
            return [];
        }

        var copy = new List<AttachmentSummary>(attachments.Count);
        foreach (AttachmentSummary attachment in attachments)
        {
            copy.Add(CloneAttachment(attachment));
        }

        return copy;
    }

    public static ToolStep CloneToolStep(ToolStep step) => new()
    {
        Label = step.Label,
        Done = step.Done,
    };

    public static IReadOnlyList<ToolStep> CloneToolSteps(IReadOnlyList<ToolStep>? steps)
    {
        if (steps is null || steps.Count == 0)
        {
            return [];
        }

        var copy = new List<ToolStep>(steps.Count);
        foreach (ToolStep step in steps)
        {
            copy.Add(CloneToolStep(step));
        }

        return copy;
    }

    public static MemoryChangeInfo CloneChange(MemoryChangeInfo change) => new()
    {
        Kind = change.Kind,
        Label = change.Label,
        Rev = change.Rev,
        Origin = change.Origin,
        Undoable = change.Undoable,
        Undone = change.Undone,
        Undoes = change.Undoes,
    };

    public static IReadOnlyList<MemoryChangeInfo> CloneChanges(
        IReadOnlyList<MemoryChangeInfo>? changes)
    {
        if (changes is null || changes.Count == 0)
        {
            return [];
        }

        var copy = new List<MemoryChangeInfo>(changes.Count);
        foreach (MemoryChangeInfo change in changes)
        {
            copy.Add(CloneChange(change));
        }

        return copy;
    }

    public static TurnRecord CloneTurn(TurnRecord turn) => new()
    {
        TurnId = turn.TurnId,
        Question = turn.Question,
        Answer = turn.Answer,
        Mode = turn.Mode,
        Attachments = CloneAttachments(turn.Attachments),
        ToolSteps = CloneToolSteps(turn.ToolSteps),
        SttMs = turn.SttMs,
        TtftMs = turn.TtftMs,
        TtsMs = turn.TtsMs,
        TotalMs = turn.TotalMs,
        Model = turn.Model,
        CreatedAt = turn.CreatedAt,
        Status = turn.Status,
        ErrorMessage = turn.ErrorMessage,
        MemoryChanges = CloneChanges(turn.MemoryChanges),
    };

    public static IReadOnlyList<TurnRecord> CloneTurns(IReadOnlyList<TurnRecord>? turns)
    {
        if (turns is null || turns.Count == 0)
        {
            return [];
        }

        var copy = new List<TurnRecord>(turns.Count);
        foreach (TurnRecord turn in turns)
        {
            copy.Add(CloneTurn(turn));
        }

        return copy;
    }

    public static StagedItemInfo CloneStagedItem(StagedItemInfo item) => new()
    {
        Id = item.Id,
        Kind = item.Kind,
        Label = item.Label,
        Detail = item.Detail,
        TtlRemainingS = item.TtlRemainingS,
        CreatedAt = item.CreatedAt,
        ExpiresAtUtc = item.ExpiresAtUtc,
        ItemText = item.ItemText,
        Preview = item.Preview,
    };

    public static IReadOnlyList<StagedItemInfo> CloneStagedItems(
        IReadOnlyList<StagedItemInfo>? items)
    {
        if (items is null || items.Count == 0)
        {
            return [];
        }

        var copy = new List<StagedItemInfo>(items.Count);
        foreach (StagedItemInfo item in items)
        {
            copy.Add(CloneStagedItem(item));
        }

        return copy;
    }

    public static StagingState CloneStaging(StagingState staging) => new()
    {
        Images = CloneStagedItems(staging.Images),
        Clips = CloneStagedItems(staging.Clips),
        TtlSeconds = staging.TtlSeconds,
    };

    public static ClientLogState CloneClientLog(ClientLogState state) => new()
    {
        Zone = state.Zone,
        AreaLevel = state.AreaLevel,
        Character = state.Character,
        CharacterClass = state.CharacterClass,
        Level = state.Level,
        Deaths = state.Deaths,
        Connected = state.Connected,
        Path = state.Path,
    };

    public static GearSlotInfo CloneGearSlot(GearSlotInfo slot) => new()
    {
        Slot = slot.Slot,
        Group = slot.Group,
        Occupied = slot.Occupied,
        Name = slot.Name,
        BaseType = slot.BaseType,
        ItemClass = slot.ItemClass,
        Rarity = slot.Rarity,
        RawText = slot.RawText,
        SummaryLines = slot.SummaryLines is null ? [] : [.. slot.SummaryLines],
    };

    public static IReadOnlyList<GearSlotInfo> CloneGearSlots(IReadOnlyList<GearSlotInfo>? slots)
    {
        if (slots is null || slots.Count == 0)
        {
            return [];
        }

        var copy = new List<GearSlotInfo>(slots.Count);
        foreach (GearSlotInfo slot in slots)
        {
            copy.Add(CloneGearSlot(slot));
        }

        return copy;
    }

    public static EngineStatus CloneEngine(EngineStatus engine) => new()
    {
        SttReady = engine.SttReady,
        TtsReady = engine.TtsReady,
        LlmReady = engine.LlmReady,
        ClientLogReady = engine.ClientLogReady,
        SttModel = engine.SttModel,
        TtsVoice = engine.TtsVoice,
        TtsEngine = TtsEngineCatalog.NormalizeKey(engine.TtsEngine),
        TtsDevice = engine.TtsDevice,
        LlmModel = engine.LlmModel,
        LlmEffort = engine.LlmEffort,
        LlmProvider = LlmProviderCatalog.NormalizeKey(engine.LlmProvider),
        Device = engine.Device,
    };

    public static UiSessionRestoredInfo? CloneSessionRestored(UiSessionRestoredInfo? info) => info is null
        ? null
        : new UiSessionRestoredInfo
        {
            SessionId = info.SessionId,
            Title = info.Title,
            UpdatedAt = info.UpdatedAt,
            TurnCount = info.TurnCount,
        };

    public static WarmupProgress? CloneWarmup(WarmupProgress? progress)
    {
        if (progress is null)
        {
            return null;
        }

        var steps = new List<WarmupStepInfo>(progress.Steps.Count);
        foreach (WarmupStepInfo step in progress.Steps)
        {
            steps.Add(new WarmupStepInfo
            {
                Id = step.Id,
                Label = step.Label,
                Detail = step.Detail,
                State = step.State,
                ProgressPercent = step.ProgressPercent,
            });
        }

        return new WarmupProgress { Steps = steps };
    }

    public static ProfileSummary CloneProfile(ProfileSummary profile) => new()
    {
        Key = profile.Key,
        DisplayName = profile.DisplayName,
        PromptFile = profile.PromptFile,
        GearFile = profile.GearFile,
        PackId = profile.PackId,
        StarterPrompts = profile.StarterPrompts is null ? null : [.. profile.StarterPrompts],
    };

    public static PackLiveState? ClonePackLiveState(PackLiveState? state)
    {
        if (state is null)
        {
            return null;
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (state.State is not null)
        {
            foreach (KeyValuePair<string, string> pair in state.State)
            {
                values[pair.Key] = pair.Value;
            }
        }

        return new PackLiveState
        {
            PackId = state.PackId,
            PackName = state.PackName,
            IsLogConnected = state.IsLogConnected,
            ResolvedLogPath = state.ResolvedLogPath,
            ContextSummary = state.ContextSummary,
            State = values,
            LastClipboardLabel = state.LastClipboardLabel,
            LastClipboardDetail = state.LastClipboardDetail,
            ClipboardStagedCount = state.ClipboardStagedCount,
            UpdatedAtUtc = state.UpdatedAtUtc,
        };
    }

    public static IReadOnlyList<ProfileSummary> CloneProfiles(IReadOnlyList<ProfileSummary>? profiles)
    {
        if (profiles is null || profiles.Count == 0)
        {
            return [];
        }

        var copy = new List<ProfileSummary>(profiles.Count);
        foreach (ProfileSummary profile in profiles)
        {
            copy.Add(CloneProfile(profile));
        }

        return copy;
    }

    public static UiErrorInfo? CloneError(UiErrorInfo? error) => error is null
        ? null
        : new UiErrorInfo
        {
            Code = error.Code,
            Title = error.Title,
            Message = error.Message,
            Hint = error.Hint,
            Recoverable = error.Recoverable,
        };

    public static CompactionState CloneCompactionState(CompactionState state) => new()
    {
        Status = state.Status,
        Reason = state.Reason,
        StartedAt = state.StartedAt,
        LastCompletedAt = state.LastCompletedAt,
        LastOutcome = state.LastOutcome,
        LastError = state.LastError,
        AutoAtTurns = state.AutoAtTurns,
    };

    public static CompactionMarker CloneMarker(CompactionMarker marker) => new()
    {
        AfterTurnId = marker.AfterTurnId,
        At = marker.At,
        Reason = marker.Reason,
        Kind = marker.Kind,
        Label = marker.Label,
    };

    public static IReadOnlyList<CompactionMarker> CloneMarkers(
        IReadOnlyList<CompactionMarker>? markers)
    {
        if (markers is null || markers.Count == 0)
        {
            return [];
        }

        var copy = new List<CompactionMarker>(markers.Count);
        foreach (CompactionMarker marker in markers)
        {
            copy.Add(CloneMarker(marker));
        }

        return copy;
    }

    public static HandoffInfo CloneHandoff(HandoffInfo handoff) => new()
    {
        Profile = handoff.Profile,
        CreatedAt = handoff.CreatedAt,
        TurnsSummarized = handoff.TurnsSummarized,
        Reason = handoff.Reason,
        CurrentGoal = handoff.CurrentGoal is null ? [] : [.. handoff.CurrentGoal],
        RecentDecisions = handoff.RecentDecisions is null ? [] : [.. handoff.RecentDecisions],
        OpenQuestions = handoff.OpenQuestions is null ? [] : [.. handoff.OpenQuestions],
        ActiveWarnings = handoff.ActiveWarnings is null ? [] : [.. handoff.ActiveWarnings],
        Stale = handoff.Stale,
    };

    public static MemoryView CloneMemory(MemoryView memory) => new()
    {
        Profile = memory.Profile,
        SchemaKey = memory.SchemaKey,
        Rev = memory.Rev,
        Sections = memory.Sections is null ? [] : [.. memory.Sections],
        Character = new CharacterInfoView
        {
            Name = memory.Character.Name,
            CharClass = memory.Character.CharClass,
            Ascendancy = memory.Character.Ascendancy,
            Level = memory.Character.Level,
            League = memory.Character.League,
            Summary = memory.Character.Summary,
        },
        Skills = CloneSkills(memory.Skills),
        Passives = ClonePassives(memory.Passives),
        Loadout = CloneLoadout(memory.Loadout),
        Goals = CloneGoals(memory.Goals),
        Notes = CloneNotes(memory.Notes),
        PlayerProfile = memory.PlayerProfile is null ? [] : [.. memory.PlayerProfile],
        MemoryFiles = memory.MemoryFiles is null ? [] : [.. memory.MemoryFiles],
        MemoryFacts = memory.MemoryFacts is null ? [] : [.. memory.MemoryFacts],
        UpdatedAt = memory.UpdatedAt,
        LoadError = CloneError(memory.LoadError),
    };

    private static IReadOnlyList<SkillView> CloneSkills(IReadOnlyList<SkillView>? skills)
    {
        if (skills is null || skills.Count == 0)
        {
            return [];
        }

        var copy = new List<SkillView>(skills.Count);
        foreach (SkillView skill in skills)
        {
            copy.Add(new SkillView
            {
                Name = skill.Name,
                Kind = skill.Kind,
                Level = skill.Level,
                Supports = skill.Supports is null ? [] : [.. skill.Supports],
                WeaponSet = skill.WeaponSet,
                Source = skill.Source,
                UpdatedAt = skill.UpdatedAt,
            });
        }

        return copy;
    }

    private static PassivesView? ClonePassives(PassivesView? passives)
    {
        if (passives is null)
        {
            return null;
        }

        return new PassivesView
        {
            Keystones = ClonePassiveNodes(passives.Keystones),
            Notables = ClonePassiveNodes(passives.Notables),
            Ascendancy = ClonePassiveNodes(passives.Ascendancy),
            PointsTotal = passives.PointsTotal,
            UpdatedAt = passives.UpdatedAt,
        };
    }

    private static IReadOnlyList<PassiveNodeView> ClonePassiveNodes(
        IReadOnlyList<PassiveNodeView>? nodes)
    {
        if (nodes is null || nodes.Count == 0)
        {
            return [];
        }

        var copy = new List<PassiveNodeView>(nodes.Count);
        foreach (PassiveNodeView node in nodes)
        {
            copy.Add(new PassiveNodeView { Name = node.Name, WeaponSet = node.WeaponSet });
        }

        return copy;
    }

    private static IReadOnlyList<LoadoutEntryView> CloneLoadout(
        IReadOnlyList<LoadoutEntryView>? entries)
    {
        if (entries is null || entries.Count == 0)
        {
            return [];
        }

        var copy = new List<LoadoutEntryView>(entries.Count);
        foreach (LoadoutEntryView entry in entries)
        {
            copy.Add(new LoadoutEntryView { Label = entry.Label, Value = entry.Value });
        }

        return copy;
    }

    private static IReadOnlyList<GoalView> CloneGoals(IReadOnlyList<GoalView>? goals)
    {
        if (goals is null || goals.Count == 0)
        {
            return [];
        }

        var copy = new List<GoalView>(goals.Count);
        foreach (GoalView goal in goals)
        {
            copy.Add(new GoalView
            {
                Id = goal.Id,
                Text = goal.Text,
                Done = goal.Done,
                CreatedAt = goal.CreatedAt,
            });
        }

        return copy;
    }

    private static IReadOnlyList<NoteView> CloneNotes(IReadOnlyList<NoteView>? notes)
    {
        if (notes is null || notes.Count == 0)
        {
            return [];
        }

        var copy = new List<NoteView>(notes.Count);
        foreach (NoteView note in notes)
        {
            copy.Add(new NoteView
            {
                Id = note.Id,
                Text = note.Text,
                CreatedAt = note.CreatedAt,
            });
        }

        return copy;
    }
}
