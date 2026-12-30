using Backseat.Core.Audio;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Memory;
using Microsoft.Extensions.Logging;

namespace Backseat.Core.Orchestration;

/// <summary>
/// Owns the session compaction lifecycle: trigger gating, idle timer, barge-in
/// wait, cancellation for session changes, and outcome bookkeeping. Mirrors
/// the compaction controller portion of Python <c>CopilotOrchestrator</c>.
/// </summary>
public sealed class CompactionController
{
    public const int CompactMinTurns = 2;

    internal static readonly TimeSpan MaxIdleDelay = TimeSpan.FromDays(24);

    private readonly CopilotOrchestrator _owner;
    private readonly SemaphoreSlim _sessionLock;
    private readonly object _gate = new();
    private Task? _task;
    private CancellationTokenSource? _cancel;
    private CancellationTokenSource? _idleCts;
    private CompactionReason? _scheduled;

    internal CompactionController(CopilotOrchestrator owner, SemaphoreSlim sessionLock)
    {
        _owner = owner;
        _sessionLock = sessionLock;
    }

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _task is not null && !_task.IsCompleted;
            }
        }
    }

    public bool IdleArmed
    {
        get
        {
            lock (_gate)
            {
                return _idleCts is not null && !_idleCts.IsCancellationRequested;
            }
        }
    }

    public CompactionReason? ScheduledReason
    {
        get
        {
            lock (_gate)
            {
                return _scheduled;
            }
        }
    }

    public Task? CurrentTask
    {
        get
        {
            lock (_gate)
            {
                return _task;
            }
        }
    }

    public async Task WaitForIdleAsync()
    {
        while (true)
        {
            Task? task;
            lock (_gate)
            {
                task = _task;
            }

            if (task is null)
            {
                return;
            }

            try
            {
                await task.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Failures are reported through compaction state events.
            }

            lock (_gate)
            {
                if (ReferenceEquals(_task, task) && task.IsCompleted)
                {
                    _task = null;
                    _cancel = null;
                }
            }
        }
    }

    public Task<string> RequestCompactionAsync(CompactionReason reason, string when = "now")
    {
        if (when is not ("now" or "after_turn"))
        {
            when = "now";
        }

        if (!GateOk(countInflight: when == "after_turn"))
        {
            EmitState("idle", reason, lastOutcome: CompactOutcomes.Skipped);
            return Task.FromResult<string>(CompactOutcomes.Skipped);
        }

        if (when == "after_turn")
        {
            if (_owner.IsTurnInProgress)
            {
                lock (_gate)
                {
                    _scheduled = reason;
                }

                EmitState("scheduled", reason);
                return Task.FromResult("scheduled");
            }

            if (IsRunning)
            {
                return Task.FromResult("busy");
            }

            return Task.FromResult(Launch(reason) ? "started" : "busy");
        }

        if (_owner.CurrentState == CopilotState.Recording
            || _owner.IsTurnInProgress
            || IsRunning)
        {
            return Task.FromResult("busy");
        }

        return Task.FromResult(Launch(reason) ? "started" : "busy");
    }

    public void CancelIdleTimer()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            cts = _idleCts;
            _idleCts = null;
        }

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

    public void ClearScheduledReason()
    {
        lock (_gate)
        {
            _scheduled = null;
        }
    }

    public async Task WaitForCompactionBeforeTurnAsync(
        double releaseAtMonotonic,
        CancellationToken turnToken)
    {
        Task? task;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            task = _task;
            cts = _cancel;
        }

        if (task is null || task.IsCompleted)
        {
            return;
        }

        double budgetSeconds = Math.Max(
            0.0,
            (double)_owner.Config.Llm.CompactBargeWaitMs / 1000.0);
        double released = releaseAtMonotonic;
        double remaining = Math.Max(
            0.0,
            budgetSeconds - Math.Max(0.0, _owner.Clock.MonotonicSeconds - released));
        if (remaining > 0.0)
        {
            using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(turnToken);
            Task delayTask = Task.Delay(TimeSpan.FromSeconds(remaining), delayCts.Token);
            Task completed = await Task.WhenAny(task, delayTask).ConfigureAwait(false);
            delayCts.Cancel();
            if (completed != task && turnToken.IsCancellationRequested)
            {
                turnToken.ThrowIfCancellationRequested();
            }
        }

        if (!task.IsCompleted)
        {
            if (cts is null)
            {
                lock (_gate)
                {
                    cts = _cancel;
                }
            }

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
        }

        try
        {
            await task.WaitAsync(turnToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (turnToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _owner.Logger.LogError(ex, "Compaction task failed");
        }
    }

    public async Task CancelForSessionChangeAsync()
    {
        CancelIdleTimer();
        Task? task;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            _scheduled = null;
            task = _task;
            cts = _cancel;
        }

        if (task is null)
        {
            return;
        }

        if (!task.IsCompleted && cts is not null)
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
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _owner.Logger.LogError(ex, "Compaction task failed");
        }

        lock (_gate)
        {
            if (ReferenceEquals(_task, task) && task.IsCompleted)
            {
                _task = null;
                _cancel = null;
            }
        }
    }

    public void NotifyTurnCompleted()
    {
        CompactionReason? scheduled;
        lock (_gate)
        {
            scheduled = _scheduled;
            if (scheduled.HasValue)
            {
                _scheduled = null;
            }
        }

        if (scheduled.HasValue)
        {
            if (!IsRunning && _owner.UncompactedTurnCount > 0)
            {
                Launch(scheduled.Value);
            }

            return;
        }

        if (!_owner.Config.Llm.AutoCompact || !IsAvailable())
        {
            return;
        }

        if (_owner.UncompactedTurnCount <= 0)
        {
            CancelIdleTimer();
            return;
        }

        if (_owner.TurnCount >= _owner.Config.Llm.CompactAtTurns)
        {
            if (!IsRunning)
            {
                Launch(CompactionReason.TurnLimit);
            }

            return;
        }

        if (_owner.Config.Llm.CompactIdleSeconds > 0
            && _owner.TurnCount >= CompactMinTurns
            && !IsRunning)
        {
            ArmIdleTimer();
        }
    }

    public void HandleBackendRecycle(string reason)
    {
        _owner.Logger.LogInformation("LLM backend recycled: {Reason}", reason);
        CancelIdleTimer();
        _owner.ResetTurnCountAndContext();
        var state = new CompactionState
        {
            Status = "idle",
            AutoAtTurns = SnapshotBuilder.EffectiveAutoAtTurns(_owner.Config.Llm),
        };
        _owner.EmitCompactionEvent(
            state,
            handoff: null,
            turnCount: 0,
            maxTurns: _owner.Config.Llm.MaxTurns,
            marker: null);
    }

    private bool IsAvailable()
    {
        if (_owner.IsClosed)
        {
            return false;
        }

        if (!_owner.Config.Memory.Enabled)
        {
            return false;
        }

        GameProfile profile;
        try
        {
            profile = _owner.Config.ActiveProfile();
        }
        catch (Exception ex)
        {
            _owner.Logger.LogError(ex, "Failed to resolve active profile for compaction");
            return false;
        }

        if (string.IsNullOrWhiteSpace(profile.HandoffFile))
        {
            return false;
        }

        if (_owner.Memory is null)
        {
            return false;
        }

        return _owner.Backend.SupportsCompaction;
    }

    private bool GateOk(bool countInflight)
    {
        if (!IsAvailable())
        {
            return false;
        }

        int turns = _owner.TurnCount;
        if (countInflight && _owner.IsTurnInProgress)
        {
            turns++;
        }

        return turns >= CompactMinTurns;
    }

    private void ArmIdleTimer()
    {
        CancellationTokenSource? toCancel;
        CancellationTokenSource? cts = null;
        int seconds;
        lock (_gate)
        {
            toCancel = _idleCts;
            _idleCts = null;
            seconds = _owner.Config.Llm.CompactIdleSeconds;
            if (_owner.Config.Llm.AutoCompact
                && seconds > 0
                && _owner.TurnCount >= CompactMinTurns
                && _owner.UncompactedTurnCount > 0
                && IsAvailable())
            {
                cts = new CancellationTokenSource();
                _idleCts = cts;
            }
        }

        if (toCancel is not null)
        {
            try
            {
                toCancel.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            toCancel.Dispose();
        }

        if (cts is null)
        {
            return;
        }

        CancellationTokenSource timerCts = cts;
        CancellationToken token = timerCts.Token;
        TimeSpan delay = ClampIdleDelay(seconds);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                _owner.Logger.LogWarning(ex, "Idle compaction timer failed");
                return;
            }

            try
            {
                OnIdleTimeout(timerCts);
            }
            catch (Exception ex)
            {
                _owner.Logger.LogWarning(ex, "Idle compaction timeout handling failed");
            }
        });
    }

    internal static TimeSpan ClampIdleDelay(int seconds)
    {
        if (seconds <= 0)
        {
            return TimeSpan.Zero;
        }

        TimeSpan delay = TimeSpan.FromSeconds(seconds);
        return delay > MaxIdleDelay ? MaxIdleDelay : delay;
    }

    private void OnIdleTimeout(CancellationTokenSource cts)
    {
        bool mine;
        lock (_gate)
        {
            mine = ReferenceEquals(_idleCts, cts);
            if (mine)
            {
                _idleCts = null;
            }
        }

        if (!mine)
        {
            return;
        }

        cts.Dispose();
        if (_owner.IsClosed || _owner.CurrentState != CopilotState.Idle)
        {
            return;
        }

        if (_owner.IsTurnInProgress || IsRunning)
        {
            return;
        }

        if (!IsAvailable()
            || _owner.TurnCount < CompactMinTurns
            || _owner.UncompactedTurnCount <= 0)
        {
            return;
        }

        Launch(CompactionReason.Idle);
    }

    private bool Launch(CompactionReason reason)
    {
        CancellationTokenSource? idleToCancel = null;
        CancellationTokenSource cts;
        lock (_gate)
        {
            if (_owner.IsClosed || (_task is not null && !_task.IsCompleted))
            {
                return false;
            }

            if (!IsAvailable() || _owner.TurnCount < CompactMinTurns)
            {
                return false;
            }

            if (reason == CompactionReason.Idle && _owner.UncompactedTurnCount <= 0)
            {
                return false;
            }

            idleToCancel = _idleCts;
            _idleCts = null;
            cts = new CancellationTokenSource();
            _cancel = cts;
            Task task = Task.Run(() => RunCompactionAsync(reason, cts));
            _task = task;
            _ = task.ContinueWith(
                t => OnTaskDone(t, cts),
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
        }

        if (idleToCancel is not null)
        {
            try
            {
                idleToCancel.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            idleToCancel.Dispose();
        }

        return true;
    }

    private void OnTaskDone(Task task, CancellationTokenSource cts)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_task, task) && task.IsCompleted)
            {
                _task = null;
                _cancel = null;
            }
        }

        try
        {
            cts.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }

        if (task.IsFaulted && task.Exception is not null)
        {
            _owner.Logger.LogError(task.Exception, "Compaction task failed");
        }
    }

    private async Task RunCompactionAsync(
        CompactionReason reason,
        CancellationTokenSource cts)
    {
        CancelIdleTimer();
        int autoAtTurns = SnapshotBuilder.EffectiveAutoAtTurns(_owner.Config.Llm);
        bool lockTaken = false;
        try
        {
            await _sessionLock.WaitAsync().ConfigureAwait(false);
            lockTaken = true;

            GameProfile profile;
            try
            {
                profile = _owner.Config.ActiveProfile();
            }
            catch (Exception ex)
            {
                _owner.Logger.LogError(ex, "Failed to resolve profile for compaction");
                EmitState(
                    "failed",
                    reason,
                    lastOutcome: CompactOutcomes.Failed,
                    lastError: MessageOrType(ex),
                    autoAtTurns: autoAtTurns);
                return;
            }

            double startedAt = _owner.Clock.UnixSeconds;
            EmitState("running", reason, startedAt: startedAt, autoAtTurns: autoAtTurns);
            CancellationToken token = cts.Token;

            CompactResult result;
            try
            {
                if (token.IsCancellationRequested)
                {
                    result = new CompactResult(CompactOutcomes.Cancelled);
                }
                else
                {
                    string requestText = _owner.CompactionRequestProvider is not null
                        ? _owner.CompactionRequestProvider()
                        : Compaction.LoadCompactionRequest();
                    Func<string, ApplyResult> acceptor = _owner.CompactionAcceptorProvider
                        ?? Compaction.BuildCompactionAcceptor(
                            _owner.Memory!,
                            profile,
                            reason,
                            _owner.TurnCount,
                            _owner.LiveCharacterName(),
                            logger: _owner.Logger);
                    result = await _owner.Backend.CompactAsync(
                        requestText,
                        acceptor,
                        token,
                        (double)_owner.Config.Llm.CompactTimeoutSeconds).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                result = new CompactResult(CompactOutcomes.Cancelled);
            }
            catch (Exception ex)
            {
                _owner.Logger.LogError(ex, "Compaction failed for reason '{Reason}'", reason);
                result = new CompactResult(CompactOutcomes.Failed, MessageOrType(ex));
            }

            string outcome = string.IsNullOrEmpty(result?.Outcome)
                ? CompactOutcomes.Failed
                : result!.Outcome;
            string error = result?.Error ?? "";
            if (outcome == CompactOutcomes.Done)
            {
                _owner.ResetAfterCompaction();
                HandoffInfo? handoffInfo = _owner.ReadHandoffInfo(profile.Key);
                double now = _owner.Clock.UnixSeconds;
                var marker = new CompactionMarker
                {
                    AfterTurnId = _owner.LastCompletedTurnId,
                    At = now,
                    Reason = reason.ToWire(),
                };
                var state = new CompactionState
                {
                    Status = "idle",
                    Reason = reason,
                    LastCompletedAt = now,
                    LastOutcome = CompactOutcomes.Done,
                    AutoAtTurns = autoAtTurns,
                };
                _owner.EmitCompactionEvent(
                    state,
                    handoffInfo,
                    turnCount: 0,
                    maxTurns: _owner.Config.Llm.MaxTurns,
                    marker);
                _owner.RecordCompactionCompleted(reason, handoffInfo);
                if (reason is CompactionReason.Manual or CompactionReason.Voice)
                {
                    _owner.PlayChime(ChimeKind.Reset);
                }
            }
            else if (outcome == CompactOutcomes.Cancelled)
            {
                _owner.ResetAfterCompaction();
                double now = _owner.Clock.UnixSeconds;
                var state = new CompactionState
                {
                    Status = "idle",
                    Reason = reason,
                    LastCompletedAt = now,
                    LastOutcome = CompactOutcomes.Cancelled,
                    AutoAtTurns = autoAtTurns,
                };
                _owner.EmitCompactionEvent(
                    state,
                    handoff: null,
                    turnCount: 0,
                    maxTurns: _owner.Config.Llm.MaxTurns,
                    marker: null);
            }
            else if (outcome == CompactOutcomes.Skipped)
            {
                _owner.ClearIdleCompactionTrigger();
                CancelIdleTimer();
                EmitState(
                    "idle",
                    reason,
                    lastOutcome: CompactOutcomes.Skipped,
                    autoAtTurns: autoAtTurns);
            }
            else
            {
                _owner.ClearIdleCompactionTrigger();
                CancelIdleTimer();
                EmitState(
                    "failed",
                    reason,
                    lastOutcome: CompactOutcomes.Failed,
                    lastError: string.IsNullOrEmpty(error) ? "Compaction failed" : error,
                    autoAtTurns: autoAtTurns);
            }
        }
        finally
        {
            if (lockTaken)
            {
                _sessionLock.Release();
            }
        }
    }

    private void EmitState(
        string status,
        CompactionReason? reason = null,
        double? startedAt = null,
        double? lastCompletedAt = null,
        string? lastOutcome = null,
        string? lastError = null,
        int? autoAtTurns = null)
    {
        var state = new CompactionState
        {
            Status = status,
            Reason = reason,
            StartedAt = startedAt,
            LastCompletedAt = lastCompletedAt,
            LastOutcome = lastOutcome,
            LastError = lastError,
            AutoAtTurns = autoAtTurns ?? SnapshotBuilder.EffectiveAutoAtTurns(_owner.Config.Llm),
        };
        _owner.EmitCompactionEvent(state);
    }

    private static string MessageOrType(Exception ex) =>
        string.IsNullOrEmpty(ex.Message) ? ex.GetType().Name : ex.Message;
}
