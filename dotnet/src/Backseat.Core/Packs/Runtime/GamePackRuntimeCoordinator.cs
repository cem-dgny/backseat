using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Packs.Runtime;

/// <summary>
/// Activates and stops the declarative Game Pack runtime as the active profile
/// changes. Inactive games and Path of Exile 2 profiles keep zero pack logging
/// pollers running.
/// </summary>
public sealed class GamePackRuntimeCoordinator : IAsyncDisposable
{
    private readonly IGamePackStore _store;
    private readonly IUiEventSink _sink;
    private readonly SafePackPathResolver? _pathResolver;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _stateLock = new();
    private GenericLogPoller? _poller;
    private GenericLogTracker? _tracker;
    private GenericClipboardMatcher? _matcher;
    private InstalledGamePack? _activePack;
    private PackLiveState? _currentLiveState;
    private string _activeProfileKey = "";
    private string _activePackId = "";
    private string _lastClipboardLabel = "";
    private string _lastClipboardDetail = "";
    private int _clipboardStagedCount;
    private int _disposed;

    public GamePackRuntimeCoordinator(
        IGamePackStore store,
        IUiEventSink? sink = null,
        SafePackPathResolver? pathResolver = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _sink = sink ?? NullUiEventSink.Instance;
        _pathResolver = pathResolver;
        _logger = logger ?? NullLogger.Instance;
    }

    public InstalledGamePack? ActivePack
    {
        get
        {
            lock (_stateLock)
            {
                return _activePack;
            }
        }
    }

    public PackLiveState? CurrentLiveState
    {
        get
        {
            lock (_stateLock)
            {
                return _currentLiveState;
            }
        }
    }

    public GenericLogTracker? ActiveLogTracker
    {
        get
        {
            lock (_stateLock)
            {
                return _tracker;
            }
        }
    }

    public GenericLogPoller? ActiveLogPoller
    {
        get
        {
            lock (_stateLock)
            {
                return _poller;
            }
        }
    }

    public GenericClipboardMatcher? ActiveClipboardMatcher
    {
        get
        {
            lock (_stateLock)
            {
                return _matcher;
            }
        }
    }

    public string ActiveProfileKey
    {
        get
        {
            lock (_stateLock)
            {
                return _activeProfileKey;
            }
        }
    }

    public async Task ActivateProfileAsync(
        string profileKey,
        string? packId,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            string normalizedProfileKey = (profileKey ?? "").Trim();
            string normalizedPackId = (packId ?? "").Trim();
            bool isPoe2 = string.Equals(normalizedProfileKey, "poe2", StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalizedPackId, "poe2", StringComparison.OrdinalIgnoreCase);

            InstalledGamePack? pack = null;
            if (!isPoe2
                && normalizedPackId.Length > 0
                && _store.TryGetInstalled(normalizedPackId, out InstalledGamePack? installed))
            {
                pack = installed;
            }

            if (pack is null)
            {
                await StopCoreAsync(emitNull: true).ConfigureAwait(false);
                lock (_stateLock)
                {
                    _activeProfileKey = normalizedProfileKey;
                    _activePackId = normalizedPackId;
                    _activePack = null;
                }

                return;
            }

            await StopCoreAsync(emitNull: false).ConfigureAwait(false);
            lock (_stateLock)
            {
                _activeProfileKey = normalizedProfileKey;
                _activePackId = normalizedPackId;
                _activePack = pack;
                _currentLiveState = null;
                _lastClipboardLabel = "";
                _lastClipboardDetail = "";
                _clipboardStagedCount = 0;
            }

            ApplyClipboardRuntime(pack);
            if (pack.Manifest.LogWatcher is not null)
            {
                await StartLogRuntimeAsync(pack).ConfigureAwait(false);
            }
            else
            {
                PackLiveState baseline = BuildBaselineState(pack);
                lock (_stateLock)
                {
                    _currentLiveState = baseline;
                }

                EmitState(baseline);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Re-reads the active installed pack after settings change (clipboard
    /// auto-stage toggle or manual log path override) and restarts the log
    /// poller only when its inputs changed.
    /// </summary>
    public async Task RefreshActivePackAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            string profileKey;
            string packId;
            InstalledGamePack? previous;
            lock (_stateLock)
            {
                profileKey = _activeProfileKey;
                packId = _activePackId;
                previous = _activePack;
            }

            bool isPoe2 = string.Equals(profileKey, "poe2", StringComparison.OrdinalIgnoreCase)
                || string.Equals(packId, "poe2", StringComparison.OrdinalIgnoreCase);
            if (isPoe2 || packId.Length == 0 || !_store.TryGetInstalled(packId, out InstalledGamePack? pack))
            {
                if (previous is not null)
                {
                    await StopCoreAsync(emitNull: true).ConfigureAwait(false);
                }

                lock (_stateLock)
                {
                    _activePack = null;
                }

                return;
            }

            bool logInputsChanged = previous is null
                || !string.Equals(previous.Metadata.ManualLogPath, pack.Metadata.ManualLogPath, StringComparison.Ordinal)
                || !string.Equals(previous.Manifest.Version, pack.Manifest.Version, StringComparison.Ordinal)
                || (previous.Manifest.LogWatcher is null) != (pack.Manifest.LogWatcher is null);

            lock (_stateLock)
            {
                _activePack = pack;
            }

            if (logInputsChanged)
            {
                GenericLogPoller? oldPoller;
                bool hadPoller;
                lock (_stateLock)
                {
                    oldPoller = _poller;
                    hadPoller = _poller is not null;
                    _poller = null;
                    _tracker = null;
                    _currentLiveState = null;
                }

                if (oldPoller is not null)
                {
                    oldPoller.StatePublished -= OnPollerStatePublished;
                    try
                    {
                        await oldPoller.StopAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to stop previous game pack log poller");
                    }

                    await oldPoller.DisposeAsync().ConfigureAwait(false);
                }

                if (pack.Manifest.LogWatcher is not null)
                {
                    await StartLogRuntimeAsync(pack).ConfigureAwait(false);
                }
                else if (hadPoller)
                {
                    PackLiveState baseline = BuildBaselineState(pack);
                    lock (_stateLock)
                    {
                        _currentLiveState = baseline;
                    }

                    EmitState(baseline);
                }
            }

            ApplyClipboardRuntime(pack);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            await StopAndResetCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public string? FormatLiveContext()
    {
        GenericLogTracker? tracker;
        lock (_stateLock)
        {
            tracker = _tracker;
        }

        if (tracker is null)
        {
            return null;
        }

        try
        {
            return tracker.FormatContext();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Failed to format game pack live context");
            return null;
        }
    }

    public bool TryMatchClipboard(string? text, out PackClipboardMatch? match)
    {
        GenericClipboardMatcher? matcher;
        lock (_stateLock)
        {
            matcher = _matcher;
        }

        match = null;
        if (matcher is null || !matcher.TryMatch(text, out PackClipboardMatch? found) || found is null)
        {
            match = null;
            return false;
        }

        match = found;
        return true;
    }

    public void RecordClipboardStaged(PackClipboardMatch match, string? packId = null)
    {
        ArgumentNullException.ThrowIfNull(match);
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        PackLiveState updated;
        lock (_stateLock)
        {
            if (Volatile.Read(ref _disposed) != 0
                || _activePack is null
                || (!string.IsNullOrWhiteSpace(packId)
                    && !string.Equals(_activePack.PackId, packId, StringComparison.Ordinal)))
            {
                return;
            }

            _lastClipboardLabel = match.Label ?? "";
            _lastClipboardDetail = match.Detail ?? "";
            _clipboardStagedCount++;
            PackLiveState current = _currentLiveState ?? new PackLiveState
            {
                PackId = _activePack.PackId,
                PackName = _activePack.Manifest.Name,
                IsLogConnected = false,
                ResolvedLogPath = "",
                ContextSummary = "",
                State = new Dictionary<string, string>(StringComparer.Ordinal),
            };
            updated = current with
            {
                PackId = string.IsNullOrWhiteSpace(current.PackId) ? _activePack.PackId : current.PackId,
                PackName = string.IsNullOrWhiteSpace(current.PackName)
                    ? _activePack.Manifest.Name
                    : current.PackName,
                LastClipboardLabel = _lastClipboardLabel,
                LastClipboardDetail = _lastClipboardDetail,
                ClipboardStagedCount = _clipboardStagedCount,
                UpdatedAtUtc = DateTimeOffset.UtcNow,
            };
            _currentLiveState = updated;
        }

        EmitState(updated);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopAndResetCoreAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogDebug(ex, "Game pack runtime coordinator stop failed during dispose");
        }
        finally
        {
            _gate.Release();
        }
    }

    private void ApplyClipboardRuntime(InstalledGamePack pack)
    {
        ClipboardMatcherSpec? spec = pack.Manifest.ClipboardMatcher;
        GenericClipboardMatcher? matcher = spec is not null && pack.Metadata.ClipboardAutoStageEnabled
            ? new GenericClipboardMatcher(spec, _logger)
            : null;
        lock (_stateLock)
        {
            _matcher = matcher;
        }
    }

    private async Task StartLogRuntimeAsync(InstalledGamePack pack)
    {
        if (pack.Manifest.LogWatcher is null)
        {
            return;
        }

        var tracker = new GenericLogTracker(pack, _pathResolver, _logger);
        var poller = new GenericLogPoller(
            tracker,
            _sink,
            logger: _logger,
            stateTransformer: EnrichLiveState);
        poller.StatePublished += OnPollerStatePublished;
        lock (_stateLock)
        {
            _tracker = tracker;
            _poller = poller;
        }

        try
        {
            poller.PollOnce();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Initial game pack log poll failed");
        }

        poller.Start();
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private PackLiveState EnrichLiveState(PackLiveState state)
    {
        lock (_stateLock)
        {
            return state with
            {
                LastClipboardLabel = _lastClipboardLabel,
                LastClipboardDetail = _lastClipboardDetail,
                ClipboardStagedCount = _clipboardStagedCount,
            };
        }
    }

    private void OnPollerStatePublished(PackLiveState state)
    {
        lock (_stateLock)
        {
            if (_activePack is not null)
            {
                _currentLiveState = state;
            }
        }
    }

    private async Task StopCoreAsync(bool emitNull)
    {
        GenericLogPoller? poller;
        lock (_stateLock)
        {
            poller = _poller;
            _poller = null;
            _tracker = null;
            _matcher = null;
            _activePack = null;
            _currentLiveState = null;
        }

        if (poller is not null)
        {
            poller.StatePublished -= OnPollerStatePublished;
            try
            {
                await poller.StopAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "Failed to stop game pack log poller");
            }

            await poller.DisposeAsync().ConfigureAwait(false);
        }

        if (emitNull)
        {
            EmitNullState();
        }
    }

    private async Task StopAndResetCoreAsync()
    {
        try
        {
            await StopCoreAsync(emitNull: true).ConfigureAwait(false);
        }
        finally
        {
            lock (_stateLock)
            {
                _activeProfileKey = "";
                _activePackId = "";
                _activePack = null;
                _lastClipboardLabel = "";
                _lastClipboardDetail = "";
                _clipboardStagedCount = 0;
            }
        }
    }

    private void EmitNullState()
    {
        try
        {
            _sink.EmitPackLiveState(null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Failed to emit cleared game pack live state");
        }
    }

    private void EmitState(PackLiveState state)
    {
        try
        {
            _sink.EmitPackLiveState(state);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Failed to emit game pack live state");
        }
    }

    private PackLiveState BuildBaselineState(InstalledGamePack pack)
    {
        lock (_stateLock)
        {
            return new PackLiveState
            {
                PackId = pack.PackId,
                PackName = pack.Manifest.Name,
                IsLogConnected = false,
                ResolvedLogPath = "",
                ContextSummary = "",
                State = new Dictionary<string, string>(StringComparer.Ordinal),
                LastClipboardLabel = _lastClipboardLabel,
                LastClipboardDetail = _lastClipboardDetail,
                ClipboardStagedCount = _clipboardStagedCount,
                UpdatedAtUtc = DateTimeOffset.UtcNow,
            };
        }
    }

    private sealed class NullUiEventSink : IUiEventSink
    {
        public static NullUiEventSink Instance { get; } = new();

        public void EmitState(UiState state, PttMode? mode = null, string detail = "", double? startedAt = null)
        {
        }

        public void EmitMicLevel(double level, double elapsedSeconds)
        {
        }

        public void EmitTranscript(
            string turnId,
            string text,
            PttMode mode,
            IReadOnlyList<AttachmentSummary> attachments)
        {
        }

        public void EmitToolStep(string turnId, string label, bool done)
        {
        }

        public void EmitToken(string turnId, string text)
        {
        }

        public void EmitTurnDone(
            string turnId,
            string answer,
            TurnTimings timings,
            string model,
            int turnCount,
            int maxTurns)
        {
        }

        public void EmitStaging(StagingState staging)
        {
        }

        public void EmitClientLog(ClientLogState state)
        {
        }

        public void EmitGearUpdated(IReadOnlyList<GearSlotInfo> slots, string? savedSlot = null)
        {
        }

        public void EmitProfileChanged(
            string activeKey,
            IReadOnlyList<ProfileSummary> profiles,
            int turnCount,
            int maxTurns)
        {
        }

        public void EmitEngine(EngineStatus engine)
        {
        }

        public void EmitError(UiErrorInfo? error)
        {
        }

        public void EmitSessionReset(int turnCount, int maxTurns)
        {
        }

        public void EmitMemoryUpdated(
            MemoryView memory,
            IReadOnlyList<MemoryChangeInfo> changes,
            string? turnId = null,
            bool handoffProvided = false,
            HandoffInfo? handoff = null)
        {
        }

        public void EmitCompaction(
            CompactionState state,
            HandoffInfo? handoff = null,
            int? turnCount = null,
            int? maxTurns = null,
            CompactionMarker? marker = null)
        {
        }
    }
}
