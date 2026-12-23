using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Llm;

/// <summary>
/// omp (Oh My Pi) print-mode JSON backend. Spawns one process per turn with
/// isolated session storage under the backend workdir and resumes with
/// <c>-r &lt;sessionId&gt;</c> on later turns. Subscription auth only.
/// </summary>
public sealed class OmpCliBackend : ILlmBackend
{
    private const double StaleShotAgeSeconds = 120.0;
    private const double StaleSessionAgeSeconds = 120.0;

    private readonly LlmConfig _cfg;
    private readonly ILogger _logger;
    private readonly string _workdir;
    private readonly string _sessionDir;
    private readonly IAgySessionSetup? _sessionSetup;
    private readonly IClock _clock;
    private readonly string? _binaryPath;
    private readonly SemaphoreSlim _turnLock = new(1, 1);
    private readonly object _stateLock = new();
    private readonly object _stderrLock = new();
    private readonly Queue<string> _stderrTail = new();
    private readonly Dictionary<string, string> _memoryEnv = new(StringComparer.Ordinal);
    private OmpProcessState? _activeState;
    private string? _stagingSessionId;
    private string? _conversationId;
    private string _resolvedBinary = string.Empty;
    private string _systemPrompt = string.Empty;
    private bool _mcpEnabled;
    private GameProfile? _profile;
    private double? _lastTurnAt;
    private bool _conversationStarted;
    private bool _started;
    private bool _disposed;

    public OmpCliBackend(
        LlmConfig cfg,
        ILogger? logger = null,
        string? workdir = null,
        IAgySessionSetup? sessionSetup = null,
        IClock? clock = null,
        string? binaryPath = null)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        _cfg = cfg;
        _logger = logger ?? NullLogger.Instance;
        _workdir = Path.GetFullPath(workdir ?? DefaultWorkdir());
        _sessionDir = Path.Combine(_workdir, "omp-sessions");
        _sessionSetup = sessionSetup;
        _clock = clock ?? new SystemClock();
        _binaryPath = binaryPath;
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

    public string? ConversationId => _conversationId;

    public int LastToolCallCount { get; private set; }

    public IReadOnlyDictionary<string, long>? LastUsage { get; private set; }

    public ContextUsageInfo? LastContextUsage { get; private set; }

    public bool IsRunning => _started && _profile is not null;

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

            bool resume = _conversationStarted || TurnCount > 0;
            OmpTurnOutcome turn = await ExecuteTurnAsync(
                requestText,
                [],
                resume,
                timeoutSeconds,
                writer: null,
                ct).ConfigureAwait(false);
            if (turn.Canceled)
            {
                return new CompactResult("cancelled");
            }

            if (!turn.Completed)
            {
                return new CompactResult("failed", turn.Error ?? "omp compaction failed");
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

            string? oldConversation = _conversationId;
            if (!string.IsNullOrEmpty(oldConversation))
            {
                DeleteConversationFile(oldConversation);
            }

            CloseStaging();
            _conversationId = OmpCliCommand.NewSessionId();
            _conversationStarted = false;
            TurnCount = 0;
            LastToolCallCount = 0;
            LastUsage = null;
            LastContextUsage = null;
            _lastTurnAt = null;
            if (_profile is not null)
            {
                PrepareSetup(_profile);
            }

            if (!_cfg.CompactPrewarm || _profile is null || ct.IsCancellationRequested)
            {
                return new CompactResult("done", Prewarmed: false);
            }

            double prewarmTimeout = Math.Min(15.0, Math.Max(5.0, timeoutSeconds));
            OmpTurnOutcome prewarm = await ExecuteTurnAsync(
                AgyProtocol.CompactPrewarmPrompt,
                [],
                resume: false,
                prewarmTimeout,
                writer: null,
                ct).ConfigureAwait(false);
            if (prewarm.Completed)
            {
                _conversationStarted = true;
                TurnCount = 0;
                return new CompactResult("done", Prewarmed: true);
            }

            _logger.LogWarning(
                "omp compaction pre-warm failed ({Reason}); respawning clean session",
                prewarm.Canceled ? "cancelled" : prewarm.Error ?? "failed");
            if (!string.IsNullOrEmpty(_conversationId))
            {
                DeleteConversationFile(_conversationId);
            }

            _conversationId = OmpCliCommand.NewSessionId();
            _conversationStarted = false;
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
            throw new ObjectDisposedException(nameof(OmpCliBackend));
        }

        if (_profile is null)
        {
            throw new InvalidOperationException("OmpCliBackend.StartAsync must be awaited before AskStreamAsync");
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
        OmpProcessState? state;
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
        if (!string.IsNullOrEmpty(_conversationId))
        {
            DeleteConversationFile(_conversationId);
        }

        _conversationId = null;
        _conversationStarted = false;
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
            SweepStaleImages();
            await TerminateActiveProcessAsync().ConfigureAwait(false);

            string? oldConversation = _conversationId;
            if (!string.IsNullOrEmpty(oldConversation))
            {
                DeleteConversationFile(oldConversation);
            }

            CloseStaging();
            _conversationId = null;
            _conversationStarted = false;
            TurnCount = 0;
            LastToolCallCount = 0;
            LastUsage = null;
            LastContextUsage = null;
            _lastTurnAt = null;

            string resolved = ResolveBinary();
            _profile = profile;
            _resolvedBinary = resolved;
            Directory.CreateDirectory(_sessionDir);
            _conversationId = OmpCliCommand.NewSessionId();
            SweepStaleSessionFiles();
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
        string resolved = string.IsNullOrWhiteSpace(_binaryPath)
            ? CliBinaryResolver.Resolve("omp")
            : _binaryPath!.Trim();
        if (string.IsNullOrWhiteSpace(resolved) || !File.Exists(resolved))
        {
            throw new InvalidOperationException(
                $"Failed to launch omp ('{resolved}'): executable not found");
        }

        return resolved;
    }

    private void PrepareSetup(GameProfile profile)
    {
        _memoryEnv.Clear();
        _mcpEnabled = false;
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

                string? mcpEndpointUrl = null;
                string? mcpConfigPath = null;
                if (_sessionSetup is CliSessionSetup cliSetup)
                {
                    foreach (KeyValuePair<string, string> entry in cliSetup.Environment)
                    {
                        _memoryEnv[entry.Key] = entry.Value;
                    }

                    mcpEndpointUrl = cliSetup.McpEndpointUrl;
                    mcpConfigPath = cliSetup.McpConfigPath;
                }
                else if (_sessionSetup is BackseatAgySetup agySetup)
                {
                    mcpEndpointUrl = agySetup.McpEndpointUrl;
                    mcpConfigPath = agySetup.McpConfigPath;
                }

                _mcpEnabled = !string.IsNullOrWhiteSpace(mcpEndpointUrl)
                    || !string.IsNullOrWhiteSpace(mcpConfigPath)
                    || File.Exists(Path.Combine(_workdir, ".mcp.json"));
            }
            catch (Exception ex)
            {
                setupFailed = true;
                _memoryEnv.Clear();
                _mcpEnabled = false;
                _logger.LogError(ex, "Backseat session setup failed; spawning omp without memory tools");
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
            systemParts.Add(profilePrompt);
        }

        if (_sessionSetup is not null && !setupFailed)
        {
            try
            {
                foreach (string part in _sessionSetup.SystemPromptParts(profile))
                {
                    if (!string.IsNullOrEmpty(part))
                    {
                        systemParts.Add(part);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not render Backseat memory prompt parts");
            }
        }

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
                    throw new InvalidOperationException("OmpCliBackend.StartAsync must be awaited before AskStreamAsync");
                }

                if (!_started)
                {
                    CloseStaging();
                    _resolvedBinary = ResolveBinary();
                    Directory.CreateDirectory(_sessionDir);
                    if (string.IsNullOrEmpty(_conversationId))
                    {
                        _conversationId = OmpCliCommand.NewSessionId();
                    }

                    PrepareSetup(_profile);
                    _started = true;
                }

                if (string.IsNullOrEmpty(_conversationId))
                {
                    _conversationId = OmpCliCommand.NewSessionId();
                }

                WriteImages(request.Images, imagePaths);
                string prompt = BuildContent(request, imagePaths);
                bool resume = _conversationStarted || TurnCount > 0;
                OmpTurnOutcome outcome = await ExecuteTurnAsync(
                    prompt,
                    imagePaths,
                    resume,
                    _cfg.TurnTimeoutSeconds,
                    writer,
                    ct).ConfigureAwait(false);
                if (outcome.Canceled)
                {
                    return;
                }

                if (!outcome.Completed)
                {
                    throw new InvalidOperationException(outcome.Error ?? "omp turn failed");
                }

                TurnCount++;
                _conversationStarted = true;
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
                    LastToolCallCount = 0;
                }

                CleanupImages(imagePaths);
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

    private async Task<OmpTurnOutcome> ExecuteTurnAsync(
        string promptText,
        IReadOnlyList<string> imagePaths,
        bool resume,
        double timeoutSeconds,
        ChannelWriter<string>? writer,
        CancellationToken ct)
    {
        bool completed = false;
        bool canceled = false;
        bool timedOut = false;
        bool terminalReceived = false;
        string? error = null;
        string? errorMessage = null;
        IReadOnlyDictionary<string, long>? usage = null;
        ContextUsageInfo? context = null;
        bool yieldedAny = false;
        bool messageSawDelta = false;
        int toolCalls = 0;
        var text = new StringBuilder();
        OmpProcessState? state = null;

        try
        {
            if (string.IsNullOrEmpty(_conversationId))
            {
                _conversationId = OmpCliCommand.NewSessionId();
            }

            string resolved = string.IsNullOrEmpty(_resolvedBinary)
                ? ResolveBinary()
                : _resolvedBinary;
            _resolvedBinary = resolved;
            Directory.CreateDirectory(_sessionDir);

            List<string> command = OmpCliCommand.Build(
                _cfg,
                promptText,
                imagePaths,
                _conversationId,
                _sessionDir,
                resume,
                _systemPrompt,
                mcpEnabled: _mcpEnabled);
            if (command.Count == 0)
            {
                throw new InvalidOperationException("Failed to launch omp (''): empty command");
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
                    $"Failed to launch omp ('{resolved}'): {ex.Message}",
                    ex);
            }

            var stderrCts = new CancellationTokenSource();
            lock (_stderrLock)
            {
                _stderrTail.Clear();
            }

            state = new OmpProcessState(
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

            try
            {
                process.StandardInput.Close();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
            }

            double deadline = _clock.MonotonicSeconds + Math.Max(0.0, timeoutSeconds);
            while (true)
            {
                double remaining = deadline - _clock.MonotonicSeconds;
                if (remaining <= 0.0)
                {
                    timedOut = true;
                    error = WithStderr(FormattableString.Invariant(
                        $"omp turn timed out after {timeoutSeconds}s"));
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
                        $"omp turn timed out after {timeoutSeconds}s"));
                    break;
                }

                if (raw is null)
                {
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
                    _logger.LogDebug("Ignoring non-JSON omp stdout line: {Line}", Truncate(line, 120));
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
                    if (type == "session")
                    {
                        if (GetString(root, "id") is { Length: > 0 } id)
                        {
                            _conversationId = id;
                        }

                        _logger.LogDebug(
                            "omp session started (id={Id}, version={Version})",
                            _conversationId,
                            GetString(root, "version") ?? "");
                        continue;
                    }

                    if (type == "turn_start")
                    {
                        messageSawDelta = false;
                        continue;
                    }

                    if (type == "tool_execution_start")
                    {
                        toolCalls++;
                        continue;
                    }

                    if (type == "message_update")
                    {
                        if (TryGetObject(root, "assistantMessageEvent", out JsonElement ev)
                            && GetString(ev, "type") == "text_delta")
                        {
                            string? delta = GetString(ev, "delta");
                            if (!string.IsNullOrEmpty(delta))
                            {
                                text.Append(delta);
                                writer?.TryWrite(delta);
                                yieldedAny = true;
                                messageSawDelta = true;
                            }
                        }

                        continue;
                    }

                    if (type == "message_end")
                    {
                        if (TryGetObject(root, "message", out JsonElement message)
                            && string.Equals(
                                GetString(message, "role"),
                                "assistant",
                                StringComparison.Ordinal))
                        {
                            if (TryGetObject(message, "usage", out JsonElement usageObject))
                            {
                                IReadOnlyDictionary<string, long>? rawUsage =
                                    CliContextUsage.ReadRawUsage(usageObject);
                                if (rawUsage is not null)
                                {
                                    usage = rawUsage;
                                }
                            }

                            ContextUsageInfo? parsed = CliContextUsage.FromOmpAssistant(
                                message,
                                _cfg.Model ?? string.Empty);
                            if (parsed is not null)
                            {
                                context = parsed;
                            }

                            if (!messageSawDelta)
                            {
                                string fallback = ExtractMessageText(message);
                                if (fallback.Length > 0)
                                {
                                    text.Append(fallback);
                                    writer?.TryWrite(fallback);
                                    yieldedAny = true;
                                }
                            }

                            messageSawDelta = false;
                        }

                        continue;
                    }

                    if (type == "turn_end")
                    {
                        if (TryGetObject(root, "message", out JsonElement message))
                        {
                            string? stopReason = GetString(message, "stopReason");
                            if (stopReason is "error" or "aborted" && errorMessage is null)
                            {
                                string? extracted = ExtractOmpError(message);
                                errorMessage = string.IsNullOrEmpty(extracted)
                                    ? $"omp turn {stopReason}"
                                    : extracted;
                            }
                        }

                        continue;
                    }

                    if (type == "agent_end")
                    {
                        terminalReceived = true;
                        if (!yieldedAny)
                        {
                            string fallback = ExtractLastAssistantText(root);
                            if (fallback.Length > 0)
                            {
                                text.Append(fallback);
                                writer?.TryWrite(fallback);
                                yieldedAny = true;
                            }
                        }

                        break;
                    }

                    if (type == "error")
                    {
                        string message = ExtractOmpError(root);
                        if (message.Length == 0)
                        {
                            message = "omp returned error";
                        }

                        _logger.LogWarning("omp reported error event: {Message}", message);
                        errorMessage ??= message;
                        continue;
                    }
                }
            }

            if (timedOut || canceled)
            {
                // error is populated for timeouts; cancellation ends the stream.
            }
            else if (terminalReceived && errorMessage is null)
            {
                completed = true;
            }
            else if (errorMessage is not null)
            {
                error = $"omp returned error: {errorMessage}";
            }
            else
            {
                if (state is not null)
                {
                    await SettleStderrAsync(state).ConfigureAwait(false);
                }

                int exitCode = state is null ? -1 : GetExitCode(state);
                error = exitCode != 0
                    ? WithStderr($"omp exited with code {exitCode}")
                    : WithStderr($"omp exited before agent_end (exit {exitCode})");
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
            }
        }

        return new OmpTurnOutcome(
            completed,
            text.ToString(),
            error,
            canceled,
            timedOut,
            toolCalls,
            usage,
            context);
    }

    private static string ExtractMessageText(JsonElement message)
    {
        if (!message.TryGetProperty("content", out JsonElement content)
            || content.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        foreach (JsonElement block in content.EnumerateArray())
        {
            if (block.ValueKind == JsonValueKind.Object
                && GetString(block, "type") == "text"
                && GetString(block, "text") is { Length: > 0 } part)
            {
                sb.Append(part);
            }
        }

        return sb.ToString();
    }

    private static string ExtractLastAssistantText(JsonElement root)
    {
        if (!root.TryGetProperty("messages", out JsonElement messages)
            || messages.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        for (int idx = messages.GetArrayLength() - 1; idx >= 0; idx--)
        {
            JsonElement message = messages[idx];
            if (message.ValueKind == JsonValueKind.Object
                && string.Equals(
                    GetString(message, "role"),
                    "assistant",
                    StringComparison.Ordinal))
            {
                return ExtractMessageText(message);
            }
        }

        return string.Empty;
    }

    private static string ExtractOmpError(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return string.Empty;
        }

        if (element.TryGetProperty("error", out JsonElement errorElement))
        {
            if (errorElement.ValueKind == JsonValueKind.String)
            {
                string? direct = errorElement.GetString();
                if (!string.IsNullOrWhiteSpace(direct))
                {
                    return direct.Trim();
                }
            }
            else if (errorElement.ValueKind == JsonValueKind.Object)
            {
                string? nested = GetString(errorElement, "message");
                if (!string.IsNullOrWhiteSpace(nested))
                {
                    return nested.Trim();
                }

                string? code = GetString(errorElement, "code");
                if (!string.IsNullOrWhiteSpace(code))
                {
                    return code.Trim();
                }
            }
        }

        string? message = GetString(element, "message");
        if (!string.IsNullOrWhiteSpace(message))
        {
            return message.Trim();
        }

        string? errorMessage = GetString(element, "errorMessage");
        if (!string.IsNullOrWhiteSpace(errorMessage))
        {
            return errorMessage.Trim();
        }

        return string.Empty;
    }

    private static async Task<string?> ReadLineWithTimeoutAsync(
        OmpProcessState state,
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

    private async Task SettleStderrAsync(OmpProcessState state)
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

    private async Task TerminateActiveProcessAsync()
    {
        OmpProcessState? state;
        lock (_stateLock)
        {
            state = _activeState;
            _activeState = null;
        }

        if (state is not null)
        {
            await CleanupStateAsync(state, forceKill: true).ConfigureAwait(false);
        }
    }

    private static async Task CleanupStateAsync(OmpProcessState state, bool forceKill)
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

    private static void CloseStdin(OmpProcessState state)
    {
        try
        {
            state.Stdin.Close();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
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

    private static string BuildContent(CopilotRequest req, IReadOnlyList<string> imagePaths)
    {
        var parts = new List<string>();
        if (imagePaths.Count > 0)
        {
            string lines = string.Join("\n", imagePaths.Select(path => $"- {path}"));
            parts.Add(
                "Inspect the screenshot image(s) attached with @path (also staged at):\n"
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
            parts.Add($"{req.ExtraContext.Trim()}\n");
        }

        parts.Add($"User question: {req.Transcript}");
        return string.Join("\n", parts);
    }

    private void WriteImages(IReadOnlyList<CapturedImage> images, List<string> paths)
    {
        Directory.CreateDirectory(_workdir);
        for (int idx = 0; idx < images.Count; idx++)
        {
            CapturedImage image = images[idx];
            string ext = ExtensionForMime(image.Mime);
            string path = Path.GetFullPath(
                Path.Combine(_workdir, $"shot_{Guid.NewGuid():N}_{idx}.{ext}"));
            paths.Add(path);
            File.WriteAllBytes(path, image.Data);
        }
    }

    private static string ExtensionForMime(string? mime)
    {
        return (mime ?? string.Empty).ToLowerInvariant() switch
        {
            "image/jpeg" or "image/jpg" => "jpg",
            "image/webp" => "webp",
            _ => "png",
        };
    }

    private void CleanupImages(List<string> paths)
    {
        foreach (string path in paths)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Failed to remove temp screenshot {Path}", path);
            }
        }
    }

    private void SweepStaleImages()
    {
        if (!Directory.Exists(_workdir))
        {
            return;
        }

        DateTime cutoff = DateTime.UtcNow.AddSeconds(-StaleShotAgeSeconds);
        IEnumerable<string> candidates;
        try
        {
            candidates = Directory.EnumerateFiles(_workdir, "shot_*");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (string path in candidates)
        {
            try
            {
                if (File.GetLastWriteTimeUtc(path) < cutoff)
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(ex, "Could not remove stale screenshot {Path}", path);
            }
        }
    }

    private void SweepStaleSessionFiles()
    {
        if (!Directory.Exists(_sessionDir))
        {
            return;
        }

        DateTime cutoff = DateTime.UtcNow.AddSeconds(-StaleSessionAgeSeconds);
        IEnumerable<string> candidates;
        try
        {
            candidates = Directory.EnumerateFiles(_sessionDir, "*.jsonl");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (string path in candidates)
        {
            try
            {
                if (File.GetLastWriteTimeUtc(path) < cutoff)
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(ex, "Could not remove stale omp session file {Path}", path);
            }
        }
    }

    private void DeleteConversationFile(string conversationId)
    {
        if (string.IsNullOrWhiteSpace(conversationId) || !Directory.Exists(_sessionDir))
        {
            return;
        }

        foreach (string pattern in new[] { $"*_{conversationId}.jsonl", $"{conversationId}.jsonl" })
        {
            try
            {
                foreach (string path in Directory.EnumerateFiles(_sessionDir, pattern))
                {
                    try
                    {
                        File.Delete(path);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        _logger.LogDebug(ex, "Could not delete omp session file {Path}", path);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(ex, "Could not enumerate omp session files for {Id}", conversationId);
            }
        }
    }

    private string WithStderr(string message)
        => CliProcessHost.WithStderr(message, _stderrTail, _stderrLock);

    private static int GetExitCode(OmpProcessState state)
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

        return Path.Combine(root, "omp");
    }

    private readonly record struct OmpTurnOutcome(
        bool Completed,
        string Text,
        string? Error,
        bool Canceled,
        bool TimedOut,
        int ToolCalls,
        IReadOnlyDictionary<string, long>? Usage,
        ContextUsageInfo? Context);

    private sealed class OmpProcessState : IDisposable
    {
        private bool _disposed;

        public OmpProcessState(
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
