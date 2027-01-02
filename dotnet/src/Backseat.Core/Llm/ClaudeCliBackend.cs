using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Llm;

/// <summary>
/// Warm persistent Claude Code stream-json CLI backend. Subscription auth only:
/// never passes <c>--bare</c> and never sets API key variables.
/// </summary>
public sealed class ClaudeCliBackend : ILlmBackend
{
    private readonly LlmConfig _cfg;
    private readonly ILogger _logger;
    private readonly string _workdir;
    private readonly CliScreenshotFiles _screenshots;
    private readonly IAgySessionSetup? _sessionSetup;
    private readonly IClock _clock;
    private readonly string? _binaryPath;
    private readonly SemaphoreSlim _turnLock = new(1, 1);
    private readonly object _stateLock = new();
    private readonly object _stderrLock = new();
    private readonly Queue<string> _stderrTail = new();
    private readonly Dictionary<string, string> _memoryEnv = new(StringComparer.Ordinal);
    private ProcessState? _state;
    private string? _sessionId;
    private string _systemPrompt = string.Empty;
    private string? _stagedSystemPromptPath;
    private string? _mcpConfigPath;
    private string? _reportedModel;
    private GameProfile? _profile;
    private double? _lastTurnAt;
    private bool _started;
    private bool _disposed;

    public ClaudeCliBackend(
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
        _screenshots = new CliScreenshotFiles(_workdir, _logger);
        _sessionSetup = sessionSetup;
        _clock = clock ?? new SystemClock();
        _binaryPath = binaryPath;
        Directory.CreateDirectory(_workdir);
    }

    public bool SupportsCompaction => true;

    public bool UsesWarmConversation => true;

    public string Workdir => _workdir;

    public int TurnCount { get; private set; }

    public string? SessionId
    {
        get
        {
            lock (_stateLock)
            {
                return _sessionId;
            }
        }
    }

    public string? ConversationId { get; private set; }

    public int LastToolCallCount { get; private set; }

    public IReadOnlyDictionary<string, long>? LastUsage { get; private set; }

    public ContextUsageInfo? LastContextUsage { get; private set; }

    public bool IsRunning
    {
        get
        {
            lock (_stateLock)
            {
                return _started && _state is not null && !_state.IsExited;
            }
        }
    }

    public List<string> BuildCommand()
    {
        string? stagedPath;
        lock (_stateLock)
        {
            stagedPath = _state?.StagedSystemPromptPath ?? _stagedSystemPromptPath;
        }

        return string.IsNullOrEmpty(stagedPath)
            ? ClaudeCliCommand.Build(_cfg, _systemPrompt, _mcpConfigPath, strictMcpConfig: true)
            : ClaudeCliCommand.Build(
                _cfg,
                stagedPath,
                _mcpConfigPath,
                strictMcpConfig: true,
                systemPromptIsFile: true);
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

            if (!IsRunning || TurnCount == 0)
            {
                return new CompactResult("skipped");
            }

            ProcessState? state = GetRunningState();
            if (state is null)
            {
                return new CompactResult("skipped");
            }

            CompactTurnResult turn = await RunCompactTurnAsync(state, requestText, ct, timeoutSeconds).ConfigureAwait(false);
            switch (turn.Kind)
            {
                case CompactTurnKind.Cancelled:
                    await TerminateProcessAsync().ConfigureAwait(false);
                    return new CompactResult("cancelled");
                case CompactTurnKind.Timeout:
                case CompactTurnKind.Eof:
                    await TerminateProcessAsync().ConfigureAwait(false);
                    return new CompactResult("failed", turn.Text);
                case CompactTurnKind.StatusError:
                    await TerminateProcessAsync().ConfigureAwait(false);
                    return new CompactResult("failed", turn.Text);
                case CompactTurnKind.RuntimeError:
                    await TerminateProcessAsync().ConfigureAwait(false);
                    return new CompactResult("failed", turn.Text);
                case CompactTurnKind.Done:
                    break;
                default:
                    await TerminateProcessAsync().ConfigureAwait(false);
                    return new CompactResult("failed", turn.Text);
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

            await TerminateProcessAsync().ConfigureAwait(false);
            if (_profile is not null && !_disposed)
            {
                try
                {
                    PrepareSetup(_profile);
                    SpawnProcess();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to spawn fresh claude session after compaction");
                    return new CompactResult("failed", ex.Message);
                }
            }

            if (!_cfg.CompactPrewarm || _profile is null || ct.IsCancellationRequested)
            {
                return new CompactResult("done", Prewarmed: false);
            }

            ProcessState? prewarmState = GetRunningState();
            if (prewarmState is null)
            {
                return new CompactResult("done", Prewarmed: false);
            }

            double prewarmTimeout = Math.Min(15.0, Math.Max(5.0, timeoutSeconds));
            CompactTurnResult prewarm = await RunCompactTurnAsync(
                prewarmState,
                AgyProtocol.CompactPrewarmPrompt,
                ct,
                prewarmTimeout).ConfigureAwait(false);
            if (prewarm.Kind == CompactTurnKind.Done)
            {
                TurnCount = 0;
                return new CompactResult("done", Prewarmed: true);
            }

            _logger.LogWarning(
                "claude compaction pre-warm failed ({Kind}); respawning clean session",
                prewarm.Kind);
            await TerminateProcessAsync().ConfigureAwait(false);
            if (_profile is not null && !_disposed)
            {
                try
                {
                    PrepareSetup(_profile);
                    SpawnProcess();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to respawn claude after failed pre-warm");
                }
            }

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
            throw new ObjectDisposedException(nameof(ClaudeCliBackend));
        }

        if (_profile is null)
        {
            throw new InvalidOperationException("ClaudeCliBackend.StartAsync must be awaited before AskStreamAsync");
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
        try
        {
            await TerminateProcessAsync().ConfigureAwait(false);
        }
        finally
        {
            DeleteStagedSystemPrompt();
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

    private async Task StartCoreAsync(GameProfile profile, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(profile);
        await _turnLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _screenshots.SweepStale();
            await TerminateProcessAsync().ConfigureAwait(false);
            TurnCount = 0;
            LastToolCallCount = 0;
            LastUsage = null;
            LastContextUsage = null;
            _lastTurnAt = null;
            _profile = profile;
            PrepareSetup(profile);
            SpawnProcess();
            _started = true;
        }
        catch
        {
            _started = false;
            DeleteStagedSystemPrompt();
            throw;
        }
        finally
        {
            _turnLock.Release();
        }
    }

    private void PrepareSetup(GameProfile profile)
    {
        _memoryEnv.Clear();
        _mcpConfigPath = null;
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

                    _mcpConfigPath = cliSetup.McpConfigPath;
                }
                else if (_sessionSetup is BackseatAgySetup agySetup)
                {
                    _mcpConfigPath = agySetup.McpConfigPath;
                }
            }
            catch (Exception ex)
            {
                setupFailed = true;
                _memoryEnv.Clear();
                _mcpConfigPath = null;
                _logger.LogError(ex, "Backseat session setup failed; spawning claude without memory tools");
            }
        }

        lock (_stateLock)
        {
            _sessionId = sessionId;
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
        StageSystemPrompt();
    }

    private void SpawnProcess()
    {
        bool stateAssigned = false;
        Process? process = null;
        try
        {
            Directory.CreateDirectory(_workdir);
            string? stagedPromptPath = _stagedSystemPromptPath;
            bool systemPromptIsFile = !string.IsNullOrEmpty(stagedPromptPath);
            List<string> command = ClaudeCliCommand.Build(
                _cfg,
                systemPromptIsFile ? stagedPromptPath! : _systemPrompt,
                _mcpConfigPath,
                strictMcpConfig: true,
                systemPromptIsFile: systemPromptIsFile);
            if (command.Count == 0)
            {
                throw new InvalidOperationException("Failed to launch claude (''): empty command");
            }

            string resolved = string.IsNullOrWhiteSpace(_binaryPath)
                ? CliBinaryResolver.Resolve("claude")
                : _binaryPath!.Trim();
            command[0] = resolved;

            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1",
            };
            foreach (KeyValuePair<string, string> entry in _memoryEnv)
            {
                environment[entry.Key] = entry.Value;
            }

            ProcessStartInfo psi = CliProcessHost.CreateStartInfo(command, _workdir, environment);
            process = new() { StartInfo = psi };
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
                process = null;
                throw new InvalidOperationException(
                    $"Failed to launch claude ('{resolved}'): {ex.Message}",
                    ex);
            }

            var stderrCts = new CancellationTokenSource();
            Process startedProcess = process;
            var state = new ProcessState(
                startedProcess,
                startedProcess.StandardOutput,
                startedProcess.StandardInput.BaseStream,
                stderrCts,
                stagedPromptPath)
            {
                StderrTask = Task.Run(
                    () => CliProcessHost.DrainStderrAsync(
                        startedProcess.StandardError,
                        _stderrTail,
                        _stderrLock,
                        stderrCts.Token),
                    CancellationToken.None),
            };
            process = null;

            lock (_stderrLock)
            {
                _stderrTail.Clear();
            }

            lock (_stateLock)
            {
                _state = state;
                _stagedSystemPromptPath = null;
            }

            stateAssigned = true;
            TurnCount = 0;
            LastToolCallCount = 0;
            LastUsage = null;
            LastContextUsage = null;
            _lastTurnAt = null;
            ConversationId = null;
            _reportedModel = null;
        }
        catch
        {
            if (process is not null)
            {
                try
                {
                    CliProcessHost.KillTree(process);
                }
                catch (Exception)
                {
                }

                process.Dispose();
            }

            throw;
        }
        finally
        {
            if (!stateAssigned)
            {
                DeleteStagedSystemPrompt();
            }
        }
    }

    private void StageSystemPrompt()
    {
        DeleteStagedSystemPrompt();
        string? path = null;
        try
        {
            string stagedDir = Path.Combine(_workdir, ".backseat");
            Directory.CreateDirectory(stagedDir);
            path = Path.Combine(stagedDir, $"claude-system-prompt-{Guid.NewGuid():N}.md");
            File.WriteAllText(
                path,
                _systemPrompt,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            _stagedSystemPromptPath = path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger.LogWarning(ex, "Could not stage Claude system prompt file; using command-line prompt");
            DeleteStagedPromptFile(path, _logger);
            _stagedSystemPromptPath = null;
        }
    }

    private void DeleteStagedSystemPrompt()
    {
        string? path = _stagedSystemPromptPath;
        _stagedSystemPromptPath = null;
        DeleteStagedPromptFile(path, _logger);
    }

    private static void DeleteStagedPromptFile(string? path, ILogger? logger = null)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger?.LogDebug(ex, "Could not delete staged Claude system prompt");
        }
    }

    private ProcessState? GetRunningState()
    {
        lock (_stateLock)
        {
            return _state is not null && !_state.IsExited ? _state : null;
        }
    }

    private async Task<ProcessState> EnsureProcessAsync()
    {
        ProcessState? existing = GetRunningState();
        if (existing is not null)
        {
            return existing;
        }

        if (_profile is null)
        {
            throw new InvalidOperationException("ClaudeCliBackend.StartAsync must be awaited before AskStreamAsync");
        }

        await TerminateProcessAsync().ConfigureAwait(false);
        try
        {
            PrepareSetup(_profile);
            SpawnProcess();
            ProcessState? state = GetRunningState();
            if (state is null)
            {
                throw new InvalidOperationException("Failed to launch claude: process was not created");
            }

            return state;
        }
        catch
        {
            DeleteStagedSystemPrompt();
            await TerminateProcessAsync().ConfigureAwait(false);
            throw;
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
                _screenshots.Write(request.Images, imagePaths);
                ProcessState state = await EnsureProcessAsync().ConfigureAwait(false);
                string content = BuildContent(request, imagePaths);
                byte[] payload = Encoding.UTF8.GetBytes(ClaudeCliCommand.BuildUserPayload(content));
                if (ct.IsCancellationRequested)
                {
                    return;
                }

                TimeSpan turnTimeout = TimeSpan.FromSeconds(Math.Max(0, _cfg.TurnTimeoutSeconds));
                try
                {
                    await WritePayloadAsync(state, payload, ct, turnTimeout).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    throw new InvalidOperationException(WithStderr("claude stopped reading its input"));
                }

                bool yieldedAny = false;
                bool sawTextDeltaSinceAssistant = false;
                int toolCalls = 0;
                while (true)
                {
                    string? raw;
                    try
                    {
                        raw = await ReadLineWithTimeoutAsync(state, turnTimeout, ct).ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                        throw new InvalidOperationException(
                            WithStderr(FormattableString.Invariant(
                                $"claude turn timed out after {_cfg.TurnTimeoutSeconds}s")));
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        return;
                    }

                    if (raw is null)
                    {
                        await SettleStderrAsync(state).ConfigureAwait(false);
                        throw new InvalidOperationException(
                            WithStderr($"claude exited before result event (exit {GetExitCode(state)})"));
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
                        _logger.LogDebug("Ignoring non-JSON claude stdout line: {Line}", Truncate(line, 120));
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
                        if (type == "system")
                        {
                            string? subtype = GetString(root, "subtype");
                            if (subtype == "init")
                            {
                                CaptureInit(root);
                                _logger.LogInformation(
                                    "claude session initialized (session={Session}, model={Model})",
                                    ConversationId,
                                    _reportedModel ?? _cfg.Model);
                            }
                            else if (string.Equals(
                                         GetString(root, "status"),
                                         "compacting",
                                         StringComparison.OrdinalIgnoreCase))
                            {
                                _logger.LogDebug("claude is compacting");
                            }

                            continue;
                        }

                        if (type == "stream_event")
                        {
                            if (TryGetObject(root, "event", out JsonElement ev)
                                && GetString(ev, "type") == "content_block_delta"
                                && TryGetObject(ev, "delta", out JsonElement delta)
                                && GetString(delta, "type") == "text_delta")
                            {
                                string? text = GetString(delta, "text");
                                if (!string.IsNullOrEmpty(text))
                                {
                                    writer.TryWrite(text);
                                    yieldedAny = true;
                                    sawTextDeltaSinceAssistant = true;
                                }
                            }

                            continue;
                        }

                        if (type == "assistant")
                        {
                            if (TryGetObject(root, "message", out JsonElement message)
                                && string.Equals(
                                    GetString(message, "role"),
                                    "assistant",
                                    StringComparison.Ordinal))
                            {
                                var texts = new List<string>();
                                if (message.TryGetProperty("content", out JsonElement contentElement)
                                    && contentElement.ValueKind == JsonValueKind.Array)
                                {
                                    foreach (JsonElement block in contentElement.EnumerateArray())
                                    {
                                        if (block.ValueKind != JsonValueKind.Object)
                                        {
                                            continue;
                                        }

                                        string? blockType = GetString(block, "type");
                                        if (blockType == "tool_use")
                                        {
                                            toolCalls++;
                                        }
                                        else if (blockType == "text")
                                        {
                                            string? text = GetString(block, "text");
                                            if (!string.IsNullOrEmpty(text))
                                            {
                                                texts.Add(text);
                                            }
                                        }
                                    }
                                }

                                if (!sawTextDeltaSinceAssistant && texts.Count > 0)
                                {
                                    string joined = string.Concat(texts);
                                    if (joined.Length > 0)
                                    {
                                        writer.TryWrite(joined);
                                        yieldedAny = true;
                                    }
                                }

                                sawTextDeltaSinceAssistant = false;
                            }

                            continue;
                        }

                        if (type == "result")
                        {
                            string? error = GetClaudeError(root);
                            if (error is not null)
                            {
                                throw new InvalidOperationException($"claude returned error: {error}");
                            }

                            if (GetString(root, "session_id") is { Length: > 0 } sid)
                            {
                                ConversationId = sid;
                            }

                            TurnCount++;
                            _lastTurnAt = _clock.MonotonicSeconds;
                            LastToolCallCount = toolCalls;
                            UpdateUsage(root);
                            if (!yieldedAny && GetString(root, "result") is { Length: > 0 } fallback)
                            {
                                writer.TryWrite(fallback);
                            }

                            completed = true;
                            break;
                        }

                        _logger.LogDebug("Ignoring claude event type {Type}", type ?? "(none)");
                    }
                }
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
                bool shouldTerminate = !completed
                    && (failure is not null || ct.IsCancellationRequested);
                if (shouldTerminate)
                {
                    LastContextUsage = null;
                    LastUsage = null;
                    await TryTerminateProcessAsync().ConfigureAwait(false);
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

    private void CaptureInit(JsonElement root)
    {
        if (GetString(root, "session_id") is { Length: > 0 } sid)
        {
            ConversationId = sid;
        }

        if (GetString(root, "model") is { Length: > 0 } model)
        {
            _reportedModel = model;
        }
    }

    private void UpdateUsage(JsonElement result)
    {
        if (TryGetObject(result, "usage", out JsonElement usage))
        {
            IReadOnlyDictionary<string, long>? raw = CliContextUsage.ReadRawUsage(usage);
            if (raw is not null)
            {
                LastUsage = raw;
            }
        }

        ContextUsageInfo? context = CliContextUsage.FromClaudeResult(
            result,
            _cfg.Model ?? string.Empty,
            _reportedModel);
        if (context is not null)
        {
            LastContextUsage = context;
        }
    }

    private async Task<CompactTurnResult> RunCompactTurnAsync(
        ProcessState state,
        string content,
        CancellationToken ct,
        double timeoutSeconds)
    {
        double deadline = _clock.MonotonicSeconds + timeoutSeconds;
        byte[] payload = Encoding.UTF8.GetBytes(ClaudeCliCommand.BuildUserPayload(content));
        double remaining = deadline - _clock.MonotonicSeconds;
        if (remaining <= 0)
        {
            return new CompactTurnResult(
                CompactTurnKind.Timeout,
                WithStderr(FormattableString.Invariant(
                    $"claude compaction timed out after {timeoutSeconds}s")));
        }

        try
        {
            await WritePayloadAsync(state, payload, ct, TimeSpan.FromSeconds(remaining)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new CompactTurnResult(CompactTurnKind.Cancelled, string.Empty);
        }
        catch (TimeoutException)
        {
            return new CompactTurnResult(
                CompactTurnKind.Timeout,
                WithStderr(FormattableString.Invariant(
                    $"claude compaction timed out after {timeoutSeconds}s")));
        }
        catch (Exception ex)
        {
            return new CompactTurnResult(CompactTurnKind.RuntimeError, ex.Message);
        }

        if (ct.IsCancellationRequested)
        {
            return new CompactTurnResult(CompactTurnKind.Cancelled, string.Empty);
        }

        var chunks = new List<string>();
        bool yieldedAny = false;
        bool sawTextDeltaSinceAssistant = false;
        while (true)
        {
            remaining = deadline - _clock.MonotonicSeconds;
            if (remaining <= 0)
            {
                return new CompactTurnResult(
                    CompactTurnKind.Timeout,
                    WithStderr(FormattableString.Invariant(
                        $"claude compaction timed out after {timeoutSeconds}s")));
            }

            string? raw;
            try
            {
                raw = await ReadLineWithTimeoutAsync(state, TimeSpan.FromSeconds(remaining), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return new CompactTurnResult(CompactTurnKind.Cancelled, string.Empty);
            }
            catch (TimeoutException)
            {
                return new CompactTurnResult(
                    CompactTurnKind.Timeout,
                    WithStderr(FormattableString.Invariant(
                        $"claude compaction timed out after {timeoutSeconds}s")));
            }
            catch (Exception ex)
            {
                return new CompactTurnResult(CompactTurnKind.RuntimeError, ex.Message);
            }

            if (raw is null)
            {
                await SettleStderrAsync(state).ConfigureAwait(false);
                return new CompactTurnResult(
                    CompactTurnKind.Eof,
                    WithStderr("claude process closed stdout during compaction"));
            }

            string line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(line);
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                string? type = GetString(root, "type");
                if (type == "system" && GetString(root, "subtype") == "init")
                {
                    CaptureInit(root);
                }
                else if (type == "stream_event")
                {
                    if (TryGetObject(root, "event", out JsonElement ev)
                        && GetString(ev, "type") == "content_block_delta"
                        && TryGetObject(ev, "delta", out JsonElement delta)
                        && GetString(delta, "type") == "text_delta")
                    {
                        string? text = GetString(delta, "text");
                        if (!string.IsNullOrEmpty(text))
                        {
                            chunks.Add(text);
                            yieldedAny = true;
                            sawTextDeltaSinceAssistant = true;
                        }
                    }
                }
                else if (type == "assistant")
                {
                    if (TryGetObject(root, "message", out JsonElement message)
                        && string.Equals(
                            GetString(message, "role"),
                            "assistant",
                            StringComparison.Ordinal))
                    {
                        var texts = new List<string>();
                        if (message.TryGetProperty("content", out JsonElement contentElement)
                            && contentElement.ValueKind == JsonValueKind.Array)
                        {
                            foreach (JsonElement block in contentElement.EnumerateArray())
                            {
                                if (block.ValueKind == JsonValueKind.Object
                                    && GetString(block, "type") == "text")
                                {
                                    string? text = GetString(block, "text");
                                    if (!string.IsNullOrEmpty(text))
                                    {
                                        texts.Add(text);
                                    }
                                }
                            }
                        }

                        if (!sawTextDeltaSinceAssistant && texts.Count > 0)
                        {
                            string joined = string.Concat(texts);
                            if (joined.Length > 0)
                            {
                                chunks.Add(joined);
                                yieldedAny = true;
                            }
                        }

                        sawTextDeltaSinceAssistant = false;
                    }
                }
                else if (type == "result")
                {
                    string? error = GetClaudeError(root);
                    if (error is not null)
                    {
                        return new CompactTurnResult(
                            CompactTurnKind.StatusError,
                            $"claude returned error: {error}");
                    }

                    if (!yieldedAny && GetString(root, "result") is { Length: > 0 } fallback)
                    {
                        chunks.Add(fallback);
                    }

                    return new CompactTurnResult(CompactTurnKind.Done, string.Concat(chunks));
                }
            }
            catch (JsonException)
            {
                _logger.LogDebug("Ignoring non-JSON claude stdout line: {Line}", Truncate(line, 120));
            }
        }
    }

    private async Task WritePayloadAsync(
        ProcessState state,
        byte[] payload,
        CancellationToken ct,
        TimeSpan timeout)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeout <= TimeSpan.Zero ? TimeSpan.Zero : timeout);
        try
        {
            await state.Stdin.WriteAsync(payload.AsMemory(), linked.Token).ConfigureAwait(false);
            await state.Stdin.FlushAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            await SettleStderrAsync(state).ConfigureAwait(false);
            throw new IOException(
                WithStderr($"Failed to write to claude input pipe: {ex.Message}"),
                ex);
        }
    }

    private static async Task<string?> ReadLineWithTimeoutAsync(
        ProcessState state,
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

    private async Task SettleStderrAsync(ProcessState state)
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
            // Drain tasks are best-effort.
        }
    }

    private async Task TerminateProcessAsync()
    {
        ProcessState? state;
        string? sessionId;
        lock (_stateLock)
        {
            state = _state;
            _state = null;
            sessionId = _sessionId;
            _sessionId = null;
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

        ConversationId = null;
        _reportedModel = null;
        LastContextUsage = null;
        LastUsage = null;

        try
        {
            if (state is not null)
            {
                try
                {
                    CloseStdin(state);
                    if (!state.IsExited)
                    {
                        CliProcessHost.KillTree(state.Process);
                        await WaitForExitAsync(state.Process).ConfigureAwait(false);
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
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "claude cleanup failed");
                }
                finally
                {
                    DeleteStagedPromptFile(state.StagedSystemPromptPath, _logger);
                    state.Dispose();
                }
            }
        }
        finally
        {
            DeleteStagedSystemPrompt();
        }
    }

    private async Task TryTerminateProcessAsync()
    {
        try
        {
            await TerminateProcessAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "claude cleanup failed; killing synchronously");
            ProcessState? state;
            lock (_stateLock)
            {
                state = _state;
                _state = null;
            }

            try
            {
                if (state is not null)
                {
                    CloseStdin(state);
                    CliProcessHost.KillTree(state.Process);
                    try
                    {
                        state.StderrCts.Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                }
            }
            finally
            {
                if (state is not null)
                {
                    DeleteStagedPromptFile(state.StagedSystemPromptPath, _logger);
                    state.Dispose();
                }

                DeleteStagedSystemPrompt();
            }
        }
    }

    private static void CloseStdin(ProcessState state)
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
                "Inspect the screenshot file(s) using the Read tool before answering:\n"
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

    private string WithStderr(string message)
        => CliProcessHost.WithStderr(message, _stderrTail, _stderrLock);

    private static int GetExitCode(ProcessState state)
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

    private static string? GetClaudeError(JsonElement root)
    {
        bool isError = root.TryGetProperty("is_error", out JsonElement isErrorElement)
            && isErrorElement.ValueKind == JsonValueKind.True;
        string subtype = GetString(root, "subtype") ?? "success";
        bool hasApiStatus = root.TryGetProperty("api_error_status", out JsonElement apiStatus)
            && apiStatus.ValueKind == JsonValueKind.Number;
        if (!isError && subtype == "success" && !hasApiStatus)
        {
            return null;
        }

        string error = (GetString(root, "result") ?? string.Empty).Trim();
        if (error.Length == 0)
        {
            error = (GetString(root, "error") ?? string.Empty).Trim();
        }

        if (error.Length == 0)
        {
            error = (GetString(root, "api_error_code") ?? string.Empty).Trim();
        }

        return error.Length > 0 ? error : "claude returned error";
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

        return Path.Combine(root, "claude");
    }

    private enum CompactTurnKind
    {
        Done,
        Cancelled,
        Timeout,
        Eof,
        StatusError,
        RuntimeError,
    }

    private readonly record struct CompactTurnResult(CompactTurnKind Kind, string Text);

    private sealed class ProcessState : IDisposable
    {
        private bool _disposed;

        public ProcessState(
            Process process,
            StreamReader stdout,
            Stream stdin,
            CancellationTokenSource stderrCts,
            string? stagedSystemPromptPath = null)
        {
            Process = process;
            Stdout = stdout;
            Stdin = stdin;
            StderrCts = stderrCts;
            StagedSystemPromptPath = stagedSystemPromptPath;
        }

        public Process Process { get; }

        public StreamReader Stdout { get; }

        public Stream Stdin { get; }

        public CancellationTokenSource StderrCts { get; }

        public string? StagedSystemPromptPath { get; }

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

            DeleteStagedPromptFile(StagedSystemPromptPath);
        }
    }
}
