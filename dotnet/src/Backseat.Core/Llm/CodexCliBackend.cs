using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Llm;

/// <summary>
/// Codex CLI exec backend. Spawns one <c>codex exec</c> process per turn and
/// resumes via the thread id reported by <c>thread.started</c>. Subscription
/// auth only; never redirects <c>CODEX_HOME</c>.
/// </summary>
public sealed class CodexCliBackend : ILlmBackend
{
    internal const string SearchToolGuidance =
        "[CODEX WEB SEARCH]\n"
        + "Use your built-in web search tool directly with one short, focused query when you need current game information. "
        + "Never look for, list, or probe a separate search tool or MCP search endpoint. "
        + "Soft budget: at most 2 web searches per turn. If the first search gives a usable answer, stop searching and reply immediately. "
        + "Do not run multi-batch search loops or repeat the same query.";

    private const string ModelUnavailableMessage =
        "The configured Codex model is not available on this account. Pick another model in Settings -> AI & Model.";
    private static readonly string[] ModelUnsupportedMarkers =
    [
        "not supported when using codex",
        "model_not_found",
        "unsupported model",
        "unsupported_model",
        "model is not supported",
        "model not supported",
        "model not found",
        "model does not exist",
    ];

    private readonly LlmConfig _cfg;
    private readonly ILogger _logger;
    private readonly string _workdir;
    private readonly CliScreenshotFiles _screenshots;
    private readonly IAgySessionSetup? _sessionSetup;
    private readonly IClock _clock;
    private readonly string? _binaryPath;
    private readonly Func<string?>? _resolveBinary;
    private readonly string _codexHome;
    private readonly SemaphoreSlim _turnLock = new(1, 1);
    private readonly object _stateLock = new();
    private readonly object _stderrLock = new();
    private readonly Queue<string> _stderrTail = new();
    private readonly Dictionary<string, string> _memoryEnv = new(StringComparer.Ordinal);
    private CodexProcessState? _activeState;
    private string? _stagingSessionId;
    private string? _threadId;
    private string _resolvedBinary = string.Empty;
    private string _systemPrompt = string.Empty;
    private string? _mcpEndpointUrl;
    private string? _mcpBearerToken;
    private string? _mcpSessionId;
    private GameProfile? _profile;
    private double? _lastTurnAt;
    private bool _started;
    private bool _disposed;

    public CodexCliBackend(
        LlmConfig cfg,
        ILogger? logger = null,
        string? workdir = null,
        IAgySessionSetup? sessionSetup = null,
        IClock? clock = null,
        string? binaryPath = null,
        Func<string?>? resolveBinary = null,
        string? codexHome = null)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        _cfg = cfg;
        _logger = logger ?? NullLogger.Instance;
        _workdir = Path.GetFullPath(workdir ?? DefaultWorkdir());
        _screenshots = new CliScreenshotFiles(_workdir, _logger);
        _sessionSetup = sessionSetup;
        _clock = clock ?? new SystemClock();
        _binaryPath = binaryPath;
        _resolveBinary = resolveBinary;
        _codexHome = CodexRolloutUsage.ResolveCodexHome(codexHome);
        Directory.CreateDirectory(_workdir);
    }

    public bool SupportsCompaction => true;

    public string Workdir => _workdir;

    public int TurnCount { get; private set; }

    public string? SessionId
    {
        get
        {
            lock (_stateLock)
            {
                return _stagingSessionId;
            }
        }
    }

    public string? ConversationId => _threadId;

    public int LastToolCallCount { get; private set; }

    public IReadOnlyDictionary<string, long>? LastUsage { get; private set; }

    public ContextUsageInfo? LastContextUsage { get; private set; }

    public bool IsRunning => _started && _profile is not null;

    public List<string> BuildCommand(CopilotRequest request, IReadOnlyList<string> imagePaths, bool includeSystemInstructions)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(imagePaths);
        string prompt = BuildPrompt(request, imagePaths, includeSystemInstructions);
        return CodexCliCommand.Build(
            _cfg,
            prompt,
            imagePaths,
            _threadId,
            includeSystemInstructions,
            _mcpEndpointUrl,
            _mcpBearerToken,
            _mcpSessionId);
    }

    public Task StartAsync(GameProfile profile, CancellationToken ct = default)
        => StartCoreAsync(profile, ct);

    public Task ResetAsync(GameProfile profile, CancellationToken ct = default)
        => StartCoreAsync(profile, ct);

    public async Task<CompactResult> CompactAsync(
        string requestText,
        Func<string, ApplyResult> accept,
        CancellationToken ct,
        double timeoutSeconds)
    {
        ArgumentNullException.ThrowIfNull(requestText);
        ArgumentNullException.ThrowIfNull(accept);

        bool lockTaken = false;
        try
        {
            try
            {
                await _turnLock.WaitAsync(ct).ConfigureAwait(false);
                lockTaken = true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return new CompactResult("cancelled");
            }

            if (ct.IsCancellationRequested)
            {
                return new CompactResult("cancelled");
            }

            if (_profile is null || !_started || TurnCount == 0)
            {
                return new CompactResult("skipped");
            }

            CodexTurnOutcome turn = await ExecuteTurnAsync(
                requestText,
                [],
                includeSystemInstructions: false,
                timeoutSeconds,
                writer: null,
                ct).ConfigureAwait(false);
            if (turn.Canceled)
            {
                return new CompactResult("cancelled");
            }

            if (!turn.Completed)
            {
                return new CompactResult("failed", turn.Error ?? "codex compaction failed");
            }

            try
            {
                await Task.Run(() => accept(turn.Text)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                string message = ex.Message;
                if (string.IsNullOrEmpty(message))
                {
                    message = ex.GetType().Name;
                }

                return new CompactResult("failed", message);
            }

            _threadId = null;
            TurnCount = 0;
            LastToolCallCount = 0;
            LastUsage = null;
            LastContextUsage = null;
            _lastTurnAt = null;
            CloseStaging();
            if (_profile is not null)
            {
                PrepareSetup(_profile);
            }

            if (!_cfg.CompactPrewarm || _profile is null || ct.IsCancellationRequested)
            {
                return new CompactResult("done", Prewarmed: false);
            }

            double prewarmTimeout = Math.Min(15.0, Math.Max(5.0, timeoutSeconds));
            string prewarmPrompt = $"[SYSTEM INSTRUCTIONS]\n{_systemPrompt}\n[/SYSTEM INSTRUCTIONS]\n"
                + AgyProtocol.CompactPrewarmPrompt;
            CodexTurnOutcome prewarm = await ExecuteTurnAsync(
                prewarmPrompt,
                [],
                includeSystemInstructions: true,
                prewarmTimeout,
                writer: null,
                ct).ConfigureAwait(false);
            if (prewarm.Completed)
            {
                TurnCount = 0;
                return new CompactResult("done", Prewarmed: true);
            }

            _logger.LogWarning(
                "codex compaction pre-warm failed ({Reason}); respawning clean session",
                prewarm.Canceled ? "cancelled" : prewarm.Error ?? "failed");
            _threadId = null;
            TurnCount = 0;
            LastUsage = null;
            LastContextUsage = null;
            return new CompactResult("done", Prewarmed: false);
        }
        finally
        {
            if (lockTaken)
            {
                _turnLock.Release();
            }
        }
    }

    public async IAsyncEnumerable<string> AskStreamAsync(
        CopilotRequest request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(CodexCliBackend));
        }

        if (_profile is null)
        {
            throw new InvalidOperationException("CodexCliBackend.StartAsync must be awaited before AskStreamAsync");
        }

        var channel = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = true,
        });
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task producer = RunAskAsync(request, channel.Writer, linked.Token);
        try
        {
            ChannelReader<string> reader = channel.Reader;
            while (true)
            {
                (bool hasMore, string? value) = await ReadTokenAsync(reader, ct).ConfigureAwait(false);
                if (!hasMore)
                {
                    break;
                }

                yield return value!;
            }
        }
        finally
        {
            linked.Cancel();
            await producer.ConfigureAwait(false);
        }
    }

    public async Task CloseAsync()
    {
        _started = false;
        _threadId = null;
        CodexProcessState? state;
        lock (_stateLock)
        {
            state = _activeState;
            _activeState = null;
        }

        if (state is not null)
        {
            await CleanupStateAsync(state, forceKill: true).ConfigureAwait(false);
        }

        CloseStaging();
        TurnCount = 0;
        LastToolCallCount = 0;
        LastUsage = null;
        LastContextUsage = null;
        _lastTurnAt = null;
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

    private async Task StartCoreAsync(GameProfile profile, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(profile);
        await _turnLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _screenshots.SweepStale();
            CodexProcessState? active;
            lock (_stateLock)
            {
                active = _activeState;
                _activeState = null;
            }

            if (active is not null)
            {
                await CleanupStateAsync(active, forceKill: true).ConfigureAwait(false);
            }

            CloseStaging();
            _threadId = null;
            TurnCount = 0;
            LastToolCallCount = 0;
            LastUsage = null;
            LastContextUsage = null;
            _lastTurnAt = null;

            string resolved = ResolveBinary();
            _profile = profile;
            _resolvedBinary = resolved;
            PrepareSetup(profile);
            _started = true;
        }
        catch
        {
            _started = false;
            throw;
        }
        finally
        {
            _turnLock.Release();
        }
    }

    private string ResolveBinary()
    {
        string resolved = _resolveBinary is null
            ? string.Empty
            : (_resolveBinary() ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(resolved))
        {
            resolved = string.IsNullOrWhiteSpace(_binaryPath)
                ? CliBinaryResolver.Resolve("codex")
                : _binaryPath!.Trim();
        }

        if (string.IsNullOrWhiteSpace(resolved) || !File.Exists(resolved))
        {
            throw new InvalidOperationException(
                $"Failed to launch codex ('{resolved}'): executable not found");
        }

        return resolved;
    }

    private void PrepareSetup(GameProfile profile)
    {
        _memoryEnv.Clear();
        _mcpEndpointUrl = null;
        _mcpBearerToken = null;
        _mcpSessionId = null;
        string? sessionId = null;
        bool setupFailed = false;
        if (_sessionSetup is not null)
        {
            try
            {
                AgySpawnPlan plan = _sessionSetup.PrepareSpawn(_workdir, profile);
                sessionId = plan.SessionId;
                foreach (KeyValuePair<string, string> entry in plan.ExtraEnv)
                {
                    _memoryEnv[entry.Key] = entry.Value;
                }

                if (_sessionSetup is CliSessionSetup cliSetup)
                {
                    foreach (KeyValuePair<string, string> entry in cliSetup.Environment)
                    {
                        _memoryEnv[entry.Key] = entry.Value;
                    }

                    _mcpEndpointUrl = cliSetup.McpEndpointUrl;
                    _mcpBearerToken = cliSetup.McpBearerToken;
                    _mcpSessionId = cliSetup.McpSessionId;
                }
                else if (_sessionSetup is BackseatAgySetup agySetup)
                {
                    _mcpEndpointUrl = agySetup.McpEndpointUrl;
                    _mcpBearerToken = agySetup.McpBearerToken;
                    _mcpSessionId = agySetup.McpSessionId;
                }

                // Codex reads the bearer token and session header from environment
                // variables (bearer_token_env_var / env_http_headers), never argv.
                if (!string.IsNullOrWhiteSpace(_mcpBearerToken))
                {
                    _memoryEnv["BACKSEAT_MEM_TOKEN"] = _mcpBearerToken;
                }

                if (!string.IsNullOrWhiteSpace(_mcpSessionId))
                {
                    _memoryEnv["BACKSEAT_SESSION_ID"] = _mcpSessionId;
                }
            }
            catch (Exception ex)
            {
                setupFailed = true;
                _memoryEnv.Clear();
                _mcpEndpointUrl = null;
                _mcpBearerToken = null;
                _mcpSessionId = null;
                _logger.LogError(ex, "Backseat session setup failed; spawning codex without memory tools");
            }
        }

        lock (_stateLock)
        {
            _stagingSessionId = sessionId;
        }

        var systemParts = new List<string>();
        string profilePrompt = profile.EffectiveSystemPrompt(_logger);
        if (!string.IsNullOrEmpty(profilePrompt))
        {
            systemParts.Add(RewriteSearchToolForCodex(profilePrompt));
        }

        if (_sessionSetup is not null && !setupFailed)
        {
            try
            {
                foreach (string part in _sessionSetup.SystemPromptParts(profile))
                {
                    if (!string.IsNullOrEmpty(part))
                    {
                        systemParts.Add(RewriteSearchToolForCodex(part));
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not render Backseat memory prompt parts");
            }
        }

        systemParts.Add(SearchToolGuidance);
        _systemPrompt = string.Join("\n\n", systemParts);
    }

    private void CloseStaging()
    {
        string? sessionId;
        lock (_stateLock)
        {
            sessionId = _stagingSessionId;
            _stagingSessionId = null;
        }

        if (!string.IsNullOrEmpty(sessionId) && _sessionSetup is not null)
        {
            try
            {
                _sessionSetup.OnSessionClosed(sessionId);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "on_session_closed failed");
            }
        }
    }

    private async Task RunAskAsync(
        CopilotRequest request,
        ChannelWriter<string> writer,
        CancellationToken ct)
    {
        Exception? failure = null;
        bool lockTaken = false;
        var imagePaths = new List<string>();
        bool completed = false;
        try
        {
            try
            {
                await _turnLock.WaitAsync(ct).ConfigureAwait(false);
                lockTaken = true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }

            if (ct.IsCancellationRequested)
            {
                return;
            }

            try
            {
                if (_profile is null)
                {
                    throw new InvalidOperationException("CodexCliBackend.StartAsync must be awaited before AskStreamAsync");
                }

                if (!_started)
                {
                    CloseStaging();
                    _resolvedBinary = ResolveBinary();
                    PrepareSetup(_profile);
                    _started = true;
                }

                _screenshots.Write(request.Images, imagePaths);
                bool includeSystem = _threadId is null;
                string prompt = BuildPrompt(request, imagePaths, includeSystem);
                CodexTurnOutcome outcome = await ExecuteTurnAsync(
                    prompt,
                    imagePaths,
                    includeSystem,
                    _cfg.TurnTimeoutSeconds,
                    writer,
                    ct).ConfigureAwait(false);
                if (outcome.Canceled)
                {
                    return;
                }

                if (!outcome.Completed)
                {
                    throw new InvalidOperationException(outcome.Error ?? "codex turn failed");
                }

                TurnCount++;
                _lastTurnAt = _clock.MonotonicSeconds;
                LastToolCallCount = outcome.ToolCalls;
                LastUsage = outcome.Usage;
                LastContextUsage = outcome.Context;
                completed = true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                if (!completed)
                {
                    LastContextUsage = null;
                    LastUsage = null;
                    _threadId = null;
                    TurnCount = 0;
                }

                _screenshots.Cleanup(imagePaths);
            }
        }
        catch (Exception ex)
        {
            failure ??= ex;
        }
        finally
        {
            if (lockTaken)
            {
                _turnLock.Release();
            }

            writer.TryComplete(failure);
        }
    }

    private async Task<CodexTurnOutcome> ExecuteTurnAsync(
        string promptText,
        IReadOnlyList<string> imagePaths,
        bool includeSystemInstructions,
        double timeoutSeconds,
        ChannelWriter<string>? writer,
        CancellationToken ct)
    {
        string? resumeThreadId = _threadId;
        int previousTurnCount = TurnCount;
        CodexTurnOutcome outcome = await ExecuteTurnAttemptAsync(
            _cfg,
            resumeThreadId,
            promptText,
            imagePaths,
            includeSystemInstructions,
            timeoutSeconds,
            writer,
            ct).ConfigureAwait(false);
        if (outcome.Completed
            || outcome.Canceled
            || outcome.TimedOut
            || !IsModelUnsupportedError(outcome.Error))
        {
            return outcome;
        }

        string configuredModel = (_cfg.Model ?? string.Empty).Trim();
        if (configuredModel.Length == 0)
        {
            return outcome with { Error = ModelUnavailableMessage };
        }

        _logger.LogWarning(
            "codex rejected configured model '{Model}'; retrying once with the account default model",
            configuredModel);
        CodexTurnOutcome retry = await ExecuteTurnAttemptAsync(
            CopyConfigWithModel(_cfg, string.Empty),
            resumeThreadId,
            promptText,
            imagePaths,
            includeSystemInstructions,
            timeoutSeconds,
            writer,
            ct).ConfigureAwait(false);
        if (retry.Canceled)
        {
            return retry;
        }

        if (retry.Completed)
        {
            TurnCount = previousTurnCount;
            if (_threadId is null && !string.IsNullOrEmpty(resumeThreadId))
            {
                _threadId = resumeThreadId;
            }

            return retry;
        }

        return retry with { Error = ModelUnavailableMessage };
    }

    private async Task<CodexTurnOutcome> ExecuteTurnAttemptAsync(
        LlmConfig cfg,
        string? resumeThreadId,
        string promptText,
        IReadOnlyList<string> imagePaths,
        bool includeSystemInstructions,
        double timeoutSeconds,
        ChannelWriter<string>? writer,
        CancellationToken ct)
    {
        bool completed = false;
        bool canceled = false;
        bool timedOut = false;
        string? error = null;
        string? streamedError = null;
        int toolCalls = 0;
        IReadOnlyDictionary<string, long>? usage = null;
        ContextUsageInfo? context = null;
        string capturedThreadId = resumeThreadId ?? string.Empty;
        var emittedByItem = new Dictionary<string, int>(StringComparer.Ordinal);
        var suppressedItems = new HashSet<string>(StringComparer.Ordinal);
        string? lastVisibleItemId = null;
        var text = new StringBuilder();
        CodexProcessState? state = null;

        try
        {
            string resolved = string.IsNullOrEmpty(_resolvedBinary)
                ? ResolveBinary()
                : _resolvedBinary;
            _resolvedBinary = resolved;

            List<string> command = CodexCliCommand.Build(
                cfg,
                promptText,
                imagePaths,
                resumeThreadId,
                includeSystemInstructions,
                _mcpEndpointUrl,
                _mcpBearerToken,
                _mcpSessionId);
            if (command.Count == 0)
            {
                throw new InvalidOperationException("Failed to launch codex (''): empty command");
            }

            command[0] = resolved;
            ProcessStartInfo psi = CliProcessHost.CreateStartInfo(command, _workdir, _memoryEnv);
            Process process = new() { StartInfo = psi };
            try
            {
                if (!process.Start())
                {
                    throw new InvalidOperationException("Process.Start returned false");
                }
            }
            catch (Exception ex)
            {
                process.Dispose();
                throw new InvalidOperationException(
                    $"Failed to launch codex ('{resolved}'): {ex.Message}",
                    ex);
            }

            var stderrCts = new CancellationTokenSource();
            lock (_stderrLock)
            {
                _stderrTail.Clear();
            }

            state = new CodexProcessState(
                process,
                process.StandardOutput,
                process.StandardInput.BaseStream,
                stderrCts)
            {
                StderrTask = Task.Run(
                    () => CliProcessHost.DrainStderrAsync(
                        process.StandardError,
                        _stderrTail,
                        _stderrLock,
                        stderrCts.Token),
                    CancellationToken.None),
            };

            lock (_stateLock)
            {
                _activeState = state;
            }

            // Deliver the prompt (including system instructions, handoff, memory,
            // clipboard, and the user question) over stdin so large payloads never
            // hit the Windows CreateProcess 32,767-character command-line limit.
            // Write in the background so a full pipe cannot deadlock the stdout loop.
            state.StdinTask = WritePromptAndCloseAsync(process.StandardInput.BaseStream, promptText, ct);

            double deadline = _clock.MonotonicSeconds + Math.Max(0.0, timeoutSeconds);
            while (true)
            {
                double remaining = deadline - _clock.MonotonicSeconds;
                if (remaining <= 0.0)
                {
                    timedOut = true;
                    error = WithStderr(FormattableString.Invariant(
                        $"codex turn timed out after {timeoutSeconds}s"));
                    break;
                }

                string? raw;
                try
                {
                    raw = await ReadLineWithTimeoutAsync(
                        state,
                        TimeSpan.FromSeconds(remaining),
                        ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    canceled = true;
                    break;
                }
                catch (TimeoutException)
                {
                    timedOut = true;
                    error = WithStderr(FormattableString.Invariant(
                        $"codex turn timed out after {timeoutSeconds}s"));
                    break;
                }

                if (raw is null)
                {
                    await SettleStderrAsync(state).ConfigureAwait(false);
                    int exitCode = GetExitCode(state);
                    string exitMessage = $"codex exited before turn.completed (exit {exitCode})";
                    if (!string.IsNullOrWhiteSpace(streamedError))
                    {
                        exitMessage += $": {streamedError}";
                    }

                    error = WithStderr(exitMessage);
                    break;
                }

                string line = raw.Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                JsonDocument doc;
                try
                {
                    doc = JsonDocument.Parse(line);
                }
                catch (JsonException)
                {
                    _logger.LogDebug("Ignoring non-JSON codex stdout line: {Line}", Truncate(line, 120));
                    continue;
                }

                using (doc)
                {
                    JsonElement root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    string? type = GetString(root, "type");
                    if (type == "thread.started")
                    {
                        string? threadId = GetString(root, "thread_id");
                        if (!string.IsNullOrEmpty(threadId))
                        {
                            capturedThreadId = threadId;
                            _threadId = threadId;
                        }

                        continue;
                    }

                    if (type == "turn.started")
                    {
                        emittedByItem.Clear();
                        suppressedItems.Clear();
                        lastVisibleItemId = null;
                        continue;
                    }

                    if (type is "item.started" or "item.updated" or "item.completed")
                    {
                        if (TryGetObject(root, "item", out JsonElement item))
                        {
                            HandleItem(
                                item,
                                type == "item.completed",
                                emittedByItem,
                                suppressedItems,
                                ref lastVisibleItemId,
                                text,
                                writer,
                                ref toolCalls);
                        }

                        continue;
                    }

                    if (type == "turn.completed")
                    {
                        usage = TryGetObject(root, "usage", out JsonElement usageObject)
                            ? CliContextUsage.ReadRawUsage(usageObject)
                            : null;
                        context = CliContextUsage.FromCodexTurnCompleted(
                            root,
                            cfg.Model ?? string.Empty);
                        completed = true;
                        break;
                    }

                    if (type == "turn.failed")
                    {
                        string message = "codex returned error";
                        if (TryGetObject(root, "error", out JsonElement errorObject)
                            && GetString(errorObject, "message") is { Length: > 0 } nestedMessage)
                        {
                            message = nestedMessage;
                        }
                        else if (GetString(root, "message") is { Length: > 0 } flatMessage)
                        {
                            message = flatMessage;
                        }
                        else if (GetString(root, "error") is { Length: > 0 } directError)
                        {
                            message = directError;
                        }

                        error = $"codex returned error: {message}";
                        break;
                    }

                    if (type == "error")
                    {
                        string message = GetString(root, "message") ?? "codex error";
                        streamedError = message;
                        _logger.LogWarning("codex reported error event: {Message}", message);
                        continue;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            canceled = true;
        }
        catch (Exception ex)
        {
            error ??= ex.Message;
        }
        finally
        {
            if (state is not null)
            {
                await CleanupStateAsync(state, forceKill: !completed).ConfigureAwait(false);
                lock (_stateLock)
                {
                    if (ReferenceEquals(_activeState, state))
                    {
                        _activeState = null;
                    }
                }
            }

            if (!completed)
            {
                LastContextUsage = null;
                LastUsage = null;
                _threadId = null;
                TurnCount = 0;
            }
        }

        if (completed)
        {
            string threadId = string.IsNullOrEmpty(_threadId) ? capturedThreadId : _threadId!;
            CodexRolloutUsageSample? rollout = CodexRolloutUsage.TryReadLatest(
                _codexHome,
                threadId,
                cfg.Model ?? string.Empty);
            if (rollout is not null)
            {
                usage = rollout.Usage;
                context = rollout.Context;
            }
        }

        return new CodexTurnOutcome(
            completed,
            text.ToString(),
            error,
            canceled,
            timedOut,
            capturedThreadId,
            toolCalls,
            usage,
            context);
    }

    private static void HandleItem(
        JsonElement item,
        bool isCompleted,
        Dictionary<string, int> emittedByItem,
        HashSet<string> suppressedItems,
        ref string? lastVisibleItemId,
        StringBuilder text,
        ChannelWriter<string>? writer,
        ref int toolCalls)
    {
        string? itemType = GetString(item, "type");
        if (itemType == "agent_message")
        {
            string id = GetString(item, "id") ?? string.Empty;
            string? phase = GetString(item, "phase");
            bool hasPhase = !string.IsNullOrEmpty(phase);
            bool isFinal = string.Equals(phase, "final_answer", StringComparison.Ordinal);
            if (hasPhase && !isFinal)
            {
                if (id.Length > 0)
                {
                    suppressedItems.Add(id);
                }

                return;
            }

            if (!isFinal && id.Length > 0 && suppressedItems.Contains(id))
            {
                return;
            }

            string? fullText = GetString(item, "text");
            string? deltaText = GetString(item, "delta");
            string? chunk = null;
            if (!string.IsNullOrEmpty(fullText))
            {
                int already = emittedByItem.TryGetValue(id, out int emitted) ? emitted : 0;
                if (fullText.Length > already)
                {
                    chunk = fullText[already..];
                    emittedByItem[id] = fullText.Length;
                }
            }
            else if (!string.IsNullOrEmpty(deltaText))
            {
                int already = emittedByItem.TryGetValue(id, out int emitted) ? emitted : 0;
                emittedByItem[id] = already + deltaText.Length;
                chunk = deltaText;
            }

            if (string.IsNullOrEmpty(chunk))
            {
                return;
            }

            if (text.Length > 0
                && !char.IsWhiteSpace(text[^1])
                && !string.Equals(lastVisibleItemId, id, StringComparison.Ordinal))
            {
                const string separator = "\n\n";
                text.Append(separator);
                writer?.TryWrite(separator);
            }

            lastVisibleItemId = id;
            text.Append(chunk);
            writer?.TryWrite(chunk);
        }
        else if (isCompleted
            && itemType is "command_execution" or "mcp_tool_call" or "file_change" or "custom_tool_call")
        {
            toolCalls++;
        }
    }

    private string BuildPrompt(
        CopilotRequest req,
        IReadOnlyList<string> imagePaths,
        bool includeSystemInstructions)
    {
        var parts = new List<string>();
        if (includeSystemInstructions)
        {
            parts.Add($"[SYSTEM INSTRUCTIONS]\n{_systemPrompt}\n[/SYSTEM INSTRUCTIONS]\n");
        }

        if (imagePaths.Count > 0)
        {
            string lines = string.Join("\n", imagePaths.Select(path => $"- {path}"));
            parts.Add(
                "Inspect the screenshot file(s) attached as images or at these paths before answering:\n"
                + lines
                + "\n");
        }

        if (req.ClipboardItems.Count > 0)
        {
            if (req.ClipboardItems.Count == 1)
            {
                parts.Add($"--- Clipboard ---\n{req.ClipboardItems[0]}\n");
            }
            else
            {
                for (int idx = 0; idx < req.ClipboardItems.Count; idx++)
                {
                    parts.Add($"--- Clipboard Item {idx + 1} ---\n{req.ClipboardItems[idx]}\n");
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(req.ExtraContext))
        {
            parts.Add($"{RewriteSearchToolForCodex(req.ExtraContext.Trim())}\n");
        }

        parts.Add($"User question: {req.Transcript}");
        return string.Join("\n", parts);
    }

    // Codex exposes native web search instead of the other backends' search_web
    // tool name, so avoid sending Codex hunting for a tool that does not exist.
    private static string RewriteSearchToolForCodex(string text)
        => text.Contains("search_web", StringComparison.Ordinal)
            ? text.Replace("search_web", "web search", StringComparison.Ordinal)
            : text;

    private static async Task<string?> ReadLineWithTimeoutAsync(
        CodexProcessState state,
        TimeSpan timeout,
        CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (timeout <= TimeSpan.Zero)
        {
            linked.Cancel();
        }
        else
        {
            linked.CancelAfter(timeout);
        }

        try
        {
            return await CliProcessHost.ReadLineAsync(
                state.Stdout,
                CliProcessHost.DefaultStreamLimit,
                linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException();
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
        catch (IOException) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private async Task SettleStderrAsync(CodexProcessState state)
    {
        try
        {
            if (!state.StderrTask.IsCompleted)
            {
                await Task.WhenAny(state.StderrTask, Task.Delay(TimeSpan.FromMilliseconds(500)))
                    .ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
        }
    }

    private static async Task CleanupStateAsync(CodexProcessState state, bool forceKill)
    {
        try
        {
            CloseStdin(state);
            if (forceKill)
            {
                CliProcessHost.KillTree(state.Process);
                await WaitForExitAsync(state.Process).ConfigureAwait(false);
            }
            else
            {
                await WaitForExitAsync(state.Process).ConfigureAwait(false);
                if (!state.IsExited)
                {
                    CliProcessHost.KillTree(state.Process);
                    await WaitForExitAsync(state.Process).ConfigureAwait(false);
                }
            }

            try
            {
                state.StderrCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            await ReapTaskAsync(state.StdinTask).ConfigureAwait(false);
            await ReapTaskAsync(state.StderrTask).ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
        finally
        {
            state.Dispose();
        }
    }

    private static void CloseStdin(CodexProcessState state)
    {
        try
        {
            state.Stdin.Close();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    private static async Task WritePromptAndCloseAsync(
        Stream stdin,
        string prompt,
        CancellationToken ct)
    {
        try
        {
            byte[] payload = Encoding.UTF8.GetBytes(prompt ?? string.Empty);
            await stdin.WriteAsync(payload.AsMemory(), ct).ConfigureAwait(false);
            await stdin.FlushAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException
            or IOException
            or ObjectDisposedException
            or InvalidOperationException
            or NotSupportedException)
        {
        }
        finally
        {
            try
            {
                stdin.Close();
            }
            catch (Exception ex) when (ex is IOException
                or ObjectDisposedException
                or InvalidOperationException)
            {
            }
        }
    }

    private static async Task WaitForExitAsync(Process process)
    {
        using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await process.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static async Task ReapTaskAsync(Task task)
    {
        try
        {
            await task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
        catch (Exception)
        {
        }
    }

    private static async Task<(bool HasMore, string? Value)> ReadTokenAsync(
        ChannelReader<string> reader,
        CancellationToken ct)
    {
        try
        {
            while (true)
            {
                if (reader.TryRead(out string? value))
                {
                    return (true, value);
                }

                bool hasMore = await reader.WaitToReadAsync(ct).ConfigureAwait(false);
                if (!hasMore)
                {
                    return (false, null);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return (false, null);
        }
    }

    private string WithStderr(string message)
        => CliProcessHost.WithStderr(message, _stderrTail, _stderrLock);

    private static int GetExitCode(CodexProcessState state)
    {
        try
        {
            return state.Process.HasExited ? state.Process.ExitCode : -1;
        }
        catch (InvalidOperationException)
        {
            return -1;
        }
    }

    private static bool TryGetObject(JsonElement root, string property, out JsonElement value)
    {
        if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty(property, out value)
            && value.ValueKind == JsonValueKind.Object)
        {
            return true;
        }

        value = default;
        return false;
    }

    private static string? GetString(JsonElement element, string property)
    {
        if (element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(property, out JsonElement value)
            && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        return null;
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];

    private static bool IsModelUnsupportedError(string? error)
    {
        if (string.IsNullOrWhiteSpace(error))
        {
            return false;
        }

        foreach (string marker in ModelUnsupportedMarkers)
        {
            if (error.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static LlmConfig CopyConfigWithModel(LlmConfig source, string model) => new()
    {
        Backend = source.Backend,
        Provider = source.Provider,
        AgyBinary = source.AgyBinary,
        Model = model,
        Effort = source.Effort,
        MaxTurns = source.MaxTurns,
        IdleResetSeconds = source.IdleResetSeconds,
        TurnTimeoutSeconds = source.TurnTimeoutSeconds,
        AutoCompact = source.AutoCompact,
        CompactAtTurns = source.CompactAtTurns,
        CompactIdleSeconds = source.CompactIdleSeconds,
        CompactTimeoutSeconds = source.CompactTimeoutSeconds,
        CompactBargeWaitMs = source.CompactBargeWaitMs,
        CompactPrewarm = source.CompactPrewarm,
        GeminiSearchGrounding = source.GeminiSearchGrounding,
        ApiBaseUrl = source.ApiBaseUrl,
    };

    private static string DefaultWorkdir()
    {
        string? localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        string root;
        if (!string.IsNullOrEmpty(localAppData))
        {
            root = Path.Combine(localAppData, "game-copilot", "session_workdir");
        }
        else
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(home))
            {
                home = Environment.GetEnvironmentVariable("HOME") ?? Directory.GetCurrentDirectory();
            }

            root = Path.Combine(home, ".game-copilot", "session_workdir");
        }

        return Path.Combine(root, "codex");
    }

    private readonly record struct CodexTurnOutcome(
        bool Completed,
        string Text,
        string? Error,
        bool Canceled,
        bool TimedOut,
        string ThreadId,
        int ToolCalls,
        IReadOnlyDictionary<string, long>? Usage,
        ContextUsageInfo? Context);

    private sealed class CodexProcessState : IDisposable
    {
        private bool _disposed;

        public CodexProcessState(
            Process process,
            StreamReader stdout,
            Stream stdin,
            CancellationTokenSource stderrCts)
        {
            Process = process;
            Stdout = stdout;
            Stdin = stdin;
            StderrCts = stderrCts;
        }

        public Process Process { get; }

        public StreamReader Stdout { get; }

        public Stream Stdin { get; }

        public CancellationTokenSource StderrCts { get; }

        public Task StderrTask { get; set; } = Task.CompletedTask;

        public Task StdinTask { get; set; } = Task.CompletedTask;

        public bool IsExited
        {
            get
            {
                try
                {
                    return Process.HasExited;
                }
                catch (InvalidOperationException)
                {
                    return true;
                }

            }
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
                Stdout.Dispose();
            }
            catch (Exception)
            {
            }

            try
            {
                Stdin.Dispose();
            }
            catch (Exception)
            {
            }

            try
            {
                StderrCts.Dispose();
            }
            catch (Exception)
            {
            }

            try
            {
                Process.Dispose();
            }
            catch (Exception)
            {
            }
        }
    }
}
