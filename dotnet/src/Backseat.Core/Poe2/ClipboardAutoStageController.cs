using System.Security.Cryptography;
using System.Text;
using Backseat.Core.Contracts;
using Backseat.Core.Imaging;
using Backseat.Core.Packs;
using Backseat.Core.Packs.Runtime;
using Microsoft.Extensions.Logging;

namespace Backseat.Core.Poe2;

/// <summary>
/// Pure, cross-platform coordinator that passively auto-stages validated PoE2 clipboard
/// items when explicitly enabled. The watcher handler never reads the clipboard unless
/// the PoE2 gate is open.
/// </summary>
public sealed class ClipboardAutoStageController : IDisposable
{
    public const double DefaultBurstDedupeWindowSeconds = 1.5;
    public const double DefaultSelfCopyWindowSeconds = 2.0;

    private const int MaxTrackedClipIds = 128;

    private readonly AppConfig _config;
    private readonly IClipboard _clipboard;
    private readonly IOrchestrator _orchestrator;
    private readonly IClipboardWatcher? _watcher;
    private readonly IClipboardWriteNotifier? _writeNotifier;
    private readonly IClock _clock;
    private readonly ILogger? _logger;
    private readonly double _burstDedupeWindowSeconds;
    private readonly double _selfCopyWindowSeconds;
    private readonly Func<bool>? _extraWatcherDemand;
    private readonly Func<string?, PackClipboardMatch?>? _packClipboardMatcher;
    private readonly Func<bool>? _packClipboardGate;
    private readonly Func<bool>? _suppressPoe2AutoStage;
    private readonly GamePackRuntimeCoordinator? _packRuntime;
    private readonly object _stateGate = new();
    private readonly SemaphoreSlim _processGate = new(1, 1);
    private readonly Dictionary<string, string> _stagedHashesById = new(StringComparer.Ordinal);
    private int _disposed;
    private bool _started;
    private uint _lastHandledSequence;
    private uint _lastSelfWriteSequence;
    private string? _lastSelfWriteHash;
    private double _lastSelfWriteMono;
    private string? _lastAutoStagedHash;
    private double _lastAutoStagedMono;

    public ClipboardAutoStageController(
        AppConfig config,
        IClipboard clipboard,
        IOrchestrator orchestrator,
        IClipboardWatcher? watcher = null,
        IClipboardWriteNotifier? writeNotifier = null,
        IClock? clock = null,
        ILogger? logger = null,
        double burstDedupeWindowSeconds = DefaultBurstDedupeWindowSeconds,
        double selfCopyWindowSeconds = DefaultSelfCopyWindowSeconds,
        Func<bool>? extraWatcherDemand = null,
        Func<string?, PackClipboardMatch?>? packClipboardMatcher = null,
        Func<bool>? packClipboardGate = null,
        GamePackRuntimeCoordinator? packRuntime = null,
        Func<bool>? suppressPoe2AutoStage = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _orchestrator = orchestrator ?? throw new ArgumentNullException(nameof(orchestrator));
        _watcher = watcher;
        _writeNotifier = writeNotifier;
        _clock = clock ?? new SystemClock();
        _logger = logger;
        _burstDedupeWindowSeconds = burstDedupeWindowSeconds;
        _selfCopyWindowSeconds = selfCopyWindowSeconds;
        _extraWatcherDemand = extraWatcherDemand;
        _packClipboardMatcher = packClipboardMatcher;
        _packClipboardGate = packClipboardGate;
        _packRuntime = packRuntime;
        _suppressPoe2AutoStage = suppressPoe2AutoStage;

        if (_watcher is not null)
        {
            _watcher.ClipboardUpdated += OnWatcherUpdated;
        }

        if (_writeNotifier is not null)
        {
            _writeNotifier.TextWritten += OnTextWritten;
        }
    }

    public void Start()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _started = true;
        if (_watcher is null)
        {
            return;
        }

        try
        {
            if (!ShouldWatch())
            {
                if (_watcher.IsRunning)
                {
                    _watcher.Stop();
                }

                return;
            }

            if (!_watcher.IsRunning)
            {
                _watcher.Start();
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to start clipboard watcher for PoE2 auto-staging");
        }
    }

    public void Stop()
    {
        _started = false;
        if (_watcher is null)
        {
            return;
        }

        try
        {
            _watcher.Stop();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to stop clipboard watcher for PoE2 auto-staging");
        }
    }

    public void NotifyConfigChanged()
    {
        if (Volatile.Read(ref _disposed) != 0 || !_started || _watcher is null)
        {
            return;
        }

        try
        {
            if (ShouldWatch())
            {
                if (!_watcher.IsRunning)
                {
                    _watcher.Start();
                }
            }
            else
            {
                _watcher.Stop();
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to apply clipboard watcher config change");
        }
    }

    public async Task<bool> ProcessClipboardChangeAsync(uint sequenceNumber, CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) != 0 || ct.IsCancellationRequested || !IsAnyGateOpen())
        {
            return false;
        }

        await _processGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0 || ct.IsCancellationRequested || !IsAnyGateOpen())
            {
                return false;
            }

            uint lastHandled;
            uint lastSelfSequence;
            string? selfHash;
            double selfMono;
            double now = _clock.MonotonicSeconds;
            lock (_stateGate)
            {
                lastHandled = _lastHandledSequence;
                lastSelfSequence = _lastSelfWriteSequence;
                selfHash = _lastSelfWriteHash;
                selfMono = _lastSelfWriteMono;
            }

            if (sequenceNumber != 0 && sequenceNumber == lastHandled)
            {
                return false;
            }

            if (sequenceNumber != 0 && sequenceNumber == lastSelfSequence)
            {
                return false;
            }

            string? raw;
            try
            {
                raw = _clipboard.ReadText(StagingManager.MaxItemTextBytes);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger?.LogWarning(ex, "Clipboard read failed during PoE2 auto-stage");
                return false;
            }

            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            string normalized = ItemParser.NormalizeLineEndings(raw).Trim();
            if (normalized.Length == 0)
            {
                return false;
            }

            string digest = HashText(normalized);
            if (selfHash is not null
                && string.Equals(selfHash, digest, StringComparison.Ordinal)
                && now - selfMono <= _selfCopyWindowSeconds)
            {
                return false;
            }

            bool poe2Mode = IsPoe2GateOpen();
            bool packMode = !poe2Mode && IsPackGateOpen();
            if (!poe2Mode && !packMode)
            {
                return false;
            }

            PackClipboardMatch? packMatch = null;
            string? matchedPackId = null;
            if (poe2Mode)
            {
                if (!ItemParser.IsPoe2ItemText(normalized))
                {
                    // Never log rejected clipboard text.
                    return false;
                }
            }
            else
            {
                matchedPackId = _packRuntime?.ActivePack?.PackId;
                Func<string?, PackClipboardMatch?>? matcher = _packClipboardMatcher;
                if (matcher is null && _packRuntime is not null)
                {
                    matcher = text =>
                        _packRuntime.TryMatchClipboard(text, out PackClipboardMatch? found)
                            ? found
                            : null;
                }

                if (matcher is null)
                {
                    return false;
                }

                try
                {
                    packMatch = matcher(normalized);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger?.LogWarning(ex, "Game pack clipboard matcher failed");
                    return false;
                }

                if (packMatch is null)
                {
                    // Never log rejected clipboard text.
                    return false;
                }
            }

            // Re-check synchronously right before staging so a gear auto-capture
            // toggle cannot race with the clipboard read and add a duplicate chip.
            if (!IsAnyGateOpen())
            {
                return false;
            }

            var preIds = SnapshotStagedHashes(digest, out bool alreadyStaged);
            if (alreadyStaged)
            {
                return false;
            }

            string? lastAutoHash;
            double lastAutoMono;
            lock (_stateGate)
            {
                lastAutoHash = _lastAutoStagedHash;
                lastAutoMono = _lastAutoStagedMono;
            }

            if (lastAutoHash is not null
                && string.Equals(lastAutoHash, digest, StringComparison.Ordinal)
                && now - lastAutoMono <= _burstDedupeWindowSeconds)
            {
                return false;
            }

            int count;
            try
            {
                if (poe2Mode)
                {
                    count = await _orchestrator.AutoStageClipboardTextAsync(normalized, ct).ConfigureAwait(false);
                }
                else
                {
                    string prefix = (packMatch!.LlmPrefix ?? "").Trim();
                    string payload = BuildPackPayload(prefix, normalized);
                    count = await _orchestrator.AutoStageClipboardTextAsync(
                            payload,
                            packMatch.Label,
                            packMatch.Detail,
                            ct)
                        .ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Auto-stage clipboard call failed");
                return false;
            }

            if (count < 0)
            {
                return false;
            }

            if (!poe2Mode && packMatch is not null && _packRuntime is not null)
            {
                _packRuntime.RecordClipboardStaged(packMatch, matchedPackId);
            }

            lock (_stateGate)
            {
                _lastHandledSequence = sequenceNumber;
                _lastAutoStagedHash = digest;
                _lastAutoStagedMono = now;
            }

            RecordStagedDigest(preIds, digest);
            return true;
        }
        finally
        {
            _processGate.Release();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_watcher is not null)
        {
            _watcher.ClipboardUpdated -= OnWatcherUpdated;
            try
            {
                _watcher.Stop();
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Failed to stop clipboard watcher during dispose");
            }

            try
            {
                _watcher.Dispose();
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Failed to dispose clipboard watcher");
            }
        }

        if (_writeNotifier is not null)
        {
            _writeNotifier.TextWritten -= OnTextWritten;
        }
    }

    private bool ShouldWatch() => IsAnyGateOpen() || IsExtraDemandOpen();

    private bool IsAnyGateOpen() => IsPoe2GateOpen() || IsPackGateOpen();

    private bool IsExtraDemandOpen()
    {
        if (_extraWatcherDemand is null)
        {
            return false;
        }

        try
        {
            return _extraWatcherDemand();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Extra clipboard watcher demand check failed");
            return false;
        }
    }

    private bool IsPoe2GateOpen()
    {
        if (!_config.Poe2.Enabled || !_config.Poe2.AutoStageCopiedItems)
        {
            return false;
        }

        if (IsPoe2AutoStageSuppressed())
        {
            return false;
        }

        try
        {
            return Poe2ProfileHelper.IsPoe2Profile(_config.ActiveProfile());
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private bool IsPoe2AutoStageSuppressed()
    {
        if (_suppressPoe2AutoStage is null)
        {
            return false;
        }

        try
        {
            return _suppressPoe2AutoStage();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "PoE2 auto-stage suppression check failed");
            return false;
        }
    }

    private bool IsPackGateOpen()
    {
        if (_packClipboardMatcher is null && _packRuntime is null)
        {
            return false;
        }

        if (_packClipboardGate is not null)
        {
            try
            {
                if (!_packClipboardGate())
                {
                    return false;
                }
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Game pack clipboard gate check failed");
                return false;
            }
        }

        if (_packRuntime is not null && _packRuntime.ActiveClipboardMatcher is null)
        {
            return false;
        }

        try
        {
            GameProfile active = _config.ActiveProfile();
            if (Poe2ProfileHelper.IsPoe2Profile(active))
            {
                return false;
            }

            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private void OnWatcherUpdated(uint sequenceNumber)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _ = HandleWatcherUpdateAsync(sequenceNumber);
    }

    private async Task HandleWatcherUpdateAsync(uint sequenceNumber)
    {
        try
        {
            await ProcessClipboardChangeAsync(sequenceNumber).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Clipboard auto-stage update failed");
        }
    }

    private void OnTextWritten(ClipboardWriteRecord record)
    {
        if (record.NormalizedText is null)
        {
            return;
        }

        string normalized = ItemParser.NormalizeLineEndings(record.NormalizedText).Trim();
        string digest = HashText(normalized);
        lock (_stateGate)
        {
            _lastSelfWriteSequence = record.SequenceNumber;
            _lastSelfWriteHash = digest;
            _lastSelfWriteMono = record.MonotonicSeconds;
        }
    }

    private HashSet<string> SnapshotStagedHashes(string digest, out bool alreadyStaged)
    {
        alreadyStaged = false;
        var liveIds = new HashSet<string>(StringComparer.Ordinal);
        IReadOnlyList<StagedItemInfo> clips = [];
        try
        {
            StagingState state = _orchestrator.GetStagingState();
            if (state?.Clips is not null)
            {
                clips = state.Clips;
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Could not inspect staging state during PoE2 auto-stage");
        }

        foreach (StagedItemInfo clip in clips)
        {
            if (!string.IsNullOrEmpty(clip.Id))
            {
                liveIds.Add(clip.Id);
            }
        }

        lock (_stateGate)
        {
            if (_stagedHashesById.Count > 0)
            {
                var removed = new List<string>();
                foreach (string id in _stagedHashesById.Keys)
                {
                    if (!liveIds.Contains(id))
                    {
                        removed.Add(id);
                    }
                }

                foreach (string id in removed)
                {
                    _stagedHashesById.Remove(id);
                }
            }

            foreach (StagedItemInfo clip in clips)
            {
                if (string.IsNullOrEmpty(clip.Id) || string.IsNullOrEmpty(clip.ItemText))
                {
                    continue;
                }

                string itemHash = HashText(ItemParser.NormalizeLineEndings(clip.ItemText).Trim());
                _stagedHashesById[clip.Id] = itemHash;
            }

            foreach (string hash in _stagedHashesById.Values)
            {
                if (string.Equals(hash, digest, StringComparison.Ordinal))
                {
                    alreadyStaged = true;
                    break;
                }
            }

            TrimTrackedClipIdsLocked(liveIds);
        }

        return liveIds;
    }

    private void RecordStagedDigest(HashSet<string> preIds, string digest)
    {
        IReadOnlyList<StagedItemInfo> clips = [];
        try
        {
            StagingState state = _orchestrator.GetStagingState();
            if (state?.Clips is not null)
            {
                clips = state.Clips;
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Could not inspect staging state after PoE2 auto-stage");
        }

        lock (_stateGate)
        {
            foreach (StagedItemInfo clip in clips)
            {
                if (string.IsNullOrEmpty(clip.Id) || preIds.Contains(clip.Id))
                {
                    continue;
                }

                _stagedHashesById[clip.Id] = digest;
            }

            TrimTrackedClipIdsLocked(null);
        }
    }

    private void TrimTrackedClipIdsLocked(HashSet<string>? liveIds)
    {
        if (_stagedHashesById.Count <= MaxTrackedClipIds)
        {
            return;
        }

        var removable = new List<string>();
        foreach (string id in _stagedHashesById.Keys)
        {
            if (liveIds is null || !liveIds.Contains(id))
            {
                removable.Add(id);
            }
        }

        foreach (string id in removable)
        {
            if (_stagedHashesById.Count <= MaxTrackedClipIds)
            {
                break;
            }

            _stagedHashesById.Remove(id);
        }

        while (_stagedHashesById.Count > MaxTrackedClipIds)
        {
            string first = _stagedHashesById.Keys.First();
            _stagedHashesById.Remove(first);
        }
    }

    private static string HashText(string normalized)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(normalized);
        byte[] hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string BuildPackPayload(string prefix, string normalized)
    {
        string payload = prefix.Length > 0 ? $"{prefix}\n{normalized}" : normalized;
        if (Encoding.UTF8.GetByteCount(payload) <= StagingManager.MaxItemTextBytes)
        {
            return payload;
        }

        if (prefix.Length > 0)
        {
            int prefixBytes = Encoding.UTF8.GetByteCount(prefix) + 1;
            int remaining = StagingManager.MaxItemTextBytes - prefixBytes;
            if (remaining > 0)
            {
                return $"{prefix}\n{TruncateUtf8(normalized, remaining)}";
            }
        }

        return TruncateUtf8(payload, StagingManager.MaxItemTextBytes);
    }

    private static string TruncateUtf8(string value, int maxBytes)
    {
        if (maxBytes <= 0 || string.IsNullOrEmpty(value))
        {
            return "";
        }

        if (Encoding.UTF8.GetByteCount(value) <= maxBytes)
        {
            return value;
        }

        int total = 0;
        int index = 0;
        foreach (Rune rune in value.EnumerateRunes())
        {
            int size = rune.Utf8SequenceLength;
            if (total + size > maxBytes)
            {
                break;
            }

            total += size;
            index += rune.Utf16SequenceLength;
        }

        return value[..index];
    }
}
