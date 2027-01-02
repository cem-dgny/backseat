using System.Collections.ObjectModel;
using System.IO;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Llm;
using Backseat.Core.Memory;
using Xunit;

namespace Backseat.App.Tests.Ui;

internal class LiveFakeOrchestrator : IOrchestrator
{
    public List<PttEvent> PttEvents { get; } = [];

    public List<ActionEvent> ActionEvents { get; } = [];

    public List<string> StagedTexts { get; } = [];

    public List<(string Text, bool SpeakReply)> SubmitTextCalls { get; } = [];

    public List<RetryTurnRequest> RetryCalls { get; } = [];

    public Func<RetryTurnRequest, Task<bool>>? OnRetry { get; set; }

    public List<(CompactionReason Reason, string When)> CompactionRequests { get; } = [];

    public List<string> RemovedStagedIds { get; } = [];

    public int ResetCalls { get; private set; }

    public int StopSpeakingCalls { get; private set; }

    public int ReloadLlmCalls { get; private set; }

    public Func<CancellationToken, Task>? OnReloadLlm { get; set; }

    public int ClearStagingCalls { get; private set; }

    public Func<PttEvent, Task>? OnPtt { get; set; }

    public Func<CompactionReason, string, Task<string>>? OnCompact { get; set; }

    public Func<Task>? OnReset { get; set; }

    public Func<Task>? OnStopSpeaking { get; set; }

    public int ToggleConversationCalls { get; private set; }

    public Func<Task>? OnToggleConversation { get; set; }

    public int ToggleMicMuteCalls { get; private set; }

    public Func<CancellationToken, Task>? OnToggleMicMute { get; set; }

    public int RetryVadWarmupCalls { get; private set; }

    public Func<CancellationToken, Task>? OnRetryVadWarmup { get; set; }

    public string? LastError { get; set; }

    public Func<string, bool>? OnRemoveStaged { get; set; }

    public Action? OnClearStaging { get; set; }

    public Func<ActionEvent, Task>? OnAction { get; set; }

    public Func<string, int>? OnStageText { get; set; }

    public Func<string, bool, Task<bool>>? OnSubmitText { get; set; }

    public Func<Task<bool>>? OnStageImage { get; set; }

    public List<string> ReplayCalls { get; } = [];

    public Func<string, Task<bool>>? OnReplay { get; set; }

    public List<(bool SpeakReply, CancellationToken Ct)> PlayerProfileInterviewCalls { get; } = [];

    public List<(byte[] Bytes, string Mime, string? Label)> StageImageBytesCalls { get; } = [];

    public Func<byte[], string, string?, Task<bool>>? OnStageImageBytes { get; set; }

    public CopilotOrchestratorSnapshot Snapshot => new();

    public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

    public async Task HandlePttAsync(PttEvent evt)
    {
        PttEvents.Add(evt);
        if (OnPtt is not null)
        {
            await OnPtt(evt);
        }
    }

    public async Task HandleActionAsync(ActionEvent evt)
    {
        ActionEvents.Add(evt);
        if (OnAction is not null)
        {
            await OnAction(evt);
        }
    }

    public int StageClipboardText(string text)
    {
        StagedTexts.Add(text);
        return OnStageText?.Invoke(text) ?? 1;
    }

    public bool RemoveStagedItem(string itemId)
    {
        RemovedStagedIds.Add(itemId);
        return OnRemoveStaged?.Invoke(itemId) ?? true;
    }

    public void ClearStaging()
    {
        ClearStagingCalls++;
        OnClearStaging?.Invoke();
    }

    public StagingState GetStagingState() => new();

    public IReadOnlyList<GearSlotInfo> GetGearSlots() => [];

    public async Task<string> RequestCompactionAsync(CompactionReason reason, string when = "now")
    {
        CompactionRequests.Add((reason, when));
        if (OnCompact is not null)
        {
            return await OnCompact(reason, when);
        }

        return "started";
    }

    public Task<GameProfile> SwitchProfileToAsync(string key) => Task.FromResult(new GameProfile(key, key));

    public async Task ResetSessionAsync()
    {
        ResetCalls++;
        if (OnReset is not null)
        {
            await OnReset();
        }
    }

    public async Task StopSpeakingAsync()
    {
        StopSpeakingCalls++;
        if (OnStopSpeaking is not null)
        {
            await OnStopSpeaking();
        }
    }

    public async Task ToggleConversationAsync(CancellationToken ct = default)
    {
        ToggleConversationCalls++;
        if (OnToggleConversation is not null)
        {
            await OnToggleConversation();
        }
    }

    public async Task ToggleMicMuteAsync(CancellationToken ct = default)
    {
        ToggleMicMuteCalls++;
        if (OnToggleMicMute is not null)
        {
            await OnToggleMicMute(ct);
        }
    }

    public async Task RetryVadWarmupAsync(CancellationToken ct = default)
    {
        RetryVadWarmupCalls++;
        if (OnRetryVadWarmup is not null)
        {
            await OnRetryVadWarmup(ct);
        }
    }

    public Task CancelCurrentTurnAsync() => Task.CompletedTask;

    public Task ReloadProfilePromptAsync(string key, string content) => Task.CompletedTask;

    public void HandleBackendRecycle(string reason)
    {
    }

    public async Task<bool> SubmitTextTurnAsync(string text, bool speakReply, CancellationToken ct = default)
    {
        SubmitTextCalls.Add((text, speakReply));
        if (OnSubmitText is not null)
        {
            return await OnSubmitText(text, speakReply);
        }

        return true;
    }

    public async Task<bool> RetryTurnAsync(RetryTurnRequest request, CancellationToken ct = default)
    {
        RetryCalls.Add(request);
        if (OnRetry is not null)
        {
            return await OnRetry(request);
        }

        return true;
    }

    public Task<bool> StartPlayerProfileInterviewAsync(bool speakReply, CancellationToken ct = default)
    {
        PlayerProfileInterviewCalls.Add((speakReply, ct));
        return Task.FromResult(true);
    }

    public int StageImageCalls { get; private set; }

    public async Task<bool> StageClipboardImageAsync(CancellationToken ct = default)
    {
        StageImageCalls++;
        if (OnStageImage is not null)
        {
            return await OnStageImage();
        }

        return false;
    }

    public async Task<bool> ReplayTurnAudioAsync(string text, CancellationToken ct = default)
    {
        ReplayCalls.Add(text);
        if (OnReplay is not null)
        {
            return await OnReplay(text);
        }

        return true;
    }

    public async Task<bool> StageImageBytesAsync(
        byte[] imageBytes,
        string mimeType,
        string? label,
        CancellationToken ct = default)
    {
        StageImageBytesCalls.Add((imageBytes, mimeType, label));
        if (OnStageImageBytes is not null)
        {
            return await OnStageImageBytes(imageBytes, mimeType, label);
        }

        return true;
    }

    public Task ReloadLlmConfigurationAsync(CancellationToken ct = default)
    {
        ReloadLlmCalls++;
        return OnReloadLlm is null ? Task.CompletedTask : OnReloadLlm(ct);
    }

    public Task CloseAsync() => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class LiveNoticeOrchestrator : LiveFakeOrchestrator, IUiNoticeSource
{
    public event Action<UiNotice>? NoticeRaised;

    public int SubscriberCount => NoticeRaised?.GetInvocationList().Length ?? 0;

    public void Raise(UiNotice notice) => NoticeRaised?.Invoke(notice);
}

internal sealed class LiveFakeMemoryService : IMemoryService
{
    public List<(string Profile, int? Rev, MemoryOrigin Origin)> UndoRequests { get; } = [];

    public Func<string, int?, MemoryOrigin, ApplyResult>? OnUndo { get; set; }

    public ApplyResult Undo(string profileKey, int? rev = null, MemoryOrigin origin = MemoryOrigin.Undo)
    {
        UndoRequests.Add((profileKey, rev, origin));
        if (OnUndo is not null)
        {
            return OnUndo(profileKey, rev, origin);
        }

        return new ApplyResult
        {
            Rev = rev ?? 0,
            Summary = "Undid change",
            Changes = [],
        };
    }

    public MemoryView View(string profileKey) => new() { Profile = profileKey };

    public IReadOnlyList<GearSlotInfo> GearSlots(string profileKey) => [];

    public ApplyResult Apply(string profileKey, OpsRequest request, MemoryOrigin origin, string? sessionId = null) =>
        new();

    public IReadOnlyList<MemoryHistoryEntry> History(string profileKey, int limit = 20) => [];

    public HandoffInfo? GetHandoff(string profileKey) => null;

    public ApplyResult WriteHandoff(string profileKey, Handoff handoff, MemoryOrigin origin = MemoryOrigin.Compaction) =>
        new();

    public ApplyResult? ClearHandoff(string profileKey, MemoryOrigin origin = MemoryOrigin.Reset) => null;

    public IReadOnlyList<string> RenderPromptParts(string profileKey, string liveCharacter = "") => [];

    public string RenderUpdateContext(string profileKey, IReadOnlySet<ChangeKind> kinds) => string.Empty;

    public void BeginTurn(TurnContext ctx)
    {
    }

    public void EndTurn(string turnId)
    {
    }

    public void BindSession(string sessionId, string profileKey)
    {
    }

    public string? SessionProfile(string sessionId) => null;

    public MemoryEvent? Reconcile(string profileKey) => null;

    public void AddListener(Action<MemoryEvent> listener)
    {
    }

    public void Close()
    {
    }

    public void Dispose()
    {
    }
}

internal sealed class LiveFakeClipboard : IClipboard
{
    public string? Text { get; set; }

    public Exception? WriteError { get; set; }

    public Exception? ReadError { get; set; }

    public int? LastWriteThreadId { get; private set; }

    public string? ReadText(int maxChars = 12000)
    {
        if (ReadError is not null)
        {
            throw ReadError;
        }

        return Text;
    }

    public void WriteText(string text)
    {
        LastWriteThreadId = Environment.CurrentManagedThreadId;
        if (WriteError is not null)
        {
            throw WriteError;
        }

        Text = text;
    }
}

internal sealed class FakeProfileDocumentService : IProfileDocumentService
{
    public List<string> RequestedKeys { get; } = [];

    public Func<string, Task<ProfileDocument>>? OnGet { get; set; }

    public Task<ProfileDocument> GetAsync(string profileKey)
    {
        RequestedKeys.Add(profileKey);
        if (OnGet is not null)
        {
            return OnGet(profileKey);
        }

        return Task.FromResult(new ProfileDocument
        {
            Key = profileKey,
            DisplayName = profileKey,
            Content = string.Empty,
        });
    }

    public Task SaveAsync(string profileKey, string content) => Task.CompletedTask;

    public Task ActivateProfileAsync(string profileKey) => Task.CompletedTask;
}

internal sealed class LiveFakeConfigService : IConfigService
{
    public AppConfig Config { get; } = new();

    public List<ConfigPatch> Patches { get; } = [];

    public Func<ConfigPatch, Task<ConfigPatchResult>>? OnPatch { get; set; }

    public ConfigView GetView() => new();

    public Task<ConfigPatchResult> PatchAsync(ConfigPatch patch)
    {
        Patches.Add(patch);
        return OnPatch?.Invoke(patch) ?? Task.FromResult(new ConfigPatchResult());
    }
}

internal sealed class LiveHarness : IDisposable
{
    private readonly ImmediateUiDispatcher _dispatcher = new();

    public LiveHarness(
        bool withMemory = true,
        Func<bool>? supportsCompaction = null,
        IConfigService? configService = null,
        ILlmModelDiscoveryService? modelDiscovery = null,
        ICliProviderDetector? providerDetector = null,
        Func<string, bool>? isPlayerProfilePromptDismissed = null,
        Action<string>? onDismissPlayerProfilePrompt = null,
        bool firstRunHintsDismissed = false,
        Action? onFirstRunHintsDismissed = null,
        SoulStore? soulStore = null)
    {
        Toasts = new ToastService(_dispatcher, timerFactory: (_, _) => new NoopDisposable());
        ViewModel = new LiveViewModel(
            _dispatcher,
            Toasts,
            Orchestrator,
            withMemory ? Memory : null,
            Clipboard,
            () => NavigateNotesCalls++,
            slot => NavigateGearCalls.Add(slot),
            supportsCompaction,
            configService,
            modelDiscovery: modelDiscovery,
            providerDetector: providerDetector,
            isPlayerProfilePromptDismissed: isPlayerProfilePromptDismissed,
            onDismissPlayerProfilePrompt: onDismissPlayerProfilePrompt,
            firstRunHintsDismissed: firstRunHintsDismissed,
            onFirstRunHintsDismissed: onFirstRunHintsDismissed,
            soulStore: soulStore);
    }

    public ToastService Toasts { get; }

    public LiveFakeOrchestrator Orchestrator { get; } = new();

    public LiveFakeMemoryService Memory { get; } = new();

    public LiveFakeClipboard Clipboard { get; } = new();

    public LiveViewModel ViewModel { get; }

    public int NavigateNotesCalls { get; private set; }

    public List<string> NavigateGearCalls { get; } = [];

    public void Dispose()
    {
        Toasts.Dispose();
    }

    private sealed class NoopDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }
}

internal static class LiveTestData
{
    public static HotkeysConfigView Hotkeys() => new()
    {
        PttVision = "F9",
        PttClipboard = "",
        Conversation = "F8",
        PttVoiceOnly = "",
        SnapVision = "CTRL+F9",
        SnapClipboard = "CTRL+F10",
        SaveGear = "CTRL+SHIFT+G",
        StopSpeaking = "CTRL+SHIFT+X",
        ResetMemory = "CTRL+SHIFT+R",
    };

    public static EngineStatus ReadyEngine(string model = "gemini-4-neon-low", string effort = "") => new()
    {
        SttReady = true,
        TtsReady = true,
        LlmReady = true,
        ClientLogReady = true,
        SttModel = "whisper-large-v3-turbo",
        TtsVoice = "af_heart",
        LlmModel = model,
        LlmEffort = effort,
        Device = "cuda",
    };

    public static CompactionState Compaction(string status = "idle", string? lastOutcome = null, string? lastError = null) =>
        new()
        {
            Status = status,
            LastOutcome = lastOutcome,
            LastError = lastError,
            AutoAtTurns = 16,
        };

    public static UiSnapshot Ready() => new()
    {
        State = UiState.Ready,
        ActiveProfile = "poe2",
        Profiles =
        [
            new ProfileSummary
            {
                Key = "poe2",
                DisplayName = "Path of Exile 2",
                PromptFile = "C:/repo/profiles/poe2.md",
                GearFile = "C:/repo/profiles/poe2_gear.md",
            },
        ],
        MaxTurns = 20,
        Hotkeys = Hotkeys(),
        Engine = ReadyEngine(),
        Compaction = Compaction(),
    };

    public static TurnRecord Turn(
        string id = "t1",
        string question = "Is this wand an upgrade?",
        string answer = "Yes, swap it in.",
        PttMode mode = PttMode.Clipboard,
        string status = "done",
        int? totalMs = 1100,
        string? errorMessage = null) => new()
        {
            TurnId = id,
            Question = question,
            Answer = answer,
            Mode = mode,
            Status = status,
            TotalMs = totalMs,
            SttMs = 320,
            TtftMs = 450,
            TtsMs = 800,
            Model = "gemini-4-neon-low",
            ErrorMessage = errorMessage,
            Attachments =
            [
                new AttachmentSummary { Kind = "image", Label = "Screen 1", Detail = "1920x1080" },
            ],
            ToolSteps =
            [
                new ToolStep { Label = "Looking up item", Done = true },
                new ToolStep { Label = "Updating character memory", Done = false },
            ],
        };

    public static MemoryChangeInfo Change(
        int rev,
        string label,
        bool undone = false,
        bool undoable = true) => new()
        {
            Rev = rev,
            Label = label,
            Kind = ChangeKind.Gear,
            Origin = MemoryOrigin.Agent,
            Undoable = undoable,
            Undone = undone,
        };
}

public sealed class LiveViewModelTests
{
    [Fact]
    public void ApplySnapshot_maps_all_seven_design_states()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;

        UiSnapshot starting = LiveTestData.Ready() with
        {
            State = UiState.Starting,
            Detail = "Loading models",
            Engine = new EngineStatus
            {
                ClientLogReady = true,
                SttReady = true,
                TtsReady = false,
                LlmReady = false,
                SttModel = "whisper",
                TtsVoice = "af_heart",
            },
        };
        vm.ApplySnapshot(starting);
        Assert.Equal(UiState.Starting, vm.State);
        Assert.True(vm.ShowStarting);
        Assert.False(vm.ShowWelcome);
        Assert.False(vm.ShowStream);
        Assert.False(vm.IsEmpty);
        Assert.False(vm.IsPttEnabled);
        Assert.Equal("Getting Backseat ready", vm.StartingTitle);
        Assert.Equal("Loading models", vm.StartingDescription);
        Assert.Equal(4, vm.WarmupRows.Count);
        Assert.Equal("Ready", vm.WarmupRows[0].StatusText);
        Assert.Equal("Ready", vm.WarmupRows[1].StatusText);
        Assert.Equal("Loading", vm.WarmupRows[2].StatusText);
        Assert.Equal("Waiting", vm.WarmupRows[3].StatusText);
        Assert.Equal("af_heart", vm.WarmupRows[2].Detail);
        Assert.Equal("Warming up agy session", vm.WarmupRows[3].Detail);

        UiSnapshot readyEmpty = LiveTestData.Ready();
        vm.ApplySnapshot(readyEmpty);
        Assert.Equal(UiState.Ready, vm.State);
        Assert.True(vm.IsEmpty);
        Assert.True(vm.ShowWelcome);
        Assert.False(vm.ShowStream);
        Assert.True(vm.IsPttEnabled);
        Assert.Equal("F9", vm.VisionKey);
        Assert.Equal(string.Empty, vm.ClipboardKey);
        Assert.False(vm.HasClipboardKey);
        Assert.Equal(string.Empty, vm.VoiceOnlyKey);
        Assert.Equal("F8", vm.ConversationKey);
        Assert.False(vm.IsConversationActive);
        Assert.False(vm.IsVoiceOnlyHintVisible);

        UiSnapshot listening = readyEmpty with
        {
            State = UiState.Listening,
            Mode = PttMode.Clipboard,
            Hotkeys = LiveTestData.Hotkeys() with { PttClipboard = "F10" },
            MicLevel = 0.5,
            RecordingElapsedS = 65,
        };
        vm.ApplySnapshot(listening);
        Assert.True(vm.IsListening);
        Assert.False(vm.ShowWelcome);
        Assert.True(vm.ShowStream);
        Assert.True(vm.IsEmpty);
        Assert.Equal("Listening · 1:05", vm.StatusHeadline);
        Assert.Equal("Release to send", vm.StatusDetail);
        var pendingListening = Assert.IsType<TurnItemViewModel>(vm.StreamItems[^1]);
        Assert.True(pendingListening.IsListening);
        Assert.True(pendingListening.IsPending);
        Assert.Equal("Holding F10 with item", pendingListening.ModeMetaText);
        Assert.Equal("IconClipboard", pendingListening.ModeInfo.Icon);
        Assert.Equal(0.5, pendingListening.MicLevel);
        Assert.Equal("1:05", pendingListening.RecordingElapsedText);

        UiSnapshot thinking = readyEmpty with { State = UiState.Thinking, Detail = "Searching" };
        vm.ApplySnapshot(thinking);
        Assert.True(vm.IsThinking);
        Assert.Equal("Thinking...", vm.StatusHeadline);
        Assert.Equal("Searching", vm.StatusDetail);
        var pendingThinking = Assert.IsType<TurnItemViewModel>(vm.StreamItems[^1]);
        Assert.True(pendingThinking.IsThinking);
        Assert.Equal("Thinking...", pendingThinking.PlaceholderText);

        UiSnapshot speaking = readyEmpty with { State = UiState.Speaking };
        vm.ApplySnapshot(speaking);
        Assert.True(vm.IsSpeaking);
        Assert.Equal("Speaking", vm.StatusHeadline);
        Assert.Equal("Answer playing", vm.StatusDetail);
        var pendingSpeaking = Assert.IsType<TurnItemViewModel>(vm.StreamItems[^1]);
        Assert.True(pendingSpeaking.IsSpeaking);
        Assert.True(pendingSpeaking.IsStreaming);
        Assert.True(pendingSpeaking.StopSpeakingVisible);

        UiSnapshot error = readyEmpty with
        {
            State = UiState.Error,
            Error = new UiErrorInfo
            {
                Code = "agy_signed_out",
                Title = "agy signed out",
                Message = "Sign in again",
                Hint = "Run agy login",
                Recoverable = true,
            },
        };
        vm.ApplySnapshot(error);
        Assert.True(vm.IsErrorState);
        Assert.True(vm.HasError);
        Assert.NotNull(vm.ErrorCard);
        Assert.Equal("agy signed out", vm.ErrorCard!.Title);
        Assert.Equal("Sign in again", vm.ErrorCard.Message);
        Assert.Equal("Run agy login", vm.ErrorCard.Hint);
        Assert.False(vm.IsEmpty);
        Assert.Contains(vm.StreamItems, item => ReferenceEquals(item, vm.ErrorCard));
        Assert.Equal("Error", vm.StatusHeadline);
        Assert.Equal("agy signed out", vm.StatusDetail);

        UiSnapshot errorNoTitle = readyEmpty with
        {
            State = UiState.Error,
            Error = new UiErrorInfo { Code = "x", Title = "", Message = "Boom" },
        };
        vm.ApplySnapshot(errorNoTitle);
        Assert.Equal("Something went wrong", vm.ErrorCard!.Title);
    }

    [Fact]
    public void Header_counter_tooltip_and_compact_gating_follow_matrix()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;

        UiSnapshot oneTurn = LiveTestData.Ready() with
        {
            TurnCount = 1,
            Turns = [LiveTestData.Turn()],
        };
        vm.ApplySnapshot(oneTurn);
        Assert.False(vm.CanCompact);
        Assert.Equal("Nothing to compact yet", vm.CompactTooltip);
        Assert.Equal("1 / 20 turns", vm.TurnCounterText);
        Assert.Equal("Compacts automatically after 16 turns", vm.TurnCounterTooltip);
        Assert.False(vm.CompactCommand.CanExecute(null));
        Assert.Equal("Path of Exile 2 · gemini-4-neon-low", vm.HeaderSubtitle);
        Assert.True(vm.HasHeaderSubtitle);

        UiSnapshot twoTurns = oneTurn with
        {
            TurnCount = 2,
            Turns = [LiveTestData.Turn(), LiveTestData.Turn("t2")],
        };
        vm.ApplySnapshot(twoTurns);
        Assert.True(vm.CanCompact);
        Assert.Equal("Summarize this chat and continue in a fresh session", vm.CompactTooltip);
        Assert.True(vm.CompactCommand.CanExecute(null));

        foreach (UiState state in new[] { UiState.Listening, UiState.Thinking, UiState.Speaking })
        {
            vm.ApplySnapshot(twoTurns with { State = state });
            Assert.False(vm.CanCompact);
            Assert.Equal("Available when Backseat is ready", vm.CompactTooltip);
        }

        vm.ApplySnapshot(twoTurns with { State = UiState.Starting });
        Assert.False(vm.CanCompact);
        Assert.Equal("Available once Backseat has started", vm.CompactTooltip);

        vm.ApplySnapshot(twoTurns with
        {
            State = UiState.Error,
            Error = new UiErrorInfo { Title = "Broken", Message = "Nope" },
        });
        Assert.False(vm.CanCompact);
        Assert.Equal(
            "A broken session cannot summarize itself. Use Reset session in the error card.",
            vm.CompactTooltip);

        vm.ApplySnapshot(twoTurns with
        {
            Compaction = LiveTestData.Compaction(status: "running"),
        });
        Assert.False(vm.CanCompact);
        Assert.True(vm.IsCompacting);
        Assert.Equal("Compacting chat", vm.CompactTooltip);
        Assert.Equal("Compacting chat", vm.HeaderSubtitle);

        vm.ApplySnapshot(twoTurns with
        {
            TurnCount = 0,
            Compaction = new CompactionState { Status = "idle", AutoAtTurns = 0 },
        });
        Assert.Equal("0 / 20 turns", vm.TurnCounterText);
        Assert.Equal("Chat memory resets after 20 turns", vm.TurnCounterTooltip);

        using var unsupported = new LiveHarness(supportsCompaction: () => false);
        unsupported.ViewModel.ApplySnapshot(twoTurns);
        Assert.False(unsupported.ViewModel.IsCompactionSupported);
        Assert.False(unsupported.ViewModel.CanCompact);
        Assert.Equal("Compaction is unavailable", unsupported.ViewModel.CompactTooltip);

        vm.ApplySnapshot(new UiSnapshot { State = UiState.Ready });
        Assert.Equal(string.Empty, vm.HeaderSubtitle);
        Assert.False(vm.HasHeaderSubtitle);
    }

    [Fact]
    public void Header_subtitle_formats_provider_model_and_prefers_compacting_chat()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Engine = LiveTestData.ReadyEngine("sonnet", "low") with { LlmProvider = "claude" },
        });
        Assert.Equal("Path of Exile 2 \u00b7 claude/sonnet", vm.HeaderSubtitle);
        Assert.True(vm.HasHeaderSubtitle);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Engine = LiveTestData.ReadyEngine("opencode-go/deepseek-v4.1-flash", "low") with { LlmProvider = "pi" },
        });
        Assert.Equal("Path of Exile 2 \u00b7 pi/opencode-go/deepseek-v4.1-flash", vm.HeaderSubtitle);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Engine = LiveTestData.ReadyEngine("", "") with { LlmProvider = "codex" },
        });
        Assert.Equal("Path of Exile 2 \u00b7 codex", vm.HeaderSubtitle);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Engine = LiveTestData.ReadyEngine("", "") with { LlmProvider = "agy" },
        });
        Assert.Equal("Path of Exile 2", vm.HeaderSubtitle);

        UiSnapshot compacting = LiveTestData.Ready() with
        {
            Engine = LiveTestData.ReadyEngine("sonnet", "low") with { LlmProvider = "claude" },
            Compaction = LiveTestData.Compaction(status: "running"),
        };
        vm.ApplySnapshot(compacting);
        Assert.Equal("Compacting chat", vm.HeaderSubtitle);
        Assert.True(vm.HasHeaderSubtitle);

        vm.ApplySnapshot(compacting with
        {
            Compaction = LiveTestData.Compaction(status: "idle"),
        });
        Assert.Equal("Path of Exile 2 \u00b7 claude/sonnet", vm.HeaderSubtitle);
    }

    [Fact]
    public void Warmup_fallback_detail_names_non_agy_provider_and_keeps_agy_default()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;

        UiSnapshot starting = LiveTestData.Ready() with
        {
            State = UiState.Starting,
            Engine = new EngineStatus
            {
                ClientLogReady = true,
                SttReady = true,
                TtsReady = true,
                LlmReady = false,
                LlmProvider = "claude",
                LlmModel = "",
                SttModel = "whisper",
                TtsVoice = "af_heart",
            },
        };
        vm.ApplySnapshot(starting);

        Assert.Equal(4, vm.WarmupRows.Count);
        Assert.Equal("Warming up claude session", vm.WarmupRows[3].Detail);
        Assert.Equal("Backseat model", vm.WarmupRows[3].Label);

        vm.ApplySnapshot(starting with
        {
            Engine = starting.Engine! with { LlmProvider = "pi" },
        });
        Assert.Equal("Warming up pi session", vm.WarmupRows[3].Detail);

        vm.ApplySnapshot(starting with
        {
            Engine = starting.Engine! with { LlmProvider = "agy" },
        });
        Assert.Equal("Warming up agy session", vm.WarmupRows[3].Detail);

        vm.ApplySnapshot(starting with
        {
            Engine = starting.Engine! with { LlmProvider = "" },
        });
        Assert.Equal("Warming up agy session", vm.WarmupRows[3].Detail);
    }

    [Fact]
    public async Task CompactCommand_calls_orchestrator_and_reports_errors()
    {
        using var harness = new LiveHarness();
        UiSnapshot twoTurns = LiveTestData.Ready() with
        {
            TurnCount = 2,
            Turns = [LiveTestData.Turn(), LiveTestData.Turn("t2")],
        };
        harness.ViewModel.ApplySnapshot(twoTurns);

        await ((AsyncRelayCommand)harness.ViewModel.CompactCommand).ExecuteAsync();
        Assert.Single(harness.Orchestrator.CompactionRequests);
        Assert.Equal((CompactionReason.Manual, "now"), harness.Orchestrator.CompactionRequests[0]);

        harness.Orchestrator.OnCompact = (_, _) => Task.FromException<string>(new InvalidOperationException("session is busy"));
        await ((AsyncRelayCommand)harness.ViewModel.CompactCommand).ExecuteAsync();
        Assert.Equal(2, harness.Orchestrator.CompactionRequests.Count);
        ToastItem toast = Assert.Single(harness.Toasts.Toasts);
        Assert.Equal("Could not compact chat: session is busy", toast.Message);
        Assert.Equal(ToastKind.Error, toast.Kind);
    }

    [Fact]
    public async Task CompactCommand_guards_while_request_is_in_flight()
    {
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var harness = new LiveHarness();
        UiSnapshot twoTurns = LiveTestData.Ready() with
        {
            TurnCount = 2,
            Turns = [LiveTestData.Turn(), LiveTestData.Turn("t2")],
        };
        harness.ViewModel.ApplySnapshot(twoTurns);
        harness.Orchestrator.OnCompact = (_, _) => gate.Task;

        Task first = ((AsyncRelayCommand)harness.ViewModel.CompactCommand).ExecuteAsync();
        Assert.False(harness.ViewModel.CanCompact);
        Assert.False(harness.ViewModel.CompactCommand.CanExecute(null));
        await ((AsyncRelayCommand)harness.ViewModel.CompactCommand).ExecuteAsync();
        Assert.Single(harness.Orchestrator.CompactionRequests);

        gate.SetResult("started");
        await first;
        Assert.True(harness.ViewModel.CanCompact);
    }

    [Fact]
    public async Task ResetSession_clears_compaction_turns_markers_staging_and_notifies()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        UiSnapshot failed = LiveTestData.Ready() with
        {
            TurnCount = 2,
            Turns = [LiveTestData.Turn()],
            Compaction = LiveTestData.Compaction(status: "failed", lastOutcome: "failed", lastError: "bad json"),
            CompactionMarkers = [new CompactionMarker { AfterTurnId = "t1", Reason = "manual" }],
            Staging = new StagingState
            {
                Images = [new StagedItemInfo { Id = "img1", Kind = "image", Label = "Shot", TtlRemainingS = 30 }],
            },
            Error = new UiErrorInfo { Title = "Broken", Message = "Nope" },
        };
        vm.ApplySnapshot(failed);
        Assert.True(vm.IsCompactionFailed);
        Assert.NotEmpty(vm.Markers);
        Assert.Single(vm.Staging.Items);

        await ((AsyncRelayCommand)vm.ResetSessionCommand).ExecuteAsync();

        Assert.Equal(1, harness.Orchestrator.ResetCalls);
        Assert.Empty(vm.Turns);
        Assert.Empty(vm.Markers);
        Assert.Empty(vm.Staging.Items);
        Assert.Empty(vm.StreamItems);
        Assert.Null(vm.ErrorCard);
        Assert.False(vm.HasCompactionNotice);
        Assert.False(vm.IsCompactionFailed);
        Assert.False(vm.IsCompactionCancelled);
        Assert.Equal("idle", vm.CompactionState.Status);
        Assert.Equal(UiState.Ready, vm.State);
        Assert.Equal(0, vm.TurnCount);
        Assert.True(vm.IsEmpty);
        Assert.True(vm.ShowWelcome);
        Assert.False(vm.CanCompact);
        ToastItem toast = Assert.Single(harness.Toasts.Toasts);
        Assert.Equal("Started a new chat", toast.Message);
        Assert.Equal(ToastKind.Success, toast.Kind);
    }

    [Fact]
    public void Turn_mapping_populates_attachments_toolsteps_timings_and_chips()
    {
        using var harness = new LiveHarness();
        TurnRecord record = LiveTestData.Turn() with
        {
            MemoryChanges =
            [
                LiveTestData.Change(1, "Change 1"),
                LiveTestData.Change(2, "Change 2"),
                LiveTestData.Change(3, "Change 3"),
                LiveTestData.Change(4, "Change 4"),
            ],
        };
        harness.ViewModel.ApplySnapshot(LiveTestData.Ready() with
        {
            Hotkeys = LiveTestData.Hotkeys() with { PttClipboard = "F10" },
            TurnCount = 1,
            Turns = [record],
        });

        TurnItemViewModel turn = Assert.Single(harness.ViewModel.Turns);
        Assert.Equal("t1", turn.TurnId);
        Assert.Equal("Is this wand an upgrade?", turn.Question);
        Assert.Equal("Yes, swap it in.", turn.Answer);
        Assert.Equal("Is this wand an upgrade?", turn.QuestionDisplay);
        Assert.Equal(PttMode.Clipboard, turn.Mode);
        Assert.Equal("F10", turn.ModeInfo.Key);
        Assert.Equal("item", turn.ModeInfo.Word);
        Assert.Equal("IconClipboard", turn.ModeInfo.Icon);
        Assert.Equal("Held F10 with item", turn.ModeMetaText);
        Assert.Equal("1.1s", turn.TotalSecondsText);
        Assert.Equal("1.1s · Gemini Neon (Low)", turn.MetaText);
        Assert.Equal("stt 320 ms · ttft 450 ms · tts 800 ms · total 1.1s", turn.MetaTooltip);
        Assert.Contains("stt 320 ms", turn.TimingsText);
        Assert.Contains("ttft 450 ms", turn.TimingsText);
        Assert.Contains("tts 800 ms", turn.TimingsText);
        Assert.Contains("total 1.1s", turn.TimingsText);
        Assert.True(turn.HasDetailedTimings);
        Assert.True(turn.IsDone);
        Assert.True(turn.CanCopy);
        Assert.True(turn.AnswerVisible);
        Assert.False(turn.IsError);

        AttachmentViewModel attachment = Assert.Single(turn.Attachments);
        Assert.Equal("IconScreen", attachment.Icon);
        Assert.Equal("Screen 1", attachment.Label);
        Assert.Equal("1920x1080", attachment.DetailDisplay);

        Assert.Equal(2, turn.ToolSteps.Count);
        Assert.Equal("Completed", turn.ToolSteps[0].StatusText);
        Assert.True(turn.ToolSteps[0].Done);
        Assert.Equal("Waiting", turn.ToolSteps[1].StatusText);

        Assert.Equal(4, turn.MemoryChanges.Count);
        Assert.Equal(3, turn.VisibleMemoryChanges.Count);
        Assert.True(turn.HasMoreChips);
        Assert.True(turn.ChipsOverflow);
        Assert.Equal(1, turn.HiddenChipCount);
        Assert.Equal("+1 more", turn.MoreChipsLabel);

        turn.ToggleChipsCommand.Execute(null);
        Assert.False(turn.ChipsOverflow);
        Assert.Equal(4, turn.VisibleMemoryChanges.Count);
        Assert.Equal("Show less", turn.MoreChipsLabel);

        turn.ToggleChipsCommand.Execute(null);
        Assert.Equal(3, turn.VisibleMemoryChanges.Count);
        Assert.Equal("+1 more", turn.MoreChipsLabel);
    }

    [Fact]
    public void Turn_streaming_and_error_flags_follow_last_turn_and_state()
    {
        using var harness = new LiveHarness();
        var first = LiveTestData.Turn("t1", status: "thinking", answer: "");
        var second = LiveTestData.Turn("t2", status: "speaking", answer: "");
        harness.ViewModel.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Speaking,
            TurnCount = 2,
            Turns = [first, second],
        });

        Assert.False(harness.ViewModel.Turns[0].IsStreaming);
        Assert.True(harness.ViewModel.Turns[1].IsStreaming);
        Assert.True(harness.ViewModel.Turns[1].StopSpeakingVisible);
        Assert.Equal("Speaking...", harness.ViewModel.Turns[1].PlaceholderText);

        harness.ViewModel.ApplySnapshot(LiveTestData.Ready() with
        {
            TurnCount = 1,
            Turns =
            [
                LiveTestData.Turn(
                    status: "error",
                    answer: "",
                    errorMessage: "The model did not answer."),
            ],
        });
        TurnItemViewModel failed = Assert.Single(harness.ViewModel.Turns);
        Assert.True(failed.IsError);
        Assert.True(failed.HasErrorMessage);
        Assert.Equal("The model did not answer.", failed.ErrorMessageDisplay);
        Assert.False(failed.IsStreaming);
    }

    [Fact]
    public void Failed_turn_exposes_can_retry_only_when_failed_and_has_content()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        TurnRecord failedRecord = LiveTestData.Turn(
            "t1",
            answer: "",
            status: "error",
            errorMessage: "Quota reached.");
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Error,
            Turns = [failedRecord],
            Error = new UiErrorInfo
            {
                Code = "turn_failed",
                Title = "Backseat could not respond",
                Message = "Quota reached.",
            },
        });

        TurnItemViewModel failed = Assert.Single(vm.Turns);
        Assert.True(failed.IsFailed);
        Assert.True(failed.HasError);
        Assert.True(failed.HasRetryableContent);
        Assert.True(failed.CanRetry);
        Assert.True(failed.RetryCommand.CanExecute(null));

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Turns = [LiveTestData.Turn("t2")],
        });
        TurnItemViewModel answered = Assert.Single(vm.Turns);
        Assert.False(answered.IsFailed);
        Assert.False(answered.CanRetry);
        Assert.False(answered.RetryCommand.CanExecute(null));

        TurnRecord emptyFailed = LiveTestData.Turn(
            "t3",
            question: "",
            answer: "",
            status: "error") with
        {
            Attachments = [],
        };
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Error,
            Turns = [emptyFailed],
            Error = new UiErrorInfo { Title = "Backseat could not respond", Message = "Quota reached." },
        });
        TurnItemViewModel empty = Assert.Single(vm.Turns);
        Assert.True(empty.IsFailed);
        Assert.False(empty.HasRetryableContent);
        Assert.False(empty.CanRetry);
        Assert.False(empty.RetryCommand.CanExecute(null));
    }

    [Fact]
    public async Task Attachment_only_restored_failed_turn_does_not_offer_retry_or_show_busy_toast()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        TurnRecord restored = LiveTestData.Turn(
            "t1",
            question: "",
            answer: "",
            status: "error",
            errorMessage: "Quota reached.") with
        {
            Attachments =
            [
                new AttachmentSummary { Kind = "image", Label = "Screenshot 1", Detail = "1280x720" },
                new AttachmentSummary { Kind = "clipboard", Label = "Item Class: Helmets", Detail = "142 chars" },
            ],
        };
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Error,
            Turns = [restored],
            Error = new UiErrorInfo { Title = "Backseat could not respond", Message = "Quota reached." },
        });

        TurnItemViewModel failed = Assert.Single(vm.Turns);
        Assert.True(failed.IsFailed);
        Assert.False(failed.HasRetryableContent);
        Assert.False(failed.CanRetry);
        Assert.False(failed.RetryCommand.CanExecute(null));

        failed.RetryCommand.Execute(null);
        await vm.RetryTurnAsync("t1");
        Assert.Empty(harness.Orchestrator.RetryCalls);
        Assert.Empty(harness.Toasts.Toasts);
    }

    [Fact]
    public async Task Can_retry_flips_false_while_busy_or_sending_and_returns_true_when_idle()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        TurnRecord failedRecord = LiveTestData.Turn(
            "t1",
            answer: "",
            status: "error",
            errorMessage: "Quota reached.");
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Error,
            Turns = [failedRecord],
            Error = new UiErrorInfo { Title = "Backseat could not respond", Message = "Quota reached." },
        });
        TurnItemViewModel failed = Assert.Single(vm.Turns);
        Assert.True(failed.CanRetry);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Thinking,
            Turns =
            [
                failedRecord,
                LiveTestData.Turn("t2", question: "another", answer: "", status: "thinking"),
            ],
        });
        Assert.False(failed.CanRetry);
        Assert.False(failed.RetryCommand.CanExecute(null));

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Ready,
            Turns = [failedRecord],
        });
        Assert.True(failed.CanRetry);
        Assert.True(failed.RetryCommand.CanExecute(null));

        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Orchestrator.OnRetry = _ => gate.Task;
        Task retry = vm.RetryTurnAsync("t1");
        Assert.True(vm.IsSending);
        Assert.False(failed.CanRetry);
        Assert.False(failed.RetryCommand.CanExecute(null));

        gate.SetResult(true);
        await retry;
        Assert.False(vm.IsSending);
        Assert.True(failed.CanRetry);
        Assert.True(failed.RetryCommand.CanExecute(null));
        Assert.Single(harness.Orchestrator.RetryCalls);
    }

    [Theory]
    [InlineData("Network error connecting to quota service.")]
    [InlineData("Authentication failed.")]
    [InlineData("Model timed out.")]
    [InlineData("Connection reset by peer.")]
    public void Ordinary_errors_stay_on_reset_session_recovery_even_when_they_mention_quota(string message)
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Error,
            Turns =
            [
                LiveTestData.Turn("t1", answer: "", status: "error", errorMessage: message),
            ],
            Error = new UiErrorInfo
            {
                Code = "turn_failed",
                Message = message,
                Hint = "Check agy auth or retry your question.",
            },
        });

        Assert.False(ErrorCardViewModel.IsProviderLimit(message));
        Assert.NotNull(vm.ErrorCard);
        Assert.Equal("Reset session", vm.ErrorCard!.ActionLabel);
        Assert.Same(vm.ResetSessionCommand, vm.ErrorCard.ResetCommand);
        Assert.Equal("Check agy auth or retry your question.", vm.ErrorCard.Hint);
        TurnItemViewModel turn = Assert.Single(vm.Turns);
        Assert.False(turn.ShowSwitchProvider);
        Assert.True(turn.CanRetry);
    }

    [Fact]
    public void Failed_turn_inline_error_is_hidden_only_while_the_error_banner_shows_the_same_message()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        const string message =
            "Failed to launch codex ('C:\\Tools\\codex.EXE'): The filename or extension is too long.";
        TurnRecord failed = LiveTestData.Turn(
            "t-codex",
            answer: "",
            status: "error",
            errorMessage: message);
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Error,
            Turns = [failed],
            Error = new UiErrorInfo
            {
                Code = "turn_failed",
                Title = "Backseat could not respond",
                Message = message,
                Hint = LlmRecoveryHints.ForTurnFailure("codex"),
            },
        });

        Assert.NotNull(vm.ErrorCard);
        Assert.Equal(message, vm.ErrorCard!.Message);
        TurnItemViewModel turn = Assert.Single(vm.Turns);
        Assert.True(turn.IsError);
        Assert.False(turn.HasErrorMessage);
        Assert.Equal(message, turn.ErrorMessageDisplay);
        Assert.True(turn.HasError);
        Assert.True(turn.CanRetry);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Error,
            Turns = [failed],
            Error = new UiErrorInfo
            {
                Code = "turn_failed",
                Title = "Backseat could not respond",
                Message = "Quota reached.",
            },
        });

        Assert.NotNull(vm.ErrorCard);
        Assert.Equal("Quota reached.", vm.ErrorCard!.Message);
        Assert.True(turn.HasErrorMessage);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Ready,
            Turns = [failed],
        });

        Assert.Null(vm.ErrorCard);
        Assert.True(turn.HasErrorMessage);
    }

    [Theory]
    [InlineData("Individual quota reached. Please upgrade your subscription to increase your limits. Resets in 2h12m54s.")]
    [InlineData("You've reached Google Gemini's free daily limit. Resets in 2h12m54s.")]
    [InlineData("You've reached OpenRouter's quota limit. Try again later.")]
    [InlineData("Rate limit exceeded")]
    [InlineData("Daily limit reached")]
    [InlineData("Quota exceeded for the current model. Switch models or try again shortly.")]
    [InlineData("HTTP 429 Too Many Requests")]
    [InlineData("Status 429 while contacting the provider")]
    [InlineData("Request failed with insufficient_quota")]
    [InlineData("resource_exhausted")]
    public void Genuine_quota_and_rate_limit_messages_route_to_switch_provider_and_preserve_retry(
        string message)
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        var attachments = new AttachmentSummary[]
        {
            new() { Kind = "image", Label = "Screenshot 1", Detail = "1920x1080" },
            new() { Kind = "clipboard", Label = "Brimstone Weaver", Detail = "Rare Wand" },
        };
        TurnRecord failed = LiveTestData.Turn(
            "t-limit",
            question: "Is this wand an upgrade?",
            answer: "",
            status: "error",
            errorMessage: message) with
        {
            Attachments = attachments,
        };
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Error,
            TurnCount = 1,
            Turns = [failed],
            Error = new UiErrorInfo
            {
                Code = "turn_failed",
                Title = "Backseat could not respond",
                Message = message,
                Hint = "Check agy auth or retry your question.",
            },
        });

        Assert.True(ErrorCardViewModel.IsProviderLimit(message));
        Assert.Null(vm.ErrorCard);
        TurnItemViewModel turn = Assert.Single(vm.Turns);
        Assert.True(turn.IsFailed);
        Assert.True(turn.ShowSwitchProvider);
        Assert.True(turn.CanRetry);
        Assert.True(turn.RetryCommand.CanExecute(null));
        Assert.Equal(2, turn.Attachments.Count);
        Assert.Equal(message, turn.ErrorMessageDisplay);
    }

    [Fact]
    public void Explicit_provider_limit_error_code_routes_to_switch_provider_without_hint()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Error,
            Error = new UiErrorInfo
            {
                Code = "quota_exhausted",
                Message = "Request could not be completed.",
                Hint = "Check agy auth or retry your question.",
            },
        });

        Assert.True(ErrorCardViewModel.IsProviderLimit("Request could not be completed.", "quota_exhausted"));
        Assert.False(ErrorCardViewModel.IsProviderLimit("Network error connecting to quota service.", "network"));
        Assert.NotNull(vm.ErrorCard);
        Assert.Equal("Switch provider", vm.ErrorCard!.ActionLabel);
        Assert.False(vm.ErrorCard.HasHint);
        Assert.NotNull(vm.ErrorCard.ResetCommand);
        vm.ErrorCard.ResetCommand!.Execute(null);
        Assert.True(vm.IsCompanionOpen);
        Assert.True(vm.Companion.IsSessionSubView);
    }

    [Fact]
    public async Task RetryCommand_dispatches_exact_prompt_attachments_and_mode_to_orchestrator()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        var attachments = new AttachmentSummary[]
        {
            new() { Kind = "image", Label = "Screenshot 1", Detail = "1920x1080" },
            new() { Kind = "clipboard", Label = "Item Class: Helmets", Detail = "142 chars" },
        };
        TurnRecord failedRecord = LiveTestData.Turn(
            "t9",
            question: "Useless, right?",
            answer: "",
            mode: PttMode.Clipboard,
            status: "error",
            errorMessage: "Quota reached.") with
        {
            Attachments = attachments,
        };
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Error,
            Turns = [failedRecord],
            Error = new UiErrorInfo { Title = "Backseat could not respond", Message = "Quota reached." },
        });
        TurnItemViewModel failed = Assert.Single(vm.Turns);
        Assert.True(failed.CanRetry);

        failed.RetryCommand.Execute(null);
        await WaitUntilAsync(
            () => harness.Orchestrator.RetryCalls.Count == 1,
            "retry command did not reach the orchestrator");

        RetryTurnRequest request = Assert.Single(harness.Orchestrator.RetryCalls);
        Assert.Equal("t9", request.TurnId);
        Assert.Equal("Useless, right?", request.Prompt);
        Assert.Equal(PttMode.Clipboard, request.Mode);
        Assert.True(request.SpeakReply);
        Assert.Equal(2, request.Attachments.Count);
        Assert.Equal("image", request.Attachments[0].Kind);
        Assert.Equal("Screenshot 1", request.Attachments[0].Label);
        Assert.Equal("1920x1080", request.Attachments[0].Detail);
        Assert.Equal("clipboard", request.Attachments[1].Kind);
        Assert.Equal("Item Class: Helmets", request.Attachments[1].Label);
        Assert.Equal("142 chars", request.Attachments[1].Detail);
        Assert.Empty(harness.Orchestrator.SubmitTextCalls);
    }

    [Fact]
    public async Task Profile_switch_and_reset_clear_stale_failed_turn_retry_state()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        TurnRecord failedRecord = LiveTestData.Turn(
            "t1",
            answer: "",
            status: "error",
            errorMessage: "Quota reached.");
        UiSnapshot failedSnapshot = LiveTestData.Ready() with
        {
            State = UiState.Error,
            Turns = [failedRecord],
            Error = new UiErrorInfo { Title = "Backseat could not respond", Message = "Quota reached." },
        };
        vm.ApplySnapshot(failedSnapshot);
        TurnItemViewModel failed = Assert.Single(vm.Turns);
        Assert.True(failed.CanRetry);

        failed.RetryCommand.Execute(null);
        await WaitUntilAsync(
            () => harness.Orchestrator.RetryCalls.Count == 1,
            "initial retry command did not reach the orchestrator");

        await ((AsyncRelayCommand)vm.ResetSessionCommand).ExecuteAsync();
        Assert.Empty(vm.Turns);
        Assert.False(failed.CanRetry);
        Assert.False(failed.RetryCommand.CanExecute(null));
        failed.RetryCommand.Execute(null);
        Assert.Single(harness.Orchestrator.RetryCalls);

        vm.ApplySnapshot(failedSnapshot);
        TurnItemViewModel failedAgain = Assert.Single(vm.Turns);
        Assert.True(failedAgain.CanRetry);

        UiSnapshot switchedProfile = LiveTestData.Ready() with
        {
            ActiveProfile = "general",
            State = UiState.Ready,
            Profiles =
            [
                new ProfileSummary { Key = "general", DisplayName = "General Gaming" },
            ],
        };
        vm.ApplySnapshot(switchedProfile);
        Assert.Empty(vm.Turns);
        Assert.False(failedAgain.CanRetry);
        Assert.False(failedAgain.RetryCommand.CanExecute(null));
        failedAgain.RetryCommand.Execute(null);
        Assert.Single(harness.Orchestrator.RetryCalls);
    }

    [Fact]
    public void UndoChange_invokes_memory_service_marks_chip_and_guards_pending_rev()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        TurnRecord turnRecord = LiveTestData.Turn() with
        {
            MemoryChanges =
            [
                LiveTestData.Change(5, "Updated Weapon -> Brimstone Weaver"),
                LiveTestData.Change(6, "Saved 4 skills", undoable: false),
            ],
        };
        vm.ApplySnapshot(LiveTestData.Ready() with { TurnCount = 1, Turns = [turnRecord] });

        TurnItemViewModel turn = Assert.Single(vm.Turns);
        MemoryChipViewModel chip = turn.MemoryChanges[0];
        Assert.True(chip.CanUndo);
        Assert.Equal("Undo: Updated Weapon -> Brimstone Weaver", chip.UndoAutomationName);
        Assert.False(turn.MemoryChanges[1].CanUndo);

        bool reentered = false;
        harness.Memory.OnUndo = (profile, rev, origin) =>
        {
            reentered = true;
            Assert.Equal("poe2", profile);
            Assert.Equal(5, rev);
            Assert.Equal(MemoryOrigin.Ui, origin);
            Assert.True(chip.UndoPending);
            Assert.False(chip.CanUndo);
            vm.UndoChangeCommand.Execute(5);
            return new ApplyResult { Rev = 5, Summary = "Undid change", Changes = [] };
        };

        vm.UndoChangeCommand.Execute(5);

        Assert.True(reentered);
        Assert.Single(harness.Memory.UndoRequests);
        Assert.True(chip.Undone);
        Assert.False(chip.UndoPending);
        Assert.False(chip.CanUndo);
        ToastItem toast = Assert.Single(harness.Toasts.Toasts);
        Assert.Equal("Undid change", toast.Message);
        Assert.Equal(ToastKind.Success, toast.Kind);
    }

    [Fact]
    public void Soul_chip_attaches_undoes_and_never_collides_with_memory_rev_1()
    {
        string root = Path.Combine(Path.GetTempPath(), "backseat-live-soul-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var soulStore = new SoulStore(Path.Combine(root, "SOUL.md"));
            soulStore.EnsureSeeded();
            string initialSoul = soulStore.Read().Content;

            using var harness = new LiveHarness(soulStore: soulStore);
            LiveViewModel vm = harness.ViewModel;
            TurnRecord turnRecord = LiveTestData.Turn("t1") with
            {
                MemoryChanges =
                [
                    new MemoryChangeInfo
                    {
                        Kind = ChangeKind.Notes,
                        Label = "Saved note",
                        Rev = 1,
                        Origin = MemoryOrigin.Agent,
                        Undoable = true,
                        Undone = false,
                    },
                ],
            };
            vm.ApplySnapshot(LiveTestData.Ready() with { TurnCount = 1, Turns = [turnRecord] });

            SoulUpdateResult applied = soulStore.ApplyStructuredUpdate(
                new SoulUpdateRequest { Tone = "dry_tactical" },
                MemoryOrigin.Agent,
                "t1");
            Assert.Equal(1, applied.SoulRev);
            var soulChange = new MemoryChangeInfo
            {
                Kind = ChangeKind.Soul,
                Label = applied.Summary,
                Rev = applied.SoulRev,
                Origin = MemoryOrigin.Agent,
                Undoable = true,
                Undone = false,
            };
            var soulEvt = new UiSoulUpdatedEvent(applied.Document.Content, soulChange, "t1");
            vm.ApplySoulUpdated(soulEvt);
            // Duplicate event with same (Kind, Rev) is ignored.
            vm.ApplySoulUpdated(soulEvt);

            TurnItemViewModel turn = Assert.Single(vm.Turns);
            Assert.Equal(2, turn.MemoryChanges.Count);
            MemoryChipViewModel memoryChip = turn.MemoryChanges[0];
            MemoryChipViewModel soulChip = turn.MemoryChanges[1];
            Assert.Equal(ChangeKind.Notes, memoryChip.Kind);
            Assert.Equal(1, memoryChip.Rev);
            Assert.Equal(ChangeKind.Soul, soulChip.Kind);
            Assert.Equal(1, soulChip.Rev);
            Assert.True(memoryChip.CanUndo);
            Assert.True(soulChip.CanUndo);

            // Re-entrancy guard: calling UndoSoulChange(1) inside SoulUpdated must not double-undo.
            int undoNotifications = 0;
            bool reenteredSoulUndo = false;
            soulStore.SoulUpdated += evt =>
            {
                if (evt.Change.Undoes == 1)
                {
                    undoNotifications++;
                    Assert.True(soulChip.UndoPending);
                    Assert.False(memoryChip.UndoPending);
                    Assert.False(soulChip.CanUndo);
                    Assert.True(memoryChip.CanUndo);
                    vm.UndoSoulChange(1);
                    reenteredSoulUndo = true;
                }
            };

            // Clicking the Soul chip UndoCommand routes to SoulStore.Undo(1) and leaves Memory rev 1 untouched.
            soulChip.UndoCommand.Execute(null);

            Assert.True(reenteredSoulUndo);
            Assert.Equal(1, undoNotifications);
            Assert.Equal(initialSoul, soulStore.Read().Content);
            Assert.True(soulChip.Undone);
            Assert.False(soulChip.UndoPending);
            Assert.False(soulChip.CanUndo);
            Assert.False(memoryChip.Undone);
            Assert.False(memoryChip.UndoPending);
            Assert.True(memoryChip.CanUndo);
            Assert.Empty(harness.Memory.UndoRequests);
            Assert.Single(harness.Toasts.Toasts, t => t.Kind == ToastKind.Success);

            // Now undoing Memory rev 1 affects only the Memory chip.
            harness.Memory.OnUndo = (profile, rev, origin) =>
            {
                Assert.Equal(1, rev);
                Assert.True(memoryChip.UndoPending);
                return new ApplyResult { Rev = 1, Summary = "Undid memory note", Changes = [] };
            };
            memoryChip.UndoCommand.Execute(null);
            Assert.Single(harness.Memory.UndoRequests);
            Assert.True(memoryChip.Undone);
            Assert.True(soulChip.Undone);

            // Opposite direction: matching Memory rev and Soul rev (secondSoul.SoulRev), undoing Memory leaves Soul untouched.
            SoulUpdateResult secondSoul = soulStore.ApplyStructuredUpdate(
                new SoulUpdateRequest { ReplyLength = "detailed" },
                MemoryOrigin.Agent,
                "t2");
            TurnRecord secondTurn = LiveTestData.Turn("t2") with
            {
                MemoryChanges =
                [
                    new MemoryChangeInfo { Kind = ChangeKind.Notes, Label = "Note 2", Rev = secondSoul.SoulRev, Undoable = true },
                    new MemoryChangeInfo { Kind = ChangeKind.Soul, Label = secondSoul.Summary, Rev = secondSoul.SoulRev, Undoable = true },
                ],
            };
            vm.ApplySnapshot(LiveTestData.Ready() with { TurnCount = 2, Turns = [turnRecord, secondTurn] });
            MemoryChipViewModel mem2 = vm.Turns[1].MemoryChanges[0];
            MemoryChipViewModel soul2 = vm.Turns[1].MemoryChanges[1];
            harness.Memory.OnUndo = (_, rev, _) => new ApplyResult { Rev = rev ?? secondSoul.SoulRev, Summary = "Undid note 2", Changes = [] };
            mem2.UndoCommand.Execute(null);
            Assert.True(mem2.Undone);
            Assert.False(soul2.Undone);
            Assert.True(soul2.CanUndo);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void UndoSoulChange_reports_conflict_errors_clears_pending_state_and_handles_null_store()
    {
        string root = Path.Combine(Path.GetTempPath(), "backseat-live-soul-err-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var soulStore = new SoulStore(Path.Combine(root, "SOUL.md"));
            soulStore.EnsureSeeded();
            string initialSoul = soulStore.Read().Content;

            SoulUpdateResult first = soulStore.ApplyStructuredUpdate(
                new SoulUpdateRequest { Tone = "dry_tactical" },
                MemoryOrigin.Agent,
                "t1");
            SoulUpdateResult second = soulStore.ApplyStructuredUpdate(
                new SoulUpdateRequest { ReplyLength = "detailed" },
                MemoryOrigin.Agent,
                "t1");

            using var harness = new LiveHarness(soulStore: soulStore);
            LiveViewModel vm = harness.ViewModel;
            TurnRecord turnRecord = LiveTestData.Turn("t1") with
            {
                MemoryChanges =
                [
                    new MemoryChangeInfo { Kind = ChangeKind.Soul, Label = first.Summary, Rev = first.SoulRev, Undoable = true },
                    new MemoryChangeInfo { Kind = ChangeKind.Soul, Label = second.Summary, Rev = second.SoulRev, Undoable = true },
                ],
            };
            vm.ApplySnapshot(LiveTestData.Ready() with { TurnCount = 1, Turns = [turnRecord] });
            MemoryChipViewModel firstChip = vm.Turns[0].MemoryChanges[0];
            MemoryChipViewModel secondChip = vm.Turns[0].MemoryChanges[1];

            // Undoing an older revision while a newer revision is active throws HistoryConflict.
            firstChip.UndoCommand.Execute(null);

            Assert.False(firstChip.Undone);
            Assert.False(firstChip.UndoPending);
            Assert.True(firstChip.CanUndo);
            ToastItem errorToast = Assert.Single(harness.Toasts.Toasts);
            Assert.Equal(ToastKind.Error, errorToast.Kind);
            Assert.StartsWith("Could not undo Soul change: ", errorToast.Message, StringComparison.Ordinal);

            // Pending state was cleared in finally, so undoing rev 2 and retrying rev 1 succeeds.
            secondChip.UndoCommand.Execute(null);
            Assert.True(secondChip.Undone);
            Assert.Equal(first.Document.Content, soulStore.Read().Content);

            firstChip.UndoCommand.Execute(null);
            Assert.True(firstChip.Undone);
            Assert.False(firstChip.UndoPending);
            Assert.False(firstChip.CanUndo);
            Assert.Equal(initialSoul, soulStore.Read().Content);

            // Null SoulStore is a safe no-op.
            using var noSoul = new LiveHarness(soulStore: null);
            noSoul.ViewModel.ApplySnapshot(LiveTestData.Ready() with { TurnCount = 1, Turns = [turnRecord] });
            MemoryChipViewModel noSoulChip = noSoul.ViewModel.Turns[0].MemoryChanges[0];
            noSoul.ViewModel.UndoSoulChange(first.SoulRev);
            noSoulChip.UndoCommand.Execute(null);
            Assert.False(noSoulChip.Undone);
            Assert.False(noSoulChip.UndoPending);
            Assert.Empty(noSoul.Toasts.Toasts);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void UndoChange_reports_errors_and_clears_pending_state()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        TurnRecord turnRecord = LiveTestData.Turn() with
        {
            MemoryChanges = [LiveTestData.Change(9, "Saved notes")],
        };
        vm.ApplySnapshot(LiveTestData.Ready() with { TurnCount = 1, Turns = [turnRecord] });
        MemoryChipViewModel chip = vm.Turns[0].MemoryChanges[0];
        harness.Memory.OnUndo = (_, _, _) => throw new InvalidOperationException("boom");

        vm.UndoChangeCommand.Execute(9);

        Assert.False(chip.Undone);
        Assert.False(chip.UndoPending);
        Assert.True(chip.CanUndo);
        ToastItem toast = Assert.Single(harness.Toasts.Toasts);
        Assert.Equal("Could not undo change: boom", toast.Message);
        Assert.Equal(ToastKind.Error, toast.Kind);

        using var noMemory = new LiveHarness(withMemory: false);
        noMemory.ViewModel.ApplySnapshot(LiveTestData.Ready() with { TurnCount = 1, Turns = [turnRecord] });
        noMemory.ViewModel.UndoChangeCommand.Execute(9);
        Assert.Empty(noMemory.Memory.UndoRequests);
    }

    [Fact]
    public void Player_profile_prompt_shows_only_when_chat_empty_profile_empty_and_not_dismissed()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready());

        Assert.True(vm.ShowPlayerProfilePrompt);
        Assert.Equal("Personalize Path of Exile 2", vm.PlayerProfilePromptTitle);
        Assert.Equal(
            "Answer 3 to 4 quick questions by voice or chat so Backseat matches your experience and preferences.",
            LiveViewModel.PlayerProfilePromptCopy);
        Assert.True(vm.StartPlayerProfileInterviewCommand.CanExecute(null));

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Memory = new MemoryView
            {
                Profile = "poe2",
                PlayerProfile = ["Prefers short combat callouts"],
            },
        });
        Assert.True(vm.ShowPlayerProfilePrompt);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Memory = new MemoryView
            {
                Profile = "poe2",
                MemoryFacts =
                [
                    new MemoryFactLine { Date = "2026-12-19", Text = "Prefers short combat callouts" },
                ],
            },
        });
        Assert.False(vm.ShowPlayerProfilePrompt);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            TurnCount = 1,
            Turns = [LiveTestData.Turn("t1")],
        });
        Assert.False(vm.ShowPlayerProfilePrompt);

        using var dismissed = new LiveHarness(isPlayerProfilePromptDismissed: key => key == "poe2");
        dismissed.ViewModel.ApplySnapshot(LiveTestData.Ready());
        Assert.False(dismissed.ViewModel.ShowPlayerProfilePrompt);

        int dismissCalls = 0;
        using var skipped = new LiveHarness(onDismissPlayerProfilePrompt: _ => dismissCalls++);
        skipped.ViewModel.ApplySnapshot(LiveTestData.Ready());
        Assert.True(skipped.ViewModel.ShowPlayerProfilePrompt);
        skipped.ViewModel.SkipPlayerProfilePromptCommand.Execute(null);
        Assert.False(skipped.ViewModel.ShowPlayerProfilePrompt);
        Assert.Equal(1, dismissCalls);
        Assert.Equal("poe2", skipped.ViewModel.ActiveProfileKey);
    }

    [Fact]
    public async Task Player_profile_interview_command_disables_while_starting_and_invokes_orchestrator()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;

        vm.ApplySnapshot(LiveTestData.Ready() with { State = UiState.Starting });
        Assert.True(vm.ShowPlayerProfilePrompt);
        Assert.False(vm.StartPlayerProfileInterviewCommand.CanExecute(null));
        await vm.StartPlayerProfileInterviewCommand.ExecuteAsync();
        Assert.Empty(harness.Orchestrator.PlayerProfileInterviewCalls);

        vm.ApplySnapshot(LiveTestData.Ready());
        Assert.True(vm.StartPlayerProfileInterviewCommand.CanExecute(null));
        await vm.StartPlayerProfileInterviewCommand.ExecuteAsync();
        Assert.Single(harness.Orchestrator.PlayerProfileInterviewCalls);
        Assert.False(harness.Orchestrator.PlayerProfileInterviewCalls[0].SpeakReply);
    }

    [Fact]
    public void Saved_player_profile_chip_undo_calls_memory_undo_and_marks_chip_undone()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        TurnRecord turnRecord = LiveTestData.Turn("t1") with
        {
            MemoryChanges =
            [
                new MemoryChangeInfo
                {
                    Kind = ChangeKind.PlayerProfile,
                    Label = "Saved player profile",
                    Rev = 12,
                    Origin = MemoryOrigin.Agent,
                    Undoable = true,
                },
            ],
        };
        vm.ApplySnapshot(LiveTestData.Ready() with { TurnCount = 1, Turns = [turnRecord] });

        TurnItemViewModel turn = Assert.Single(vm.Turns);
        MemoryChipViewModel chip = Assert.Single(turn.MemoryChanges);
        Assert.Equal(ChangeKind.PlayerProfile, chip.Kind);
        Assert.Equal("Saved player profile", chip.Label);
        Assert.Equal("Undo: Saved player profile", chip.UndoAutomationName);
        Assert.True(chip.CanUndo);

        vm.UndoChangeCommand.Execute(12);

        (string Profile, int? Rev, MemoryOrigin Origin) undo = Assert.Single(harness.Memory.UndoRequests);
        Assert.Equal("poe2", undo.Profile);
        Assert.Equal(12, undo.Rev);
        Assert.Equal(MemoryOrigin.Ui, undo.Origin);
        Assert.True(chip.Undone);
        Assert.False(chip.CanUndo);
        Assert.Equal("Undid change", harness.Toasts.Toasts.Last().Message);
    }

    [Fact]
    public void Staging_remove_and_clear_call_orchestrator_and_update_local_items()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        var staging = new StagingState
        {
            TtlSeconds = 90,
            Images =
            [
                new StagedItemInfo
                {
                    Id = "img1",
                    Kind = "image",
                    Label = "Screenshot 1",
                    Detail = "1920x1080",
                    TtlRemainingS = 30,
                },
            ],
            Clips =
            [
                new StagedItemInfo
                {
                    Id = "clip1",
                    Kind = "clipboard",
                    Label = "Brimstone Weaver",
                    Detail = "Rare Wand",
                    TtlRemainingS = 60,
                },
            ],
        };
        vm.ApplySnapshot(LiveTestData.Ready() with { Staging = staging });

        Assert.Equal(2, vm.Staging.Items.Count);
        Assert.Equal("img1", vm.Staging.Items[0].Id);
        Assert.Equal("IconScreen", vm.Staging.Items[0].Icon);
        Assert.Equal("0:30", vm.Staging.Items[0].TtlText);
        Assert.Equal("clip1", vm.Staging.Items[1].Id);
        Assert.Equal("IconClipboard", vm.Staging.Items[1].Icon);
        Assert.Equal("1:00", vm.Staging.Items[1].TtlText);
        Assert.True(vm.ClearStagingCommand.CanExecute(null));

        vm.RemoveStagedItemCommand.Execute("img1");
        Assert.Equal(["img1"], harness.Orchestrator.RemovedStagedIds);
        Assert.Single(vm.Staging.Items);
        Assert.Equal("Removed staged item", harness.Toasts.Toasts.Last().Message);

        harness.Orchestrator.OnRemoveStaged = _ => false;
        vm.RemoveStagedItemCommand.Execute("clip1");
        Assert.Empty(vm.Staging.Items);
        Assert.False(vm.ClearStagingCommand.CanExecute(null));
        Assert.Equal("Removed staged item", harness.Toasts.Toasts.Last().Message);

        vm.ApplySnapshot(LiveTestData.Ready() with { Staging = staging });
        vm.ClearStagingCommand.Execute(null);
        Assert.Equal(1, harness.Orchestrator.ClearStagingCalls);
        Assert.Empty(vm.Staging.Items);
        Assert.Equal("Cleared staged items", harness.Toasts.Toasts.Last().Message);

        harness.Orchestrator.OnRemoveStaged = _ => throw new InvalidOperationException("gone wrong");
        vm.ApplySnapshot(LiveTestData.Ready() with { Staging = staging });
        vm.RemoveStagedItemCommand.Execute("img1");
        Assert.Equal("Could not remove staged item: gone wrong", harness.Toasts.Toasts.Last().Message);
        Assert.Equal(2, vm.Staging.Items.Count);

        harness.Orchestrator.OnClearStaging = () => throw new InvalidOperationException("clear failed");
        vm.ClearStaging();
        Assert.Equal("Could not clear staged items: clear failed", harness.Toasts.Toasts.Last().Message);
    }

    [Fact]
    public void Staging_tick_counts_down_from_snapshot_baseline_and_prunes_expired()
    {
        double now = 100;
        var staging = new StagingViewModel(() => now);
        staging.ApplyStaging(new StagingState
        {
            TtlSeconds = 30,
            Images =
            [
                new StagedItemInfo { Id = "img1", Kind = "image", Label = "Shot", TtlRemainingS = 10 },
            ],
        });
        Assert.Single(staging.Items);
        Assert.Equal("0:10", staging.Items[0].TtlText);

        now = 105;
        staging.Tick();
        Assert.Equal("0:05", staging.Items[0].TtlText);
        Assert.True(staging.Items[0].IsLow);

        now = 111;
        staging.Tick();
        Assert.Empty(staging.Items);
        Assert.False(staging.HasItems);

        staging.ApplyStaging(new StagingState
        {
            TtlSeconds = 30,
            Images =
            [
                new StagedItemInfo { Id = "img1", Kind = "image", Label = "Shot", TtlRemainingS = 20 },
            ],
        });
        now = 112;
        staging.Tick();
        Assert.Equal("0:19", staging.Items[0].TtlText);
    }

    [Fact]
    public void Stream_interleaves_compaction_markers_after_matching_turns()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        UiSnapshot snapshot = LiveTestData.Ready() with
        {
            TurnCount = 2,
            Turns = [LiveTestData.Turn("t1"), LiveTestData.Turn("t2")],
            CompactionMarkers =
            [
                new CompactionMarker { AfterTurnId = "t1", Reason = "manual" },
                new CompactionMarker { AfterTurnId = "missing", Reason = "idle" },
            ],
        };
        vm.ApplySnapshot(snapshot);

        Assert.Equal(2, vm.Markers.Count);
        Assert.Collection(
            vm.StreamItems,
            item => Assert.Equal("t1", Assert.IsType<TurnItemViewModel>(item).TurnId),
            item => Assert.IsType<CompactionDividerItem>(item),
            item => Assert.Equal("t2", Assert.IsType<TurnItemViewModel>(item).TurnId));

        CompactionDividerItem divider = Assert.IsType<CompactionDividerItem>(vm.StreamItems[1]);
        Assert.Equal("Chat compacted. Handoff saved.", divider.Message);
        Assert.NotNull(divider.ViewHandoffCommand);
        vm.IsCompanionOpen = false;
        vm.Companion.NavigateTo(CompanionSubView.Overview);
        vm.ViewHandoffCommand.Execute(null);
        Assert.True(vm.IsCompanionOpen);
        Assert.Equal(CompanionSubView.Handoff, vm.Companion.ActiveSubView);
        Assert.Equal(0, harness.NavigateNotesCalls);
    }

    [Fact]
    public void Stream_collapses_consecutive_compaction_markers_without_turns_between()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        UiSnapshot snapshot = LiveTestData.Ready() with
        {
            TurnCount = 1,
            Turns = [LiveTestData.Turn("t1")],
            CompactionMarkers =
            [
                new CompactionMarker { AfterTurnId = "t1", At = 10, Reason = "idle" },
            ],
        };
        vm.ApplySnapshot(snapshot);
        Assert.Equal(2, vm.StreamItems.Count);
        Assert.Single(vm.StreamItems.OfType<CompactionDividerItem>());

        UiSnapshot duplicate = snapshot with
        {
            CompactionMarkers =
            [
                new CompactionMarker { AfterTurnId = "t1", At = 10, Reason = "idle" },
                new CompactionMarker { AfterTurnId = "t1", At = 20, Reason = "idle" },
            ],
        };
        vm.ApplySnapshot(duplicate);

        CompactionDividerItem collapsed = Assert.Single(vm.StreamItems.OfType<CompactionDividerItem>());
        Assert.Equal("t1", collapsed.AfterTurnId);
        Assert.Equal(20, collapsed.Marker.At);
        Assert.Collection(
            vm.StreamItems,
            item => Assert.Equal("t1", Assert.IsType<TurnItemViewModel>(item).TurnId),
            item => Assert.IsType<CompactionDividerItem>(item));

        UiSnapshot afterTurn = duplicate with
        {
            TurnCount = 2,
            Turns = [LiveTestData.Turn("t1"), LiveTestData.Turn("t2")],
            CompactionMarkers =
            [
                new CompactionMarker { AfterTurnId = "t1", At = 10, Reason = "idle" },
                new CompactionMarker { AfterTurnId = "t1", At = 20, Reason = "idle" },
                new CompactionMarker { AfterTurnId = "t2", At = 30, Reason = "manual" },
            ],
        };
        vm.ApplySnapshot(afterTurn);

        Assert.Equal(2, vm.StreamItems.OfType<CompactionDividerItem>().Count());
        Assert.Collection(
            vm.StreamItems,
            item => Assert.Equal("t1", Assert.IsType<TurnItemViewModel>(item).TurnId),
            item => Assert.Equal("t1", Assert.IsType<CompactionDividerItem>(item).AfterTurnId),
            item => Assert.Equal("t2", Assert.IsType<TurnItemViewModel>(item).TurnId),
            item => Assert.Equal("t2", Assert.IsType<CompactionDividerItem>(item).AfterTurnId));
    }

    [Fact]
    public void Compaction_failed_and_cancelled_notices_expose_actions()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        UiSnapshot failed = LiveTestData.Ready() with
        {
            TurnCount = 2,
            Turns = [LiveTestData.Turn()],
            Compaction = LiveTestData.Compaction(status: "failed", lastOutcome: "failed", lastError: "invalid summary format"),
        };
        vm.ApplySnapshot(failed);
        Assert.True(vm.IsCompactionFailed);
        Assert.Equal("Compaction failed: invalid summary format", vm.CompactionNotice);
        CompactionNoticeItem failedItem = Assert.Single(vm.StreamItems.OfType<CompactionNoticeItem>());
        Assert.True(failedItem.IsFailed);
        Assert.False(failedItem.IsCancelled);
        Assert.NotNull(failedItem.RetryCommand);
        Assert.NotNull(failedItem.ResetCommand);
        Assert.True(vm.RetryCompactionCommand.CanExecute(null));

        UiSnapshot cancelled = failed with
        {
            Compaction = LiveTestData.Compaction(status: "idle", lastOutcome: "cancelled"),
        };
        vm.ApplySnapshot(cancelled);
        Assert.False(vm.IsCompactionFailed);
        Assert.True(vm.IsCompactionCancelled);
        Assert.Equal("Compaction skipped so Backseat could answer", vm.CompactionNotice);
        CompactionNoticeItem cancelledItem = Assert.Single(vm.StreamItems.OfType<CompactionNoticeItem>());
        Assert.True(cancelledItem.IsCancelled);
        Assert.Null(cancelledItem.RetryCommand);

        UiSnapshot lastErrorFailed = failed with
        {
            Compaction = new CompactionState
            {
                Status = "idle",
                LastOutcome = "failed",
                LastError = null,
                AutoAtTurns = 16,
            },
        };
        vm.ApplySnapshot(lastErrorFailed);
        Assert.Equal(string.Empty, vm.CompactionNotice);

        UiSnapshot unknownError = failed with
        {
            Compaction = new CompactionState
            {
                Status = "failed",
                LastOutcome = "failed",
                LastError = "",
                AutoAtTurns = 16,
            },
        };
        vm.ApplySnapshot(unknownError);
        Assert.Equal("Compaction failed: Unknown error", vm.CompactionNotice);
    }

    [Fact]
    public async Task CopyAnswer_writes_clipboard_and_reports_toasts()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            TurnCount = 1,
            Turns = [LiveTestData.Turn("t1", answer: "Use the rare wand.")],
        });

        await vm.CopyAnswerAsync("t1");
        Assert.Equal("Use the rare wand.", harness.Clipboard.Text);
        ToastItem ok = Assert.Single(harness.Toasts.Toasts);
        Assert.Equal("Copied answer text", ok.Message);
        Assert.Equal(ToastKind.Success, ok.Kind);

        harness.Clipboard.WriteError = new InvalidOperationException("locked");
        await vm.CopyAnswerAsync("t1");
        Assert.Equal("Could not copy answer", harness.Toasts.Toasts.Last().Message);
        Assert.Equal(ToastKind.Error, harness.Toasts.Toasts.Last().Kind);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            TurnCount = 1,
            Turns = [LiveTestData.Turn("t2", answer: "")],
        });
        int toastCount = harness.Toasts.Toasts.Count;
        await vm.CopyAnswerAsync("t2");
        Assert.Equal(toastCount, harness.Toasts.Toasts.Count);
    }

    [Fact]
    public async Task CopyAnswer_invokes_clipboard_off_the_ui_thread()
    {
        using var dispatcher = new DedicatedThreadUiDispatcher();
        using var toasts = new ToastService(dispatcher, timerFactory: (_, _) => new NoopDisposable());
        var orchestrator = new LiveFakeOrchestrator();
        var memory = new LiveFakeMemoryService();
        var clipboard = new LiveFakeClipboard();
        var vm = new LiveViewModel(dispatcher, toasts, orchestrator, memory, clipboard);

        await dispatcher.InvokeAsync(() => vm.ApplySnapshot(LiveTestData.Ready() with
        {
            TurnCount = 1,
            Turns = [LiveTestData.Turn("t1", answer: "Use the rare wand.")],
        })).WaitAsync(TimeSpan.FromSeconds(5));
        await dispatcher.InvokeAsync(() => vm.CopyAnswerAsync("t1")).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.NotNull(clipboard.LastWriteThreadId);
        Assert.NotEqual(dispatcher.ThreadId, clipboard.LastWriteThreadId);
    }

    [Fact]
    public void Staging_reapply_respects_absolute_expiry_and_never_extends_baseline()
    {
        double now = 100;
        DateTimeOffset wall = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
        var staging = new StagingViewModel(() => now, () => wall);
        DateTimeOffset expiresAt = wall.AddSeconds(30);
        var state = new StagingState
        {
            TtlSeconds = 90,
            Images =
            [
                new StagedItemInfo
                {
                    Id = "img1",
                    Kind = "image",
                    Label = "Shot",
                    TtlRemainingS = 30,
                    ExpiresAtUtc = expiresAt,
                },
            ],
        };

        staging.ApplyStaging(state);
        Assert.Single(staging.Items);
        Assert.Equal("0:30", staging.Items[0].TtlText);
        StagedItemViewModel item = staging.Items[0];

        now = 105;
        wall = wall.AddSeconds(5);
        staging.Tick();
        Assert.Equal("0:25", staging.Items[0].TtlText);

        staging.ApplyStaging(state);
        Assert.Same(item, Assert.Single(staging.Items));
        Assert.Equal("0:25", staging.Items[0].TtlText);

        now = 110;
        wall = wall.AddSeconds(5);
        staging.Tick();
        staging.ApplyStaging(state with
        {
            Images = [state.Images[0] with { TtlRemainingS = 30 }],
        });
        Assert.Equal("0:20", staging.Items[0].TtlText);

        now = 131;
        wall = wall.AddSeconds(21);
        staging.Tick();
        Assert.Empty(staging.Items);
        Assert.False(staging.HasItems);
    }

    [Fact]
    public void Cancelled_turn_clears_speaking_badge_on_turn_done_and_ready_transition()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        UiSnapshot speaking = LiveTestData.Ready() with
        {
            State = UiState.Speaking,
            TurnCount = 1,
            Turns = [LiveTestData.Turn("t1", status: "speaking", answer: "partial")],
        };
        vm.ApplySnapshot(speaking);
        Assert.True(vm.Turns[0].SpeakingBadgeVisible);

        vm.ApplySnapshot(speaking with { State = UiState.Ready });
        Assert.False(vm.Turns[0].IsSpeaking);
        Assert.False(vm.Turns[0].SpeakingBadgeVisible);
        Assert.True(vm.Turns[0].IsDone);

        vm.ApplySnapshot(speaking);
        Assert.True(vm.Turns[0].IsSpeaking);
        bool applied = vm.ApplyTurnDone(new UiTurnDoneEvent(
            "t1",
            "final answer",
            new TurnTimings { TotalMs = 1200 },
            "gemini-4-neon-low",
            1,
            20));
        Assert.True(applied);
        Assert.False(vm.Turns[0].IsSpeaking);
        Assert.False(vm.Turns[0].SpeakingBadgeVisible);
        Assert.False(vm.Turns[0].IsStreaming);
        Assert.True(vm.Turns[0].IsDone);
        Assert.Equal("final answer", vm.Turns[0].Answer);
        Assert.Equal("done", vm.Turns[0].Status);

        vm.ApplySnapshot(speaking);
        vm.ApplyStateEvent(UiState.Ready, null, string.Empty, null);
        Assert.False(vm.Turns[0].SpeakingBadgeVisible);
        Assert.False(vm.Turns[0].IsSpeaking);
    }

    [Fact]
    public void Turn_done_updates_live_and_companion_turn_counts_immediately()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Thinking,
            TurnCount = 1,
            MaxTurns = 20,
            Turns = [LiveTestData.Turn("t1", status: "thinking", answer: "")],
        });
        Assert.Equal("1 / 20 turns", vm.Companion.SessionTurnsText);

        bool applied = vm.ApplyTurnDone(new UiTurnDoneEvent(
            "t1",
            "final answer",
            new TurnTimings { TotalMs = 900 },
            "gemini-4-neon-low",
            2,
            20));

        Assert.True(applied);
        Assert.Equal(2, vm.TurnCount);
        Assert.Equal(2, vm.Companion.TurnCount);
        Assert.Equal(20, vm.Companion.MaxTurns);
        Assert.Equal("2 / 20 turns", vm.Companion.SessionTurnsText);
    }

    [Fact]
    public void Unrelated_snapshots_and_state_events_preserve_stream_item_instances()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        UiSnapshot baseSnapshot = LiveTestData.Ready() with
        {
            State = UiState.Listening,
            Mode = PttMode.Clipboard,
            Hotkeys = LiveTestData.Hotkeys() with { PttClipboard = "F10" },
            MicLevel = 0.4,
            TurnCount = 2,
            Turns = [LiveTestData.Turn("t1"), LiveTestData.Turn("t2")],
            CompactionMarkers = [new CompactionMarker { AfterTurnId = "t1", Reason = "manual" }],
        };
        vm.ApplySnapshot(baseSnapshot);
        object[] items = vm.StreamItems.ToArray();
        Assert.Equal(4, items.Length);
        TurnItemViewModel pending = Assert.Single(
            vm.StreamItems.OfType<TurnItemViewModel>(),
            item => item.TurnId.Length == 0);
        int collectionChanges = 0;
        vm.StreamItems.CollectionChanged += (_, _) => collectionChanges++;

        void AssertStreamPreserved()
        {
            Assert.Equal(items.Length, vm.StreamItems.Count);
            for (int index = 0; index < items.Length; index++)
            {
                Assert.Same(items[index], vm.StreamItems[index]);
            }

            Assert.Equal(0, collectionChanges);
        }

        vm.ApplySnapshot(baseSnapshot with
        {
            ContextUsage = new ContextUsageInfo
            {
                TotalTokens = 42_000,
                ContextWindowTokens = 1_000_000,
            },
        });
        AssertStreamPreserved();
        Assert.Same(pending, vm.StreamItems.OfType<TurnItemViewModel>().Last());

        vm.ApplySnapshot(baseSnapshot with
        {
            Engine = LiveTestData.ReadyEngine("gemini-4-neon-low", "high"),
        });
        AssertStreamPreserved();

        vm.ApplyStateEvent(UiState.Listening, PttMode.Clipboard, "Hold F10 PTT", null);
        AssertStreamPreserved();
        Assert.Same(pending, vm.StreamItems.OfType<TurnItemViewModel>().Last());
        Assert.Equal("Holding F10 with item", pending.ModeMetaText);

        vm.ApplyStateEvent(UiState.Ready, null, string.Empty, null);
        Assert.Equal(3, vm.StreamItems.Count);
        Assert.DoesNotContain(vm.StreamItems, item => ReferenceEquals(item, pending));
    }

    [Fact]
    public async Task Ptt_press_release_guard_single_press_and_report_errors()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready());

        await vm.PressPtt(PttMode.Vision);
        Assert.True(vm.IsVisionPressed);
        Assert.Equal("Release to send", vm.VisionButtonName);
        Assert.Equal("Hold Voice", vm.VoiceButtonName);
        Assert.Single(harness.Orchestrator.PttEvents);
        Assert.Equal(PttAction.Press, harness.Orchestrator.PttEvents[0].Action);
        Assert.Equal(PttMode.Vision, harness.Orchestrator.PttEvents[0].Mode);
        Assert.True(harness.Orchestrator.PttEvents[0].Timestamp >= 0);

        await vm.PressPtt(PttMode.Clipboard);
        Assert.Single(harness.Orchestrator.PttEvents);
        Assert.False(vm.IsClipboardPressed);

        await vm.ReleasePtt(PttMode.Vision);
        Assert.False(vm.IsVisionPressed);
        Assert.Equal(2, harness.Orchestrator.PttEvents.Count);
        Assert.Equal(PttAction.Release, harness.Orchestrator.PttEvents[1].Action);
        Assert.Equal(PttMode.Vision, harness.Orchestrator.PttEvents[1].Mode);

        await vm.ReleasePtt(PttMode.Vision);
        Assert.Equal(2, harness.Orchestrator.PttEvents.Count);

        vm.ApplySnapshot(LiveTestData.Ready() with { State = UiState.Starting });
        await vm.PressPtt(PttMode.Vision);
        Assert.Equal(2, harness.Orchestrator.PttEvents.Count);

        vm.ApplySnapshot(LiveTestData.Ready());
        harness.Orchestrator.OnPtt = _ => Task.FromException(new InvalidOperationException("mic busy"));
        await vm.PressPtt(PttMode.Clipboard);
        Assert.False(vm.IsClipboardPressed);
        ToastItem pressError = harness.Toasts.Toasts.Last();
        Assert.Equal("Could not start listening: mic busy", pressError.Message);

        harness.Orchestrator.OnPtt = evt =>
            evt.Action == PttAction.Release
                ? Task.FromException(new InvalidOperationException("release failed"))
                : Task.CompletedTask;
        await vm.PressPtt(PttMode.Clipboard);
        await vm.ReleasePtt(PttMode.Clipboard);
        ToastItem releaseError = harness.Toasts.Toasts.Last();
        Assert.Equal("Could not release push to talk: release failed", releaseError.Message);
    }

    [Fact]
    public async Task StopSpeakingCommand_calls_orchestrator_and_toasts()
    {
        using var harness = new LiveHarness();
        await ((AsyncRelayCommand)harness.ViewModel.StopSpeakingCommand).ExecuteAsync();
        Assert.Equal(1, harness.Orchestrator.StopSpeakingCalls);
        ToastItem toast = Assert.Single(harness.Toasts.Toasts);
        Assert.Equal("Stopped speaking", toast.Message);
        Assert.Equal(ToastKind.Success, toast.Kind);

        harness.Orchestrator.OnStopSpeaking = () => Task.FromException(new InvalidOperationException("nope"));
        await ((AsyncRelayCommand)harness.ViewModel.StopSpeakingCommand).ExecuteAsync();
        Assert.Equal("Could not stop speaking: nope", harness.Toasts.Toasts.Last().Message);
    }

    [Fact]
    public void Companion_defaults_collapsed_below_1200_and_open_at_1200_preserving_user_toggle()
    {
        using var collapsed = new LiveHarness();
        LiveViewModel collapsedVm = collapsed.ViewModel;
        collapsedVm.ApplySnapshot(LiveTestData.Ready());

        collapsedVm.SetAdaptiveState(AdaptiveState.Wide, 1199);
        Assert.False(collapsedVm.IsCompanionOpen);
        Assert.False(collapsedVm.IsCompanionVisible);

        collapsedVm.ToggleCompanionCommand.Execute(null);
        Assert.True(collapsedVm.IsCompanionOpen);
        Assert.True(collapsedVm.IsCompanionVisible);

        collapsedVm.SetAdaptiveState(AdaptiveState.Compact, 560);
        Assert.True(collapsedVm.ShowCompanionToggle);
        Assert.True(collapsedVm.IsCompanionOverlay);
        Assert.False(collapsedVm.IsCompanionInlineVisible);
        Assert.True(collapsedVm.IsCompanionDrawerVisible);

        collapsedVm.SetAdaptiveState(AdaptiveState.Narrow, 900);
        Assert.True(collapsedVm.IsCompanionOpen);
        Assert.True(collapsedVm.IsCompanionVisible);
        Assert.True(collapsedVm.ShowCompanionToggle);
        Assert.True(collapsedVm.IsCompanionOverlay);
        Assert.True(collapsedVm.IsCompanionDrawerVisible);

        using var open = new LiveHarness();
        LiveViewModel openVm = open.ViewModel;
        openVm.ApplySnapshot(LiveTestData.Ready());
        openVm.SetAdaptiveState(AdaptiveState.Wide, 1200);
        Assert.True(openVm.IsCompanionOpen);
        Assert.True(openVm.IsCompanionVisible);
        Assert.True(openVm.IsCompanionInlineVisible);
        Assert.False(openVm.IsCompanionDrawerVisible);

        openVm.ToggleCompanionCommand.Execute(null);
        Assert.False(openVm.IsCompanionOpen);
        openVm.SetAdaptiveState(AdaptiveState.Medium, 1000);
        Assert.False(openVm.IsCompanionOpen);
        Assert.False(openVm.IsCompanionVisible);
    }

    [Fact]
    public void Companion_toggle_and_adaptive_state_control_panel_visibility()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready());

        Assert.True(vm.IsCompanionOpen);
        Assert.True(vm.IsCompanionVisible);
        Assert.True(vm.ShowCompanionToggle);
        Assert.True(vm.IsCompanionInlineVisible);
        Assert.False(vm.IsCompanionDrawerVisible);
        vm.ToggleCompanionCommand.Execute(null);
        Assert.False(vm.IsCompanionOpen);
        Assert.False(vm.IsCompanionVisible);
        vm.ToggleCompanionCommand.Execute(null);
        Assert.True(vm.IsCompanionOpen);

        vm.SetAdaptiveState(AdaptiveState.Compact);
        Assert.Equal(AdaptiveState.Compact, vm.Adaptive);
        Assert.True(vm.ShowCompanionToggle);
        Assert.True(vm.IsCompanionOverlay);
        Assert.False(vm.IsCompanionInlineVisible);
        Assert.True(vm.IsCompanionDrawerVisible);
        Assert.False(vm.ShowTurnCounterText);
        Assert.False(vm.ShowProfileLabel);

        vm.SetAdaptiveState(AdaptiveState.Wide);
        Assert.True(vm.ShowCompanionToggle);
        Assert.False(vm.IsCompanionOverlay);
        Assert.True(vm.IsCompanionInlineVisible);
        Assert.False(vm.IsCompanionDrawerVisible);
        Assert.True(vm.IsCompanionVisible);
        Assert.True(vm.ShowTurnCounterText);
        Assert.True(vm.ShowProfileLabel);
    }

    [Fact]
    public void Companion_width_clamps_protects_chat_min_width_debounces_and_flushes()
    {
        var saved = new List<int>();
        using var vm = new LiveViewModel(
            new ImmediateUiDispatcher(),
            new ToastService(new ImmediateUiDispatcher(), timerFactory: (_, _) => new NoopDisposable()),
            new LiveFakeOrchestrator(),
            new LiveFakeMemoryService(),
            new LiveFakeClipboard(),
            initialCompanionWidth: 900,
            onCompanionWidthChanged: width => saved.Add(width));

        // Initial width clamped to 520 max.
        Assert.Equal(520, vm.CompanionWidth);

        vm.SetWorkspaceWidth(1280);
        Assert.Equal(520, vm.CompanionMaxWidth);
        Assert.Equal(520, vm.CompanionWidth);

        vm.SetCompanionWidth(100);
        Assert.Equal(260, vm.CompanionWidth);

        vm.ResetCompanionWidth();
        Assert.Equal(320, vm.CompanionWidth);

        vm.AdjustCompanionWidth(16);
        Assert.Equal(336, vm.CompanionWidth);

        // Flush immediately persists latest value without waiting for debounce.
        vm.FlushCompanionWidth();
        Assert.Equal([336], saved);

        // Narrower workspace protects 420px minimum chat stream width.
        vm.SetWorkspaceWidth(880);
        Assert.Equal(460, vm.CompanionMaxWidth);
        vm.SetCompanionWidth(520);
        Assert.Equal(460, vm.CompanionWidth);

        // Wait for debounce callback naturally.
        saved.Clear();
        vm.SetCompanionWidth(380);
        Assert.Empty(saved);
        DateTime deadline = DateTime.UtcNow.AddSeconds(2);
        while (saved.Count == 0 && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(20);
        }

        Assert.Equal([380], saved);
    }

    [Fact]
    public void HandleEscape_steps_back_from_subview_before_closing_compact_drawer()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready());

        vm.SetAdaptiveState(AdaptiveState.Compact, 560);
        vm.IsCompanionOpen = true;
        vm.Companion.NavigateTo(CompanionSubView.Memory);
        Assert.True(vm.IsCompanionDrawerVisible);
        Assert.True(vm.Companion.IsMemorySubView);

        // First Escape returns to Overview without closing the drawer.
        Assert.True(vm.HandleEscape());
        Assert.True(vm.Companion.IsOverview);
        Assert.True(vm.IsCompanionDrawerVisible);

        // Second Escape dismisses the drawer.
        Assert.True(vm.HandleEscape());
        Assert.False(vm.IsCompanionOpen);
        Assert.False(vm.IsCompanionDrawerVisible);

        // Third Escape has nothing left to dismiss.
        Assert.False(vm.HandleEscape());
    }

    private sealed class NoopDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }

    [Fact]
    public void Pending_turns_are_not_appended_when_snapshot_already_has_matching_status()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Listening,
            TurnCount = 1,
            Turns = [LiveTestData.Turn("t1", status: "listening", answer: "")],
        });
        Assert.Single(vm.Turns);
        Assert.DoesNotContain(
            vm.StreamItems.OfType<TurnItemViewModel>(),
            turn => turn.IsPending);
        Assert.True(vm.Turns[0].IsListening);
        Assert.Equal("listening", vm.Turns[0].Status);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Thinking,
            TurnCount = 1,
            Turns = [LiveTestData.Turn("t1", status: "thinking", answer: "")],
        });
        Assert.DoesNotContain(
            vm.StreamItems.OfType<TurnItemViewModel>(),
            turn => turn.IsPending);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Speaking,
            TurnCount = 1,
            Turns = [LiveTestData.Turn("t1", status: "speaking", answer: "")],
        });
        Assert.DoesNotContain(
            vm.StreamItems.OfType<TurnItemViewModel>(),
            turn => turn.IsPending);
        Assert.True(vm.Turns[0].IsStreaming);
    }

    [Fact]
    public void Companion_defaults_to_no_document_service_and_still_updates_gear()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        UiSnapshot snapshot = LiveTestData.Ready() with
        {
            GearSlots =
            [
                new GearSlotInfo { Slot = "Helmet", Occupied = true, Name = "Crown", Rarity = "rare" },
                new GearSlotInfo { Slot = "Ring 1", Occupied = false },
            ],
        };
        vm.ApplySnapshot(snapshot);
        Assert.Equal("1 of 2 saved", vm.Companion.GearSummaryText);
        Assert.Single(vm.Companion.OccupiedGear);
        vm.Companion.OpenGearSlotCommand.Execute("Helmet");
        Assert.Equal(["Helmet"], harness.NavigateGearCalls);
    }

    [Fact]
    public async Task CopyQuestion_writes_question_and_toasts_and_errors()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            TurnCount = 1,
            Turns = [LiveTestData.Turn("t1", question: "Is this wand an upgrade?")],
        });

        await vm.CopyQuestionAsync("t1");
        Assert.Equal("Is this wand an upgrade?", harness.Clipboard.Text);
        ToastItem ok = Assert.Single(harness.Toasts.Toasts);
        Assert.Equal("Copied question", ok.Message);
        Assert.Equal(ToastKind.Success, ok.Kind);

        harness.Clipboard.WriteError = new InvalidOperationException("locked");
        await vm.CopyQuestionAsync("t1");
        ToastItem error = harness.Toasts.Toasts.Last();
        Assert.Equal("Could not copy question", error.Message);
        Assert.Equal(ToastKind.Error, error.Kind);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            TurnCount = 1,
            Turns = [LiveTestData.Turn("t2", question: "")],
        });
        int count = harness.Toasts.Toasts.Count;
        await vm.CopyQuestionAsync("t2");
        Assert.Equal(count, harness.Toasts.Toasts.Count);
    }

    [Fact]
    public async Task ReplayAnswer_calls_orchestrator_and_toasts_rejection_or_error()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            TurnCount = 1,
            Turns = [LiveTestData.Turn("t1", answer: "Use the rare wand.")],
        });

        await vm.ReplayAnswerAsync("t1");
        Assert.Equal(["Use the rare wand."], harness.Orchestrator.ReplayCalls);
        Assert.Empty(harness.Toasts.Toasts);
        vm.ApplyStateEvent(UiState.Ready, null, string.Empty, null);

        harness.Orchestrator.OnReplay = _ => Task.FromResult(false);
        await vm.ReplayAnswerAsync("t1");
        ToastItem rejected = Assert.Single(harness.Toasts.Toasts);
        Assert.Equal("Cannot replay while listening or thinking", rejected.Message);
        Assert.Equal(ToastKind.Info, rejected.Kind);
        Assert.False(vm.Turns[0].IsReplaying);
        Assert.True(vm.Turns[0].CanReplay);

        harness.Orchestrator.OnReplay = _ => Task.FromException<bool>(new InvalidOperationException("busy"));
        await vm.ReplayAnswerAsync("t1");
        ToastItem failed = harness.Toasts.Toasts.Last();
        Assert.Equal("Could not replay answer", failed.Message);
        Assert.Equal(ToastKind.Error, failed.Kind);
        Assert.False(vm.Turns[0].IsReplaying);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Speaking,
            TurnCount = 1,
            Turns = [LiveTestData.Turn("t1", status: "speaking", answer: "partial")],
        });
        int calls = harness.Orchestrator.ReplayCalls.Count;
        await vm.ReplayAnswerAsync("t1");
        Assert.Equal(calls, harness.Orchestrator.ReplayCalls.Count);
        await vm.ReplayAnswerAsync("missing");
        Assert.Equal(calls, harness.Orchestrator.ReplayCalls.Count);
    }

    [Fact]
    public async Task Replay_from_idle_shows_stop_on_replayed_turn_without_phantom_bubble_until_ready()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            TurnCount = 1,
            Turns = [LiveTestData.Turn("t1", answer: "Use the rare wand.")],
        });
        TurnItemViewModel turn = Assert.Single(vm.Turns);
        TurnItemViewModel streamed = Assert.Single(vm.StreamItems.OfType<TurnItemViewModel>());
        Assert.Same(turn, streamed);
        Assert.False(turn.StopSpeakingVisible);
        Assert.True(turn.CanReplay);

        await vm.ReplayAnswerAsync("t1");

        Assert.Equal(["Use the rare wand."], harness.Orchestrator.ReplayCalls);
        Assert.True(turn.IsReplaying);
        Assert.True(turn.StopSpeakingVisible);
        Assert.False(turn.CanReplay);
        Assert.Same(streamed, Assert.Single(vm.StreamItems.OfType<TurnItemViewModel>()));

        vm.ApplyStateEvent(UiState.Speaking, PttMode.Vision, "Replaying", null);
        Assert.Same(streamed, Assert.Single(vm.StreamItems.OfType<TurnItemViewModel>()));
        Assert.DoesNotContain(vm.StreamItems.OfType<TurnItemViewModel>(), item => item.TurnId.Length == 0);
        Assert.True(turn.StopSpeakingVisible);
        Assert.False(turn.CanReplay);

        vm.ApplyStateEvent(UiState.Speaking, PttMode.Vision, "Answer playing", null);
        Assert.Same(streamed, Assert.Single(vm.StreamItems.OfType<TurnItemViewModel>()));

        vm.ApplyStateEvent(UiState.Ready, null, string.Empty, null);
        Assert.False(turn.IsReplaying);
        Assert.False(turn.StopSpeakingVisible);
        Assert.True(turn.CanReplay);
        Assert.Same(streamed, Assert.Single(vm.StreamItems.OfType<TurnItemViewModel>()));
    }

    [Fact]
    public async Task Replay_rejection_or_error_clears_replaying_state_and_restores_replay()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            TurnCount = 1,
            Turns = [LiveTestData.Turn("t1", answer: "Use the rare wand.")],
        });
        TurnItemViewModel turn = Assert.Single(vm.Turns);

        harness.Orchestrator.OnReplay = _ => Task.FromResult(false);
        await vm.ReplayAnswerAsync("t1");
        Assert.False(turn.IsReplaying);
        Assert.False(turn.StopSpeakingVisible);
        Assert.True(turn.CanReplay);
        ToastItem info = Assert.Single(harness.Toasts.Toasts);
        Assert.Equal("Cannot replay while listening or thinking", info.Message);

        harness.Toasts.Clear();
        harness.Orchestrator.OnReplay = _ => Task.FromException<bool>(new InvalidOperationException("busy"));
        await vm.ReplayAnswerAsync("t1");
        Assert.False(turn.IsReplaying);
        Assert.False(turn.StopSpeakingVisible);
        Assert.True(turn.CanReplay);
        ToastItem error = Assert.Single(harness.Toasts.Toasts);
        Assert.Equal("Could not replay answer", error.Message);
    }

    [Fact]
    public async Task Mute_toggle_without_config_flips_local_state_and_snapshot_sync_notifies()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        var changed = new List<string?>();
        vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        vm.ApplySnapshot(LiveTestData.Ready() with { Ui = new UiSettingsView { TtsMuted = true } });
        Assert.True(vm.IsTtsMuted);
        Assert.Contains(nameof(LiveViewModel.IsTtsMuted), changed);

        vm.ApplySnapshot(LiveTestData.Ready() with { Ui = new UiSettingsView { TtsMuted = false } });
        Assert.False(vm.IsTtsMuted);

        await vm.ToggleMuteCommand.ExecuteAsync();
        Assert.True(vm.IsTtsMuted);

        vm.ApplySnapshot(LiveTestData.Ready() with { Ui = new UiSettingsView { TtsMuted = true } });
        Assert.True(vm.IsTtsMuted);

        vm.ApplySnapshot(LiveTestData.Ready());
        Assert.False(vm.IsTtsMuted);

        await vm.ToggleMuteAsync();
        Assert.True(vm.IsTtsMuted);
    }

    [Fact]
    public async Task Mute_toggle_with_config_patches_applies_result_and_toasts_failure()
    {
        var config = new LiveFakeConfigService();
        using var harness = new LiveHarness(configService: config);
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready() with { Ui = new UiSettingsView { TtsMuted = false } });

        config.OnPatch = patch => Task.FromResult(new ConfigPatchResult
        {
            Config = new ConfigView
            {
                Audio = new AudioConfigView { TtsMuted = patch.Audio?.TtsMuted ?? false },
            },
        });

        await vm.ToggleMuteCommand.ExecuteAsync();
        ConfigPatch patch = Assert.Single(config.Patches);
        Assert.True(patch.Audio?.TtsMuted);
        Assert.True(vm.IsTtsMuted);

        config.OnPatch = _ => Task.FromException<ConfigPatchResult>(new InvalidOperationException("disk full"));
        await vm.ToggleMuteCommand.ExecuteAsync();
        Assert.Equal(2, config.Patches.Count);
        Assert.False(config.Patches[1].Audio?.TtsMuted);
        Assert.True(vm.IsTtsMuted);
        ToastItem toast = Assert.Single(harness.Toasts.Toasts);
        Assert.Equal("Could not change voice mute", toast.Message);
        Assert.Equal(ToastKind.Error, toast.Kind);
    }

    [Fact]
    public async Task StageDroppedFiles_filters_and_summarizes_toasts()
    {
        string directory = Path.Combine(Path.GetTempPath(), "backseat-drop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            byte[] png = [1, 2, 3, 4];
            string one = Path.Combine(directory, "one.PNG");
            string two = Path.Combine(directory, "two.jpg");
            string text = Path.Combine(directory, "notes.txt");
            string empty = Path.Combine(directory, "empty.png");
            string huge = Path.Combine(directory, "huge.png");
            string webp = Path.Combine(directory, "anim.webp");
            await File.WriteAllBytesAsync(one, png);
            await File.WriteAllBytesAsync(two, png);
            await File.WriteAllBytesAsync(webp, png);
            await File.WriteAllTextAsync(text, "not an image");
            await File.WriteAllBytesAsync(empty, []);
            using (var stream = File.Create(huge))
            {
                stream.SetLength(LiveViewModel.MaxDropImageBytes + 1);
            }

            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            vm.ApplySnapshot(LiveTestData.Ready());

            await vm.StageDroppedFilesAsync([one, two]);
            Assert.Equal(2, harness.Orchestrator.StageImageBytesCalls.Count);
            Assert.Equal("image/png", harness.Orchestrator.StageImageBytesCalls[0].Mime);
            Assert.Equal("one.PNG", harness.Orchestrator.StageImageBytesCalls[0].Label);
            Assert.Equal("image/jpeg", harness.Orchestrator.StageImageBytesCalls[1].Mime);
            Assert.All(harness.Orchestrator.StageImageBytesCalls, call => Assert.Equal(png, call.Bytes));
            ToastItem success = Assert.Single(harness.Toasts.Toasts);
            Assert.Equal("Staged 2 images", success.Message);
            Assert.Equal(ToastKind.Success, success.Kind);

            harness.Toasts.Clear();
            harness.Orchestrator.StageImageBytesCalls.Clear();
            await vm.StageDroppedFilesAsync([one, text, empty, huge, webp, Path.Combine(directory, "missing.png")]);
            Assert.Equal("one.PNG", Assert.Single(harness.Orchestrator.StageImageBytesCalls).Label);
            ToastItem partial = Assert.Single(harness.Toasts.Toasts);
            Assert.Equal("Staged 1 image(s); skipped 5 file(s)", partial.Message);
            Assert.Equal(ToastKind.Info, partial.Kind);

            harness.Toasts.Clear();
            harness.Orchestrator.StageImageBytesCalls.Clear();
            harness.Orchestrator.OnStageImageBytes = (_, _, _) => Task.FromResult(false);
            await vm.StageDroppedFilesAsync([one]);
            Assert.DoesNotContain(harness.Toasts.Toasts, toast => toast.Kind == ToastKind.Success);
            Assert.Equal("Only PNG, JPG, and BMP images up to 25 MB can be staged",
                Assert.Single(harness.Toasts.Toasts).Message);

            harness.Toasts.Clear();
            int beforeUnsupported = harness.Orchestrator.StageImageBytesCalls.Count;
            await vm.StageDroppedFilesAsync([text]);
            Assert.Equal(beforeUnsupported, harness.Orchestrator.StageImageBytesCalls.Count);
            ToastItem rejected = Assert.Single(harness.Toasts.Toasts);
            Assert.Equal("Only PNG, JPG, and BMP images up to 25 MB can be staged", rejected.Message);
            Assert.Equal(ToastKind.Error, rejected.Kind);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task StageDroppedFiles_guards_concurrent_drops_and_counts_errors()
    {
        string directory = Path.Combine(Path.GetTempPath(), "backseat-drop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string file = Path.Combine(directory, "one.png");
            await File.WriteAllBytesAsync(file, [9, 8, 7]);

            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            vm.ApplySnapshot(LiveTestData.Ready());
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            harness.Orchestrator.OnStageImageBytes = (_, _, _) =>
            {
                started.SetResult();
                return gate.Task;
            };

            Task first = vm.StageDroppedFilesAsync([file]);
            await started.Task;
            await vm.StageDroppedFilesAsync([file]);
            Assert.Single(harness.Orchestrator.StageImageBytesCalls);
            gate.SetResult(true);
            await first;
            Assert.Equal("Staged 1 image", Assert.Single(harness.Toasts.Toasts).Message);

            harness.Toasts.Clear();
            harness.Orchestrator.OnStageImageBytes = (_, _, _) =>
                Task.FromException<bool>(new InvalidOperationException("decode failed"));
            await vm.StageDroppedFilesAsync([file]);
            ToastItem failed = Assert.Single(harness.Toasts.Toasts);
            Assert.Equal("Only PNG, JPG, and BMP images up to 25 MB can be staged", failed.Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Open_staged_and_attachment_images_raise_lightbox_requests()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        byte[] data = [1, 2, 3];
        var preview = new ImagePreview(data, "image/png", 1600, 900);
        var requests = new List<ImageLightboxRequest>();
        vm.OpenImageRequested += requests.Add;

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Staging = new StagingState
            {
                Images =
                [
                    new StagedItemInfo
                    {
                        Id = "img1",
                        Kind = "image",
                        Label = "Screenshot 1",
                        Detail = "1600x900",
                        TtlRemainingS = 30,
                        Preview = preview,
                    },
                    new StagedItemInfo
                    {
                        Id = "clip1",
                        Kind = "clipboard",
                        Label = "Brimstone Weaver",
                        Detail = "Rare Wand",
                        TtlRemainingS = 30,
                    },
                ],
            },
            TurnCount = 1,
            Turns =
            [
                LiveTestData.Turn("t1") with
                {
                    Attachments =
                    [
                        new AttachmentSummary
                        {
                            Kind = "image",
                            Label = "Screen 1",
                            Detail = "1920x1080",
                            Preview = preview,
                        },
                    ],
                },
            ],
        });

        vm.OpenStagedImageCommand.Execute("img1");
        ImageLightboxRequest staged = Assert.Single(requests);
        Assert.Same(preview, staged.Preview);
        Assert.Equal("Screenshot 1 \u00b7 1600x900", staged.Caption);

        vm.OpenStagedImage("clip1");
        vm.OpenStagedImage("missing");
        Assert.Single(requests);

        vm.OpenAttachmentImage(preview, "Screen 1", "1920x1080");
        ImageLightboxRequest attachment = requests[^1];
        Assert.Same(preview, attachment.Preview);
        Assert.Equal("Screen 1 \u00b7 1920x1080", attachment.Caption);

        vm.OpenAttachmentImage(null, "Screen 1", "1920x1080");
        Assert.Equal(2, requests.Count);

        TurnItemViewModel turn = Assert.Single(vm.Turns);
        AttachmentViewModel attachmentVm = Assert.Single(turn.Attachments);
        Assert.Same(preview, attachmentVm.Preview);
        Assert.True(attachmentVm.HasImagePreview);
        Assert.NotNull(attachmentVm.OpenImageCommand);
        attachmentVm.OpenImageCommand!.Execute(null);
        ImageLightboxRequest viaTurn = requests[^1];
        Assert.Same(preview, viaTurn.Preview);
        Assert.Equal("Screen 1 \u00b7 1920x1080", viaTurn.Caption);
        Assert.Equal(3, requests.Count);
    }

    [Fact]
    public void Preview_passthrough_on_turns_and_staging_preserves_identity()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        var preview = new ImagePreview([4, 5, 6], "image/png", 800, 600);
        var attachment = new AttachmentSummary
        {
            Kind = "image",
            Label = "Screen 1",
            Detail = "800x600",
            Preview = preview,
        };
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Staging = new StagingState
            {
                Images =
                [
                    new StagedItemInfo
                    {
                        Id = "img1",
                        Kind = "image",
                        Label = "Screenshot 1",
                        Detail = "800x600",
                        TtlRemainingS = 30,
                        Preview = preview,
                    },
                ],
            },
            TurnCount = 1,
            Turns = [LiveTestData.Turn("t1") with { Attachments = [attachment] }],
        });

        Assert.Same(preview, vm.Turns[0].Attachments[0].Preview);
        StagedItemViewModel staged = Assert.Single(vm.Staging.Items);
        Assert.Same(preview, staged.Preview);
        Assert.True(staged.HasImagePreview);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string message)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(10);
        }

        Assert.True(condition(), message);
    }
}

public sealed class LiveComposerViewModelTests
{
    private const string SampleItem = "Item Class: Wands\nRarity: Rare\nBrimstone Weaver\nOmen Wand";

    [Fact]
    public async Task Composer_send_gating_accept_reject_exception_and_in_flight_typing()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready());

        Assert.False(vm.CanSendComposer);
        Assert.False(vm.SendComposerCommand.CanExecute(null));
        vm.ComposerText = "   ";
        Assert.False(vm.CanSendComposer);
        vm.ComposerText = "  Hello  ";
        Assert.True(vm.CanSendComposer);
        Assert.True(vm.SendComposerCommand.CanExecute(null));

        vm.ApplySnapshot(LiveTestData.Ready() with { State = UiState.Listening });
        Assert.False(vm.CanSendComposer);
        vm.ApplySnapshot(LiveTestData.Ready() with { State = UiState.Thinking });
        Assert.False(vm.CanSendComposer);
        vm.ApplySnapshot(LiveTestData.Ready() with { State = UiState.Starting });
        Assert.False(vm.CanSendComposer);
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Ready,
            Compaction = LiveTestData.Compaction("running"),
        });
        Assert.False(vm.CanSendComposer);
        Assert.False(((AsyncRelayCommand)vm.SendComposerCommand).CanExecute(null));
        vm.ApplySnapshot(LiveTestData.Ready() with { State = UiState.Speaking });
        Assert.True(vm.CanSendComposer);
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Error,
            Error = new UiErrorInfo { Title = "agy signed out", Message = "Sign in again" },
        });
        Assert.True(vm.CanSendComposer);

        vm.ApplySnapshot(LiveTestData.Ready());
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Orchestrator.OnSubmitText = (_, _) => gate.Task;
        vm.ComposerText = "  Question  ";
        Task sending = vm.SendComposerAsync();
        Assert.True(vm.IsSending);
        Assert.False(vm.CanSendComposer);
        Assert.Equal(("Question", false), Assert.Single(harness.Orchestrator.SubmitTextCalls));
        gate.SetResult(true);
        await sending;
        Assert.False(vm.IsSending);
        Assert.Equal(string.Empty, vm.ComposerText);
        Assert.False(vm.CanSendComposer);

        harness.Orchestrator.OnSubmitText = (_, _) => Task.FromResult(false);
        vm.ComposerText = "keep rejected";
        await vm.SendComposerAsync();
        Assert.Equal("keep rejected", vm.ComposerText);
        ToastItem rejected = harness.Toasts.Toasts.Last();
        Assert.Equal("Cannot send while listening, thinking, or compacting", rejected.Message);
        Assert.Equal(ToastKind.Error, rejected.Kind);

        harness.Orchestrator.OnSubmitText = (_, _) => Task.FromException<bool>(new InvalidOperationException("boom"));
        await vm.SendComposerAsync();
        Assert.Equal("keep rejected", vm.ComposerText);
        ToastItem failed = harness.Toasts.Toasts.Last();
        Assert.Equal("Could not send message: boom", failed.Message);
        Assert.Equal(ToastKind.Error, failed.Kind);

        var gate2 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Orchestrator.OnSubmitText = (_, _) => gate2.Task;
        vm.ComposerText = "first draft";
        Task slow = vm.SendComposerAsync();
        vm.ComposerText = "second draft";
        gate2.SetResult(true);
        await slow;
        Assert.Equal("second draft", vm.ComposerText);
        Assert.False(vm.IsSending);
    }

    [Fact]
    public async Task Speak_typed_replies_toggle_persists_reverts_and_passes_value_to_submit()
    {
        var config = new LiveFakeConfigService();
        using var harness = new LiveHarness(configService: config);
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Ui = new UiSettingsView { SpeakTypedReplies = true },
        });
        Assert.True(vm.SpeakTypedReplies);
        Assert.Empty(config.Patches);

        vm.ToggleSpeakTypedRepliesCommand.Execute(null);
        Assert.False(vm.SpeakTypedReplies);
        ConfigPatch first = Assert.Single(config.Patches);
        Assert.False(first.Ui?.SpeakTypedReplies);
        Assert.Null(first.Audio);
        Assert.Null(first.Hotkeys);

        vm.ToggleSpeakTypedRepliesCommand.Execute(null);
        Assert.True(vm.SpeakTypedReplies);
        Assert.Equal(2, config.Patches.Count);
        Assert.True(config.Patches[1].Ui?.SpeakTypedReplies);

        config.OnPatch = _ => Task.FromException<ConfigPatchResult>(new InvalidOperationException("disk full"));
        vm.ToggleSpeakTypedRepliesCommand.Execute(null);
        Assert.True(vm.SpeakTypedReplies);
        Assert.Equal(3, config.Patches.Count);
        ToastItem failure = harness.Toasts.Toasts.Last();
        Assert.Equal("Could not save speak-replies setting: disk full", failure.Message);
        Assert.Equal(ToastKind.Error, failure.Kind);

        vm.ComposerText = "hello";
        await ((AsyncRelayCommand)vm.SendComposerCommand).ExecuteAsync();
        Assert.Equal(("hello", true), Assert.Single(harness.Orchestrator.SubmitTextCalls));

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Ui = new UiSettingsView { SpeakTypedReplies = false },
        });
        Assert.False(vm.SpeakTypedReplies);
        vm.ComposerText = "quiet";
        await ((AsyncRelayCommand)vm.SendComposerCommand).ExecuteAsync();
        Assert.Equal(("quiet", false), harness.Orchestrator.SubmitTextCalls[^1]);
    }

    [Fact]
    public async Task Smart_paste_stages_poe2_item_without_inserting_text()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready());
        vm.ComposerText = "draft";
        harness.Clipboard.Text = SampleItem;
        var inserted = new List<string>();

        await vm.SmartPasteAsync(inserted.Add);

        Assert.Empty(inserted);
        Assert.Equal("draft", vm.ComposerText);
        Assert.Equal(SampleItem, Assert.Single(harness.Orchestrator.StagedTexts));
        Assert.Equal(0, harness.Orchestrator.StageImageCalls);
        ToastItem toast = Assert.Single(harness.Toasts.Toasts);
        Assert.Equal("Staged item: Brimstone Weaver", toast.Message);
        Assert.Equal(ToastKind.Success, toast.Kind);

        harness.Orchestrator.StagedTexts.Clear();
        harness.Toasts.Clear();
        harness.Clipboard.Text = "Item Class: Wands\nRarity: Rare";
        await vm.SmartPasteAsync(inserted.Add);
        Assert.Empty(inserted);
        Assert.Single(harness.Orchestrator.StagedTexts);
        Assert.Equal("Staged item: Wands", harness.Toasts.Toasts.Last().Message);
    }

    [Fact]
    public async Task Smart_paste_prefers_image_over_plain_text_and_falls_through()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready());
        var inserted = new List<string>();

        harness.Orchestrator.OnStageImage = () => Task.FromResult(true);
        harness.Clipboard.Text = null;
        await vm.SmartPasteAsync(inserted.Add);
        Assert.Empty(inserted);
        Assert.Empty(harness.Orchestrator.StagedTexts);
        Assert.Equal("Staged clipboard image", Assert.Single(harness.Toasts.Toasts).Message);
        Assert.Equal(ToastKind.Success, harness.Toasts.Toasts.Last().Kind);

        harness.Toasts.Clear();
        harness.Clipboard.Text = "plain clipboard text";
        await vm.SmartPasteAsync(inserted.Add);
        Assert.Empty(inserted);
        Assert.Equal("Staged clipboard image", Assert.Single(harness.Toasts.Toasts).Message);

        harness.Toasts.Clear();
        harness.Orchestrator.OnStageImage = () => Task.FromResult(false);
        await vm.SmartPasteAsync(inserted.Add);
        Assert.Equal(["plain clipboard text"], inserted);
        Assert.Empty(harness.Toasts.Toasts);

        inserted.Clear();
        harness.Clipboard.Text = "not a poe item";
        harness.Orchestrator.OnStageImage = () => Task.FromResult(true);
        await vm.SmartPasteAsync(inserted.Add);
        Assert.Empty(inserted);
        Assert.Equal("Staged clipboard image", Assert.Single(harness.Toasts.Toasts).Message);

        harness.Toasts.Clear();
        harness.Clipboard.Text = null;
        harness.Orchestrator.OnStageImage = () => Task.FromResult(false);
        await vm.SmartPasteAsync(inserted.Add);
        Assert.Empty(inserted);
        Assert.Empty(harness.Toasts.Toasts);

        harness.Orchestrator.OnStageImage = () => Task.FromException<bool>(new InvalidOperationException("img fail"));
        await vm.SmartPasteAsync(inserted.Add);
        Assert.Empty(inserted);
        Assert.Equal("Could not stage clipboard image: img fail", harness.Toasts.Toasts.Last().Message);

        harness.Toasts.Clear();
        harness.Clipboard.Text = "still plain";
        await vm.SmartPasteAsync(inserted.Add);
        Assert.Equal(["still plain"], inserted);
        Assert.Equal("Could not stage clipboard image: img fail", harness.Toasts.Toasts.Last().Message);
    }

    [Fact]
    public async Task Paste_plain_text_inserts_items_and_handles_clipboard_and_stage_errors()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready());
        var inserted = new List<string>();

        harness.Clipboard.Text = SampleItem;
        await vm.PastePlainTextAsync(inserted.Add);
        Assert.Equal([SampleItem], inserted);
        Assert.Empty(harness.Orchestrator.StagedTexts);
        Assert.Equal(0, harness.Orchestrator.StageImageCalls);

        inserted.Clear();
        harness.Clipboard.Text = null;
        await vm.PastePlainTextAsync(inserted.Add);
        Assert.Empty(inserted);

        harness.Clipboard.ReadError = new InvalidOperationException("read fail");
        await vm.PastePlainTextAsync(inserted.Add);
        Assert.Empty(inserted);
        Assert.Equal("Could not paste: read fail", harness.Toasts.Toasts.Last().Message);

        harness.Toasts.Clear();
        await vm.SmartPasteAsync(inserted.Add);
        Assert.Empty(inserted);
        ToastItem readError = Assert.Single(harness.Toasts.Toasts);
        Assert.Equal("Could not read clipboard: read fail", readError.Message);
        Assert.Equal(ToastKind.Error, readError.Kind);

        harness.Toasts.Clear();
        harness.Clipboard.ReadError = null;
        harness.Clipboard.Text = SampleItem;
        harness.Orchestrator.OnStageText = _ => throw new InvalidOperationException("stage failed");
        await vm.SmartPasteAsync(inserted.Add);
        Assert.Empty(inserted);
        Assert.Equal("Could not stage item: stage failed", harness.Toasts.Toasts.Last().Message);
        Assert.Equal(0, harness.Orchestrator.StageImageCalls);
    }

    [Fact]
    public async Task Attach_actions_route_snap_actions_or_image_and_toast_errors()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready());

        await vm.AttachScreenAsync();
        ActionEvent screen = Assert.Single(harness.Orchestrator.ActionEvents);
        Assert.Equal(HotkeyActionKind.SnapVision, screen.Action);
        Assert.True(screen.Timestamp >= 0);

        harness.Clipboard.Text = SampleItem;
        await vm.AttachClipboardAsync();
        Assert.Equal(2, harness.Orchestrator.ActionEvents.Count);
        Assert.Equal(HotkeyActionKind.SnapClipboard, harness.Orchestrator.ActionEvents[1].Action);
        Assert.Equal(0, harness.Orchestrator.StageImageCalls);

        harness.Clipboard.Text = null;
        harness.Orchestrator.OnStageImage = () => Task.FromResult(true);
        await vm.AttachClipboardAsync();
        Assert.Equal(1, harness.Orchestrator.StageImageCalls);
        Assert.Empty(harness.Toasts.Toasts);

        harness.Orchestrator.OnStageImage = () => Task.FromResult(false);
        await vm.AttachClipboardAsync();
        ToastItem empty = Assert.Single(harness.Toasts.Toasts);
        Assert.Equal("Clipboard is empty", empty.Message);
        Assert.Equal(ToastKind.Info, empty.Kind);

        harness.Toasts.Clear();
        harness.Orchestrator.OnAction = _ => Task.FromException(new InvalidOperationException("nope"));
        await vm.AttachScreenAsync();
        Assert.Equal("Could not stage screenshot: nope", Assert.Single(harness.Toasts.Toasts).Message);

        harness.Toasts.Clear();
        harness.Clipboard.ReadError = new InvalidOperationException("read boom");
        await vm.AttachClipboardAsync();
        Assert.Equal("Could not stage clipboard: read boom", Assert.Single(harness.Toasts.Toasts).Message);

        vm.ApplySnapshot(LiveTestData.Ready() with { State = UiState.Starting });
        Assert.False(vm.AttachScreenCommand.CanExecute(null));
        Assert.False(vm.AttachClipboardCommand.CanExecute(null));
        vm.ApplySnapshot(LiveTestData.Ready());
        Assert.True(vm.AttachScreenCommand.CanExecute(null));
        Assert.True(vm.AttachClipboardCommand.CanExecute(null));
    }

    [Fact]
    public async Task Tap_mode_copy_press_release_second_press_and_state_reset()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        UiSnapshot tap = LiveTestData.Ready() with
        {
            Ui = new UiSettingsView { RecordingMode = "tap_silence" },
        };
        vm.ApplySnapshot(tap);

        Assert.True(vm.IsTapMode);
        Assert.Equal("tap_silence", vm.RecordingMode);
        Assert.Equal("Tap", vm.PttVerb);
        Assert.Equal("Tap to finish", vm.PttPressedText);
        Assert.Equal("F8 Talk \u00B7 Tap F9 + Screenshot", vm.ReadyHint);
        Assert.Equal("F8 Talk \u00B7 Tap F9 + Screenshot", vm.StatusDetail);
        Assert.DoesNotContain("Hold a key in game", vm.WelcomeDescription, StringComparison.Ordinal);
        Assert.DoesNotContain("Tap a key in game", vm.WelcomeDescription, StringComparison.Ordinal);
        Assert.Equal(
            "Press once to start, again to stop, with a screenshot of what is on screen. Staged clipboard items attach too.",
            vm.VisionHintText);
        Assert.Equal("Grab live clipboard text on demand (optional)", vm.ClipboardHintText);
        Assert.Equal(
            "Press once to start, again to stop. Ask out loud; staged clipboard items attach automatically.",
            vm.TalkHintText);
        Assert.Equal("Copy items with Ctrl+C to stage them, or just type / paste below.", vm.WelcomeFooterHint);
        Assert.Equal("Tap to ask without screen or clipboard", vm.VoiceHintText);
        Assert.Equal("Tap F9 Talk + Screenshot", vm.VisionButtonName);
        Assert.Equal("Tap F9 Talk + Screenshot", vm.VisionButtonTooltip);
        Assert.Equal("Tap Clipboard", vm.ClipboardButtonName);
        Assert.Equal("Tap Clipboard", vm.ClipboardButtonTooltip);
        Assert.Equal("Tap Voice", vm.VoiceButtonName);

        await vm.PressPtt(PttMode.Vision);
        Assert.Single(harness.Orchestrator.PttEvents);
        Assert.Equal(PttAction.Press, harness.Orchestrator.PttEvents[0].Action);
        Assert.True(vm.IsVisionPressed);
        Assert.Equal("Tap to finish", vm.VisionButtonName);
        Assert.Equal("Tap to finish", vm.VisionButtonTooltip);

        await vm.ReleasePtt(PttMode.Vision);
        Assert.Single(harness.Orchestrator.PttEvents);
        Assert.True(vm.IsVisionPressed);

        vm.ApplySnapshot(tap with { State = UiState.Listening, Mode = PttMode.Vision });
        Assert.True(vm.IsVisionPressed);
        Assert.Equal("Pause to send or tap to finish", vm.StatusDetail);
        Assert.Equal("Listening \u00b7 0:00", vm.StatusHeadline);

        await vm.PressPtt(PttMode.Clipboard);
        Assert.Equal(2, harness.Orchestrator.PttEvents.Count);
        Assert.Equal(PttAction.Press, harness.Orchestrator.PttEvents[1].Action);
        Assert.Equal(PttMode.Clipboard, harness.Orchestrator.PttEvents[1].Mode);
        Assert.True(vm.IsVisionPressed);
        Assert.False(vm.IsClipboardPressed);

        vm.ApplyStateEvent(UiState.Thinking, PttMode.Clipboard, string.Empty, null);
        Assert.False(vm.IsVisionPressed);
        Assert.False(vm.IsClipboardPressed);
        Assert.Equal("Tap F9 Talk + Screenshot", vm.VisionButtonName);

        await vm.PressPtt(PttMode.Voice);
        Assert.True(vm.IsVoicePressed);
        vm.ApplyStateEvent(UiState.Ready, null, string.Empty, null);
        Assert.False(vm.IsVoicePressed);
        Assert.Equal("F8 Talk \u00B7 Tap F9 + Screenshot", vm.StatusDetail);

        vm.ApplySnapshot(tap with { State = UiState.Ready, Detail = "No speech detected" });
        Assert.Equal("No speech detected", vm.StatusDetail);
        vm.ApplySnapshot(tap with { State = UiState.Ready, Detail = string.Empty });
        Assert.Equal("F8 Talk \u00B7 Tap F9 + Screenshot", vm.StatusDetail);

        UiSnapshot hold = LiveTestData.Ready();
        vm.ApplySnapshot(hold with { State = UiState.Listening });
        Assert.False(vm.IsTapMode);
        Assert.Equal("Release to send", vm.StatusDetail);
        vm.ApplySnapshot(hold);
        Assert.Equal("F8 Talk \u00B7 Hold F9 + Screenshot", vm.StatusDetail);
        Assert.Equal("Hold", vm.PttVerb);
        Assert.Equal("Release to send", vm.PttPressedText);
        Assert.Equal("Hold F9 Talk + Screenshot", vm.VisionButtonName);
        Assert.DoesNotContain("Hold a key in game", vm.WelcomeDescription, StringComparison.Ordinal);
        Assert.Equal(
            "Hold to talk with a screenshot of what is on screen. Staged clipboard items attach too.",
            vm.VisionHintText);
        Assert.Equal("Grab live clipboard text on demand (optional)", vm.ClipboardHintText);
        Assert.Equal(
            "Hold to talk. Ask out loud; staged clipboard items attach automatically.",
            vm.TalkHintText);
        Assert.Equal("Hold to ask without screen or clipboard", vm.VoiceHintText);

        await vm.PressPtt(PttMode.Vision);
        Assert.True(vm.IsVisionPressed);
        Assert.Equal("Release to send", vm.VisionButtonName);
        await vm.ReleasePtt(PttMode.Vision);
        Assert.False(vm.IsVisionPressed);
        Assert.Equal(PttAction.Release, harness.Orchestrator.PttEvents[^1].Action);
    }

    [Fact]
    public void Empty_state_key_instructions_track_mode_custom_hotkeys_and_hot_reload_snapshots()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        var changed = new List<string?>();
        vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        UiSnapshot hold = LiveTestData.Ready();
        vm.ApplySnapshot(hold);
        Assert.Equal("F8", vm.ConversationKey);
        Assert.Equal("F9", vm.VisionKey);
        Assert.DoesNotContain("Hold a key in game", vm.WelcomeDescription, StringComparison.Ordinal);
        Assert.StartsWith("Hold to talk", vm.TalkHintText, StringComparison.Ordinal);
        Assert.StartsWith("Hold to talk", vm.VisionHintText, StringComparison.Ordinal);
        Assert.DoesNotContain('\u2014', vm.WelcomeDescription);
        Assert.DoesNotContain('\u2014', vm.TalkHintText);
        Assert.DoesNotContain('\u2014', vm.VisionHintText);

        changed.Clear();
        UiSnapshot tap = hold with { Ui = new UiSettingsView { RecordingMode = "tap_silence" } };
        vm.ApplySnapshot(tap);
        Assert.True(vm.IsTapMode);
        Assert.Contains(nameof(LiveViewModel.TalkHintText), changed);
        Assert.Contains(nameof(LiveViewModel.VisionHintText), changed);
        Assert.Contains(nameof(LiveViewModel.WelcomeDescription), changed);
        Assert.StartsWith("Press once to start, again to stop", vm.TalkHintText, StringComparison.Ordinal);
        Assert.StartsWith("Press once to start, again to stop", vm.VisionHintText, StringComparison.Ordinal);
        Assert.DoesNotContain("Hold a key in game", vm.WelcomeDescription, StringComparison.Ordinal);
        Assert.DoesNotContain("Tap a key in game", vm.WelcomeDescription, StringComparison.Ordinal);

        changed.Clear();
        UiSnapshot rebound = tap with
        {
            Hotkeys = LiveTestData.Hotkeys() with { Conversation = "f6", PttVision = "Insert" },
        };
        vm.ApplySnapshot(rebound);
        Assert.Equal("F6", vm.ConversationKey);
        Assert.Equal("Insert", vm.VisionKey);
        Assert.Contains(nameof(LiveViewModel.ConversationKey), changed);
        Assert.Contains(nameof(LiveViewModel.VisionKey), changed);
        Assert.Contains(nameof(LiveViewModel.TalkHintText), changed);
        Assert.Contains(nameof(LiveViewModel.VisionHintText), changed);
        Assert.StartsWith("Press once to start, again to stop", vm.TalkHintText, StringComparison.Ordinal);
        Assert.StartsWith("Press once to start, again to stop", vm.VisionHintText, StringComparison.Ordinal);

        // Hot-reload snapshots switch keybinds and input mode without restarting.
        changed.Clear();
        UiSnapshot hotReloaded = rebound with
        {
            Ui = new UiSettingsView { RecordingMode = "hold" },
            Hotkeys = LiveTestData.Hotkeys() with { Conversation = "CTRL+F6", PttVision = "F10" },
        };
        vm.ApplySnapshot(hotReloaded);
        Assert.Equal("CTRL+F6", vm.ConversationKey);
        Assert.Equal("F10", vm.VisionKey);
        Assert.False(vm.IsTapMode);
        Assert.Contains(nameof(LiveViewModel.ConversationKey), changed);
        Assert.Contains(nameof(LiveViewModel.VisionKey), changed);
        Assert.Contains(nameof(LiveViewModel.IsTapMode), changed);
        Assert.Contains(nameof(LiveViewModel.TalkHintText), changed);
        Assert.Contains(nameof(LiveViewModel.VisionHintText), changed);
        Assert.StartsWith("Hold to talk", vm.TalkHintText, StringComparison.Ordinal);
        Assert.StartsWith("Hold to talk", vm.VisionHintText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Conversation_mode_properties_pill_text_and_status_follow_snapshots_and_compact_state()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        UiSnapshot ready = LiveTestData.Ready();
        vm.ApplySnapshot(ready);

        Assert.False(vm.IsConversationActive);
        Assert.Equal("F8", vm.ConversationKey);
        Assert.Equal("Mic live \u00b7 F8", vm.ConversationPillText);
        Assert.Equal(
            "Hands-free conversation active. Click or press F8 to end.",
            vm.ConversationPillTooltip);
        Assert.Equal("Ready", vm.StatusHeadline);
        Assert.Equal("F8 Talk \u00B7 Hold F9 + Screenshot", vm.StatusDetail);

        UiSnapshot active = ready with { ConversationActive = true };
        vm.ApplySnapshot(active);
        Assert.True(vm.IsConversationActive);
        Assert.Equal("Live \u00b7 Waiting", vm.StatusHeadline);
        Assert.Equal("Press F8 to end", vm.StatusDetail);

        vm.ApplyStateEvent(UiState.Listening, PttMode.Voice, string.Empty, null);
        Assert.True(vm.IsConversationActive);
        Assert.Equal("Live \u00b7 Listening", vm.StatusHeadline);
        Assert.Equal("0:00 \u00b7 Press F8 to end", vm.StatusDetail);

        vm.ApplySnapshot(active with { State = UiState.Listening, RecordingElapsedS = 4 });
        Assert.Equal("Live \u00b7 Listening", vm.StatusHeadline);
        Assert.Equal("0:04 \u00b7 Press F8 to end", vm.StatusDetail);

        vm.ApplySnapshot(active with { State = UiState.Thinking });
        Assert.Equal("Live \u00b7 Thinking...", vm.StatusHeadline);
        Assert.Equal("Press F8 to end", vm.StatusDetail);

        vm.ApplySnapshot(active with { State = UiState.Speaking });
        Assert.Equal("Live \u00b7 Speaking", vm.StatusHeadline);
        Assert.Equal("Press F8 to end", vm.StatusDetail);

        vm.ApplySnapshot(active);
        vm.SetAdaptiveState(AdaptiveState.Compact, 560);
        Assert.True(vm.IsCompact);
        Assert.Equal("Mic live", vm.ConversationPillText);
        Assert.Equal(
            "Hands-free conversation active. Click or press F8 to end.",
            vm.ConversationPillTooltip);

        vm.SetAdaptiveState(AdaptiveState.Wide, 1280);
        Assert.False(vm.IsCompact);
        Assert.Equal("Mic live \u00b7 F8", vm.ConversationPillText);

        vm.ApplySnapshot(active with { Hotkeys = LiveTestData.Hotkeys() with { Conversation = "" } });
        Assert.Equal(string.Empty, vm.ConversationKey);
        Assert.Equal("Mic live", vm.ConversationPillText);
        Assert.Equal(
            "Hands-free conversation active. Click to end.",
            vm.ConversationPillTooltip);
        Assert.Equal("Click Mic live to end", vm.StatusDetail);

        vm.ApplySnapshot(active with { Hotkeys = LiveTestData.Hotkeys() with { Conversation = "ctrl+f8" } });
        Assert.Equal("CTRL+F8", vm.ConversationKey);
        Assert.Equal("Mic live \u00b7 CTRL+F8", vm.ConversationPillText);
        Assert.Equal(
            "Hands-free conversation active. Click or press CTRL+F8 to end.",
            vm.ConversationPillTooltip);
        Assert.Equal("Press CTRL+F8 to end", vm.StatusDetail);

        var command = Assert.IsType<AsyncRelayCommand>(vm.ToggleConversationCommand);
        await command.ExecuteAsync();
        Assert.Equal(1, harness.Orchestrator.ToggleConversationCalls);

        harness.Orchestrator.OnToggleConversation = () => Task.FromException(new InvalidOperationException("nope"));
        await command.ExecuteAsync();
        Assert.Equal(2, harness.Orchestrator.ToggleConversationCalls);
        Assert.Equal(
            "Could not toggle conversation mode: nope",
            harness.Toasts.Toasts[^1].Message);
    }

    [Fact]
    public void Conversation_blocked_and_idle_timeout_ready_details_surface_in_status_detail()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        UiSnapshot ready = LiveTestData.Ready();

        vm.ApplySnapshot(ready with
        {
            State = UiState.Ready,
            Detail = "Unmute voice replies to start conversation mode",
        });
        Assert.False(vm.IsConversationActive);
        Assert.Equal("Unmute voice replies to start conversation mode", vm.StatusDetail);

        vm.ApplySnapshot(ready with
        {
            State = UiState.Ready,
            Detail = "Conversation ended (idle timeout)",
        });
        Assert.Equal("Conversation ended (idle timeout)", vm.StatusDetail);

        vm.ApplySnapshot(ready with { State = UiState.Ready, Detail = string.Empty });
        Assert.Equal("F8 Talk \u00B7 Hold F9 + Screenshot", vm.StatusDetail);
    }

    [Fact]
    public void Starter_prompts_tailor_to_poe2_general_and_custom_game_profiles_and_update_on_switch()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        var changedProps = new List<string?>();
        vm.PropertyChanged += (_, args) => changedProps.Add(args.PropertyName);

        // PoE2 profile (exact casing and uppercase)
        vm.ApplySnapshot(LiveTestData.Ready());
        Assert.Equal(
            [
                "Review my current build goals",
                "How do I check an item with Ctrl+C?",
                "What should I prioritize early in the campaign?",
            ],
            vm.StarterPrompts);
        Assert.All(vm.StarterPrompts, p => Assert.DoesNotContain('\u2014', p));

        changedProps.Clear();
        vm.ApplySnapshot(LiveTestData.Ready() with { ActiveProfile = "POE2" });
        Assert.Equal(3, vm.StarterPrompts.Count);
        Assert.Equal("Review my current build goals", vm.StarterPrompts[0]);

        // General profile
        changedProps.Clear();
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            ActiveProfile = "general",
            Profiles = [new ProfileSummary { Key = "general", DisplayName = "General Gaming" }],
        });
        Assert.Contains(nameof(LiveViewModel.StarterPrompts), changedProps);
        Assert.Equal(
            [
                "How do voice and screenshot hotkeys work?",
                "Give me a quick tip on using Backseat while playing",
                "How do I set up a profile for my favorite game?",
            ],
            vm.StarterPrompts);
        Assert.All(vm.StarterPrompts, p => Assert.DoesNotContain('\u2014', p));

        // Custom game profile
        changedProps.Clear();
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            ActiveProfile = "elden-ring",
            Profiles = [new ProfileSummary { Key = "elden-ring", DisplayName = "Elden Ring" }],
        });
        Assert.Contains(nameof(LiveViewModel.StarterPrompts), changedProps);
        Assert.Equal(
            [
                "What can you help me with in Elden Ring?",
                "How do I ask about what is on my screen?",
                "Save a starter goal for my Elden Ring run",
            ],
            vm.StarterPrompts);
        Assert.All(vm.StarterPrompts, p => Assert.DoesNotContain('\u2014', p));

        // Custom game with blank display name falls back cleanly to profile key
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            ActiveProfile = "factorio",
            Profiles = [new ProfileSummary { Key = "factorio", DisplayName = "   " }],
        });
        Assert.Equal("What can you help me with in factorio?", vm.StarterPrompts[0]);
        Assert.Equal("Save a starter goal for my factorio run", vm.StarterPrompts[2]);
    }

    [Fact]
    public async Task Starter_prompt_click_submits_text_dismisses_hints_and_invokes_callback_once()
    {
        int dismissedCount = 0;
        using var harness = new LiveHarness(
            firstRunHintsDismissed: false,
            onFirstRunHintsDismissed: () => dismissedCount++);
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Ui = new UiSettingsView { SpeakTypedReplies = true },
        });
        vm.ComposerText = "existing draft";

        Assert.True(vm.ShowPlayerProfilePrompt);
        Assert.False(vm.ShowStarterPrompts);
        Assert.False(vm.IsFirstRunHintsDismissed);

        vm.SkipPlayerProfilePromptCommand.Execute(null);
        Assert.False(vm.ShowPlayerProfilePrompt);
        Assert.True(vm.ShowStarterPrompts);
        Assert.False(vm.IsFirstRunHintsDismissed);

        string prompt = vm.StarterPrompts[1];
        Assert.True(vm.UseStarterPromptCommand.CanExecute(prompt));
        await vm.UseStarterPromptCommand.ExecuteAsync(prompt);

        Assert.True(vm.IsFirstRunHintsDismissed);
        Assert.False(vm.ShowStarterPrompts);
        Assert.Equal(1, dismissedCount);
        Assert.Equal((prompt, true), Assert.Single(harness.Orchestrator.SubmitTextCalls));
        Assert.Equal("existing draft", vm.ComposerText);

        // Subsequent turn does not invoke callback a second time
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            TurnCount = 1,
            Turns = [LiveTestData.Turn("t1")],
        });
        Assert.Equal(1, dismissedCount);
        Assert.False(vm.ShowStarterPrompts);
    }

    [Fact]
    public async Task Starter_prompts_auto_hide_on_first_turn_active_conversation_or_initial_dismissed_flag()
    {
        // Initially dismissed via persisted UiWindowState
        int dismissedAlreadyCount = 0;
        using var alreadyDismissed = new LiveHarness(
            firstRunHintsDismissed: true,
            onFirstRunHintsDismissed: () => dismissedAlreadyCount++);
        alreadyDismissed.ViewModel.ApplySnapshot(LiveTestData.Ready());
        Assert.True(alreadyDismissed.ViewModel.IsFirstRunHintsDismissed);
        Assert.False(alreadyDismissed.ViewModel.ShowStarterPrompts);
        Assert.Equal(0, dismissedAlreadyCount);

        // Active conversation hides chips temporarily without permanently dismissing
        int dismissedCount = 0;
        using var harness = new LiveHarness(
            firstRunHintsDismissed: false,
            onFirstRunHintsDismissed: () => dismissedCount++,
            isPlayerProfilePromptDismissed: _ => true);
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready());
        Assert.False(vm.ShowPlayerProfilePrompt);
        Assert.True(vm.ShowStarterPrompts);

        vm.ApplySnapshot(LiveTestData.Ready() with { ConversationActive = true });
        Assert.False(vm.ShowStarterPrompts);
        Assert.False(vm.IsFirstRunHintsDismissed);
        Assert.Equal(0, dismissedCount);

        vm.ApplySnapshot(LiveTestData.Ready() with { ConversationActive = false });
        Assert.True(vm.ShowStarterPrompts);

        // Starting state disables starter prompt command
        vm.ApplySnapshot(LiveTestData.Ready() with { State = UiState.Starting });
        Assert.False(vm.UseStarterPromptCommand.CanExecute(vm.StarterPrompts[0]));

        // First turn arriving permanently dismisses starter hints even after reset
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            TurnCount = 1,
            Turns = [LiveTestData.Turn("t1")],
        });
        Assert.True(vm.IsFirstRunHintsDismissed);
        Assert.False(vm.ShowStarterPrompts);
        Assert.Equal(1, dismissedCount);

        await ((AsyncRelayCommand)vm.ResetSessionCommand).ExecuteAsync();
        Assert.Empty(vm.Turns);
        Assert.True(vm.IsFirstRunHintsDismissed);
        Assert.False(vm.ShowStarterPrompts);
        Assert.Equal(1, dismissedCount);
    }

    [Fact]
    public async Task NoticeRaised_from_background_thread_marshals_trimmed_info_toast_onto_ui_dispatcher()
    {
        var dispatcher = new QueuedUiDispatcher();
        using ToastService toasts = CreateNoticeToasts();
        var orchestrator = new LiveNoticeOrchestrator();
        using var vm = new LiveViewModel(
            dispatcher,
            toasts,
            orchestrator,
            memory: null,
            clipboard: new LiveFakeClipboard());

        await Task.Run(() => orchestrator.Raise(new UiNotice("  Clipboard skipped on F10.  ")));

        Assert.Empty(toasts.Toasts);
        Assert.Equal(1, dispatcher.BeginInvokeCalls);

        dispatcher.RunPending();

        ToastItem toast = Assert.Single(toasts.Toasts);
        Assert.Equal("Clipboard skipped on F10.", toast.Message);
        Assert.Equal(ToastKind.Info, toast.Kind);
    }

    [Fact]
    public void NoticeRaised_ignores_null_or_whitespace_messages()
    {
        using ToastService toasts = CreateNoticeToasts();
        var orchestrator = new LiveNoticeOrchestrator();
        using var vm = new LiveViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            orchestrator,
            memory: null,
            clipboard: new LiveFakeClipboard());

        orchestrator.Raise(null!);
        orchestrator.Raise(new UiNotice(string.Empty));
        orchestrator.Raise(new UiNotice("   \t\n "));
        orchestrator.Raise(new UiNotice(null!));

        Assert.Empty(toasts.Toasts);
    }

    [Fact]
    public void Dispose_unsubscribes_notice_source_and_is_idempotent()
    {
        using ToastService toasts = CreateNoticeToasts();
        var orchestrator = new LiveNoticeOrchestrator();
        var vm = new LiveViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            orchestrator,
            memory: null,
            clipboard: new LiveFakeClipboard());

        orchestrator.Raise(new UiNotice("before"));
        Assert.Single(toasts.Toasts);
        Assert.Equal(1, orchestrator.SubscriberCount);

        toasts.Clear();
        vm.Dispose();
        vm.Dispose();

        Assert.Equal(0, orchestrator.SubscriberCount);
        orchestrator.Raise(new UiNotice("after"));
        Assert.Empty(toasts.Toasts);
    }

    [Fact]
    public void Orchestrator_without_notice_source_constructs_and_disposes_cleanly()
    {
        using var harness = new LiveHarness();

        Assert.False(harness.Orchestrator is IUiNoticeSource);
        harness.ViewModel.Dispose();
        harness.ViewModel.Dispose();
        Assert.Empty(harness.Toasts.Toasts);
    }

    [Theory]
    [InlineData("error", ToastKind.Error)]
    [InlineData("ERROR", ToastKind.Error)]
    [InlineData("warning", ToastKind.Info)]
    [InlineData("info", ToastKind.Info)]
    [InlineData("", ToastKind.Info)]
    public void NoticeRaised_maps_severity_to_toast_kind(string severity, ToastKind expected)
    {
        using ToastService toasts = CreateNoticeToasts();
        var orchestrator = new LiveNoticeOrchestrator();
        using var vm = new LiveViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            orchestrator,
            memory: null,
            clipboard: new LiveFakeClipboard());

        orchestrator.Raise(new UiNotice("  status note  ", severity));

        ToastItem toast = Assert.Single(toasts.Toasts);
        Assert.Equal("status note", toast.Message);
        Assert.Equal(expected, toast.Kind);
    }

    private static ToastService CreateNoticeToasts()
    {
        return new ToastService(
            new ImmediateUiDispatcher(),
            timerFactory: (_, _) => new NoticeTestDisposable());
    }

    private sealed class NoticeTestDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }

    private sealed class QueuedUiDispatcher : IUiDispatcher
    {
        private readonly int _uiThreadId = Environment.CurrentManagedThreadId;
        private readonly Queue<Action> _queue = new();
        private int _beginInvokeCalls;

        public int BeginInvokeCalls => Volatile.Read(ref _beginInvokeCalls);

        public bool CheckAccess() => Environment.CurrentManagedThreadId == _uiThreadId;

        public void BeginInvoke(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);
            Interlocked.Increment(ref _beginInvokeCalls);
            lock (_queue)
            {
                _queue.Enqueue(action);
            }
        }

        public void RunPending()
        {
            while (true)
            {
                Action? next;
                lock (_queue)
                {
                    if (_queue.Count == 0)
                    {
                        return;
                    }

                    next = _queue.Dequeue();
                }

                next!();
            }
        }

        public Task InvokeAsync(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);
            try
            {
                action();
                return Task.CompletedTask;
            }
            catch (Exception ex)
            {
                return Task.FromException(ex);
            }
        }

        public Task InvokeAsync(Func<Task> action)
        {
            ArgumentNullException.ThrowIfNull(action);
            try
            {
                return action() ?? Task.CompletedTask;
            }
            catch (Exception ex)
            {
                return Task.FromException(ex);
            }
        }

        public Task<T> InvokeAsync<T>(Func<T> action)
        {
            ArgumentNullException.ThrowIfNull(action);
            try
            {
                return Task.FromResult(action());
            }
            catch (Exception ex)
            {
                return Task.FromException<T>(ex);
            }
        }

        public Task<T> InvokeAsync<T>(Func<Task<T>> action)
        {
            ArgumentNullException.ThrowIfNull(action);
            try
            {
                return action();
            }
            catch (Exception ex)
            {
                return Task.FromException<T>(ex);
            }
        }
    }
}
