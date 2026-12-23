namespace Backseat.Core.Orchestration;

/// <summary>
/// Thread-safe queue of pending context updates (gear saves and memory changes)
/// injected into the next turn. A monotonic epoch guards updates captured
/// before a session reset, compaction, or backend recycle so stale updates can
/// never leak into a fresh LLM session.
/// </summary>
public sealed class PendingContextBuffer
{
    private readonly object _gate = new();
    private readonly List<string> _updates = [];
    private int _epoch;

    /// <summary>Current session epoch. Incremented on every context reset.</summary>
    public int Epoch
    {
        get
        {
            lock (_gate)
            {
                return _epoch;
            }
        }
    }

    /// <summary>Copy of the currently pending updates (diagnostics and tests).</summary>
    public IReadOnlyList<string> Snapshot()
    {
        lock (_gate)
        {
            return [.. _updates];
        }
    }

    /// <summary>Queue an update, dropping blanks and stale-epoch writes.</summary>
    public void Enqueue(string? text, int? expectedEpoch = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        string trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return;
        }

        lock (_gate)
        {
            if (expectedEpoch.HasValue && expectedEpoch.Value != _epoch)
            {
                return;
            }

            _updates.Add(trimmed);
        }
    }

    /// <summary>
    /// Atomically take and clear all pending updates along with the epoch they
    /// belong to. Restoring with the same epoch puts them back for a later turn.
    /// </summary>
    public (IReadOnlyList<string> Updates, int Epoch) Take()
    {
        lock (_gate)
        {
            IReadOnlyList<string> taken = [.. _updates];
            _updates.Clear();
            return (taken, _epoch);
        }
    }

    /// <summary>
    /// Prepend taken updates back onto the queue in order when the session
    /// epoch has not advanced in the meantime.
    /// </summary>
    public void Restore(IReadOnlyList<string>? updates, int expectedEpoch)
    {
        if (updates is null || updates.Count == 0)
        {
            return;
        }

        lock (_gate)
        {
            if (expectedEpoch == _epoch)
            {
                _updates.InsertRange(0, updates);
            }
        }
    }

    /// <summary>
    /// Advance the epoch and discard pending updates. Returns the new epoch.
    /// </summary>
    public int Reset()
    {
        lock (_gate)
        {
            _epoch++;
            _updates.Clear();
            return _epoch;
        }
    }
}
