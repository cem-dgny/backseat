using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Packs.Runtime;

/// <summary>
/// Polls a <see cref="GenericLogTracker"/> off the UI thread and publishes
/// deduplicated <see cref="PackLiveState"/> snapshots to the UI event sink.
/// </summary>
public sealed class GenericLogPoller : IDisposable, IAsyncDisposable
{
    public const double MinIntervalSeconds = 0.5;

    public const double MaxIntervalSeconds = 30.0;

    private readonly GenericLogTracker _tracker;
    private readonly IUiEventSink _sink;
    private readonly double _intervalSeconds;
    private readonly ILogger _logger;
    private readonly Func<PackLiveState, PackLiveState>? _stateTransformer;
    private readonly object _stateGate = new();
    private readonly object _loopGate = new();
    private PackLiveState? _lastState;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private int _disposed;

    public GenericLogPoller(
        GenericLogTracker tracker,
        IUiEventSink sink,
        double? intervalSeconds = null,
        PackLiveState? initialSnapshot = null,
        ILogger? logger = null,
        Func<PackLiveState, PackLiveState>? stateTransformer = null)
    {
        ArgumentNullException.ThrowIfNull(tracker);
        ArgumentNullException.ThrowIfNull(sink);
        _tracker = tracker;
        _sink = sink;
        _intervalSeconds = ResolveIntervalSeconds(intervalSeconds, tracker.PollIntervalSeconds);
        _lastState = initialSnapshot;
        _logger = logger ?? NullLogger.Instance;
        _stateTransformer = stateTransformer;
    }

    public event Action<PackLiveState>? StatePublished;

    public double IntervalSeconds => _intervalSeconds;

    public PackLiveState? LastState
    {
        get
        {
            lock (_stateGate)
            {
                return _lastState;
            }
        }
    }

    /// <summary>
    /// Polls the tracker once and emits the state only when it meaningfully
    /// changed (ignoring the <see cref="PackLiveState.UpdatedAtUtc"/> stamp).
    /// </summary>
    public PackLiveState PollOnce()
    {
        _tracker.PollOnce();
        PackLiveState snapshot = _tracker.Snapshot();
        if (_stateTransformer is not null)
        {
            try
            {
                snapshot = _stateTransformer(snapshot) ?? snapshot;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Game pack live state transformer failed");
            }
        }

        bool changed;
        lock (_stateGate)
        {
            changed = !StatesEqual(_lastState, snapshot);
            if (changed)
            {
                _lastState = snapshot;
            }
        }

        if (changed)
        {
            try
            {
                _sink.EmitPackLiveState(snapshot);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to emit game pack live state");
            }

            try
            {
                StatePublished?.Invoke(snapshot);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Game pack live state observer failed");
            }
        }

        return snapshot;
    }

    public Task<PackLiveState> PollOnceAsync(CancellationToken ct = default)
    {
        return Task.Run(PollOnce, ct);
    }

    public void Start()
    {
        lock (_loopGate)
        {
            if (Volatile.Read(ref _disposed) != 0 || _loopTask is { IsCompleted: false })
            {
                return;
            }

            var cts = new CancellationTokenSource();
            _cts = cts;
            _loopTask = Task.Run(() => RunAsync(cts.Token));
        }
    }

    public Task StartAsync()
    {
        Start();
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        CancellationTokenSource? cts;
        Task? task;
        lock (_loopGate)
        {
            cts = _cts;
            task = _loopTask;
            _cts = null;
            _loopTask = null;
        }

        if (cts is not null)
        {
            try
            {
                await cts.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
            }
        }

        if (task is not null)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected shutdown path.
            }
        }

        cts?.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await StopAsync().ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            StopAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await PollOnceAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Game pack log poll failed");
            }

            if (ct.IsCancellationRequested)
            {
                break;
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(_intervalSeconds), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private static double ResolveIntervalSeconds(double? requested, double specSeconds)
    {
        double value = requested ?? specSeconds;
        if (double.IsNaN(value))
        {
            return MinIntervalSeconds;
        }

        if (double.IsInfinity(value))
        {
            return value > 0 ? MaxIntervalSeconds : MinIntervalSeconds;
        }

        return Math.Clamp(value, MinIntervalSeconds, MaxIntervalSeconds);
    }

    private static bool StatesEqual(PackLiveState? left, PackLiveState? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null)
        {
            return false;
        }

        if (!string.Equals(left.PackId, right.PackId, StringComparison.Ordinal)
            || !string.Equals(left.PackName, right.PackName, StringComparison.Ordinal)
            || left.IsLogConnected != right.IsLogConnected
            || !string.Equals(left.ResolvedLogPath, right.ResolvedLogPath, StringComparison.Ordinal)
            || !string.Equals(left.ContextSummary, right.ContextSummary, StringComparison.Ordinal)
            || !string.Equals(left.LastClipboardLabel, right.LastClipboardLabel, StringComparison.Ordinal)
            || !string.Equals(left.LastClipboardDetail, right.LastClipboardDetail, StringComparison.Ordinal)
            || left.ClipboardStagedCount != right.ClipboardStagedCount)
        {
            return false;
        }

        IReadOnlyDictionary<string, string> leftState = left.State
            ?? new Dictionary<string, string>(StringComparer.Ordinal);
        IReadOnlyDictionary<string, string> rightState = right.State
            ?? new Dictionary<string, string>(StringComparer.Ordinal);
        if (leftState.Count != rightState.Count)
        {
            return false;
        }

        foreach (KeyValuePair<string, string> pair in leftState)
        {
            if (!rightState.TryGetValue(pair.Key, out string? value)
                || !string.Equals(pair.Value, value, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}
