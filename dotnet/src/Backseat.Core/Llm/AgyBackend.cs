using System.Diagnostics;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Llm;

/// <summary>
/// Persistent warm agy CLI session implementing ILlmBackend.
/// Mirrors Python game_copilot.llm.agy.AgyBackend.
/// </summary>
public sealed class AgyBackend : ILlmBackend
{
    private const int StderrTailLines = 40;
    private const int StderrLineMax = 500;
    private const int StderrTailInErrors = 5;
    private const double StaleShotAgeSeconds = 120.0;
    private const double CompactDrainTimeoutSeconds = 2.0;

    private readonly LlmConfig _cfg;
    private readonly IReadOnlyList<string>? _cmdOverride;
    private readonly string _workdir;
    private readonly int _streamLimit;
    private readonly IAgySessionSetup? _sessionSetup;
    private readonly Action<string>? _onRecycle;
    private readonly Action<Exception>? _onSetupError;
    private readonly IClock _clock;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _turnLock = new(1, 1);
    private readonly object _stateLock = new();
    private readonly object _stderrLock = new();
    private readonly Queue<string> _stderrTail = new();
    private AgyProcessState? _state;
    private GameProfile? _profile;
    private bool _systemSent;
    private double? _lastTurnAt;
    private bool _setupFailed;
    private bool _compactPending;
    private bool _compactHadOutput;
    private bool _disposed;

    public AgyBackend(
        LlmConfig cfg,
        ILogger? logger = null,
        IReadOnlyList<string>? cmdOverride = null,
        string? workdir = null,
        int streamLimit = AgyProtocol.DefaultStreamLimit,
        IAgySessionSetup? sessionSetup = null,
        Action<string>? onRecycle = null,
        Action<Exception>? onSetupError = null,
        IClock? clock = null)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        _cfg = cfg;
        _logger = logger ?? NullLogger.Instance;
        _cmdOverride = cmdOverride is null ? null : cmdOverride.ToList();
        _workdir = Path.GetFullPath(workdir ?? DefaultWorkdir());
        _streamLimit = Math.Max(1024, streamLimit);
        _sessionSetup = sessionSetup;
        _onRecycle = onRecycle;
        _onSetupError = onSetupError;
        _clock = clock ?? new SystemClock();
        Directory.CreateDirectory(_workdir);
    }

    public bool SupportsCompaction => true;

    public string Workdir => _workdir;

    public int TurnCount { get; private set; }

    public string? SessionId { get; private set; }

    public string? ConversationId { get; private set; }

    public int LastToolCallCount { get; private set; }

    public IReadOnlyDictionary<string, long>? LastUsage { get; private set; }

    public ContextUsageInfo? LastContextUsage { get; private set; }

    public bool SetupFailed => _setupFailed;

    public bool IsRunning
    {
        get
        {
            lock (_stateLock)
            {
                return _state is not null && !_state.IsExited;
            }
        }
    }

    public List<string> BuildCommand()
    {
        if (_cmdOverride is not null)
        {
            return [.. _cmdOverride];
        }

        return AgyCommand.Build(_cfg);
    }

    public async Task StartAsync(GameProfile profile, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        await _turnLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            SweepStaleImages();
            LastContextUsage = null;
            await TerminateProcessAsync().ConfigureAwait(false);
            _profile = profile;
            Spawn();
        }
        finally
        {
            _turnLock.Release();
        }
    }

    public Task ResetAsync(GameProfile profile, CancellationToken ct = default)
        => StartAsync(profile, ct);

    public async IAsyncEnumerable<string> AskStreamAsync(
        CopilotRequest request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_profile is null)
        {
            throw new InvalidOperationException("AgyBackend.start() must be awaited before ask_stream()");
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

            if (_compactPending && !await SettlePendingCompactAsync(ct).ConfigureAwait(false))
            {
                return new CompactResult("cancelled");
            }

            if (!IsRunning || TurnCount == 0)
            {
                return new CompactResult("skipped");
            }

            AgyProcessState? state;
            lock (_stateLock)
            {
                state = _state;
            }

            if (state is null)
            {
                return new CompactResult("skipped");
            }

            _compactHadOutput = false;
            CompactTurnResult turn = await RunCompactTurnAsync(
                state,
                requestText,
                ct,
                timeoutSeconds).ConfigureAwait(false);

            switch (turn.Kind)
            {
                case CompactTurnKind.Cancelled:
                    await TerminateProcessAsync().ConfigureAwait(false);
                    return new CompactResult("cancelled");
                case CompactTurnKind.Timeout:
                    // Keep the warm process and drain the unresolved reply on the
                    // next ask/compact so Retry still has the conversation context.
                    _compactPending = true;
                    return new CompactResult(
                        "failed",
                        WithStderr(FormattableString.Invariant(
                            $"agy compaction timed out after {timeoutSeconds.ToString(CultureInfo.InvariantCulture)}s")));
                case CompactTurnKind.Eof:
                    await TerminateProcessAsync().ConfigureAwait(false);
                    return new CompactResult(
                        "failed",
                        WithStderr("agy process closed stdout during compaction"));
                case CompactTurnKind.StatusError:
                    return new CompactResult("failed", turn.Text);
                case CompactTurnKind.RuntimeError:
                    if (state.IsExited)
                    {
                        await TerminateProcessAsync().ConfigureAwait(false);
                    }

                    return new CompactResult("failed", turn.Text);
                case CompactTurnKind.Done:
                    break;
                default:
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
            Spawn();

            if (!_cfg.CompactPrewarm || _profile is null || ct.IsCancellationRequested)
            {
                return new CompactResult("done", Prewarmed: false);
            }

            double prewarmTimeout = Math.Min(15.0, Math.Max(5.0, timeoutSeconds));
            string seedContent = BuildContent(
                new CopilotRequest(
                    AgyCommand.CompactPrewarmPrompt,
                    PttMode.Voice,
                    [],
                    [],
                    string.Empty),
                includeSystem: true,
                imagePaths: []);
            AgyProcessState? prewarmState;
            lock (_stateLock)
            {
                prewarmState = _state;
            }

            CompactTurnResult prewarm = prewarmState is null
                ? new CompactTurnResult(CompactTurnKind.RuntimeError, "agy process failed to start")
                : await RunCompactTurnAsync(prewarmState, seedContent, ct, prewarmTimeout).ConfigureAwait(false);

            if (prewarm.Kind == CompactTurnKind.Done)
            {
                _systemSent = true;
                TurnCount = 0;
                return new CompactResult("done", Prewarmed: true);
            }

            switch (prewarm.Kind)
            {
                case CompactTurnKind.Cancelled:
                    _logger.LogInformation("Compaction pre-warm cancelled; respawning clean session");
                    break;
                case CompactTurnKind.Timeout:
                    _logger.LogWarning(
                        "Compaction pre-warm timed out after {Timeout}s; respawning clean session",
                        prewarmTimeout);
                    break;
                case CompactTurnKind.Eof:
                    _logger.LogWarning("Compaction pre-warm closed stdout; respawning clean session");
                    break;
                case CompactTurnKind.StatusError:
                    _logger.LogWarning(
                        "Compaction pre-warm returned ERROR ({Error}); respawning clean session",
                        prewarm.Text);
                    break;
                default:
                    _logger.LogWarning(
                        "Compaction pre-warm failed ({Error}); respawning clean session",
                        prewarm.Text);
                    break;
            }

            await TerminateProcessAsync().ConfigureAwait(false);
            Spawn();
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

    public async Task CloseAsync()
    {
        // Deliberately lock-free: a turn wedged while holding the turn lock must
        // not be able to block shutdown.
        await TerminateProcessAsync().ConfigureAwait(false);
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

    /// <summary>
    /// Builds the agy process launch info. A hidden console is created with
    /// <c>STARTF_USESHOWWINDOW</c> + <c>SW_HIDE</c> (<see cref="ProcessWindowStyle.Hidden"/>
    /// with <c>CreateNoWindow = false</c>) so child console tools inherit the
    /// hidden console instead of each flashing a visible window.
    /// </summary>
    public static ProcessStartInfo CreateStartInfo(
        IReadOnlyList<string> command,
        string workingDirectory,
        IReadOnlyDictionary<string, string>? environmentOverrides = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Count == 0)
        {
            throw new ArgumentException("Command must contain at least a file name.", nameof(command));
        }

        var psi = new ProcessStartInfo
        {
            FileName = command[0],
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = false,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        for (int i = 1; i < command.Count; i++)
        {
            psi.ArgumentList.Add(command[i]);
        }

        if (environmentOverrides is not null)
        {
            foreach (KeyValuePair<string, string> entry in environmentOverrides)
            {
                psi.Environment[entry.Key] = entry.Value;
            }
        }

        return psi;
    }

    private static string DefaultWorkdir()
    {
        string? localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (!string.IsNullOrEmpty(localAppData))
        {
            return Path.Combine(localAppData, "game-copilot", "session_workdir");
        }

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(home))
        {
            home = Environment.GetEnvironmentVariable("HOME") ?? Directory.GetCurrentDirectory();
        }

        return Path.Combine(home, ".game-copilot", "session_workdir");
    }

    private void Spawn()
    {
        Directory.CreateDirectory(_workdir);
        List<string> cmd = BuildCommand();
        if (cmd.Count == 0)
        {
            throw new InvalidOperationException("Failed to launch agy (''): empty command");
        }

        cmd[0] = AgyBinaryResolver.Resolve(cmd[0]);
        string? sessionId = null;
        bool setupFailed = false;
        IReadOnlyDictionary<string, string>? extraEnv = null;

        if (_sessionSetup is not null && _profile is not null)
        {
            try
            {
                AgySpawnPlan plan = _sessionSetup.PrepareSpawn(_workdir, _profile);
                if (plan.ExtraArgs.Count > 0)
                {
                    cmd.AddRange(plan.ExtraArgs);
                }

                sessionId = plan.SessionId;
                if (plan.ExtraEnv.Count > 0)
                {
                    extraEnv = plan.ExtraEnv;
                }
            }
            catch (Exception ex)
            {
                setupFailed = true;
                _logger.LogError(ex, "Backseat session setup failed; spawning agy without memory tools");
                if (_onSetupError is not null)
                {
                    try
                    {
                        _onSetupError(ex);
                    }
                    catch (Exception callbackEx)
                    {
                        _logger.LogError(callbackEx, "on_setup_error callback failed");
                    }
                }
            }
        }

        _setupFailed = setupFailed;
        lock (_stateLock)
        {
            SessionId = sessionId;
        }

        ProcessStartInfo psi = CreateStartInfo(cmd, _workdir, extraEnv);

        Process? process = null;
        try
        {
            process = new Process { StartInfo = psi };
            if (!process.Start())
            {
                throw new InvalidOperationException("Process.Start returned false");
            }
        }
        catch (Exception ex)
        {
            process?.Dispose();
            throw new InvalidOperationException(
                $"Failed to launch agy ('{cmd[0]}'): {ex.Message}",
                ex);
        }

        var readerCts = new CancellationTokenSource();
        var channel = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = true,
        });
        var state = new AgyProcessState(process, readerCts, channel);
        lock (_stateLock)
        {
            _state = state;
        }

        TurnCount = 0;
        _systemSent = false;
        _lastTurnAt = null;
        ConversationId = null;
        _compactPending = false;
        _compactHadOutput = false;
        lock (_stderrLock)
        {
            _stderrTail.Clear();
        }

        state.StdoutTask = Task.Run(() => DrainStdoutAsync(state, readerCts.Token), CancellationToken.None);
        state.StderrTask = Task.Run(() => DrainStderrAsync(state, readerCts.Token), CancellationToken.None);
    }

    private async Task<AgyProcessState> EnsureProcessAsync()
    {
        AgyProcessState? state;
        lock (_stateLock)
        {
            state = _state;
        }

        if (state is null || state.IsExited)
        {
            if (state is not null)
            {
                _logger.LogInformation("agy subprocess exited; respawning warm session");
            }

            LastContextUsage = null;
            await TerminateProcessAsync().ConfigureAwait(false);
            Spawn();
            lock (_stateLock)
            {
                state = _state;
            }
        }

        if (state is null)
        {
            throw new InvalidOperationException("Failed to launch agy: process was not created");
        }

        return state;
    }

    private AgyProcessState? DetachState()
    {
        AgyProcessState? state;
        string? sessionId;
        lock (_stateLock)
        {
            state = _state;
            _state = null;
            _lastTurnAt = null;
            ConversationId = null;
            _compactPending = false;
            _compactHadOutput = false;
            sessionId = SessionId;
            SessionId = null;
        }

        if (sessionId is not null && _sessionSetup is not null)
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

        if (state is not null)
        {
            try
            {
                state.Stdin.Close();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                _logger.LogDebug(ex, "Closing agy stdin failed");
            }
        }

        return state;
    }

    private async Task TerminateProcessAsync()
    {
        AgyProcessState? state = DetachState();
        if (state is null)
        {
            return;
        }

        try
        {
            if (!state.IsExited)
            {
                try
                {
                    state.Process.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    _logger.LogDebug(ex, "agy terminate signal failed");
                }

                using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try
                {
                    await state.Process.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    _logger.LogWarning("agy subprocess did not exit after kill");
                }
                catch (InvalidOperationException)
                {
                }
            }

            state.CancelReaders();
            await ReapTaskAsync(state.StdoutTask).ConfigureAwait(false);
            await ReapTaskAsync(state.StderrTask).ConfigureAwait(false);
        }
        finally
        {
            state.Dispose();
        }
    }

    private async Task TryTerminateAsync()
    {
        try
        {
            await TerminateProcessAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "agy cleanup failed; killing synchronously");
            AgyProcessState? state = DetachState();
            if (state is null)
            {
                return;
            }

            try
            {
                state.CancelReaders();
                if (!state.IsExited)
                {
                    try
                    {
                        state.Process.Kill(entireProcessTree: true);
                    }
                    catch (Exception killEx) when (killEx is Win32Exception or InvalidOperationException or NotSupportedException)
                    {
                        _logger.LogDebug(killEx, "agy synchronous kill failed");
                    }
                }
            }
            finally
            {
                state.Dispose();
            }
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
            // Drain tasks are best-effort and must never fail shutdown.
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
        bool payloadAttempted = false;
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
                WriteImages(request.Images, imagePaths);

                string? recycleReason = NeedsRecycle();
                if (recycleReason is not null)
                {
                    LastContextUsage = null;
                    if (IsRunning)
                    {
                        _logger.LogInformation(
                            "Recycling warm agy session ({Reason}) to keep context fresh",
                            recycleReason);
                        await TerminateProcessAsync().ConfigureAwait(false);
                        if (_onRecycle is not null)
                        {
                            try
                            {
                                _onRecycle(recycleReason);
                            }
                            catch (Exception ex)
                            {
                                _logger.LogError(ex, "on_recycle callback failed");
                            }
                        }
                    }
                }

                AgyProcessState state = await EnsureProcessAsync().ConfigureAwait(false);
                if (_compactPending)
                {
                    if (!await SettlePendingCompactAsync(ct).ConfigureAwait(false))
                    {
                        return;
                    }

                    state = await EnsureProcessAsync().ConfigureAwait(false);
                }

                if (ct.IsCancellationRequested)
                {
                    return;
                }

                bool includeSystem = TurnCount == 0 && !_systemSent;
                string content = BuildContent(request, includeSystem, imagePaths);
                byte[] payload = Encoding.UTF8.GetBytes(AgyCommand.BuildUserPayload(content));
                if (ct.IsCancellationRequested)
                {
                    return;
                }

                payloadAttempted = true;
                TimeSpan turnTimeout = TimeSpan.FromSeconds(Math.Max(0, _cfg.TurnTimeoutSeconds));
                try
                {
                    await WritePayloadAsync(state, payload, ct, turnTimeout).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    throw new InvalidOperationException(WithStderr("agy stopped reading its input"));
                }

                if (includeSystem)
                {
                    _systemSent = true;
                }

                bool yielded = false;
                int toolCalls = 0;
                while (true)
                {
                    byte[]? raw;
                    try
                    {
                        raw = await ReadNextLineAsync(state, ct, turnTimeout).ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                        throw new InvalidOperationException(
                            WithStderr(FormattableString.Invariant(
                                $"agy turn timed out after {_cfg.TurnTimeoutSeconds}s")));
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        return;
                    }

                    if (raw is null)
                    {
                        await SettleStderrAsync().ConfigureAwait(false);
                        throw new InvalidOperationException(
                            WithStderr("agy process closed stdout before result event"));
                    }

                    string line = Encoding.UTF8.GetString(raw).Trim();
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
                        _logger.LogDebug("Ignoring non-JSON agy stdout line: {Line}", Truncate(line, 120));
                        continue;
                    }

                    using (doc)
                    {
                        JsonElement root = doc.RootElement;
                        if (root.ValueKind != JsonValueKind.Object)
                        {
                            continue;
                        }

                        string? eventName = GetString(root, "event");
                        if (eventName == "init")
                        {
                            ConversationId = GetString(root, "conversation_id");
                        }
                        else if (eventName == "step_update")
                        {
                            if (TryGetObject(root, "step_update", out JsonElement su))
                            {
                                string? stepType = GetString(su, "step_type");
                                if (stepType == "agent_response")
                                {
                                    string? delta = GetString(su, "text_delta");
                                    if (!string.IsNullOrEmpty(delta))
                                    {
                                        yielded = true;
                                        writer.TryWrite(delta);
                                    }
                                }
                                else if (stepType == "tool")
                                {
                                    string? toolState = su.TryGetProperty("state", out JsonElement suState)
                                        ? GetStringValue(suState)
                                        : root.TryGetProperty("state", out JsonElement rootState)
                                            ? GetStringValue(rootState)
                                            : null;
                                    if (toolState == "ACTIVE")
                                    {
                                        toolCalls++;
                                    }
                                }
                            }
                        }
                        else if (eventName == "result")
                        {
                            JsonElement res = TryGetObject(root, "result", out JsonElement resultElement)
                                ? resultElement
                                : default;
                            TurnCount++;
                            _lastTurnAt = _clock.MonotonicSeconds;
                            LastToolCallCount = toolCalls;
                            if (res.ValueKind == JsonValueKind.Object
                                && res.TryGetProperty("usage", out JsonElement usage)
                                && usage.ValueKind == JsonValueKind.Object)
                            {
                                var captured = new Dictionary<string, long>(StringComparer.Ordinal);
                                foreach (JsonProperty property in usage.EnumerateObject())
                                {
                                    if (property.Value.ValueKind == JsonValueKind.Number
                                        && property.Value.TryGetDouble(out double numeric))
                                    {
                                        captured[property.Name] = (long)numeric;
                                    }
                                }

                                LastUsage = captured;
                            }

                            string usageLog = LastUsage is null
                                ? "None"
                                : string.Join(", ", LastUsage.Select(pair => $"{pair.Key}={pair.Value}"));
                            _logger.LogInformation(
                                "agy turn {Turn} completed (session={Session}, tool_calls={Tools}, usage={Usage})",
                                TurnCount,
                                SessionId,
                                toolCalls,
                                usageLog);
                            completed = true;
                            ContextUsageInfo? contextUsage =
                                AgyContextUsage.FromResult(res, _cfg.Model);
                            if (contextUsage is not null)
                            {
                                LastContextUsage = contextUsage;
                            }

                            string status = GetString(res, "status") ?? string.Empty;
                            if (status == "ERROR")
                            {
                                string error = GetString(res, "error") ?? string.Empty;
                                if (error.Length == 0)
                                {
                                    error = "agy returned ERROR";
                                }

                                throw new InvalidOperationException(error);
                            }

                            if (!yielded)
                            {
                                string? response = GetString(res, "response");
                                if (!string.IsNullOrEmpty(response))
                                {
                                    writer.TryWrite(response);
                                }
                            }

                            break;
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Mid-turn cancellation: end the stream without yielding more.
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                bool shouldTerminate = !completed
                    && (failure is not null || (payloadAttempted && ct.IsCancellationRequested));
                if (shouldTerminate)
                {
                    LastContextUsage = null;
                    await TryTerminateAsync().ConfigureAwait(false);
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

    private string? NeedsRecycle()
    {
        if (_cfg.MaxTurns > 0 && TurnCount >= _cfg.MaxTurns)
        {
            return FormattableString.Invariant($"reached max_turns={_cfg.MaxTurns}");
        }

        if (_cfg.IdleResetSeconds > 0
            && _lastTurnAt is double lastTurnAt
            && (_clock.MonotonicSeconds - lastTurnAt) >= _cfg.IdleResetSeconds)
        {
            return FormattableString.Invariant($"idle for >= {_cfg.IdleResetSeconds}s");
        }

        return null;
    }

    private string BuildContent(
        CopilotRequest req,
        bool includeSystem,
        IReadOnlyList<string> imagePaths)
    {
        var parts = new List<string>();
        if (includeSystem && _profile is not null)
        {
            var systemParts = new List<string>
            {
                _profile.EffectiveSystemPrompt(_logger),
            };
            if (_sessionSetup is not null && !_setupFailed)
            {
                try
                {
                    systemParts.AddRange(_sessionSetup.SystemPromptParts(_profile));
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Could not render Backseat memory prompt parts");
                }
            }

            string systemPrompt = string.Join(
                "\n\n",
                systemParts.Where(part => !string.IsNullOrEmpty(part)));
            parts.Add($"[SYSTEM INSTRUCTIONS]\n{systemPrompt}\n[/SYSTEM INSTRUCTIONS]\n");
        }

        if (imagePaths.Count > 0)
        {
            string lines = string.Join("\n", imagePaths.Select(path => $"- {path}"));
            parts.Add(
                "Inspect the screenshot file(s) using read_file before answering:\n"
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
                // Still open by a dying agy on Windows; start() sweeps it later.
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

    private async Task SettleStderrAsync()
    {
        Task stderrTask;
        lock (_stateLock)
        {
            stderrTask = _state?.StderrTask ?? Task.CompletedTask;
        }

        if (stderrTask.IsCompleted)
        {
            return;
        }

        await Task.WhenAny(stderrTask, Task.Delay(TimeSpan.FromMilliseconds(500))).ConfigureAwait(false);
    }

    private async Task<bool> SettlePendingCompactAsync(CancellationToken ct)
    {
        if (!_compactPending)
        {
            return true;
        }

        _compactPending = false;
        bool timedOutHadOutput = _compactHadOutput;
        _compactHadOutput = false;
        AgyProcessState? state;
        lock (_stateLock)
        {
            state = _state;
        }

        if (state is null || state.IsExited)
        {
            await TerminateProcessAsync().ConfigureAwait(false);
            return true;
        }

        (string status, bool sawOutput) = await DrainPendingCompactAsync(state, ct).ConfigureAwait(false);
        if (status == "cancelled")
        {
            await TerminateProcessAsync().ConfigureAwait(false);
            return false;
        }

        if (status == "drained")
        {
            return true;
        }

        if (status is "eof" or "error" || (status == "timeout" && (sawOutput || timedOutHadOutput)))
        {
            _logger.LogWarning("Respawning clean agy session after unresolved compaction timeout");
            await TerminateProcessAsync().ConfigureAwait(false);
        }

        return true;
    }

    private async Task<(string Status, bool SawOutput)> DrainPendingCompactAsync(
        AgyProcessState state,
        CancellationToken ct)
    {
        double deadline = _clock.MonotonicSeconds + CompactDrainTimeoutSeconds;
        bool sawOutput = false;
        while (true)
        {
            double remaining = deadline - _clock.MonotonicSeconds;
            if (remaining <= 0)
            {
                return ("timeout", sawOutput);
            }

            byte[]? raw;
            try
            {
                raw = await ReadNextLineAsync(state, ct, TimeSpan.FromSeconds(remaining)).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return ("cancelled", sawOutput);
            }
            catch (TimeoutException)
            {
                return ("timeout", sawOutput);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                return ("error", sawOutput);
            }

            if (raw is null)
            {
                return ("eof", sawOutput);
            }

            sawOutput = true;
            string line = Encoding.UTF8.GetString(raw).Trim();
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

                string? eventName = GetString(root, "event");
                if (eventName == "init")
                {
                    ConversationId = GetString(root, "conversation_id");
                }
                else if (eventName == "result")
                {
                    return ("drained", sawOutput);
                }
            }
            catch (JsonException)
            {
                continue;
            }
        }
    }

    private async Task<CompactTurnResult> RunCompactTurnAsync(
        AgyProcessState state,
        string content,
        CancellationToken ct,
        double timeoutSeconds)
    {
        double deadline = _clock.MonotonicSeconds + timeoutSeconds;
        byte[] payload = Encoding.UTF8.GetBytes(AgyCommand.BuildUserPayload(content));
        double remaining = deadline - _clock.MonotonicSeconds;
        if (remaining <= 0)
        {
            return new CompactTurnResult(CompactTurnKind.Timeout, string.Empty);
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
            return new CompactTurnResult(CompactTurnKind.Timeout, string.Empty);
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
        bool yielded = false;
        while (true)
        {
            remaining = deadline - _clock.MonotonicSeconds;
            if (remaining <= 0)
            {
                return new CompactTurnResult(CompactTurnKind.Timeout, string.Empty);
            }

            byte[]? raw;
            try
            {
                raw = await ReadNextLineAsync(state, ct, TimeSpan.FromSeconds(remaining)).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return new CompactTurnResult(CompactTurnKind.Cancelled, string.Empty);
            }
            catch (TimeoutException)
            {
                return new CompactTurnResult(CompactTurnKind.Timeout, string.Empty);
            }
            catch (Exception ex)
            {
                return new CompactTurnResult(CompactTurnKind.RuntimeError, ex.Message);
            }

            if (raw is null)
            {
                return new CompactTurnResult(CompactTurnKind.Eof, string.Empty);
            }

            string line = Encoding.UTF8.GetString(raw).Trim();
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

                string? eventName = GetString(root, "event");
                if (eventName == "init")
                {
                    ConversationId = GetString(root, "conversation_id");
                }
                else if (eventName == "step_update")
                {
                    _compactHadOutput = true;
                    if (TryGetObject(root, "step_update", out JsonElement su)
                        && GetString(su, "step_type") == "agent_response")
                    {
                        string? delta = GetString(su, "text_delta");
                        if (!string.IsNullOrEmpty(delta))
                        {
                            yielded = true;
                            chunks.Add(delta);
                        }
                    }
                }
                else if (eventName == "result")
                {
                    JsonElement res = TryGetObject(root, "result", out JsonElement resultElement)
                        ? resultElement
                        : default;
                    if (res.ValueKind == JsonValueKind.Object && GetString(res, "status") == "ERROR")
                    {
                        string error = GetString(res, "error") ?? string.Empty;
                        if (error.Length == 0)
                        {
                            error = "agy returned ERROR";
                        }

                        return new CompactTurnResult(CompactTurnKind.StatusError, error);
                    }

                    if (yielded)
                    {
                        return new CompactTurnResult(CompactTurnKind.Done, string.Concat(chunks));
                    }

                    string? response = res.ValueKind == JsonValueKind.Object
                        ? GetString(res, "response")
                        : null;
                    return new CompactTurnResult(CompactTurnKind.Done, response ?? string.Empty);
                }
            }
            catch (JsonException)
            {
                _logger.LogDebug("Ignoring non-JSON agy stdout line: {Line}", Truncate(line, 120));
            }
        }
    }

    private async Task DrainStdoutAsync(AgyProcessState state, CancellationToken ct)
    {
        ChannelWriter<byte[]> writer = state.StdoutLines.Writer;
        try
        {
            byte[] buffer = new byte[Math.Min(_streamLimit, 65536)];
            var pending = new List<byte>();
            while (true)
            {
                int read = await state.Stdout.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                int start = 0;
                for (int i = 0; i < read; i++)
                {
                    if (buffer[i] != (byte)'\n')
                    {
                        continue;
                    }

                    if (pending.Count == 0)
                    {
                        writer.TryWrite(buffer.AsSpan(start, i - start).ToArray());
                    }
                    else
                    {
                        for (int j = start; j < i; j++)
                        {
                            pending.Add(buffer[j]);
                        }

                        writer.TryWrite(pending.ToArray());
                        pending.Clear();
                    }

                    start = i + 1;
                }

                for (int j = start; j < read; j++)
                {
                    pending.Add(buffer[j]);
                }
            }

            if (pending.Count > 0)
            {
                writer.TryWrite(pending.ToArray());
            }

            writer.TryComplete();
        }
        catch (OperationCanceledException)
        {
            writer.TryComplete();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            writer.TryComplete(ex);
        }
    }

    private async Task DrainStderrAsync(AgyProcessState state, CancellationToken ct)
    {
        try
        {
            byte[] buffer = new byte[Math.Min(_streamLimit, 65536)];
            var pending = new List<byte>();
            while (true)
            {
                int read = await state.Stderr.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                int start = 0;
                for (int i = 0; i < read; i++)
                {
                    if (buffer[i] != (byte)'\n')
                    {
                        continue;
                    }

                    for (int j = start; j < i; j++)
                    {
                        pending.Add(buffer[j]);
                    }

                    RecordStderrLine(pending.ToArray());
                    pending.Clear();
                    start = i + 1;
                }

                for (int j = start; j < read; j++)
                {
                    pending.Add(buffer[j]);
                }

                if (pending.Count > StderrLineMax)
                {
                    RecordStderrLine(pending.ToArray());
                    pending.Clear();
                }
            }

            if (pending.Count > 0)
            {
                RecordStderrLine(pending.ToArray());
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _logger.LogDebug(ex, "agy stderr drain stopped");
        }
    }

    private void RecordStderrLine(byte[] raw)
    {
        string text = Encoding.UTF8.GetString(raw).Trim();
        if (text.Length == 0)
        {
            return;
        }

        if (text.Length > StderrLineMax)
        {
            text = text[..StderrLineMax];
        }

        lock (_stderrLock)
        {
            _stderrTail.Enqueue(text);
            while (_stderrTail.Count > StderrTailLines)
            {
                _stderrTail.Dequeue();
            }
        }

        _logger.LogDebug("agy stderr: {Line}", text);
    }

    private string WithStderr(string message)
    {
        List<string> tail;
        lock (_stderrLock)
        {
            tail = _stderrTail.Skip(Math.Max(0, _stderrTail.Count - StderrTailInErrors)).ToList();
        }

        if (tail.Count == 0)
        {
            return message;
        }

        return $"{message}; agy stderr: " + string.Join(" | ", tail);
    }

    private async Task WritePayloadAsync(
        AgyProcessState state,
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
            await SettleStderrAsync().ConfigureAwait(false);
            throw new IOException(
                WithStderr($"Failed to write to agy input pipe: {ex.Message}"),
                ex);
        }
    }

    private static async Task<byte[]?> ReadNextLineAsync(
        AgyProcessState state,
        CancellationToken ct,
        TimeSpan timeout)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeout <= TimeSpan.Zero ? TimeSpan.Zero : timeout);
        try
        {
            ChannelReader<byte[]> reader = state.StdoutLines.Reader;
            while (true)
            {
                if (reader.TryRead(out byte[]? line))
                {
                    return line;
                }

                bool hasMore = await reader.WaitToReadAsync(linked.Token).ConfigureAwait(false);
                if (!hasMore)
                {
                    return null;
                }

                if (reader.TryRead(out line))
                {
                    return line;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException();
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
            && element.TryGetProperty(property, out JsonElement value))
        {
            return GetStringValue(value);
        }

        return null;
    }

    private static string? GetStringValue(JsonElement element)
        => element.ValueKind == JsonValueKind.String ? element.GetString() : null;

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];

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

    private sealed class AgyProcessState : IDisposable
    {
        private bool _disposed;

        public AgyProcessState(Process process, CancellationTokenSource readerCts, Channel<byte[]> stdoutLines)
        {
            Process = process;
            ReaderCts = readerCts;
            StdoutLines = stdoutLines;
            Stdin = process.StandardInput.BaseStream;
            Stdout = process.StandardOutput.BaseStream;
            Stderr = process.StandardError.BaseStream;
        }

        public Process Process { get; }

        public CancellationTokenSource ReaderCts { get; }

        public Channel<byte[]> StdoutLines { get; }

        public Stream Stdin { get; }

        public Stream Stdout { get; }

        public Stream Stderr { get; }

        public Task StdoutTask { get; set; } = Task.CompletedTask;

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

        public void CancelReaders()
        {
            try
            {
                ReaderCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Process.Dispose();
            ReaderCts.Dispose();
        }
    }
}
