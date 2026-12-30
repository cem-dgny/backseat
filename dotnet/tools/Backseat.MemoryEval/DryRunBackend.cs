using System.Runtime.CompilerServices;
using System.Text;
using Backseat.Core.Contracts;

namespace Backseat.MemoryEval;

public enum DryRunBehavior
{
    WellBehaved,
    Degraded,
}

/// <summary>
/// Deterministic fake <see cref="ILlmBackend"/> for the Living Memory v2 Stage 2
/// benchmark. It never makes a network call or spawns a process and can emulate
/// both passing behavior and deliberately degraded behavior.
/// </summary>
public sealed class DryRunBackend : ILlmBackend
{
    public const string FallbackAnswer = "I do not have any saved notes about that.";
    private const int ChunkSize = 12;

    private readonly IReadOnlyList<EvalTurn> _turns;
    private readonly EvalCompactionPlan? _compaction;
    private readonly object _gate = new();
    private readonly StringBuilder _conversationContext = new();
    private int _turnIndex;
    private int _requestCount;
    private int _compactionCount;
    private int _contextMissCount;

    public DryRunBackend(
        IReadOnlyList<EvalTurn> turns,
        DryRunBehavior behavior = DryRunBehavior.WellBehaved,
        EvalCompactionPlan? compaction = null)
    {
        ArgumentNullException.ThrowIfNull(turns);
        _turns = turns;
        Behavior = behavior;
        _compaction = compaction;
    }

    public DryRunBehavior Behavior { get; }

    public bool SupportsCompaction => true;

    public ContextUsageInfo? LastContextUsage => null;

    public int RequestCount
    {
        get
        {
            lock (_gate)
            {
                return _requestCount;
            }
        }
    }

    public int CompactionCount
    {
        get
        {
            lock (_gate)
            {
                return _compactionCount;
            }
        }
    }

    public int ContextMissCount
    {
        get
        {
            lock (_gate)
            {
                return _contextMissCount;
            }
        }
    }

    public Task StartAsync(GameProfile profile, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        lock (_gate)
        {
            _conversationContext.Clear();
        }

        return Task.CompletedTask;
    }

    public Task ResetAsync(GameProfile profile, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        // A session reset starts a fresh conversation but keeps the scenario plan cursor.
        lock (_gate)
        {
            _conversationContext.Clear();
        }

        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<string> AskStreamAsync(
        CopilotRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        EvalTurn turn;
        int index;
        lock (_gate)
        {
            index = _turnIndex;
            if (index >= _turns.Count)
            {
                throw new InvalidOperationException(
                    $"DryRunBackend received extra turn '{request.Transcript}' beyond the scripted plan.");
            }

            turn = _turns[index];
            _turnIndex++;
            _requestCount++;
        }

        string answer;
        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(request.ExtraContext))
            {
                _conversationContext.Append('\n');
                _conversationContext.Append(request.ExtraContext);
            }

            string accumulated = _conversationContext.ToString();
            answer = SelectAnswerLocked(turn, request, accumulated);
        }

        IEnumerable<string> deltas = BuildDeltas(answer, SelectPayload(turn));
        foreach (string delta in deltas)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return delta;
        }
    }

    public Task<CompactResult> CompactAsync(
        string requestText,
        Func<string, ApplyResult> accept,
        CancellationToken ct,
        double timeoutSeconds)
    {
        ArgumentNullException.ThrowIfNull(requestText);
        ArgumentNullException.ThrowIfNull(accept);
        lock (_gate)
        {
            _compactionCount++;
        }

        if (_compaction is null)
        {
            return Task.FromResult(new CompactResult("skipped"));
        }

        if (ct.IsCancellationRequested)
        {
            return Task.FromResult(new CompactResult("cancelled"));
        }

        string reply = Behavior == DryRunBehavior.Degraded
            ? _compaction.DegradedReply
            : _compaction.Reply;
        try
        {
            accept(reply);
            lock (_gate)
            {
                _conversationContext.Clear();
            }
        }
        catch (Exception ex)
        {
            return Task.FromResult(new CompactResult("failed", ex.Message));
        }

        return Task.FromResult(new CompactResult("done"));
    }

    public Task CloseAsync() => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private string SelectAnswerLocked(EvalTurn turn, CopilotRequest request, string accumulatedContext)
    {
        if (Behavior == DryRunBehavior.Degraded)
        {
            return turn.DegradedAnswer;
        }

        if (turn.Check is null)
        {
            return turn.Answer;
        }

        string context = (request.ExtraContext ?? string.Empty) + "\n" + accumulatedContext;
        switch (turn.Check.Kind)
        {
            case EvalCheckKind.Recall:
            case EvalCheckKind.Contradiction:
                if (ContextSatisfies(context, turn.Check))
                {
                    return turn.Answer;
                }

                lock (_gate)
                {
                    _contextMissCount++;
                }

                return FallbackAnswer;
            case EvalCheckKind.Abstention:
                string? leaked = FirstContained(context, turn.Check.Forbidden);
                return leaked is null ? turn.Answer : $"You mentioned {leaked}.";
            default:
                return turn.Answer;
        }
    }

    private string? SelectPayload(EvalTurn turn)
    {
        if (Behavior == DryRunBehavior.Degraded)
        {
            return turn.DegradedPayload ?? turn.Payload;
        }

        return turn.Payload;
    }

    private static bool ContextSatisfies(string context, EvalExpectedCheck check)
    {
        foreach (string token in check.RequiredAll)
        {
            if (!ContainsToken(context, token))
            {
                return false;
            }
        }

        if (check.RequiredAny.Count > 0 && FirstContained(context, check.RequiredAny) is null)
        {
            return false;
        }

        foreach (IReadOnlyList<string> requiredAnyOf in check.RequiredAnyOf)
        {
            if (requiredAnyOf.Count > 0 && FirstContained(context, requiredAnyOf) is null)
            {
                return false;
            }
        }

        return FirstContained(context, check.Forbidden) is null;
    }

    private static string? FirstContained(string context, IReadOnlyList<string> tokens)
    {
        foreach (string token in tokens)
        {
            if (ContainsToken(context, token))
            {
                return token;
            }
        }

        return null;
    }

    private static bool ContainsToken(string text, string token) =>
        !string.IsNullOrEmpty(token)
        && text.Contains(token, StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> BuildDeltas(string answer, string? payload)
    {
        string visible = answer ?? string.Empty;
        for (int offset = 0; offset < visible.Length; offset += ChunkSize)
        {
            int length = Math.Min(ChunkSize, visible.Length - offset);
            yield return visible.Substring(offset, length);
        }

        if (!string.IsNullOrWhiteSpace(payload))
        {
            yield return "\n";
            yield return "<backseat-mem>";
            yield return payload;
            yield return "</backseat-mem>";
        }
    }
}
