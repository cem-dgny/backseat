using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Backseat.Core.Audio;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Imaging;
using Backseat.Core.Memory;
using Backseat.Core.Orchestration;
using Backseat.Core.Poe2;
using Microsoft.Extensions.Logging;

namespace Backseat.Core.Tests.Orchestration;

internal static class TestItems
{
    public const string Helmet =
        "Item Class: Helmets\nRarity: Rare\nGale Crown\nExpert Hood\n--------\n+80 to maximum Life";

    public const string ValidCompactReply =
        "{\"current_goal\": [\"Reach level 45\"], \"recent_decisions\": [], "
        + "\"open_questions\": [], \"active_warnings\": []}";

    public static string Item(string name) =>
        $"Item Class: Helmets\nRarity: Rare\n{name}\nExpert Hood\n--------\n+80 to maximum Life";

    public static CapturedImage Shot(byte[] data, ulong dhash = 0, int width = 0, int height = 0)
    {
        return new CapturedImage(data, "image/jpeg", dhash, 0.0, width, height);
    }
}

internal static class ChimeTestHelper
{
    public static string Identify(SpeechPcm pcm)
    {
        foreach (string cue in ChimeSynth.CueNames)
        {
            if (pcm.Samples.SequenceEqual(ChimeSynth.SynthesizeCue(cue, 1.0)))
            {
                return cue;
            }
        }

        for (int count = 1; count <= 4; count++)
        {
            if (pcm.Samples.SequenceEqual(ChimeSynth.SynthesizeSnap(count, 1.0)))
            {
                return $"snap:{count}";
            }
        }

        return "unknown";
    }
}

internal sealed class FakeAudioPlayer : IAudioPlayer
{
    private readonly object _gate = new();
    private TaskCompletionSource<bool> _stop =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public List<SpeechPcm> Enqueued { get; } = [];

    public List<string> ReloadedOutputDevices { get; } = [];

    public Exception? ReloadOutputError { get; set; }

    public int CancelCalls { get; private set; }

    public bool Block { get; set; }

    public bool Stall { get; set; }

    public Exception? WaitError { get; set; }

    public TimeSpan? LastTimeout { get; private set; }

    public bool Closed { get; private set; }

    public bool Started { get; private set; }

    public Exception? EnqueueError { get; set; }

    public List<string>? Order { get; set; }

    public TaskCompletionSource<bool> WaitStarted { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Start()
    {
        Started = true;
    }

    public void Enqueue(SpeechPcm pcm)
    {
        lock (_gate)
        {
            Enqueued.Add(pcm);
            _stop = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        if (EnqueueError is not null)
        {
            throw EnqueueError;
        }
    }

    public void ReloadOutputDevice(string outputDevice)
    {
        ReloadedOutputDevices.Add(outputDevice);
        if (ReloadOutputError is not null)
        {
            throw ReloadOutputError;
        }
    }

    public void Cancel()
    {
        TaskCompletionSource<bool> gate;
        lock (_gate)
        {
            CancelCalls++;
            gate = _stop;
        }

        gate.TrySetResult(true);
    }

    public async Task<bool> WaitUntilDoneAsync(
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        Order?.Add("playback_done");
        LastTimeout = timeout;
        if (WaitError is not null)
        {
            throw WaitError;
        }

        if (Stall)
        {
            TimeSpan delay = (timeout ?? TimeSpan.FromSeconds(5))
                + TimeSpan.FromSeconds(1);
            WaitStarted.TrySetResult(true);
            await Task.Delay(delay, ct).ConfigureAwait(false);
            return true;
        }

        if (!Block)
        {
            return true;
        }

        TaskCompletionSource<bool> gate;
        lock (_gate)
        {
            gate = _stop;
        }

        WaitStarted.TrySetResult(true);
        await gate.Task
            .WaitAsync(timeout ?? Timeout.InfiniteTimeSpan, ct)
            .ConfigureAwait(false);
        return true;
    }

    public void Close()
    {
        Closed = true;
    }

    public void Dispose()
    {
        Closed = true;
    }
}

internal sealed class FakeChimes
{
    public FakeChimes(bool fail = false)
    {
        ChimeAudio = new FakeAudioPlayer
        {
            EnqueueError = fail ? new InvalidOperationException("audio device lost") : null,
        };
        Player = new ChimePlayer(
            new AudioConfig { ChimesEnabled = true, ChimesVolume = 1.0 },
            ChimeAudio);
    }

    public FakeAudioPlayer ChimeAudio { get; }

    public ChimePlayer Player { get; }

    public List<string> Cues =>
        ChimeAudio.Enqueued.Select(ChimeTestHelper.Identify).ToList();

    public void Clear()
    {
        ChimeAudio.Enqueued.Clear();
    }
}

internal sealed class FakeRecorder : IAudioRecorder, IAudioFrameSource
{
    public float[] Audio { get; set; } = [0.1f, 0.2f, 0.3f];

    public int Begins { get; private set; }

    public int BeginWithoutPrerollCalls { get; private set; }

    public int Ends { get; private set; }

    public bool IdleMonitoringEnabled { get; private set; }

    public List<bool> IdleMonitoringChanges { get; } = [];

    public int StartStreamCalls { get; private set; }

    public List<string> ReloadedInputDevices { get; } = [];

    public Exception? ReloadInputError { get; set; }

    public bool Closed { get; private set; }

    public Exception? BeginError { get; set; }

    public Exception? EndError { get; set; }

    public event Action<double, double>? LevelChanged;

    public event AudioFrameHandler? FrameCaptured;

    public event Action<ReadOnlyMemory<short>>? IdleFrameCaptured;

    public void StartStream()
    {
        StartStreamCalls++;
    }

    public void ReloadInputDevice(string inputDevice)
    {
        ReloadedInputDevices.Add(inputDevice);
        if (ReloadInputError is not null)
        {
            throw ReloadInputError;
        }
    }

    public void BeginRecording()
    {
        Begins++;
        if (BeginError is not null)
        {
            throw BeginError;
        }
    }

    public void BeginRecordingWithoutPreroll()
    {
        BeginWithoutPrerollCalls++;
        BeginRecording();
    }

    public float[] EndRecording()
    {
        Ends++;
        if (EndError is not null)
        {
            throw EndError;
        }

        return Audio;
    }

    public void RaiseLevel(double level, double elapsedSeconds)
    {
        LevelChanged?.Invoke(level, elapsedSeconds);
    }

    public void RaiseFrame(ReadOnlySpan<float> frame)
    {
        FrameCaptured?.Invoke(frame);
    }

    public void SetIdleFrameMonitoring(bool enabled)
    {
        IdleMonitoringEnabled = enabled;
        IdleMonitoringChanges.Add(enabled);
    }

    public void RaiseIdleFrame(ReadOnlyMemory<short> frame)
    {
        IdleFrameCaptured?.Invoke(frame);
    }

    public void Close()
    {
        Closed = true;
    }

    public void Dispose()
    {
        Closed = true;
    }
}

internal sealed class FakeVoiceActivityDetector : IVoiceActivityDetector
{
    private readonly object _gate = new();

    public bool IsReady { get; set; } = true;

    public string ActiveEngine => IsReady ? "silero_vad" : "rms";

    public Queue<float?> Probabilities { get; } = new();

    public float? DefaultProbability { get; set; } = 0.9f;

    public Func<short[], float?>? Handler { get; set; }

    public Exception? EvaluateError { get; set; }

    public int ResetCalls { get; private set; }

    public int EvaluateCalls { get; private set; }

    public int EnsureReadyCalls { get; private set; }

    public bool EnsureReadyResult { get; set; } = true;

    public List<short[]> ReceivedFrames { get; } = [];

    public float? EvaluateFrame(ReadOnlySpan<short> pcm16k)
    {
        lock (_gate)
        {
            EvaluateCalls++;
            if (EvaluateError is not null)
            {
                throw EvaluateError;
            }

            short[] captured = pcm16k.ToArray();
            ReceivedFrames.Add(captured);
            if (Handler is not null)
            {
                return Handler(captured);
            }

            if (Probabilities.Count > 0)
            {
                return Probabilities.Dequeue();
            }

            return DefaultProbability;
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            ResetCalls++;
        }
    }

    public Task<bool> EnsureReadyAsync(IProgress<double>? progress = null, CancellationToken ct = default)
    {
        lock (_gate)
        {
            EnsureReadyCalls++;
        }

        progress?.Report(1.0);
        return Task.FromResult(EnsureReadyResult);
    }
}

internal sealed class FakeStt : ISpeechToText
{
    public string Transcript { get; set; } = "what is this?";

    public Func<float[], string, string>? Handler { get; set; }

    public List<(float[] Audio, string Prompt)> Calls { get; } = [];

    public string ModelName => "large-v3-turbo";

    public string ConfiguredDevice => "cuda";

    public string ActiveDevice => "cuda";

    public void Warmup()
    {
    }

    public string Transcribe(float[] audio16kMono, string initialPrompt)
    {
        lock (Calls)
        {
            Calls.Add((audio16kMono, initialPrompt));
        }

        if (Handler is not null)
        {
            return Handler(audio16kMono, initialPrompt);
        }

        return Transcript;
    }
}

internal sealed class FakeTts : ITextToSpeech
{
    private readonly object _gate = new();
    private readonly Dictionary<SpeechPcm, string> _labels = [];

    public List<string> Synthesized { get; } = [];

    public Func<string, SpeechPcm>? Handler { get; set; }

    public string Voice => "af_heart";

    public string ConfiguredDevice => "cuda";

    public string ActiveDevice => "cuda";

    public void Warmup()
    {
    }

    public SpeechPcm Synthesize(string text)
    {
        lock (_gate)
        {
            Synthesized.Add(text);
        }

        SpeechPcm pcm = Handler is not null
            ? Handler(text)
            : new SpeechPcm([0.5f, text.Length], 24000);
        lock (_gate)
        {
            _labels[pcm] = text;
        }

        return pcm;
    }

    public IReadOnlyList<string> SpokenTexts(IEnumerable<SpeechPcm> enqueued)
    {
        lock (_gate)
        {
            var labels = new List<string>();
            foreach (SpeechPcm pcm in enqueued)
            {
                if (_labels.TryGetValue(pcm, out string? label))
                {
                    labels.Add(label);
                }
            }

            return labels;
        }
    }
}

internal class FakeLlm : ILlmBackend
{
    public string[] Deltas { get; set; } = ["Hello ", "there. ", "Next sentence."];

    public List<CopilotRequest> Requests { get; } = [];

    public List<GameProfile> Resets { get; } = [];

    public Exception? ResetError { get; set; }

    public bool SupportsCompactionFlag { get; set; } = true;

    public bool UsesWarmConversationFlag { get; set; }

    public bool Closed { get; private set; }

    public Func<GameProfile, Task>? ResetHandler { get; set; }

    public bool SupportsCompaction => SupportsCompactionFlag;

    public bool UsesWarmConversation => UsesWarmConversationFlag;

    public ContextUsageInfo? LastContextUsage { get; set; }

    public virtual Task StartAsync(GameProfile profile, CancellationToken ct = default) =>
        Task.CompletedTask;

    public virtual async IAsyncEnumerable<string> AskStreamAsync(
        CopilotRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        lock (Requests)
        {
            Requests.Add(request);
        }

        foreach (string delta in Deltas)
        {
            if (ct.IsCancellationRequested)
            {
                yield break;
            }

            await Task.Yield();
            yield return delta;
        }
    }

    public virtual async Task ResetAsync(GameProfile profile, CancellationToken ct = default)
    {
        lock (Resets)
        {
            Resets.Add(profile);
        }

        await Task.Yield();
        if (ResetHandler is not null)
        {
            await ResetHandler(profile).ConfigureAwait(false);
        }

        if (ResetError is not null)
        {
            throw ResetError;
        }
    }

    public virtual Task<CompactResult> CompactAsync(
        string requestText,
        Func<string, ApplyResult> accept,
        CancellationToken ct,
        double timeoutSeconds) =>
        Task.FromResult(new CompactResult(CompactOutcomes.Skipped));

    public virtual Task CloseAsync()
    {
        Closed = true;
        return Task.CompletedTask;
    }

    public virtual ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class StallingLlm : FakeLlm
{
    public TaskCompletionSource<bool> Stalled { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public override async IAsyncEnumerable<string> AskStreamAsync(
        CopilotRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        int count;
        lock (Requests)
        {
            Requests.Add(request);
            count = Requests.Count;
        }

        if (count == 1)
        {
            Stalled.TrySetResult(true);
            await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
        }

        await Task.Yield();
        yield return "Answer.";
    }
}

internal sealed class FailingLlm : FakeLlm
{
    public string ErrorMessage { get; set; } = "agy exited with code 1";

    public override async IAsyncEnumerable<string> AskStreamAsync(
        CopilotRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        lock (Requests)
        {
            Requests.Add(request);
        }

        await Task.Yield();
        if (ErrorMessage.Length > 0)
        {
            throw new InvalidOperationException(ErrorMessage);
        }

        yield break;
    }
}

internal sealed class SlowCancelLlm : FakeLlm
{
    public TaskCompletionSource<bool> InFirstTurn { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int ClosedStreams { get; private set; }

    public override async IAsyncEnumerable<string> AskStreamAsync(
        CopilotRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        int count;
        lock (Requests)
        {
            Requests.Add(request);
            count = Requests.Count;
        }

        bool first = count == 1;
        try
        {
            if (first)
            {
                InFirstTurn.TrySetResult(true);
                try
                {
                    await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    await Task.Delay(300).ConfigureAwait(false);
                    throw;
                }
            }

            await Task.Yield();
            yield return "Answer.";
        }
        finally
        {
            ClosedStreams++;
        }
    }
}

internal sealed class CompactingFakeLlm : ILlmBackend
{
    private readonly object _gate = new();

    public string[] Deltas { get; set; } = ["Answer."];

    public List<CopilotRequest> Requests { get; } = [];

    public List<GameProfile> Resets { get; } = [];

    public List<string> Order { get; }

    public List<(string RequestText, double TimeoutSeconds)> CompactCalls { get; } = [];

    public Func<CopilotRequest, Task>? OnAsk { get; set; }

    public string Mode { get; set; } = "done";

    public string Reply { get; set; } = TestItems.ValidCompactReply;

    public string Error { get; set; } = "";

    public bool SupportsCompaction { get; set; } = true;

    public bool Closed { get; private set; }

    public bool CancelledSeen { get; private set; }

    public TaskCompletionSource<bool> CompactStarted { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource<bool>? CompactGate { get; set; }

    public TaskCompletionSource<bool> CompactFinished { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public CompactingFakeLlm(List<string> order)
    {
        Order = order;
    }

    public Task StartAsync(GameProfile profile, CancellationToken ct = default) =>
        Task.CompletedTask;

    public async IAsyncEnumerable<string> AskStreamAsync(
        CopilotRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        lock (_gate)
        {
            Requests.Add(request);
            Order.Add("ask");
        }

        if (OnAsk is not null)
        {
            await OnAsk(request).ConfigureAwait(false);
        }

        foreach (string delta in Deltas)
        {
            if (ct.IsCancellationRequested)
            {
                yield break;
            }

            await Task.Yield();
            yield return delta;
        }
    }

    public async Task ResetAsync(GameProfile profile, CancellationToken ct = default)
    {
        lock (_gate)
        {
            Resets.Add(profile);
        }

        await Task.Yield();
    }

    public async Task<CompactResult> CompactAsync(
        string requestText,
        Func<string, ApplyResult> accept,
        CancellationToken ct,
        double timeoutSeconds)
    {
        lock (_gate)
        {
            CompactCalls.Add((requestText, timeoutSeconds));
            Order.Add("compact_start");
        }

        CompactStarted.TrySetResult(true);
        try
        {
            switch (Mode)
            {
                case "skip":
                    return new CompactResult(CompactOutcomes.Skipped);
                case "fail":
                    return new CompactResult(
                        CompactOutcomes.Failed,
                        Error.Length > 0 ? Error : "compaction failed");
                case "raise":
                    throw new InvalidOperationException(
                        Error.Length > 0 ? Error : "compaction crashed");
                case "hang":
                    try
                    {
                        await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        CancelledSeen = true;
                        return new CompactResult(CompactOutcomes.Cancelled);
                    }

                    return new CompactResult(CompactOutcomes.Cancelled);
                case "block_done":
                    if (CompactGate is not null)
                    {
                        var cancelTcs = new TaskCompletionSource<bool>(
                            TaskCreationOptions.RunContinuationsAsynchronously);
                        using CancellationTokenRegistration registration = ct.Register(
                            () => cancelTcs.TrySetResult(true));
                        Task completed = await Task.WhenAny(
                            CompactGate.Task,
                            cancelTcs.Task).ConfigureAwait(false);
                        if (completed != CompactGate.Task && !CompactGate.Task.IsCompleted)
                        {
                            CancelledSeen = true;
                            return new CompactResult(CompactOutcomes.Cancelled);
                        }
                    }

                    break;
            }

            if (ct.IsCancellationRequested)
            {
                CancelledSeen = true;
                return new CompactResult(CompactOutcomes.Cancelled);
            }

            accept(Reply);
            lock (_gate)
            {
                Order.Add("compact_accept");
            }

            return new CompactResult(CompactOutcomes.Done);
        }
        finally
        {
            lock (_gate)
            {
                Order.Add("compact_end");
            }

            CompactFinished.TrySetResult(true);
        }
    }

    public Task CloseAsync()
    {
        Closed = true;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class FakeMemory : IMemoryService
{
    private readonly object _gate = new();

    public List<Action<MemoryEvent>> Listeners { get; } = [];

    public int Rev { get; set; }

    public List<TurnContext> Turns { get; } = [];

    public List<string> Ended { get; } = [];

    public List<string> Reconciles { get; } = [];

    public List<(string ProfileKey, OpsRequest Request, MemoryOrigin Origin)> Applies { get; } = [];

    public List<(string ProfileKey, Handoff Handoff, MemoryOrigin Origin)> WriteCalls { get; } = [];

    public List<(string ProfileKey, MemoryOrigin Origin)> ClearHandoffs { get; } = [];

    public List<(string ProfileKey, IReadOnlySet<ChangeKind> Kinds)> RenderCalls { get; } = [];

    public List<MemoryEvent> Events { get; } = [];

    public HandoffInfo? HandoffValue { get; set; }

    public IReadOnlyList<GearSlotInfo> GearSlotData { get; set; } = [];

    public IReadOnlyList<string> PromptPartsData { get; set; } = [];

    public string UpdateText { get; set; } = "[CHARACTER MEMORY UPDATED rev 1]\nKinds: gear";

    public Exception? BeginError { get; set; }

    public Exception? EndError { get; set; }

    public Exception? ViewError { get; set; }

    public Exception? RenderError { get; set; }

    public Exception? ReconcileError { get; set; }

    public Exception? ApplyError { get; set; }

    public Exception? ClearError { get; set; }

    public Exception? RecallError { get; set; }

    public List<(string ProfileKey, string UserText, string? BriefText, int MaxHits, int MaxChars)> RecallCalls { get; } = [];

    public Func<string, string, string?, int, int, MemoryRecallResult>? RecallHandler { get; set; }

    public ManualResetEventSlim? ApplyGate { get; set; }

    public ManualResetEventSlim ApplyStarted { get; } = new(false);

    public bool EmitOnApply { get; set; } = true;

    public MemoryView View(string profileKey)
    {
        if (ViewError is not null)
        {
            throw ViewError;
        }

        lock (_gate)
        {
            return new MemoryView
            {
                Profile = profileKey,
                SchemaKey = "poe2",
                Rev = Rev,
                Sections = ["gear", "skills"],
                Character = new CharacterInfoView
                {
                    Name = "Exile",
                    CharClass = "Witch",
                    Level = 42,
                },
                UpdatedAt = "2026-12-16T00:00:00Z",
            };
        }
    }

    public IReadOnlyList<GearSlotInfo> GearSlots(string profileKey) => GearSlotData;

    public ApplyResult Apply(
        string profileKey,
        OpsRequest request,
        MemoryOrigin origin,
        string? sessionId = null)
    {
        lock (_gate)
        {
            Applies.Add((profileKey, request, origin));
        }

        ApplyStarted.Set();
        ApplyGate?.Wait(5000);
        if (ApplyError is not null)
        {
            throw ApplyError;
        }

        int rev;
        ChangeSummary change;
        string? turnId;
        lock (_gate)
        {
            Rev++;
            rev = Rev;
            change = new ChangeSummary
            {
                Kind = ChangeKind.Gear,
                Label = "Updated Weapon -> Brimstone Weaver",
                Rev = rev,
                Origin = origin,
            };
            turnId = Turns.Count > 0 ? Turns[^1].TurnId : null;
        }

        var result = new ApplyResult
        {
            Rev = rev,
            Summary = "Updated Weapon -> Brimstone Weaver",
            Changes = [change],
        };
        if (EmitOnApply)
        {
            Emit(new MemoryEvent
            {
                ProfileKey = profileKey,
                Rev = rev,
                Origin = origin,
                Changes = [change],
                TurnId = turnId,
                SessionId = sessionId,
                FromCurrentSession = false,
                Kinds = new HashSet<ChangeKind> { ChangeKind.Gear },
            });
        }

        return result;
    }

    public ApplyResult Undo(
        string profileKey,
        int? rev = null,
        MemoryOrigin origin = MemoryOrigin.Undo) =>
        new() { Rev = Rev, Summary = "", Changes = [] };

    public IReadOnlyList<MemoryHistoryEntry> History(string profileKey, int limit = 20) => [];

    public HandoffInfo? GetHandoff(string profileKey) => HandoffValue;

    public ApplyResult WriteHandoff(
        string profileKey,
        Handoff handoff,
        MemoryOrigin origin = MemoryOrigin.Compaction)
    {
        int rev;
        lock (_gate)
        {
            WriteCalls.Add((profileKey, handoff, origin));
            Rev++;
            rev = Rev;
            HandoffValue = new HandoffInfo
            {
                Profile = handoff.Profile,
                CreatedAt = handoff.CreatedAt,
                TurnsSummarized = handoff.TurnsSummarized,
                Reason = handoff.Reason,
                CurrentGoal = handoff.CurrentGoal,
                RecentDecisions = handoff.RecentDecisions,
                OpenQuestions = handoff.OpenQuestions,
                ActiveWarnings = handoff.ActiveWarnings,
                Stale = handoff.Stale,
            };
        }

        return new ApplyResult { Rev = rev, Summary = "Saved handoff", Changes = [] };
    }

    public ApplyResult? ClearHandoff(string profileKey, MemoryOrigin origin)
    {
        lock (_gate)
        {
            ClearHandoffs.Add((profileKey, origin));
        }

        if (ClearError is not null)
        {
            throw ClearError;
        }

        HandoffValue = null;
        return null;
    }

    public IReadOnlyList<string> RenderPromptParts(
        string profileKey,
        string liveCharacter = "") => PromptPartsData;

    public MemoryRecallResult RecallForPrompt(
        string profileKey,
        string userText,
        string? currentBriefText = null,
        int maxHits = 3,
        int maxChars = 700)
    {
        lock (_gate)
        {
            RecallCalls.Add((profileKey, userText, currentBriefText, maxHits, maxChars));
        }

        if (RecallError is not null)
        {
            throw RecallError;
        }

        return RecallHandler?.Invoke(profileKey, userText, currentBriefText, maxHits, maxChars)
            ?? new MemoryRecallResult([], "", false);
    }

    public string RenderUpdateContext(string profileKey, IReadOnlySet<ChangeKind> kinds)
    {
        lock (_gate)
        {
            RenderCalls.Add((profileKey, kinds));
        }

        if (RenderError is not null)
        {
            throw RenderError;
        }

        return UpdateText;
    }

    public void BeginTurn(TurnContext ctx)
    {
        lock (_gate)
        {
            Turns.Add(ctx);
        }

        if (BeginError is not null)
        {
            throw BeginError;
        }
    }

    public void EndTurn(string turnId)
    {
        lock (_gate)
        {
            Ended.Add(turnId);
        }

        if (EndError is not null)
        {
            throw EndError;
        }
    }

    public void BindSession(string sessionId, string profileKey)
    {
    }

    public string? SessionProfile(string sessionId) => null;

    public MemoryEvent? Reconcile(string profileKey)
    {
        lock (_gate)
        {
            Reconciles.Add(profileKey);
        }

        if (ReconcileError is not null)
        {
            throw ReconcileError;
        }

        return null;
    }

    public void AddListener(Action<MemoryEvent> listener)
    {
        lock (_gate)
        {
            Listeners.Add(listener);
        }
    }

    public void Emit(MemoryEvent evt)
    {
        List<Action<MemoryEvent>> listeners;
        lock (_gate)
        {
            Events.Add(evt);
            listeners = [.. Listeners];
        }

        foreach (Action<MemoryEvent> listener in listeners)
        {
            listener(evt);
        }
    }

    public void Close()
    {
    }

    public void Dispose()
    {
    }
}

internal sealed class FakeSink : IUiEventSink
{
    public List<(UiState State, PttMode? Mode, string Detail, double? StartedAt)> States { get; } = [];

    public List<(string TurnId, string Text, PttMode Mode, IReadOnlyList<AttachmentSummary> Attachments)> Transcripts { get; } = [];

    public List<(string TurnId, string Label, bool Done)> ToolSteps { get; } = [];

    public List<(string TurnId, string Text)> Tokens { get; } = [];

    public List<(string TurnId, string Answer, TurnTimings Timings, string Model, int TurnCount, int MaxTurns)> TurnDone { get; } = [];

    public List<StagingState> Stagings { get; } = [];

    public List<(IReadOnlyList<GearSlotInfo> Slots, string? SavedSlot)> GearUpdates { get; } = [];

    public List<(string ActiveKey, IReadOnlyList<ProfileSummary> Profiles, int TurnCount, int MaxTurns)> ProfileChanges { get; } = [];

    public List<UiErrorInfo?> Errors { get; } = [];

    public List<(int TurnCount, int MaxTurns)> SessionResets { get; } = [];

    public List<(MemoryView Memory, IReadOnlyList<MemoryChangeInfo> Changes, string? TurnId, bool HandoffProvided, HandoffInfo? Handoff)> MemoryUpdates { get; } = [];

    public List<(CompactionState State, HandoffInfo? Handoff, int? TurnCount, int? MaxTurns, CompactionMarker? Marker)> Compactions { get; } = [];

    public List<(double Level, double ElapsedSeconds)> MicLevels { get; } = [];

    public List<ContextUsageInfo?> ContextUsages { get; } = [];

    public List<(bool MicMuted, bool OpenMicActive)> MicStates { get; } = [];

    public List<(bool Active, string Reason)> Conversations { get; } = [];

    public (CompactionState State, HandoffInfo? Handoff, int? TurnCount, int? MaxTurns, CompactionMarker? Marker) LastCompaction =>
        Compactions.Count > 0 ? Compactions[^1] : throw new InvalidOperationException("No compaction events emitted");

    public void EmitState(UiState state, PttMode? mode = null, string detail = "", double? startedAt = null)
    {
        lock (States)
        {
            States.Add((state, mode, detail, startedAt));
        }
    }

    public void EmitMicLevel(double level, double elapsedSeconds)
    {
        lock (MicLevels)
        {
            MicLevels.Add((level, elapsedSeconds));
        }
    }

    public void EmitTranscript(
        string turnId,
        string text,
        PttMode mode,
        IReadOnlyList<AttachmentSummary> attachments)
    {
        lock (Transcripts)
        {
            Transcripts.Add((turnId, text, mode, [.. attachments]));
        }
    }

    public void EmitToolStep(string turnId, string label, bool done)
    {
        ToolSteps.Add((turnId, label, done));
    }

    public void EmitToken(string turnId, string text)
    {
        Tokens.Add((turnId, text));
    }

    public void EmitTurnDone(
        string turnId,
        string answer,
        TurnTimings timings,
        string model,
        int turnCount,
        int maxTurns)
    {
        lock (TurnDone)
        {
            TurnDone.Add((turnId, answer, timings, model, turnCount, maxTurns));
        }
    }

    public void EmitStaging(StagingState staging)
    {
        Stagings.Add(staging);
    }

    public void EmitClientLog(ClientLogState state)
    {
    }

    public void EmitGearUpdated(IReadOnlyList<GearSlotInfo> slots, string? savedSlot = null)
    {
        lock (GearUpdates)
        {
            GearUpdates.Add(([.. slots], savedSlot));
        }
    }

    public void EmitProfileChanged(
        string activeKey,
        IReadOnlyList<ProfileSummary> profiles,
        int turnCount,
        int maxTurns)
    {
        lock (ProfileChanges)
        {
            ProfileChanges.Add((activeKey, [.. profiles], turnCount, maxTurns));
        }
    }

    public void EmitEngine(EngineStatus engine)
    {
    }

    public void EmitError(UiErrorInfo? error)
    {
        lock (Errors)
        {
            Errors.Add(error);
        }
    }

    public void EmitSessionReset(int turnCount, int maxTurns)
    {
        lock (SessionResets)
        {
            SessionResets.Add((turnCount, maxTurns));
        }
    }

    public void EmitMemoryUpdated(
        MemoryView memory,
        IReadOnlyList<MemoryChangeInfo> changes,
        string? turnId = null,
        bool handoffProvided = false,
        HandoffInfo? handoff = null)
    {
        lock (MemoryUpdates)
        {
            MemoryUpdates.Add((memory, [.. changes], turnId, handoffProvided, handoff));
        }
    }

    public void EmitCompaction(
        CompactionState state,
        HandoffInfo? handoff = null,
        int? turnCount = null,
        int? maxTurns = null,
        CompactionMarker? marker = null)
    {
        lock (Compactions)
        {
            Compactions.Add((state, handoff, turnCount, maxTurns, marker));
        }
    }

    public void EmitContextUsage(ContextUsageInfo? usage)
    {
        lock (ContextUsages)
        {
            ContextUsages.Add(usage);
        }
    }

    public void EmitMicState(bool micMuted, bool openMicActive)
    {
        lock (MicStates)
        {
            MicStates.Add((micMuted, openMicActive));
        }
    }

    public void EmitConversation(bool active, string reason = "")
    {
        lock (Conversations)
        {
            Conversations.Add((active, reason ?? string.Empty));
        }
    }
}

internal sealed class FakeScreenCapture : IScreenCapture
{
    public List<ScreenConfig> Calls { get; } = [];

    public CapturedImage? Image { get; set; } =
        TestItems.Shot(Encoding.UTF8.GetBytes("screen-bytes"));

    public Exception? Error { get; set; }

    public Func<ScreenConfig, CapturedImage?>? Handler { get; set; }

    public CapturedImage? Capture(ScreenConfig cfg)
    {
        lock (Calls)
        {
            Calls.Add(cfg);
        }

        if (Handler is not null)
        {
            return Handler(cfg);
        }

        if (Error is not null)
        {
            throw Error;
        }

        return Image;
    }
}

internal sealed class FakeImageImporter : IImageImporter
{
    private readonly object _gate = new();

    public int Calls { get; private set; }

    public List<(byte[] Bytes, ScreenConfig Config, double CapturedAt)> Requests { get; } = [];

    public CapturedImage? Result { get; set; }

    public Func<byte[], ScreenConfig, double, CapturedImage?>? Handler { get; set; }

    public Exception? Error { get; set; }

    public ManualResetEventSlim? Gate { get; set; }

    public ManualResetEventSlim GateEntered { get; } = new(false);

    public CapturedImage? Import(byte[] bytes, ScreenConfig config, double capturedAt)
    {
        lock (_gate)
        {
            Calls++;
            Requests.Add((bytes, config, capturedAt));
        }

        if (Gate is not null)
        {
            GateEntered.Set();
            Gate.Wait(5000);
        }

        if (Error is not null)
        {
            throw Error;
        }

        return Handler is not null ? Handler(bytes, config, capturedAt) : Result;
    }
}

internal sealed class FakeClipboard : IClipboard
{
    public string? Value { get; set; }

    public Exception? Error { get; set; }

    public int ReadCalls { get; private set; }

    public ManualResetEventSlim? Gate { get; set; }

    public ManualResetEventSlim GateEntered { get; } = new(false);

    public CapturedImage? Image { get; set; }

    public Exception? ImageError { get; set; }

    public int ReadImageCalls { get; private set; }

    public ScreenConfig? LastImageConfig { get; private set; }

    public ManualResetEventSlim? ImageGate { get; set; }

    public ManualResetEventSlim ImageGateEntered { get; } = new(false);

    public string? ReadText(int maxChars = 12000)
    {
        ReadCalls++;
        if (Gate is not null)
        {
            GateEntered.Set();
            Gate.Wait(5000);
        }

        if (Error is not null)
        {
            throw Error;
        }

        return Value;
    }

    public CapturedImage? ReadImage(ScreenConfig config)
    {
        ReadImageCalls++;
        LastImageConfig = config;
        if (ImageGate is not null)
        {
            ImageGateEntered.Set();
            ImageGate.Wait(5000);
        }

        if (ImageError is not null)
        {
            throw ImageError;
        }

        return Image;
    }

    public void WriteText(string text)
    {
    }
}

internal sealed class OrchestratorHarness
{
    public OrchestratorHarness(
        AppConfig? cfg = null,
        ILlmBackend? llm = null,
        IMemoryService? memory = null,
        IUiEventSink? eventSink = null,
        string? clipboard = null,
        bool failChimes = false,
        GearLocker? gearLocker = null,
        Func<string, GearLocker>? gearLockerFactory = null,
        ClientLogTracker? clientLog = null,
        IStagingManager? staging = null,
        IClock? clock = null,
        string transcript = "what is this?",
        bool blockPlayer = false,
        ILogger? logger = null,
        IImageImporter? imageImporter = null,
        IVoiceActivityDetector? vad = null,
        IChatSessionStore? sessions = null)
    {
        Cfg = cfg ?? new AppConfig();
        Stt = new FakeStt { Transcript = transcript };
        Tts = new FakeTts();
        Llm = llm ?? new FakeLlm();
        Player = new FakeAudioPlayer { Block = blockPlayer };
        Recorder = new FakeRecorder();
        Screen = new FakeScreenCapture();
        Clipboard = new FakeClipboard { Value = clipboard };
        Chimes = new FakeChimes(failChimes);
        Memory = memory;
        Staging = staging ?? new StagingManager(Cfg.Screen, clock);
        Orch = new CopilotOrchestrator(
            Cfg,
            Stt,
            Tts,
            Llm,
            Recorder,
            Player,
            Screen,
            Clipboard,
            chimes: Chimes.Player,
            staging: Staging,
            memory: memory,
            eventSink: eventSink,
            clientLog: clientLog,
            gearLocker: gearLocker,
            gearLockerFactory: gearLockerFactory,
            clock: clock,
            logger: logger,
            imageImporter: imageImporter,
            vad: vad,
            sessions: sessions);
        Orch.NoticeRaised += notice =>
        {
            lock (Notices)
            {
                Notices.Add(notice);
            }
        };
    }

    public AppConfig Cfg { get; }

    public FakeStt Stt { get; }

    public FakeTts Tts { get; }

    public ILlmBackend Llm { get; }

    public FakeAudioPlayer Player { get; }

    public FakeRecorder Recorder { get; }

    public FakeScreenCapture Screen { get; }

    public FakeClipboard Clipboard { get; }

    public FakeChimes Chimes { get; }

    public IMemoryService? Memory { get; }

    public IStagingManager Staging { get; }

    public List<UiNotice> Notices { get; } = [];

    public CopilotOrchestrator Orch { get; }

    public async Task RunPttAsync(PttMode mode, double t0 = 0.0, double t1 = 1.0)
    {
        await Orch.HandlePttAsync(new PttEvent(mode, PttAction.Press, t0)).ConfigureAwait(false);
        await Orch.HandlePttAsync(new PttEvent(mode, PttAction.Release, t1)).ConfigureAwait(false);
        await Orch.WaitForTurnIdleAsync().ConfigureAwait(false);
    }
}

internal sealed class CompactionHarness
{
    public CompactionHarness(
        bool memory = true,
        bool compactCapable = true,
        AppConfig? cfg = null,
        Func<string>? compactionRequestProvider = null,
        Func<string, ApplyResult>? compactionAcceptor = null,
        IChatSessionStore? sessions = null)
    {
        Order = [];
        Cfg = cfg ?? new AppConfig();
        Cfg.Profiles["poe2"].HandoffFile = "profiles/poe2_handoff.md";
        if (cfg is null)
        {
            Cfg.Llm.CompactIdleSeconds = 0;
        }

        Memory = memory
            ? new FakeMemory
            {
                HandoffValue = new HandoffInfo
                {
                    Profile = "poe2",
                    CreatedAt = "2026-12-16T00:00:00Z",
                    TurnsSummarized = 2,
                    Reason = CompactionReason.Manual,
                    CurrentGoal = ["Reach level 45"],
                },
            }
            : null;
        Llm = new CompactingFakeLlm(Order) { SupportsCompaction = compactCapable };
        Player = new FakeAudioPlayer { Order = Order };
        Recorder = new FakeRecorder();
        Stt = new FakeStt();
        Tts = new FakeTts();
        Screen = new FakeScreenCapture();
        Clipboard = new FakeClipboard();
        Chimes = new FakeChimes();
        Sink = new FakeSink();
        Staging = new StagingManager(Cfg.Screen);
        Orch = new CopilotOrchestrator(
            Cfg,
            Stt,
            Tts,
            Llm,
            Recorder,
            Player,
            Screen,
            Clipboard,
            chimes: Chimes.Player,
            staging: Staging,
            eventSink: Sink,
            memory: Memory,
            compactionRequestProvider: compactionRequestProvider,
            compactionAcceptor: compactionAcceptor,
            sessions: sessions);
    }

    public List<string> Order { get; }

    public AppConfig Cfg { get; }

    public FakeMemory? Memory { get; }

    public CompactingFakeLlm Llm { get; }

    public FakeAudioPlayer Player { get; }

    public FakeRecorder Recorder { get; }

    public FakeStt Stt { get; }

    public FakeTts Tts { get; }

    public FakeScreenCapture Screen { get; }

    public FakeClipboard Clipboard { get; }

    public FakeChimes Chimes { get; }

    public FakeSink Sink { get; }

    public IStagingManager Staging { get; }

    public CopilotOrchestrator Orch { get; }

    public async Task RunPttAsync(PttMode mode, double t0 = 1.0, double t1 = 2.0)
    {
        await Orch.HandlePttAsync(new PttEvent(mode, PttAction.Press, t0)).ConfigureAwait(false);
        await Orch.HandlePttAsync(new PttEvent(mode, PttAction.Release, t1)).ConfigureAwait(false);
        await Orch.WaitForTurnIdleAsync().ConfigureAwait(false);
    }

    public async Task TwoTurnsAsync()
    {
        await RunPttAsync(PttMode.Voice, 1.0, 2.0).ConfigureAwait(false);
        await RunPttAsync(PttMode.Voice, 3.0, 4.0).ConfigureAwait(false);
    }

    public async Task WaitCompactionIdleAsync()
    {
        await Orch.WaitForCompactionIdleAsync().ConfigureAwait(false);
    }
}
