using System.Security.Cryptography;
using System.Text;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Poe2;

/// <summary>
/// Manages per-profile PoB2 build snapshots: imports local XML or share codes,
/// deduplicates identical content by SHA-256, watches configured paths with a
/// debounce window, and preserves the last valid snapshot on parse failures.
/// </summary>
public sealed class Pob2BuildService : IPob2BuildService
{
    private const int WatchDebounceMs = 600;

    private static readonly int[] ReadRetryDelayMs = [100, 250, 500];

    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private readonly Pob2SnapshotStore _store;
    private readonly IClock _clock;
    private readonly ILogger _logger;
    private readonly IPob2LinkFetcher? _linkFetcher;
    private readonly Func<string, Pob2BuildSnapshot, Pob2SnapshotSyncResult?>? _snapshotReconciler;
    private readonly object _gate = new();
    private readonly object _watchGate = new();
    private readonly SemaphoreSlim _importGate = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly Dictionary<string, Pob2BuildSnapshot> _cache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _configuredPaths = new(StringComparer.Ordinal);
    private readonly Dictionary<string, WatchHandle> _watchers = new(StringComparer.Ordinal);
    private int _disposed;

    public Pob2BuildService(
        string profilesDirectory,
        IAtomicFileStore? fileStore = null,
        ILogger? logger = null,
        IClock? clock = null,
        IPob2LinkFetcher? linkFetcher = null,
        Func<string, Pob2BuildSnapshot, Pob2SnapshotSyncResult?>? snapshotReconciler = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(profilesDirectory);
        _logger = logger ?? NullLogger.Instance;
        _clock = clock ?? new SystemClock();
        _linkFetcher = linkFetcher;
        _snapshotReconciler = snapshotReconciler;
        _store = new Pob2SnapshotStore(profilesDirectory, fileStore, _logger);
    }

    public event Action<string, Pob2BuildSnapshot?>? SnapshotChanged;

    public Pob2BuildSnapshot? GetSnapshot(string profileKey)
    {
        string key = Pob2SnapshotStore.NormalizeProfileKey(profileKey);
        lock (_gate)
        {
            if (_cache.TryGetValue(key, out Pob2BuildSnapshot? cached))
            {
                return cached;
            }
        }

        Pob2BuildSnapshot? loaded = _store.Load(key);
        if (loaded is null)
        {
            return null;
        }

        lock (_gate)
        {
            if (_cache.TryGetValue(key, out Pob2BuildSnapshot? raced))
            {
                return raced;
            }

            _cache[key] = loaded;
            return loaded;
        }
    }

    public Pob2BuildSummary? GetSummary(string profileKey)
    {
        return GetSnapshot(profileKey)?.ToSummary();
    }

    public Task<Pob2SyncResult> ImportXmlFileAsync(
        string profileKey,
        string filePath,
        CancellationToken ct = default)
    {
        string key = Pob2SnapshotStore.NormalizeProfileKey(profileKey);
        return ImportXmlFileCoreAsync(key, filePath, ct);
    }

    public async Task<Pob2SyncResult> ImportShareCodeAsync(
        string profileKey,
        string shareCode,
        CancellationToken ct = default)
    {
        string key = Pob2SnapshotStore.NormalizeProfileKey(profileKey);
        ct.ThrowIfCancellationRequested();

        string trimmed = (shareCode ?? string.Empty).Trim();
        string effectiveShareCode = trimmed;
        string sourceKind = "share_code";
        string sourceLabel = "Shared code";

        if (_linkFetcher is not null && Pob2LinkFetcher.IsUrlLike(trimmed))
        {
            if (!Pob2LinkFetcher.TryParsePobbInSlug(trimmed, out string slug))
            {
                return Failure(Pob2LinkFetcher.GetRejectedUrlMessage(trimmed));
            }

            try
            {
                effectiveShareCode = await _linkFetcher.FetchShareCodeAsync(trimmed, ct).ConfigureAwait(false);
            }
            catch (Pob2LinkFetchException ex)
            {
                return Failure(ex.Message);
            }

            sourceKind = "pobb_in";
            sourceLabel = $"pobb.in/{slug}";
        }

        byte[] xmlBytes;
        try
        {
            xmlBytes = Pob2ShareCodeDecoder.DecodeToBytes(effectiveShareCode);
        }
        catch (FormatException ex)
        {
            return Failure(ex.Message);
        }

        if (xmlBytes.Length > Pob2Limits.MaxXmlBytes)
        {
            return Failure("PoB2 share code decompressed payload exceeds 10 MiB limit.");
        }

        string xml;
        try
        {
            xml = StrictUtf8.GetString(xmlBytes);
        }
        catch (DecoderFallbackException)
        {
            return Failure("PoB2 share code is not valid UTF-8 XML.");
        }

        string hash = Sha256Hex(xmlBytes);
        return await ImportParsedCoreAsync(
            key,
            xml,
            hash,
            sourceKind,
            "",
            sourceLabel,
            ct).ConfigureAwait(false);
    }

    public Task<Pob2SyncResult> SyncFromConfiguredPathAsync(
        string profileKey,
        CancellationToken ct = default)
    {
        string key = Pob2SnapshotStore.NormalizeProfileKey(profileKey);
        string path;
        lock (_gate)
        {
            _configuredPaths.TryGetValue(key, out path!);
        }

        path = (path ?? "").Trim();
        if (path.Length == 0)
        {
            return Task.FromResult(Failure("No PoB2 build XML path configured."));
        }

        return ImportXmlFileCoreAsync(key, path, ct);
    }

    public async Task ClearAsync(string profileKey, CancellationToken ct = default)
    {
        string key = Pob2SnapshotStore.NormalizeProfileKey(profileKey);
        await _importGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                _cache.Remove(key);
            }

            _store.Delete(key);
            NotifySnapshotChanged(key, null);
        }
        finally
        {
            _importGate.Release();
        }
    }

    public string RenderPromptBlock(string profileKey, DateTimeOffset? nowUtc = null)
    {
        Pob2BuildSnapshot? snapshot = GetSnapshot(profileKey);
        if (snapshot is null)
        {
            return "";
        }

        return Pob2PromptFormatter.Format(snapshot, nowUtc ?? _clock.UtcNow);
    }

    public string RenderPromptBlock(
        string profileKey,
        DateTimeOffset nowUtc,
        int? liveClientLevel)
    {
        Pob2BuildSnapshot? snapshot = GetSnapshot(profileKey);
        if (snapshot is null)
        {
            return "";
        }

        BuildSnapshotStaleness staleness = BuildSnapshotReconciler.EvaluateSnapshotStaleness(
            snapshot.Build?.Level,
            liveClientLevel);
        return Pob2PromptFormatter.Format(snapshot, nowUtc, staleness);
    }

    public void WatchConfiguredPath(string profileKey, string? filePath)
    {
        string key = Pob2SnapshotStore.NormalizeProfileKey(profileKey);
        string trimmed = (filePath ?? "").Trim();
        lock (_gate)
        {
            _configuredPaths[key] = trimmed;
        }

        List<WatchHandle> stale = [];
        lock (_watchGate)
        {
            if (_watchers.Remove(key, out WatchHandle? previous) && previous is not null)
            {
                stale.Add(previous);
            }

            // Only one profile is active at a time: clearing the path stops all
            // watchers, and a new active path replaces any other profile watcher.
            foreach (string existingKey in _watchers.Keys.ToList())
            {
                if (trimmed.Length != 0 && string.Equals(existingKey, key, StringComparison.Ordinal))
                {
                    continue;
                }

                if (_watchers.Remove(existingKey, out WatchHandle? other) && other is not null)
                {
                    stale.Add(other);
                }
            }
        }

        foreach (WatchHandle staleHandle in stale)
        {
            staleHandle.Dispose();
        }

        if (trimmed.Length == 0 || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(trimmed);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            _logger.LogWarning(ex, "Invalid PoB2 build path configured for profile {Profile}", key);
            return;
        }

        string? directory = Path.GetDirectoryName(fullPath);
        string fileName = Path.GetFileName(fullPath);
        if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(fileName) || !Directory.Exists(directory))
        {
            _logger.LogDebug("PoB2 watch directory does not exist yet for profile {Profile}", key);
            return;
        }

        WatchHandle? handle = null;
        try
        {
            var watcher = new FileSystemWatcher(directory, fileName)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                IncludeSubdirectories = false,
            };
            handle = new WatchHandle(key, fullPath, watcher);
            handle.Timer = new Timer(OnWatchTimer, handle, Timeout.Infinite, Timeout.Infinite);
            watcher.Changed += (_, _) => ScheduleWatch(handle);
            watcher.Created += (_, _) => ScheduleWatch(handle);
            watcher.Renamed += (_, _) => ScheduleWatch(handle);

            List<WatchHandle> replaced = [];
            lock (_watchGate)
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    handle.Dispose();
                    return;
                }

                foreach (string existingKey in _watchers.Keys.ToList())
                {
                    if (string.Equals(existingKey, key, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (_watchers.Remove(existingKey, out WatchHandle? other) && other is not null)
                    {
                        replaced.Add(other);
                    }
                }

                _watchers[key] = handle;
            }

            foreach (WatchHandle other in replaced)
            {
                other.Dispose();
            }

            watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger.LogWarning(ex, "Could not watch PoB2 build path for profile {Profile}", key);
            if (handle is not null)
            {
                lock (_watchGate)
                {
                    if (_watchers.TryGetValue(key, out WatchHandle? current) && ReferenceEquals(current, handle))
                    {
                        _watchers.Remove(key);
                    }
                }

                handle.Dispose();
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            _disposeCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        List<WatchHandle> handles;
        lock (_watchGate)
        {
            handles = _watchers.Values.ToList();
            _watchers.Clear();
        }

        foreach (WatchHandle handle in handles)
        {
            handle.Dispose();
        }
    }

    private async Task<Pob2SyncResult> ImportXmlFileCoreAsync(
        string key,
        string filePath,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string trimmed = (filePath ?? "").Trim();
        if (trimmed.Length == 0)
        {
            return Failure("PoB2 XML path is empty.");
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(trimmed);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Failure("PoB2 XML path is invalid.");
        }

        if (!File.Exists(fullPath))
        {
            return Failure($"PoB2 XML file not found: {fullPath}");
        }

        byte[]? bytes;
        try
        {
            bytes = await ReadBoundedBytesWithRetryAsync(fullPath, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failure($"Could not read PoB2 XML file: {ex.Message}");
        }

        if (bytes is null)
        {
            return Failure("PoB2 XML exceeds the 10 MiB limit.");
        }

        string xml;
        try
        {
            xml = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Failure("PoB2 XML file is not valid UTF-8.");
        }

        string hash = Sha256Hex(bytes);
        return await ImportParsedCoreAsync(
            key,
            xml,
            hash,
            "xml_file",
            fullPath,
            Path.GetFileName(fullPath),
            ct).ConfigureAwait(false);
    }

    private async Task<Pob2SyncResult> ImportParsedCoreAsync(
        string key,
        string xml,
        string hash,
        string sourceKind,
        string sourcePath,
        string sourceLabel,
        CancellationToken ct)
    {
        await _importGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            Pob2BuildSnapshot? existing = GetSnapshot(key);
            if (existing is not null
                && string.Equals(existing.ContentSha256, hash, StringComparison.OrdinalIgnoreCase)
                && string.Equals(existing.SourceKind, sourceKind, StringComparison.OrdinalIgnoreCase))
            {
                return new Pob2SyncResult
                {
                    Succeeded = true,
                    Unchanged = true,
                    Snapshot = existing,
                };
            }

            Pob2BuildSnapshot snapshot;
            try
            {
                snapshot = Pob2XmlParser.Parse(
                    xml,
                    key,
                    sourceKind,
                    sourcePath,
                    sourceLabel,
                    _clock.UtcNow,
                    hash);
            }
            catch (FormatException ex)
            {
                return Failure(ex.Message);
            }

            try
            {
                _store.Save(snapshot);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                _logger.LogWarning(ex, "Could not save PoB2 snapshot for profile {Profile}", key);
                return Failure($"Could not save PoB2 snapshot: {ex.Message}");
            }

            lock (_gate)
            {
                _cache[key] = snapshot;
            }

            Pob2SnapshotSyncResult? reconciliation = null;
            if (_snapshotReconciler is not null)
            {
                try
                {
                    reconciliation = _snapshotReconciler(key, snapshot);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _logger.LogWarning(
                        ex,
                        "PoB2 snapshot reconciliation failed for profile {Profile}",
                        key);
                }
            }

            NotifySnapshotChanged(key, snapshot);
            return new Pob2SyncResult
            {
                Succeeded = true,
                Unchanged = false,
                Snapshot = snapshot,
                Reconciliation = reconciliation,
            };
        }
        finally
        {
            _importGate.Release();
        }
    }

    private async Task<byte[]?> ReadBoundedBytesWithRetryAsync(string fullPath, CancellationToken ct)
    {
        const int maxBytes = Pob2Limits.MaxXmlBytes;
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                await using var stream = new FileStream(
                    fullPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read | FileShare.Write | FileShare.Delete,
                    bufferSize: 64 * 1024,
                    options: FileOptions.Asynchronous | FileOptions.SequentialScan);
                long length = stream.Length;
                if (length > maxBytes)
                {
                    return null;
                }

                using var buffer = new MemoryStream(capacity: (int)length);
                byte[] chunk = new byte[64 * 1024];
                int total = 0;
                while (total <= maxBytes)
                {
                    int remaining = maxBytes + 1 - total;
                    int toRead = Math.Min(chunk.Length, remaining);
                    int read = await stream.ReadAsync(chunk.AsMemory(0, toRead), ct).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    total += read;
                    if (total > maxBytes)
                    {
                        return null;
                    }

                    buffer.Write(chunk, 0, read);
                }

                return buffer.ToArray();
            }
            catch (IOException) when (attempt < ReadRetryDelayMs.Length)
            {
                await Task.Delay(ReadRetryDelayMs[attempt], ct).ConfigureAwait(false);
            }
        }
    }

    private void ScheduleWatch(WatchHandle handle)
    {
        if (handle.IsDisposed || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            handle.Timer?.Change(WatchDebounceMs, Timeout.Infinite);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void OnWatchTimer(object? state)
    {
        if (state is not WatchHandle handle
            || handle.IsDisposed
            || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _ = RunWatchSyncAsync(handle);
    }

    private async Task RunWatchSyncAsync(WatchHandle handle)
    {
        try
        {
            lock (_watchGate)
            {
                if (!_watchers.TryGetValue(handle.ProfileKey, out WatchHandle? current)
                    || !ReferenceEquals(current, handle))
                {
                    return;
                }
            }

            Pob2SyncResult result = await ImportXmlFileCoreAsync(
                handle.ProfileKey,
                handle.FullPath,
                _disposeCts.Token).ConfigureAwait(false);

            if (!result.Succeeded)
            {
                if (result.ErrorMessage.Contains("not found", StringComparison.OrdinalIgnoreCase))
                {
                    _logger.LogDebug(
                        "PoB2 watched file is missing for profile {Profile}; preserving previous snapshot",
                        handle.ProfileKey);
                }
                else
                {
                    _logger.LogWarning(
                        "PoB2 watch sync failed for profile {Profile}: {Message}",
                        handle.ProfileKey,
                        result.ErrorMessage);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "PoB2 watch sync failed for profile {Profile}", handle.ProfileKey);
        }
    }

    private void NotifySnapshotChanged(string profileKey, Pob2BuildSnapshot? snapshot)
    {
        Action<string, Pob2BuildSnapshot?>? handlers = SnapshotChanged;
        if (handlers is null)
        {
            return;
        }

        foreach (Action<string, Pob2BuildSnapshot?> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(profileKey, snapshot);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "PoB2 SnapshotChanged handler failed for profile {Profile}", profileKey);
            }
        }
    }

    private static Pob2SyncResult Failure(string message) => new()
    {
        Succeeded = false,
        ErrorMessage = message,
    };

    private static string Sha256Hex(byte[] bytes)
    {
        byte[] hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private sealed class WatchHandle : IDisposable
    {
        private int _disposed;

        public WatchHandle(string profileKey, string fullPath, FileSystemWatcher watcher)
        {
            ProfileKey = profileKey;
            FullPath = fullPath;
            Watcher = watcher;
        }

        public string ProfileKey { get; }

        public string FullPath { get; }

        public FileSystemWatcher Watcher { get; }

        public Timer? Timer { get; set; }

        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                Timer?.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }

            try
            {
                Watcher.EnableRaisingEvents = false;
            }
            catch (Exception)
            {
            }

            try
            {
                Watcher.Dispose();
            }
            catch (Exception)
            {
            }
        }
    }
}
