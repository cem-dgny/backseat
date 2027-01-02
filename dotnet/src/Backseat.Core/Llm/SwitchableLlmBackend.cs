using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Llm;

/// <summary>
/// Wraps the active provider backend so provider, model, and effort switches are
/// hot-reloadable. A candidate backend is started before the previous backend is
/// closed so a failing or missing CLI keeps the old backend warm for rollback.
/// </summary>
public sealed class SwitchableLlmBackend : ILlmBackend
{
    private readonly LlmConfig _config;
    private readonly Func<string, ILlmBackend> _backendFactory;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _stateLock = new();
    private ILlmBackend? _active;
    private string _activeProvider = string.Empty;
    private volatile bool _disposed;
    private volatile bool _closed;

    public SwitchableLlmBackend(
        LlmConfig config,
        Func<string, ILlmBackend> backendFactory,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(backendFactory);
        _config = config;
        _backendFactory = backendFactory;
        _logger = logger ?? NullLogger.Instance;
    }

    public string ActiveProvider
    {
        get
        {
            lock (_stateLock)
            {
                return _activeProvider;
            }
        }
    }

    internal ILlmBackend? ActiveBackend => Volatile.Read(ref _active);

    public bool SupportsCompaction => Volatile.Read(ref _active)?.SupportsCompaction ?? true;

    public bool UsesWarmConversation =>
        LlmProviderCatalog.IsCliProvider(ActiveProvider)
        || (Volatile.Read(ref _active)?.UsesWarmConversation ?? false);

    public ContextUsageInfo? LastContextUsage => Volatile.Read(ref _active)?.LastContextUsage;

    public Task StartAsync(GameProfile profile, CancellationToken ct = default)
        => EnsureForProviderAsync(profile, ct, reset: false);

    public Task ResetAsync(GameProfile profile, CancellationToken ct = default)
        => EnsureForProviderAsync(profile, ct, reset: true);

    public IAsyncEnumerable<string> AskStreamAsync(CopilotRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ILlmBackend? active = Volatile.Read(ref _active);
        if (active is null)
        {
            throw new InvalidOperationException("LLM backend has not been started");
        }

        return active.AskStreamAsync(request, ct);
    }

    public Task<CompactResult> CompactAsync(
        string requestText,
        Func<string, ApplyResult> accept,
        CancellationToken ct,
        double timeoutSeconds)
    {
        ILlmBackend? active = Volatile.Read(ref _active);
        if (active is null)
        {
            return Task.FromResult(new CompactResult("skipped"));
        }

        return active.CompactAsync(requestText, accept, ct, timeoutSeconds);
    }

    public async Task CloseAsync()
    {
        ILlmBackend? active;
        lock (_stateLock)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            active = _active;
            Volatile.Write(ref _active, null);
            _activeProvider = string.Empty;
        }

        if (active is null)
        {
            return;
        }

        try
        {
            await active.CloseAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to close active LLM backend");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await CloseAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    private async Task EnsureForProviderAsync(GameProfile profile, CancellationToken ct, bool reset)
    {
        ObjectDisposedException.ThrowIf(_disposed || _closed, this);
        ArgumentNullException.ThrowIfNull(profile);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed || _closed, this);
            string desired = LlmProviderCatalog.NormalizeKey(_config.Provider);
            if (!LlmProviderCatalog.IsKnown(desired))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(_config.Provider),
                    _config.Provider,
                    $"Unknown LLM provider '{desired}'");
            }

            ILlmBackend? active;
            string activeProvider;
            lock (_stateLock)
            {
                active = _active;
                activeProvider = _activeProvider;
            }

            if (active is not null && string.Equals(activeProvider, desired, StringComparison.Ordinal))
            {
                if (reset)
                {
                    await active.ResetAsync(profile, ct).ConfigureAwait(false);
                }
                else
                {
                    await active.StartAsync(profile, ct).ConfigureAwait(false);
                }

                return;
            }

            ILlmBackend candidate = _backendFactory(desired)
                ?? throw new InvalidOperationException(
                    $"LLM backend factory returned null for provider '{desired}'");
            try
            {
                await candidate.StartAsync(profile, ct).ConfigureAwait(false);
            }
            catch
            {
                await SafeCloseAsync(candidate).ConfigureAwait(false);
                throw;
            }

            bool rejected;
            lock (_stateLock)
            {
                rejected = _disposed || _closed;
                if (!rejected)
                {
                    Volatile.Write(ref _active, candidate);
                    _activeProvider = desired;
                }
            }

            if (rejected)
            {
                await SafeCloseAsync(candidate).ConfigureAwait(false);
                throw new ObjectDisposedException(nameof(SwitchableLlmBackend));
            }

            if (active is not null)
            {
                try
                {
                    await active.CloseAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        ex,
                        "Failed to close previous LLM backend for provider {Provider}",
                        activeProvider);
                }
            }

            _logger.LogInformation(
                "Switched LLM provider {Old} -> {New} (model={Model}, effort={Effort})",
                activeProvider.Length == 0 ? "(none)" : activeProvider,
                desired,
                _config.Model,
                _config.Effort);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task SafeCloseAsync(ILlmBackend backend)
    {
        try
        {
            await backend.CloseAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to close rejected LLM backend candidate");
        }
    }
}
