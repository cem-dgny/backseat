using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Security;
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
    private const int LocalModelListMaxBytes = 4_000_000;
    private const int DiscoveryCommandMaxOutputBytes = 4_000_000;

    private readonly LlmConfig? _config;
    private readonly ILogger _logger;
    private readonly IClock _clock;
    private readonly TimeSpan _cacheTtl;
    private readonly TimeSpan _commandTimeout;
    private readonly ISecretStore? _secretStore;
    private readonly HttpMessageHandler? _httpMessageHandler;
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

    private static readonly HttpClient LocalHttpClient = CreateLocalHttpClient();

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
        string? workingDirectory = null,
        ISecretStore? secretStore = null,
        HttpMessageHandler? httpMessageHandler = null)
    {
        _config = config;
        _logger = logger ?? NullLogger.Instance;
        _clock = clock ?? new SystemClock();
        _secretStore = secretStore;
        _httpMessageHandler = httpMessageHandler;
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
                CliProcessHost.RunCaptureAsync(
                    command,
                    workDir,
                    timeout,
                    ct,
                    maxOutputBytes: DiscoveryCommandMaxOutputBytes));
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

        string cacheKey = CacheKey(key);
        lock (_gate)
        {
            if (!_cache.TryGetValue(cacheKey, out CacheEntry? entry))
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

        string cacheKey = CacheKey(key);
        Task<LlmModelDiscoverySnapshot> flight;
        lock (_gate)
        {
            if (!forceRefresh
                && _cache.TryGetValue(cacheKey, out CacheEntry? entry)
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

            if (!_inFlight.TryGetValue(cacheKey, out Task<LlmModelDiscoverySnapshot>? existing))
            {
                existing = StartFlight(key, cacheKey);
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
        => providerKey == LlmProviderCatalog.Agy
            || providerKey == LlmProviderCatalog.Codex
            || providerKey == LlmProviderCatalog.Pi
            || providerKey == LlmProviderCatalog.Local;

    private Task<LlmModelDiscoverySnapshot> StartFlight(string provider, string cacheKey)
    {
        var completion = new TaskCompletionSource<LlmModelDiscoverySnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Task<LlmModelDiscoverySnapshot> task = completion.Task;
        _inFlight[cacheKey] = task;

        _ = Task.Run(async () =>
        {
            LlmModelDiscoverySnapshot snapshot;
            try
            {
                snapshot = await FetchAsync(provider, cacheKey).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                snapshot = FailureCore(provider, cacheKey, Compact(ex.Message, 240), ex);
            }

            lock (_gate)
            {
                if (_inFlight.TryGetValue(cacheKey, out Task<LlmModelDiscoverySnapshot>? current)
                    && ReferenceEquals(current, task))
                {
                    _inFlight.Remove(cacheKey);
                }
            }

            completion.TrySetResult(snapshot);
            RaiseModelsChanged(snapshot);
        });

        return task;
    }

    private async Task<LlmModelDiscoverySnapshot> FetchAsync(string provider, string cacheKey)
    {
        if (Volatile.Read(ref _disposed))
        {
            return FailureCore(provider, cacheKey, "Model discovery service is disposed.");
        }

        if (provider == LlmProviderCatalog.Local)
        {
            return await FetchLocalAsync(provider, cacheKey).ConfigureAwait(false);
        }

        string binary = ResolveBinary(provider);
        if (binary.Length == 0)
        {
            return FailureCore(provider, cacheKey, $"Provider CLI '{provider}' was not found on PATH.");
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
            return FailureCore(provider, cacheKey, "Model discovery was canceled.");
        }
        catch (Exception ex)
        {
            return FailureCore(provider, cacheKey, Compact(ex.Message, 240), ex);
        }

        if (capture.Canceled)
        {
            return FailureCore(provider, cacheKey, "Model discovery was canceled.");
        }

        if (capture.TimedOut)
        {
            return FailureCore(
                provider,
                cacheKey,
                $"Model discovery for '{provider}' timed out after {_commandTimeout.TotalSeconds:0.#}s.");
        }

        if (capture.ExitCode != 0)
        {
            string stderr = Compact(capture.StandardError, 200);
            string message = stderr.Length > 0
                ? $"'{provider} models' exited with code {capture.ExitCode}: {stderr}"
                : $"'{provider} models' exited with code {capture.ExitCode}.";
            return FailureCore(provider, cacheKey, message);
        }

        IReadOnlyList<DiscoveredLlmModel> models;
        try
        {
            models = provider switch
            {
                LlmProviderCatalog.Agy => ParseAgyModels(capture.StandardOutput),
                LlmProviderCatalog.Codex => ParseCodexModels(capture.StandardOutput),
                _ => ParsePiModels(capture.StandardOutput),
            };
        }
        catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException)
        {
            return FailureCore(
                provider,
                cacheKey,
                $"Malformed model list from '{provider} models': {Compact(ex.Message, 200)}");
        }

        if (models.Count == 0)
        {
            return FailureCore(provider, cacheKey, $"'{provider} models' returned no models.");
        }

        return StoreSuccess(provider, cacheKey, models);
    }

    private async Task<LlmModelDiscoverySnapshot> FetchLocalAsync(string provider, string cacheKey)
    {
        string baseUrl;
        try
        {
            string configured = ConfigValidator.ValidateLocalApiBaseUrlValue(_config?.ApiBaseUrl);
            baseUrl = configured.Length > 0
                ? configured
                : LlmProviderCatalog.LocalDefaultBaseEndpoint;
        }
        catch (ConfigValidationException ex)
        {
            return FailureCore(provider, cacheKey, ex.Message);
        }

        baseUrl = baseUrl.TrimEnd('/');
        string apiKey = string.Empty;
        if (_secretStore is not null)
        {
            try
            {
                apiKey = (_secretStore.GetSecret(SecretKeys.ForLlmProvider(provider)) ?? string.Empty).Trim();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "Could not read the stored optional Local LLM API key");
            }
        }

        bool ownsClient = false;
        HttpClient client;
        if (_httpMessageHandler is not null)
        {
            client = new HttpClient(_httpMessageHandler, disposeHandler: false)
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
            ownsClient = true;
        }
        else
        {
            client = LocalHttpClient;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        timeoutCts.CancelAfter(_commandTimeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/models");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (apiKey.Length > 0)
            {
                SecretRedactor.Shared.RegisterSecret(apiKey);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            }

            using HttpResponseMessage response = await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);
            string body = await ReadBoundedBodyAsync(
                    response,
                    LocalModelListMaxBytes,
                    timeoutCts.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                int status = (int)response.StatusCode;
                if (status is >= 300 and < 400)
                {
                    return FailureCore(
                        provider,
                        cacheKey,
                        $"Local LLM server returned a redirect ({status}). Redirects are not allowed.");
                }

                string redactedBody = SecretRedactor.Shared.Redact(body ?? string.Empty);
                string detail = Compact(redactedBody, 200);
                string message = detail.Length > 0
                    ? $"Local LLM server returned HTTP {status}: {detail}"
                    : $"Local LLM server returned HTTP {status}.";
                return FailureCore(provider, cacheKey, message);
            }

            IReadOnlyList<DiscoveredLlmModel> models;
            try
            {
                models = OpenAiModelListParser.Parse(
                    provider,
                    body,
                    includeTextOnly: true,
                    SecretRedactor.Shared);
            }
            catch (HttpLlmException ex)
            {
                return FailureCore(provider, cacheKey, ex.Message);
            }
            catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException)
            {
                return FailureCore(
                    provider,
                    cacheKey,
                    $"Malformed model list from '{provider} models': {Compact(ex.Message, 200)}");
            }

            if (models.Count == 0)
            {
                return FailureCore(provider, cacheKey, $"'{provider} models' returned no models.");
            }

            return StoreSuccess(provider, cacheKey, models);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            return FailureCore(provider, cacheKey, "Model discovery was canceled.");
        }
        catch (OperationCanceledException)
        {
            return FailureCore(
                provider,
                cacheKey,
                $"Model discovery for '{provider}' timed out after {_commandTimeout.TotalSeconds:0.#}s.");
        }
        catch (HttpRequestException ex)
        {
            return FailureCore(
                provider,
                cacheKey,
                $"Couldn't reach Local LLM at {baseUrl}: {Compact(ex.Message, 160)}",
                ex);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            return FailureCore(provider, cacheKey, Compact(ex.Message, 240), ex);
        }
        finally
        {
            if (ownsClient)
            {
                client.Dispose();
            }
        }
    }

    private LlmModelDiscoverySnapshot StoreSuccess(
        string provider,
        string cacheKey,
        IReadOnlyList<DiscoveredLlmModel> models)
    {
        DateTimeOffset fetchedAt = _clock.UtcNow;
        lock (_gate)
        {
            _cache[cacheKey] = new CacheEntry(models, fetchedAt);
        }

        return new LlmModelDiscoverySnapshot(
            provider,
            models,
            fetchedAt,
            FromCache: false,
            Stale: false,
            Error: null);
    }

    private string CacheKey(string provider)
        => provider == LlmProviderCatalog.Local
            ? $"{provider}\n{ResolveLocalBaseUrlForCache()}"
            : provider;

    private string ResolveLocalBaseUrlForCache()
    {
        string raw = _config?.ApiBaseUrl ?? string.Empty;
        try
        {
            string configured = ConfigValidator.ValidateLocalApiBaseUrlValue(raw);
            return (configured.Length > 0 ? configured : LlmProviderCatalog.LocalDefaultBaseEndpoint)
                .TrimEnd('/');
        }
        catch (ConfigValidationException)
        {
            string trimmed = raw.Trim().TrimEnd('/');
            return trimmed.Length > 0 ? trimmed : LlmProviderCatalog.LocalDefaultBaseEndpoint;
        }
    }

    private static async Task<string> ReadBoundedBodyAsync(
        HttpResponseMessage response,
        int maxBytes,
        CancellationToken ct)
    {
        await using Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[64 * 1024];
        int total = 0;
        while (total < maxBytes)
        {
            int read = await stream
                .ReadAsync(chunk.AsMemory(0, Math.Min(chunk.Length, maxBytes - total)), ct)
                .ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            buffer.Write(chunk, 0, read);
            total += read;
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, checked((int)buffer.Length));
    }

    private string ResolveBinary(string provider)
    {
        if (_resolveBinary is not null)
        {
            return (_resolveBinary(provider) ?? string.Empty).Trim();
        }

        string resolved = provider switch
        {
            LlmProviderCatalog.Agy => AgyBinaryResolver.Resolve(_config?.AgyBinary ?? "agy"),
            LlmProviderCatalog.Codex => new CodexBinaryLocator().ResolvePreferredPath() ?? string.Empty,
            _ => CliBinaryResolver.Resolve(provider),
        };
        if (string.IsNullOrWhiteSpace(resolved) || !File.Exists(resolved))
        {
            return string.Empty;
        }

        return resolved;
    }

    private static IReadOnlyList<string> BuildCommand(string provider, string binary) => provider switch
    {
        LlmProviderCatalog.Agy => [binary, "models"],
        LlmProviderCatalog.Codex => [binary, "debug", "models"],
        LlmProviderCatalog.Pi => [binary, "--offline", "--list-models"],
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

    internal static IReadOnlyList<DiscoveredLlmModel> ParsePiModels(string stdout)
    {
        var models = new List<DiscoveredLlmModel>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string normalized = (stdout ?? string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        bool sawHeader = false;
        bool sawNoModelsNotice = false;
        int lineNumber = 0;
        foreach (string rawLine in normalized.Split('\n'))
        {
            lineNumber++;
            string line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (IsPiInformationalLine(line))
            {
                sawNoModelsNotice = true;
                continue;
            }

            string[] tokens = line.Split(
                (char[]?)null,
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (tokens.Length == 0)
            {
                continue;
            }

            if (!sawHeader)
            {
                if (IsPiTableHeader(tokens))
                {
                    sawHeader = true;
                    continue;
                }

                if (sawNoModelsNotice)
                {
                    continue;
                }

                throw new FormatException(
                    $"Malformed pi models output at line {lineNumber}: expected the 'provider model' table header.");
            }

            if (tokens.Length < 2)
            {
                throw new FormatException(
                    $"Malformed pi models output at line {lineNumber}: expected a 'provider model' table row.");
            }

            string provider = tokens[0].Trim();
            string model = tokens[1].Trim();
            if (provider.Length == 0 || model.Length == 0)
            {
                throw new FormatException(
                    $"Malformed pi models output at line {lineNumber}: empty provider or model.");
            }

            string id = $"{provider}/{model}";
            if (!seen.Add(id))
            {
                continue;
            }

            long? contextWindow = null;
            if (tokens.Length > 2 && TryParseContextTokens(tokens[2], out long parsedContext))
            {
                contextWindow = parsedContext;
            }

            models.Add(new DiscoveredLlmModel(LlmProviderCatalog.Pi, id, id, contextWindow));
        }

        return models;
    }

    internal static IReadOnlyList<DiscoveredLlmModel> ParseCodexModels(string stdout)
    {
        var models = new List<DiscoveredLlmModel>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string trimmed = (stdout ?? string.Empty).Trim().TrimStart('\uFEFF');
        if (trimmed.Length == 0)
        {
            throw new FormatException("Malformed codex models output: expected JSON.");
        }

        using JsonDocument document = JsonDocument.Parse(trimmed);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("models", out JsonElement entries)
            || entries.ValueKind != JsonValueKind.Array)
        {
            throw new FormatException(
                "Malformed codex models output: expected an object with a 'models' array.");
        }

        foreach (JsonElement entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string? visibility = ReadJsonString(entry, "visibility");
            if (string.Equals(visibility, "hide", StringComparison.OrdinalIgnoreCase)
                || string.Equals(visibility, "hidden", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string slug = (ReadJsonString(entry, "slug") ?? string.Empty).Trim();
            if (slug.Length == 0 || !seen.Add(slug))
            {
                continue;
            }

            string label = (ReadJsonString(entry, "display_name") ?? string.Empty).Trim();
            if (label.Length == 0)
            {
                label = slug;
            }

            models.Add(new DiscoveredLlmModel(
                LlmProviderCatalog.Codex,
                slug,
                label,
                ReadPositiveInt64(entry, "context_window")));
        }

        return models;
    }

    private static string? ReadJsonString(JsonElement element, string property)
    {
        if (element.TryGetProperty(property, out JsonElement value)
            && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        return null;
    }

    private static long? ReadPositiveInt64(JsonElement element, string property)
    {
        if (element.TryGetProperty(property, out JsonElement value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out long number)
            && number > 0)
        {
            return number;
        }

        return null;
    }

    private static bool IsPiTableHeader(string[] tokens)
        => tokens.Length >= 2
            && string.Equals(tokens[0], "provider", StringComparison.OrdinalIgnoreCase)
            && string.Equals(tokens[1], "model", StringComparison.OrdinalIgnoreCase);

    private static bool IsPiInformationalLine(string line)
        => line.StartsWith("No models available", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("No models matching", StringComparison.OrdinalIgnoreCase);

    private static bool TryParseContextTokens(string raw, out long tokens)
    {
        tokens = 0;
        string text = (raw ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return false;
        }

        char suffix = char.ToUpperInvariant(text[^1]);
        double multiplier = 1d;
        string numberPart = text;
        if (suffix is 'K' or 'M' or 'G')
        {
            multiplier = suffix switch
            {
                'K' => 1_000d,
                'M' => 1_000_000d,
                _ => 1_000_000_000d,
            };
            numberPart = text[..^1];
        }

        if (!double.TryParse(
                numberPart,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double value)
            || !double.IsFinite(value)
            || value <= 0)
        {
            return false;
        }

        double scaled = value * multiplier;
        tokens = scaled >= long.MaxValue ? long.MaxValue : (long)Math.Round(scaled);
        return tokens > 0;
    }

    private static HttpClient CreateLocalHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = DecompressionMethods.All,
        };
        return new HttpClient(handler, disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    private LlmModelDiscoverySnapshot FailureCore(
        string provider,
        string cacheKey,
        string message,
        Exception? exception = null)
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
            if (_cache.TryGetValue(cacheKey, out CacheEntry? entry))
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
