using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Windows.Audio;

namespace Backseat.App.Tests.Services;

internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Root = Path.Combine(Path.GetTempPath(), $"backseat-m3f-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string Combine(params string[] parts)
    {
        string path = Root;
        foreach (string part in parts)
        {
            path = Path.Combine(path, part);
        }

        return path;
    }

    public string WriteFile(string relativePath, string content)
    {
        string path = Combine(relativePath.Split('/', '\\'));
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, content, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

internal sealed class AppTestConfigService : IConfigService
{
    public AppTestConfigService(AppConfig? config = null)
    {
        Config = config ?? new AppConfig();
    }

    public AppConfig Config { get; }

    public int GetViewCalls { get; private set; }

    public List<ConfigPatch> Patches { get; } = [];

    public Func<ConfigPatch, ConfigPatchResult>? OnPatch { get; set; }

    public ConfigView GetView()
    {
        GetViewCalls++;
        return ConfigService.ToView(Config);
    }

    public Task<ConfigPatchResult> PatchAsync(ConfigPatch patch)
    {
        Patches.Add(patch);
        ConfigPatchResult result = OnPatch?.Invoke(patch)
            ?? new ConfigPatchResult { Config = ConfigService.ToView(Config), RestartRequired = [] };
        return Task.FromResult(result);
    }
}

internal sealed class AppTestAudioDeviceService : IAudioDeviceService
{
    public DevicesResponse Response { get; set; } = new()
    {
        Inputs = [new AudioDeviceInfo { Index = 0, Name = "Microphone", IsDefault = true }],
        Outputs = [new AudioDeviceInfo { Index = 0, Name = "Headphones", IsDefault = true }],
    };

    public Task<DevicesResponse> GetAsync() => Task.FromResult(Response);
}

internal sealed class AppTestClipboard : IClipboard
{
    public string? Text { get; set; }

    public string? ReadText(int maxChars = 12000) => Text;

    public void WriteText(string text) => Text = text;
}

internal sealed class AppTestRecorder : IAudioRecorder
{
    public event Action<double, double>? LevelChanged;

    public int StartStreamCalls { get; private set; }

    public int BeginRecordingCalls { get; private set; }

    public int EndRecordingCalls { get; private set; }

    public bool Disposed { get; private set; }

    public void StartStream() => StartStreamCalls++;

    public void BeginRecording() => BeginRecordingCalls++;

    public float[] EndRecording()
    {
        EndRecordingCalls++;
        return [];
    }

    public void RaiseLevel(double level, double elapsed) => LevelChanged?.Invoke(level, elapsed);

    public void Dispose() => Disposed = true;
}

internal sealed class AppTestPlayer : IAudioPlayer
{
    public List<SpeechPcm> Enqueued { get; } = [];

    public int StartCalls { get; private set; }

    public int CancelCalls { get; private set; }

    public int CloseCalls { get; private set; }

    public bool Disposed { get; private set; }

    public void Start() => StartCalls++;

    public void Enqueue(SpeechPcm pcm) => Enqueued.Add(pcm);

    public void Cancel() => CancelCalls++;

    public Task<bool> WaitUntilDoneAsync(TimeSpan? timeout = null, CancellationToken ct = default) =>
        Task.FromResult(true);

    public void Close() => CloseCalls++;

    public void Dispose() => Disposed = true;
}

internal sealed class AppTestScreenCapture : IScreenCapture
{
    public int CaptureCalls { get; private set; }

    public CapturedImage? Capture(ScreenConfig cfg)
    {
        CaptureCalls++;
        return null;
    }
}

internal sealed class AppTestHotkeyService : IHotkeyService
{
    public event Action<PttEvent>? PttReceived;

    public event Action<ActionEvent>? ActionReceived;

    public int StartCalls { get; private set; }

    public int StopCalls { get; private set; }

    public List<HotkeysConfig> Reloads { get; } = [];

    public bool Started { get; private set; }

    public bool Disposed { get; private set; }

    public void Start()
    {
        StartCalls++;
        Started = true;
    }

    public void Stop()
    {
        StopCalls++;
        Started = false;
    }

    public void Reload(HotkeysConfig cfg)
    {
        Reloads.Add(cfg);
    }

    public void RaisePtt(PttEvent evt) => PttReceived?.Invoke(evt);

    public void RaiseAction(ActionEvent evt) => ActionReceived?.Invoke(evt);

    public void Dispose() => Disposed = true;
}

internal sealed class AppTestAudioTestService : IAudioTestService
{
    public int StartCalls { get; private set; }

    public int StopMicTestCalls { get; private set; }

    public int DisposeCalls { get; private set; }

    public string? LastInputDevice { get; private set; }

    public Action<float?>? ProbabilityCallback { get; private set; }

    public void StartMicTest(string? inputDeviceName, Action<float> onLevel, Action<string> onError)
    {
        StartCalls++;
        LastInputDevice = inputDeviceName;
    }

    public void StartMicTest(
        string? inputDeviceName,
        Action<float> onLevel,
        Action<string> onError,
        Action<float?>? onSpeechProbability)
    {
        StartCalls++;
        LastInputDevice = inputDeviceName;
        ProbabilityCallback = onSpeechProbability;
    }

    public void StopMicTest() => StopMicTestCalls++;

    public Task PlayTestChimeAsync(string? outputDeviceName, double volume, CancellationToken ct = default) =>
        Task.CompletedTask;

    public void Dispose() => DisposeCalls++;
}

internal sealed class AppTestVoiceActivityDetector : IVoiceActivityDetector, IDisposable
{
    private int _ensureReadyCalls;
    private int _resetCalls;
    private int _evaluateCalls;
    private int _disposeCalls;

    public bool IsReady { get; set; }

    public bool EnsureReadyResult { get; set; } = true;

    public float? NextProbability { get; set; }

    public Func<CancellationToken, Task<bool>>? OnEnsureReady { get; set; }

    public int EnsureReadyCalls => Volatile.Read(ref _ensureReadyCalls);

    public int ResetCalls => Volatile.Read(ref _resetCalls);

    public int EvaluateCalls => Volatile.Read(ref _evaluateCalls);

    public int DisposeCalls => Volatile.Read(ref _disposeCalls);

    public bool Disposed => DisposeCalls > 0;

    public string ActiveEngine => IsReady ? "silero_vad" : "rms";

    public async Task<bool> EnsureReadyAsync(IProgress<double>? progress = null, CancellationToken ct = default)
    {
        Interlocked.Increment(ref _ensureReadyCalls);
        bool result = OnEnsureReady is null
            ? EnsureReadyResult
            : await OnEnsureReady(ct).ConfigureAwait(false);
        if (result)
        {
            IsReady = true;
        }

        return result;
    }

    public float? EvaluateFrame(ReadOnlySpan<short> pcm16k)
    {
        Interlocked.Increment(ref _evaluateCalls);
        return IsReady ? NextProbability : null;
    }

    public void Reset() => Interlocked.Increment(ref _resetCalls);

    public void Dispose()
    {
        Interlocked.Increment(ref _disposeCalls);
        IsReady = false;
    }
}

internal sealed class AppTestVoiceCatalog : IVoiceCatalog
{
    public IReadOnlyList<VoiceOption> Voices { get; set; } = [];

    public int Calls { get; private set; }

    public string? LastIncludeVoiceId { get; private set; }

    public IReadOnlyList<VoiceOption> ListVoices(string? includeVoiceId = null)
    {
        Calls++;
        LastIncludeVoiceId = includeVoiceId;
        var results = new List<VoiceOption>(Voices);
        if (!string.IsNullOrWhiteSpace(includeVoiceId)
            && !results.Any(option => string.Equals(option.Id, includeVoiceId, StringComparison.Ordinal)))
        {
            results.Add(new VoiceOption(includeVoiceId, includeVoiceId));
        }

        return results;
    }
}

internal sealed class AppTestVoicePreviewService : IVoicePreviewService
{
    public bool CanPreview { get; set; } = true;

    public List<VoicePreviewRequest> Requests { get; } = [];

    public int StopCalls { get; private set; }

    public int DisposeCalls { get; private set; }

    public VoicePreviewResult Result { get; set; } = new(true);

    public Func<VoicePreviewRequest, CancellationToken, Task<VoicePreviewResult>>? OnPlay { get; set; }

    public Task<VoicePreviewResult> PlayPreviewAsync(VoicePreviewRequest request, CancellationToken ct = default)
    {
        Requests.Add(request);
        return OnPlay is null ? Task.FromResult(Result) : OnPlay(request, ct);
    }

    public void StopPreview() => StopCalls++;

    public void Dispose() => DisposeCalls++;
}

internal sealed class AppTestHotkeyDiagnosticsLauncher : IHotkeyDiagnosticsLauncher, IDisposable
{
    public int ShowCalls { get; private set; }

    public int DisposeCalls { get; private set; }

    public void Show() => ShowCalls++;

    public void Dispose() => DisposeCalls++;
}

internal sealed class AppTestSpeechToText : ISpeechToText
{
    public string ModelName { get; set; } = "whisper-large-v3-turbo";

    public string ConfiguredDevice { get; set; } = "cuda";

    public string ActiveDevice { get; set; } = "cuda";

    public int WarmupCalls { get; private set; }

    public int ParameterlessWarmupCalls { get; private set; }

    public int ProgressWarmupCalls { get; private set; }

    public IProgress<double>? LastWarmupProgress { get; private set; }

    public Action? OnWarmup { get; set; }

    public void Warmup()
    {
        ParameterlessWarmupCalls++;
        LastWarmupProgress = null;
        WarmupCalls++;
        OnWarmup?.Invoke();
    }

    public void Warmup(IProgress<double>? progress)
    {
        ProgressWarmupCalls++;
        LastWarmupProgress = progress;
        WarmupCalls++;
        OnWarmup?.Invoke();
    }

    public string Transcribe(float[] audio16kMono, string initialPrompt) => "hello";
}

internal sealed class AppTestTextToSpeech : ITextToSpeech
{
    public string Voice { get; set; } = "af_heart";

    public string ConfiguredDevice { get; set; } = "cuda";

    public string ActiveDevice { get; set; } = "cuda";

    public int WarmupCalls { get; private set; }

    public int ParameterlessWarmupCalls { get; private set; }

    public int ProgressWarmupCalls { get; private set; }

    public IProgress<double>? LastWarmupProgress { get; private set; }

    public Action? OnWarmup { get; set; }

    public void Warmup()
    {
        ParameterlessWarmupCalls++;
        LastWarmupProgress = null;
        WarmupCalls++;
        OnWarmup?.Invoke();
    }

    public void Warmup(IProgress<double>? progress)
    {
        ProgressWarmupCalls++;
        LastWarmupProgress = progress;
        WarmupCalls++;
        OnWarmup?.Invoke();
    }

    public SpeechPcm Synthesize(string text) => new([0.1f], 24000);
}

internal sealed class AppTestLlmBackend : ILlmBackend
{
    public bool SupportsCompaction { get; set; } = true;

    public int StartCalls { get; private set; }

    public int CloseCalls { get; private set; }

    public Action<GameProfile>? OnStart { get; set; }

    public Task StartAsync(GameProfile profile, CancellationToken ct = default)
    {
        StartCalls++;
        OnStart?.Invoke(profile);
        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<string> AskStreamAsync(
        CopilotRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        yield break;
    }

    public Task ResetAsync(GameProfile profile, CancellationToken ct = default) => Task.CompletedTask;

    public Task<CompactResult> CompactAsync(
        string requestText,
        Func<string, ApplyResult> accept,
        CancellationToken ct,
        double timeoutSeconds)
    {
        return Task.FromResult(new CompactResult("done"));
    }

    public Task CloseAsync()
    {
        CloseCalls++;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        CloseCalls++;
        return ValueTask.CompletedTask;
    }
}

internal sealed class AppTestOrchestrator : IOrchestrator
{
    private readonly object _sequenceGate = new();

    public int MarkReadyCalls { get; private set; }

    public List<PttEvent> PttEvents { get; } = [];

    public List<ActionEvent> ActionEvents { get; } = [];

    public List<string> Sequence { get; } = [];

    public List<string> SwitchProfileCalls { get; } = [];

    public List<(string Key, string Content)> ReloadPromptCalls { get; } = [];

    public List<int> CloseCalls { get; } = [];

    public int ReloadLlmCalls { get; private set; }

    public int ToggleMicMuteCalls { get; private set; }

    public Func<CancellationToken, Task>? OnReloadLlm { get; set; }

    public Func<string, GameProfile>? OnSwitchProfile { get; set; }

    public Func<PttEvent, Task>? OnPtt { get; set; }

    public Func<ActionEvent, Task>? OnAction { get; set; }

    public Action<PttEvent>? AfterPtt { get; set; }

    public Action<ActionEvent>? AfterAction { get; set; }

    public CopilotOrchestratorSnapshot Snapshot { get; } = new();

    public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

    public void MarkReady() => MarkReadyCalls++;

    public async Task HandlePttAsync(PttEvent evt)
    {
        if (OnPtt is not null)
        {
            await OnPtt(evt).ConfigureAwait(false);
        }

        lock (_sequenceGate)
        {
            PttEvents.Add(evt);
            Sequence.Add($"ptt:{evt.Action}:{evt.Mode}");
        }

        AfterPtt?.Invoke(evt);
    }

    public async Task HandleActionAsync(ActionEvent evt)
    {
        if (OnAction is not null)
        {
            await OnAction(evt).ConfigureAwait(false);
        }

        lock (_sequenceGate)
        {
            ActionEvents.Add(evt);
            Sequence.Add($"action:{evt.Action}");
        }

        AfterAction?.Invoke(evt);
    }

    public int StageClipboardText(string text) => 1;

    public bool RemoveStagedItem(string itemId) => true;

    public void ClearStaging()
    {
    }

    public StagingState GetStagingState() => new();

    public IReadOnlyList<GearSlotInfo> GetGearSlots() => [];

    public Task<GearSaveResult> SaveGearFromClipboardAsync(CancellationToken ct = default) =>
        Task.FromResult(new GearSaveResult { Saved = false, Error = "Gear save is not supported." });

    public Task<bool> RemoveGearSlotAsync(string slot, CancellationToken ct = default) =>
        Task.FromResult(false);

    public Task<string> RequestCompactionAsync(CompactionReason reason, string when = "now") =>
        Task.FromResult("started");

    public Task<GameProfile> SwitchProfileToAsync(string key)
    {
        SwitchProfileCalls.Add(key);
        GameProfile profile = OnSwitchProfile?.Invoke(key) ?? new GameProfile(key, key);
        return Task.FromResult(profile);
    }

    public Task ResetSessionAsync() => Task.CompletedTask;

    public Task StopSpeakingAsync() => Task.CompletedTask;

    public Task ToggleMicMuteAsync(CancellationToken ct = default)
    {
        ToggleMicMuteCalls++;
        return Task.CompletedTask;
    }

    public Task CancelCurrentTurnAsync() => Task.CompletedTask;

    public Task ReloadProfilePromptAsync(string key, string content)
    {
        ReloadPromptCalls.Add((key, content));
        return Task.CompletedTask;
    }

    public Task ReloadLlmConfigurationAsync(CancellationToken ct = default)
    {
        ReloadLlmCalls++;
        return OnReloadLlm is null ? Task.CompletedTask : OnReloadLlm(ct);
    }

    public void HandleBackendRecycle(string reason)
    {
    }

    public Task CloseAsync()
    {
        CloseCalls.Add(1);
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class AppTestMemoryService : IMemoryService
{
    public MemoryView ViewResult { get; set; } = new();

    public IReadOnlyList<GearSlotInfo> GearSlotsResult { get; set; } = [];

    public HandoffInfo? HandoffResult { get; set; }

    public IReadOnlyList<MemoryHistoryEntry> HistoryResult { get; set; } = [];

    public List<(string Profile, int? Rev, MemoryOrigin Origin)> UndoRequests { get; } = [];

    public int CloseCalls { get; private set; }

    public bool Closed { get; private set; }

    public List<string> Events { get; } = [];

    public MemoryView View(string profileKey)
    {
        Events.Add($"View:{profileKey}");
        return ViewResult;
    }

    public IReadOnlyList<GearSlotInfo> GearSlots(string profileKey) => GearSlotsResult;

    public ApplyResult Apply(string profileKey, OpsRequest request, MemoryOrigin origin, string? sessionId = null) =>
        new() { Rev = 1, Summary = "applied" };

    public ApplyResult Undo(string profileKey, int? rev = null, MemoryOrigin origin = MemoryOrigin.Undo)
    {
        UndoRequests.Add((profileKey, rev, origin));
        return new ApplyResult { Rev = 1, Summary = "undone" };
    }

    public IReadOnlyList<MemoryHistoryEntry> History(string profileKey, int limit = 20) => HistoryResult;

    public HandoffInfo? GetHandoff(string profileKey) => HandoffResult;

    public ApplyResult WriteHandoff(string profileKey, Handoff handoff, MemoryOrigin origin = MemoryOrigin.Compaction) =>
        new() { Rev = 1, Summary = "handoff" };

    public ApplyResult? ClearHandoff(string profileKey, MemoryOrigin origin) =>
        new ApplyResult { Rev = 1, Summary = "cleared" };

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
        CloseCalls++;
        Closed = true;
    }

    public void Dispose() => Close();
}

internal sealed class AppTestProfileDocumentService : IProfileDocumentService
{
    public Dictionary<string, ProfileDocument> Documents { get; } = new(StringComparer.Ordinal);

    public Func<string, Task<ProfileDocument>>? OnGet { get; set; }

    public List<(string Key, string Content)> Saves { get; } = [];

    public List<string> Activations { get; } = [];

    public Func<string, Task>? OnActivate { get; set; }

    public Task<ProfileDocument> GetAsync(string profileKey)
    {
        if (OnGet is not null)
        {
            return OnGet(profileKey);
        }

        if (Documents.TryGetValue(profileKey, out ProfileDocument? document))
        {
            return Task.FromResult(document);
        }

        return Task.FromResult(new ProfileDocument
        {
            Key = profileKey,
            DisplayName = profileKey,
            Content = string.Empty,
        });
    }

    public Task SaveAsync(string profileKey, string content)
    {
        Saves.Add((profileKey, content));
        return Task.CompletedTask;
    }

    public Task ActivateProfileAsync(string profileKey)
    {
        Activations.Add(profileKey);
        return OnActivate?.Invoke(profileKey) ?? Task.CompletedTask;
    }
}

/// <summary>
/// Test dispatcher that queues <see cref="BeginInvoke"/> work for deterministic
/// draining on the test thread, avoiding cross-thread mutation of UI collections
/// while event-bus subscribers deliver on background workers.
/// Never mutates the ambient <see cref="SynchronizationContext.Current"/> (xUnit's
/// <c>AsyncTestSyncContext</c> stays intact). <see cref="CheckAccess"/> is
/// true only for the serialized dispatch owner inside <see cref="Drain"/> /
/// <see cref="InvokeAsync(Action)"/>, or on the owning STA thread of a WPF
/// <see cref="Dispatcher"/>. Non-STA callers, background workers, and recycled
/// ThreadPool threads return false so mutations serialize through the queue.
/// </summary>
internal sealed class DrainingUiDispatcher : IUiDispatcher
{
    private readonly ConcurrentQueue<Action> _queue = new();
    private readonly object _gate = new();
    private readonly Dispatcher? _wpfDispatcher;
    private int _activeDispatchThreadId = -1;

    public DrainingUiDispatcher()
    {
        _wpfDispatcher = Thread.CurrentThread.GetApartmentState() == ApartmentState.STA
            ? Dispatcher.FromThread(Thread.CurrentThread)
            : null;
    }

    public int PendingCount => _queue.Count;

    public event Action? WorkEnqueued;

    public bool CheckAccess()
    {
        if (Volatile.Read(ref _activeDispatchThreadId) == Environment.CurrentManagedThreadId)
        {
            return true;
        }

        return _wpfDispatcher is not null && _wpfDispatcher.CheckAccess();
    }

    public void BeginInvoke(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        _queue.Enqueue(action);
        WorkEnqueued?.Invoke();
    }

    public void Drain()
    {
        lock (_gate)
        {
            while (_queue.TryDequeue(out Action? action))
            {
                RunDispatched(action);
            }
        }
    }

    public Task InvokeAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_gate)
        {
            try
            {
                RunDispatched(action);
                return Task.CompletedTask;
            }
            catch (Exception ex)
            {
                return Task.FromException(ex);
            }
        }
    }

    public Task InvokeAsync(Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_gate)
        {
            try
            {
                return RunDispatched(() => action() ?? Task.CompletedTask);
            }
            catch (Exception ex)
            {
                return Task.FromException(ex);
            }
        }
    }

    public Task<T> InvokeAsync<T>(Func<T> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_gate)
        {
            try
            {
                return RunDispatched(() => Task.FromResult(action()));
            }
            catch (Exception ex)
            {
                return Task.FromException<T>(ex);
            }
        }
    }

    public Task<T> InvokeAsync<T>(Func<Task<T>> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_gate)
        {
            try
            {
                return RunDispatched(action);
            }
            catch (Exception ex)
            {
                return Task.FromException<T>(ex);
            }
        }
    }

    private void RunDispatched(Action action)
    {
        int previous = _activeDispatchThreadId;
        Volatile.Write(ref _activeDispatchThreadId, Environment.CurrentManagedThreadId);
        try
        {
            action();
        }
        finally
        {
            Volatile.Write(ref _activeDispatchThreadId, previous);
        }
    }

    private T RunDispatched<T>(Func<T> action)
    {
        int previous = _activeDispatchThreadId;
        Volatile.Write(ref _activeDispatchThreadId, Environment.CurrentManagedThreadId);
        try
        {
            return action();
        }
        finally
        {
            Volatile.Write(ref _activeDispatchThreadId, previous);
        }
    }

}

internal sealed class AppTestGuideService : IGuideService
{
    public IReadOnlyList<GuideSummary> Guides { get; set; } = [];

    public IReadOnlyList<GuideSummary> List(string profileKey) => Guides;

    public Task<GuideMutation> CreateAsync(string profileKey, GuideWritePayload payload) =>
        Task.FromResult(new GuideMutation { Content = payload.Content ?? string.Empty });

    public Task<GuideMutation> UpdateAsync(string profileKey, string guideId, GuideWritePayload payload) =>
        Task.FromResult(new GuideMutation { Content = payload.Content ?? string.Empty });

    public Task<GuideMutation> ActivateAsync(string profileKey, string guideId) =>
        Task.FromResult(new GuideMutation());

    public Task<GuideMutation> DeleteAsync(string profileKey, string guideId) =>
        Task.FromResult(new GuideMutation());
}
