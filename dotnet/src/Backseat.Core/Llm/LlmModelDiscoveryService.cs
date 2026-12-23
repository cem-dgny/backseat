using System.Text.Json;
using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Llm;

/// <summary>
/// Automatic model discovery for subscription CLIs. The static
/// <see cref="LlmProviderCatalog"/> remains the instant offline seed; this
/// service probes installed CLIs in the background, caches per provider, and
/// never throws for expected CLI/offline failures.
/// </summary>
public sealed class LlmModelDiscoveryService : ILlmModelDiscoveryService, IDisposable
{
    public static readonly TimeSpan DefaultCacheTtl = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan DefaultCommandTimeout = TimeSpan.FromSeconds(10);

    private readonly LlmConfig? _config;
    private readonly ILogger _logger;
    private readonly IClock _clock;
    private readonly TimeSpan _cacheTtl;
    private readonly TimeSpan _commandTimeout;
    private readonly Func<string, string?>? _resolveBinary;
    private readonly Func<
        IReadOnlyList<string>,
        string,
        TimeSpan,
        CancellationToken,
        Task<CliProcessCaptureResult>> _runProcess;
    private readonly string _workingDirectory;
    private readonly object _gate = new();
    private readonly Dictionary<string, CacheEntry> _cache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task<LlmModelDiscoverySnapshot>> _inFlight = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _lifetime = new();
    private bool _disposed;

    public LlmModelDiscoveryService(
        LlmConfig? config = null,
        ILogger? logger = null,
        IClock? clock = null,
        TimeSpan? cacheTtl = null,
        TimeSpan? commandTimeout = null,
        Func<string, string?>? resolveBinary = null,
        Func<
            IReadOnlyList<string>,
            string,
            TimeSpan,
            CancellationToken,
            Task<CliProcessCaptureResult>>? runProcess = null,
        string? workingDirectory = null)
    {
        _config = config;
        _logger = logger ?? NullLogger.Instance;
        _clock = clock ?? new SystemClock();
        _cacheTtl = cacheTtl ?? DefaultCacheTtl;
        _commandTimeout = commandTimeout ?? DefaultCommandTimeout;
        if (_cacheTtl <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(cacheTtl));
        }

        if (_commandTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(commandTimeout));
        }

        _resolveBinary = resolveBinary;
        _runProcess = runProcess
            ?? ((command, workDir, timeout, ct) =>
                CliProcessHost.RunCaptureAsync(command, workDir, timeout, ct));
        _workingDirectory = string.IsNullOrWhiteSpace(workingDirectory)
            ? Path.GetTempPath()
            : workingDirectory;
    }

    public event EventHandler<LlmModelDiscoverySnapshot>? ModelsChanged;

    public LlmModelDiscoverySnapshot? GetCached(string providerKey)
    {
        string key = LlmProviderCatalog.NormalizeKey(providerKey);
        if (!LlmProviderCatalog.IsKnown(key))
        {
            return null;
        }

        lock (_gate)
        {
            if (!_cache.TryGetValue(key, out CacheEntry? entry))
            {
                return null;
            }

            DateTimeOffset now = _clock.UtcNow;
            bool stale = now - entry.FetchedAt >= _cacheTtl;
            return new LlmModelDiscoverySnapshot(
                key,
                entry.Models,
                entry.FetchedAt,
                FromCache: true,
                Stale: stale,
                Error: null);
        }
    }

    public async Task<LlmModelDiscoverySnapshot> RefreshAsync(
        string providerKey,
        bool forceRefresh = false,
        CancellationToken ct = default)
    {
        string key = LlmProviderCatalog.NormalizeKey(providerKey);
        if (!LlmProviderCatalog.IsKnown(key))
        {
            return new LlmModelDiscoverySnapshot(
                key,
                [],
                _clock.UtcNow,
                FromCache: false,
                Stale: false,
                Error: $"Unknown LLM provider '{key}'");
        }

        if (!SupportsDiscovery(key))
        {
            return new LlmModelDiscoverySnapshot(
                key,
                [],
                _clock.UtcNow,
                FromCache: false,
                Stale: false,
                Error: null);
        }

        if (Volatile.Read(ref _disposed))
        {
            return new LlmModelDiscoverySnapshot(
                key,
                [],
                _clock.UtcNow,
                FromCache: false,
                Stale: false,
                Error: "Model discovery service is disposed.");
        }

        Task<LlmModelDiscoverySnapshot> flight;
        lock (_gate)
        {
            if (!forceRefresh
                && _cache.TryGetValue(key, out CacheEntry? entry)
                && _clock.UtcNow - entry.FetchedAt < _cacheTtl)
            {
                return new LlmModelDiscoverySnapshot(
                    key,
                    entry.Models,
                    entry.FetchedAt,
                    FromCache: true,
                    Stale: false,
                    Error: null);
            }

            if (!_inFlight.TryGetValue(key, out Task<LlmModelDiscoverySnapshot>? existing))
            {
                existing = StartFlight(key);
            }

            flight = existing;
        }

        return await flight.WaitAsync(ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _lifetime.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        _lifetime.Dispose();
    }

    private static bool SupportsDiscovery(string providerKey)
        => providerKey == LlmProviderCatalog.Agy || providerKey == LlmProviderCatalog.Omp;

    private Task<LlmModelDiscoverySnapshot> StartFlight(string provider)
    {
        var completion = new TaskCompletionSource<LlmModelDiscoverySnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Task<LlmModelDiscoverySnapshot> task = completion.Task;
        _inFlight[provider] = task;

        _ = Task.Run(async () =>
        {
            LlmModelDiscoverySnapshot snapshot;
            try
            {
                snapshot = await FetchAsync(provider).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                snapshot = Failure(provider, Compact(ex.Message, 240), ex);
            }

            lock (_gate)
            {
                if (_inFlight.TryGetValue(provider, out Task<LlmModelDiscoverySnapshot>? current)
                    && ReferenceEquals(current, task))
                {
                    _inFlight.Remove(provider);
                }
            }

            completion.TrySetResult(snapshot);
            RaiseModelsChanged(snapshot);
        });

        return task;
    }

    private async Task<LlmModelDiscoverySnapshot> FetchAsync(string provider)
    {
        if (Volatile.Read(ref _disposed))
        {
            return Failure(provider, "Model discovery service is disposed.");
        }

        string binary = ResolveBinary(provider);
        if (binary.Length == 0)
        {
            return Failure(provider, $"Provider CLI '{provider}' was not found on PATH.");
        }

        IReadOnlyList<string> command = BuildCommand(provider, binary);
        CliProcessCaptureResult capture;
        try
        {
            capture = await _runProcess(
                command,
                _workingDirectory,
                _commandTimeout,
                _lifetime.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return Failure(provider, "Model discovery was canceled.");
        }
        catch (Exception ex)
        {
            return Failure(provider, Compact(ex.Message, 240), ex);
        }

        if (capture.Canceled)
        {
            return Failure(provider, "Model discovery was canceled.");
        }

        if (capture.TimedOut)
        {
            return Failure(
                provider,
                $"Model discovery for '{provider}' timed out after {_commandTimeout.TotalSeconds:0.#}s.");
        }

        if (capture.ExitCode != 0)
        {
            string stderr = Compact(capture.StandardError, 200);
            string message = stderr.Length > 0
                ? $"'{provider} models' exited with code {capture.ExitCode}: {stderr}"
                : $"'{provider} models' exited with code {capture.ExitCode}.";
            return Failure(provider, message);
        }

        IReadOnlyList<DiscoveredLlmModel> models;
        try
        {
            models = provider == LlmProviderCatalog.Agy
                ? ParseAgyModels(capture.StandardOutput)
                : ParseOmpModels(capture.StandardOutput);
        }
        catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException)
        {
            return Failure(provider, $"Malformed model list from '{provider} models': {Compact(ex.Message, 200)}");
        }

        if (models.Count == 0)
        {
            return Failure(provider, $"'{provider} models' returned no models.");
        }

        DateTimeOffset fetchedAt = _clock.UtcNow;
        lock (_gate)
        {
            _cache[provider] = new CacheEntry(models, fetchedAt);
        }

        return new LlmModelDiscoverySnapshot(
            provider,
            models,
            fetchedAt,
            FromCache: false,
            Stale: false,
            Error: null);
    }

    private string ResolveBinary(string provider)
    {
        if (_resolveBinary is not null)
        {
            return (_resolveBinary(provider) ?? string.Empty).Trim();
        }

        string resolved = provider == LlmProviderCatalog.Agy
            ? AgyBinaryResolver.Resolve(_config?.AgyBinary ?? "agy")
            : CliBinaryResolver.Resolve(provider);
        if (string.IsNullOrWhiteSpace(resolved) || !File.Exists(resolved))
        {
            return string.Empty;
        }

        return resolved;
    }

    private static IReadOnlyList<string> BuildCommand(string provider, string binary) => provider switch
    {
        LlmProviderCatalog.Agy => [binary, "models"],
        LlmProviderCatalog.Omp => [binary, "models", "--json"],
        _ => throw new ArgumentOutOfRangeException(nameof(provider)),
    };

    private static IReadOnlyList<DiscoveredLlmModel> ParseAgyModels(string stdout)
    {
        var models = new List<DiscoveredLlmModel>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string normalized = (stdout ?? string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        int lineNumber = 0;
        foreach (string rawLine in normalized.Split('\n'))
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(rawLine))
            {
                continue;
            }

            int tab = rawLine.IndexOf('\t', StringComparison.Ordinal);
            if (tab <= 0)
            {
                throw new FormatException(
                    $"Malformed agy models output at line {lineNumber}: expected 'id<TAB>label'.");
            }

            string id = rawLine[..tab].Trim();
            string label = rawLine[(tab + 1)..].Trim();
            if (id.Length == 0)
            {
                throw new FormatException(
                    $"Malformed agy models output at line {lineNumber}: empty model ID.");
            }

            if (label.Length == 0)
            {
                label = id;
            }

            if (!seen.Add(id))
            {
                continue;
            }

            models.Add(new DiscoveredLlmModel(LlmProviderCatalog.Agy, id, label));
        }

        return models;
    }

    private static IReadOnlyList<DiscoveredLlmModel> ParseOmpModels(string stdout)
    {
        using JsonDocument doc = JsonDocument.Parse(stdout ?? string.Empty);
        if (doc.RootElement.ValueKind != JsonValueKind.Object
            || !doc.RootElement.TryGetProperty("models", out JsonElement array)
            || array.ValueKind != JsonValueKind.Array)
        {
            throw new FormatException(
                "Malformed omp models output: expected an object with a 'models' array.");
        }

        var models = new List<DiscoveredLlmModel>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string kind = GetString(item, "kind");
            if (!string.Equals(kind, "chat", StringComparison.Ordinal))
            {
                continue;
            }

            string provider = GetString(item, "provider");
            string id = GetString(item, "selector");
            string elementId = GetString(item, "id");
            if (id.Length == 0 && provider.Length > 0 && elementId.Length > 0)
            {
                id = $"{provider}/{elementId}";
            }

            if (id.Length == 0)
            {
                id = elementId;
            }

            if (id.Length == 0)
            {
                continue;
            }

            string label = GetString(item, "name");
            if (label.Length == 0)
            {
                label = elementId.Length > 0 ? elementId : id;
            }

            long? contextWindow = null;
            if (item.TryGetProperty("contextWindow", out JsonElement cw)
                && cw.ValueKind == JsonValueKind.Number
                && cw.TryGetInt64(out long parsedCw)
                && parsedCw > 0)
            {
                contextWindow = parsedCw;
            }

            IReadOnlyList<string>? thinking = null;
            if (item.TryGetProperty("thinking", out JsonElement thinkingElement)
                && thinkingElement.ValueKind == JsonValueKind.Array)
            {
                var levels = new List<string>();
                foreach (JsonElement level in thinkingElement.EnumerateArray())
                {
                    if (level.ValueKind == JsonValueKind.String)
                    {
                        string text = (level.GetString() ?? string.Empty).Trim();
                        if (text.Length > 0)
                        {
                            levels.Add(text);
                        }
                    }
                }

                if (levels.Count > 0)
                {
                    thinking = levels;
                }
            }

            if (!seen.Add(id))
            {
                continue;
            }

            models.Add(new DiscoveredLlmModel(
                LlmProviderCatalog.Omp,
                id,
                label,
                contextWindow,
                thinking));
        }

        return models;
    }

    private static string GetString(JsonElement element, string propertyName)
        => element.TryGetProperty(propertyName, out JsonElement value)
            && value.ValueKind == JsonValueKind.String
            ? (value.GetString() ?? string.Empty).Trim()
            : string.Empty;

    private LlmModelDiscoverySnapshot Failure(string provider, string message, Exception? exception = null)
    {
        if (exception is null)
        {
            _logger.LogWarning(
                "Model discovery failed for provider {Provider}: {Message}",
                provider,
                message);
        }
        else
        {
            _logger.LogWarning(
                exception,
                "Model discovery failed for provider {Provider}: {Message}",
                provider,
                message);
        }

        lock (_gate)
        {
            if (_cache.TryGetValue(provider, out CacheEntry? entry))
            {
                return new LlmModelDiscoverySnapshot(
                    provider,
                    entry.Models,
                    entry.FetchedAt,
                    FromCache: true,
                    Stale: true,
                    Error: message);
            }
        }

        return new LlmModelDiscoverySnapshot(
            provider,
            [],
            _clock.UtcNow,
            FromCache: false,
            Stale: false,
            Error: message);
    }

    private static string Compact(string? text, int maxLength)
    {
        string value = (text ?? string.Empty)
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Trim();
        if (value.Length == 0)
        {
            return string.Empty;
        }

        return value.Length <= maxLength ? value : value[..maxLength] + "...";
    }

    private void RaiseModelsChanged(LlmModelDiscoverySnapshot snapshot)
    {
        EventHandler<LlmModelDiscoverySnapshot>? handler = ModelsChanged;
        if (handler is null)
        {
            return;
        }

        foreach (Delegate registered in handler.GetInvocationList())
        {
            if (registered is not EventHandler<LlmModelDiscoverySnapshot> subscriber)
            {
                continue;
            }

            try
            {
                subscriber(this, snapshot);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Model discovery subscriber failed for provider {Provider}",
                    snapshot.Provider);
            }
        }
    }

    private sealed record CacheEntry(IReadOnlyList<DiscoveredLlmModel> Models, DateTimeOffset FetchedAt);
}
