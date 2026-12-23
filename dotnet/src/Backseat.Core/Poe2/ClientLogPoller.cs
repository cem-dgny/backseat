using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Poe2;

/// <summary>
/// Polls Client.txt off the UI thread and publishes changed state to the
/// in-process UI event sink. Mirrors Python ui.server.ClientLogPoller while
/// depending only on the frozen IUiEventSink contract.
/// </summary>
public sealed class ClientLogPoller
{
    private readonly ClientLogTracker _tracker;
    private readonly IUiEventSink _sink;
    private readonly double _intervalSeconds;
    private readonly ILogger _logger;
    private readonly object _stateGate = new();
    private readonly object _loopGate = new();
    private ClientLogState _lastState;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public ClientLogPoller(
        ClientLogTracker tracker,
        IUiEventSink sink,
        double intervalSeconds = 2.0,
        ClientLogState? initialSnapshot = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(tracker);
        ArgumentNullException.ThrowIfNull(sink);
        _tracker = tracker;
        _sink = sink;
        _intervalSeconds = double.IsNaN(intervalSeconds) ? 0.01 : Math.Max(0.01, intervalSeconds);
        _lastState = initialSnapshot ?? new ClientLogState();
        _logger = logger ?? NullLogger.Instance;
    }

    public double IntervalSeconds => _intervalSeconds;

    /// <summary>
    /// Poll the tracker once and emit only when the mapped ClientLogState
    /// differs from the last emitted/baseline state.
    /// </summary>
    public ClientLogState PollOnce()
    {
        Poe2LiveState raw = _tracker.Poll();
        ClientLogState state = MapState(raw, _tracker.Path);
        bool changed;
        lock (_stateGate)
        {
            changed = !Equals(state, _lastState);
            if (changed)
            {
                _lastState = state;
            }
        }

        if (changed)
        {
            _sink.EmitClientLog(state);
        }

        return state;
    }

    public Task<ClientLogState> PollOnceAsync(CancellationToken ct = default)
    {
        return Task.Run(PollOnce, ct);
    }

    public Task StartAsync()
    {
        lock (_loopGate)
        {
            if (_loopTask is { IsCompleted: false })
            {
                return Task.CompletedTask;
            }

            var cts = new CancellationTokenSource();
            _cts = cts;
            _loopTask = Task.Run(() => RunAsync(cts.Token));
            return Task.CompletedTask;
        }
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
            await cts.CancelAsync().ConfigureAwait(false);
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
                _logger.LogError(ex, "PoE2 Client.txt poll failed");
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

    public static ClientLogState MapState(Poe2LiveState raw, string path)
    {
        ArgumentNullException.ThrowIfNull(raw);
        string safePath = path ?? "";
        bool connected = safePath.Length > 0
            || raw.Zone.Length > 0
            || raw.Character.Length > 0
            || raw.CharacterClass.Length > 0
            || raw.AreaLevel.HasValue
            || raw.Level.HasValue
            || raw.Deaths > 0;

        return new ClientLogState
        {
            Zone = raw.Zone,
            AreaLevel = raw.AreaLevel,
            Character = raw.Character,
            CharacterClass = raw.CharacterClass,
            Level = raw.Level,
            Deaths = raw.Deaths,
            Connected = connected,
            Path = safePath,
        };
    }
}
