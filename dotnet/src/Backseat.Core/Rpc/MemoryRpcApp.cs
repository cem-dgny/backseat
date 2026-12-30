using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Rpc;

/// <summary>
/// Headless loopback memory RPC app mirroring Python memory/rpc.py.
/// </summary>
public sealed class MemoryRpcApp
{
    public const string ToolStepLabel = "Updating character memory";
    public const string SoulToolStepLabel = "Updating Soul preferences";
    public const string SessionHeader = "X-Backseat-Session-Id";

    private const string TokenHeader = "X-Backseat-Mem-Token";

    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly Regex HostHeaderRegex = new(
        @"\A(?:127\.0\.0\.1|localhost|testserver)(?::\d+)?\z|\A\[::1\](?::\d+)?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex OriginHeaderRegex = new(
        @"\Ahttp://(?:127\.0\.0\.1|localhost)(?::\d+)?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly IMemoryService? _memory;
    private readonly AppConfig _cfg;
    private readonly string _token;
    private readonly Func<string, Task<string>>? _onCompact;
    private readonly IMemoryRpcEventBus? _bus;
    private readonly ILogger _logger;
    private readonly MemoryMcpHandler _mcp;
    private readonly SoulStore? _soulStore;

    public MemoryRpcApp(
        IMemoryService? memory,
        AppConfig cfg,
        string memToken,
        Func<string, Task<string>>? onCompact = null,
        IMemoryRpcEventBus? bus = null,
        ILogger? logger = null,
        SoulStore? soulStore = null)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        _memory = memory;
        _cfg = cfg;
        _token = memToken ?? "";
        _onCompact = onCompact;
        _bus = bus;
        _logger = logger ?? NullLogger.Instance;
        _soulStore = soulStore;
        _mcp = new MemoryMcpHandler(this, _logger);
    }

    public string Token => _token;

    internal SoulStore? SoulStore => _soulStore;

    internal AppConfig Config => _cfg;

    internal Func<string, Task<string>>? OnCompact => _onCompact;

    internal IMemoryRpcEventBus? EventBus => _bus;

    internal IMemoryService RequireMcpMemory() => RequireMemory();

    internal void RequireMcpMemoryEnabled() => RequireEnabled();

    internal (string Profile, string SessionId) ResolveMcpSession(IMemoryService memory, RpcRequest request)
    {
        string? sessionRaw = request.HeaderOrNull(SessionHeader);
        (string profile, string sessionId) = AgentProfile(memory, sessionRaw);
        string? requestedProfile = request.QueryParam("profile");
        if (!string.IsNullOrEmpty(requestedProfile)
            && !string.Equals(requestedProfile.Trim(), profile, StringComparison.Ordinal))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ProfileMismatch,
                $"Session is bound to profile '{profile}', not '{requestedProfile}'",
                "Use the session's bound profile or omit profile.");
        }

        return (profile, sessionId);
    }

    public LoopbackHttpServer CreateServer(ILogger? logger = null) =>
        new(HandleAsync, logger ?? _logger);

    public async Task<RpcResponse> HandleAsync(RpcRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            ValidateLoopbackHeaders(request);
        }
        catch (MemoryOpError error)
        {
            return ErrorResponse(error);
        }

        if (!IsAuthorized(request))
        {
            return ErrorResponse(
                new MemoryOpError(
                    MemoryErrorCodes.Unauthorized,
                    "Unauthorized",
                    "Provide the X-Backseat-Mem-Token from the session shim."));
        }

        string method = request.Method;
        string path = request.Path;
        try
        {
            switch (method, path)
            {
                case ("GET", "/api/memory"):
                case ("GET", "/rpc/memory/show"):
                    return RunSync("Memory could not be read", () => GetMemory(request));

                case ("POST", "/api/memory/ops"):
                case ("POST", "/rpc/memory/apply"):
                    return RunSync("Memory update failed", () => PostMemoryOps(request));

                case ("POST", "/api/memory/undo"):
                case ("POST", "/rpc/memory/undo"):
                    return RunSync("Memory undo failed", () => PostMemoryUndo(request));

                case ("GET", "/api/memory/history"):
                case ("GET", "/rpc/memory/history"):
                    return RunSync("Memory history could not be read", () => GetMemoryHistory(request));

                case ("POST", "/api/session/compact"):
                case ("POST", "/rpc/memory/compact"):
                    return await RunAsync("Compaction request failed", () => PostSessionCompactAsync(request)).ConfigureAwait(false);

                case ("POST", "/rpc/memory/validate"):
                    return RunSync("Ops payload could not be validated", () => PostMemoryValidate(request));

                case ("GET", "/api/session/handoff"):
                case ("GET", "/rpc/memory/handoff"):
                    return RunSync("Handoff could not be read", () => GetHandoff(request));

                case ("DELETE", "/api/session/handoff"):
                case ("DELETE", "/rpc/memory/handoff"):
                    return RunSync("Handoff could not be cleared", () => DeleteHandoff(request));

                case ("GET", "/api/memory/files"):
                    return RunSync("Memory files could not be read", () => GetMemoryFiles(request));

                case ("GET", "/api/memory/file"):
                    return RunSync("Memory file could not be read", () => GetMemoryFile(request));

                case ("GET", "/api/memory/search"):
                    return RunSync("Memory search failed", () => SearchMemory(request));

                case ("GET", "/api/soul"):
                    return RunSync("Soul could not be read", () => GetSoul(request));

                case ("POST", "/api/soul"):
                    return RunSync("Soul update failed", () => PostSoul(request));

                case ("POST", "/api/soul/undo"):
                    return RunSync("Soul undo failed", () => PostSoulUndo(request));

                case ("POST", MemoryMcpHandler.EndpointPath):
                    return await RunAsync("MCP request failed", () => _mcp.HandleAsync(request, ct))
                        .ConfigureAwait(false);

                default:
                    return NotFoundOrMethodNotAllowed(method, path);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (MemoryOpError error)
        {
            return ErrorResponse(error);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled memory RPC error for {Method} {Path}", method, path);
            return ErrorResponse(
                new MemoryOpError(
                    MemoryErrorCodes.InternalError,
                    "Memory request failed",
                    "Check the Backseat logs for details."));
        }
    }

    private RpcResponse RunSync(string internalMessage, Func<RpcResponse> action)
    {
        try
        {
            return action();
        }
        catch (MemoryOpError error)
        {
            return ErrorResponse(error);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Memory RPC route failed");
            return ErrorResponse(
                new MemoryOpError(
                    MemoryErrorCodes.InternalError,
                    internalMessage,
                    "Check the Backseat logs for details."));
        }
    }

    private async Task<RpcResponse> RunAsync(string internalMessage, Func<Task<RpcResponse>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (MemoryOpError error)
        {
            return ErrorResponse(error);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Memory RPC route failed");
            return ErrorResponse(
                new MemoryOpError(
                    MemoryErrorCodes.InternalError,
                    internalMessage,
                    "Check the Backseat logs for details."));
        }
    }

    private static RpcResponse ErrorResponse(MemoryOpError error) =>
        RpcResponse.Json(error.HttpStatus, MemoryJson.ErrorPayload(error, includeDetailsWhenNull: true));

    private static RpcResponse NotFoundOrMethodNotAllowed(string method, string path)
    {
        bool pathKnown = path is "/api/memory" or "/rpc/memory/show"
            or "/api/memory/ops" or "/rpc/memory/apply"
            or "/api/memory/undo" or "/rpc/memory/undo"
            or "/api/memory/history" or "/rpc/memory/history"
            or "/api/session/compact" or "/rpc/memory/compact"
            or "/rpc/memory/validate"
            or "/api/session/handoff" or "/rpc/memory/handoff"
            or "/api/memory/files" or "/api/memory/file" or "/api/memory/search"
            or "/api/soul" or "/api/soul/undo"
            or MemoryMcpHandler.EndpointPath;
        int status = pathKnown ? 405 : 404;
        var error = new MemoryOpError(
            MemoryErrorCodes.NotApplicable,
            pathKnown ? "Method not allowed" : "Not found",
            "");
        RpcResponse response = ErrorResponse(error);
        return RpcResponse.Json(status, response.Body);
    }

    private static void ValidateLoopbackHeaders(RpcRequest request)
    {
        if (!request.TryGetHeader("Host", out string host) || host.Length == 0)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.Forbidden,
                "Host header must be a loopback address",
                "Connect to Backseat through 127.0.0.1, localhost, or [::1].");
        }

        string trimmedHost = host.Trim();
        if (trimmedHost.Length == 0 || !HostHeaderRegex.IsMatch(trimmedHost))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.Forbidden,
                "Host header must be a loopback address",
                "Connect to Backseat through 127.0.0.1, localhost, or [::1].");
        }

        if (request.TryGetHeader("Origin", out string origin))
        {
            string trimmedOrigin = origin.Trim();
            if (!OriginHeaderRegex.IsMatch(trimmedOrigin))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.Forbidden,
                    "Origin header must be a loopback http origin",
                    "Open Backseat from http://127.0.0.1 or http://localhost.");
            }
        }
    }

    private bool IsAuthorized(RpcRequest request)
    {
        string? supplied = null;
        if (request.HeaderOrNull(TokenHeader) is string tokenHeader && tokenHeader.Length > 0)
        {
            supplied = tokenHeader;
        }
        else if (request.HeaderOrNull("Authorization") is string authorization
                 && authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            supplied = authorization["Bearer ".Length..].Trim();
        }

        return MemoryRpcToken.Matches(_token, supplied);
    }

    private void RequireEnabled()
    {
        if (!_cfg.Memory.Enabled)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.NotApplicable,
                "Memory is disabled",
                "Enable memory in config.toml or Settings, then retry.");
        }
    }

    private IMemoryService RequireMemory()
    {
        if (_memory is null)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.NotApplicable,
                "Memory service is not available",
                "Enable memory in config.toml or restart Backseat.");
        }

        return _memory;
    }

    private RpcResponse GetMemory(RpcRequest request)
    {
        RequireEnabled();
        IMemoryService memory = RequireMemory();
        string profile = ResolveReadProfile(memory, request);
        MemoryView view = memory.View(profile);
        IReadOnlyList<GearSlotInfo> slots = memory.GearSlots(profile);
        HandoffInfo? handoff = memory.GetHandoff(profile);
        string gearFile = _cfg.Profiles.TryGetValue(profile, out GameProfile? profileCfg)
            ? profileCfg.GearFile
            : "";
        var content = new JsonObject
        {
            ["memory"] = MemoryJson.ViewJson(view),
            ["gear"] = new JsonObject
            {
                ["slots"] = MemoryJson.GearSlotsJson(slots),
                ["gear_file"] = gearFile,
            },
            ["handoff"] = MemoryJson.HandoffJson(handoff),
        };

        string? rawFlag = request.QueryParam("raw");
        if (rawFlag is not null && !IsFalsyRawFlag(rawFlag))
        {
            content["raw"] = new JsonObject
            {
                ["gear"] = SafeReadText(profileCfg?.GearFile ?? ""),
                ["character"] = SafeReadText(profileCfg?.CharacterFile ?? ""),
                ["handoff"] = SafeReadText(profileCfg?.HandoffFile ?? ""),
            };
        }

        return RpcResponse.Json(200, content);
    }

    private RpcResponse PostMemoryOps(RpcRequest request)
    {
        RequireEnabled();
        IMemoryService memory = RequireMemory();
        JsonObject payload = ReadJsonObject(request, allowEmpty: false);
        string? sessionRaw = ResolveBodySessionId(request, payload);
        (string profile, string sessionId) = AgentProfile(memory, sessionRaw);
        OpsRequest opsRequest = ParseOpsRequest(payload);
        string? turnId = _bus?.ActiveTurnId();
        if (!string.IsNullOrEmpty(turnId))
        {
            _bus!.EmitToolStep(turnId, ToolStepLabel, done: false);
        }

        try
        {
            ApplyResult result = memory.Apply(profile, opsRequest, MemoryOrigin.Agent, sessionId);
            return RpcResponse.Json(200, MemoryJson.ApplyResultJson(result, richChanges: true));
        }
        finally
        {
            if (!string.IsNullOrEmpty(turnId))
            {
                _bus?.EmitToolStep(turnId, ToolStepLabel, done: true);
            }
        }
    }

    private RpcResponse PostMemoryUndo(RpcRequest request)
    {
        RequireEnabled();
        IMemoryService memory = RequireMemory();
        JsonObject payload = ReadJsonObject(request, allowEmpty: true);
        int? rev = null;
        if (payload.TryGetPropertyValue("rev", out JsonNode? revNode) && revNode is not null)
        {
            if (!TryGetInt(revNode, out int parsedRev))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    "rev must be an integer",
                    "Pass the revision number to undo.");
            }

            rev = parsedRev;
        }

        string? sessionRaw = ResolveBodySessionId(request, payload);
        (string profile, _) = AgentProfile(memory, sessionRaw);
        ApplyResult result = memory.Undo(profile, rev, MemoryOrigin.Agent);
        return RpcResponse.Json(200, MemoryJson.ApplyResultJson(result, richChanges: true));
    }

    private RpcResponse GetMemoryHistory(RpcRequest request)
    {
        RequireEnabled();
        IMemoryService memory = RequireMemory();
        string profile = ResolveReadProfile(memory, request);
        int limit = 20;
        string? limitRaw = request.QueryParam("limit");
        if (!string.IsNullOrEmpty(limitRaw))
        {
            if (!int.TryParse(limitRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out limit))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    "limit must be an integer",
                    "Pass a limit between 1 and 100.");
            }

            if (limit < 1)
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    "limit must be at least 1",
                    "Pass a limit between 1 and 100.");
            }

            limit = Math.Min(limit, 100);
        }

        IReadOnlyList<MemoryHistoryEntry> entries = memory.History(profile, limit);
        return RpcResponse.Json(
            200,
            new JsonObject { ["entries"] = MemoryJson.HistoryEntriesJson(entries) });
    }

    private RpcResponse PostMemoryValidate(RpcRequest request)
    {
        JsonObject payload = ReadJsonObject(request, allowEmpty: false);
        string profile = ResolveValidateProfile(request, payload);
        string schemaKey = _cfg.Profiles.TryGetValue(profile, out GameProfile? profileCfg)
            ? profileCfg.MemorySchema
            : (string.Equals(profile, "poe2", StringComparison.Ordinal) ? "poe2" : "generic");

        var validatePayload = new JsonObject();
        foreach (KeyValuePair<string, JsonNode?> pair in payload)
        {
            if (string.Equals(pair.Key, "profile", StringComparison.OrdinalIgnoreCase)
                || string.Equals(pair.Key, "session_id", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            validatePayload[pair.Key] = pair.Value?.DeepClone();
        }

        IReadOnlyList<JsonObject> validated;
        try
        {
            validated = MemSchema.ValidateOpsPayload(validatePayload, schemaKey);
        }
        catch (MemoryOpError error) when (string.IsNullOrEmpty(error.Hint))
        {
            throw new MemoryOpError(
                error.Code,
                error.Message,
                "Fix the ops JSON once and retry.",
                error.Details);
        }

        return RpcResponse.Json(
            200,
            new JsonObject
            {
                ["ok"] = true,
                ["valid"] = true,
                ["profile"] = profile,
                ["ops"] = validated.Count,
            });
    }

    private async Task<RpcResponse> PostSessionCompactAsync(RpcRequest request)
    {
        JsonObject payload = ReadJsonObject(request, allowEmpty: true);
        string when = "now";
        if (payload.TryGetPropertyValue("when", out JsonNode? whenNode))
        {
            if (whenNode is not JsonValue whenValue
                || !whenValue.TryGetValue<string>(out string? parsedWhen)
                || parsedWhen is not ("now" or "after_turn"))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    "when must be 'now' or 'after_turn'",
                    "Send {\"when\": \"now\"} or {\"when\": \"after_turn\"}.");
            }

            when = parsedWhen;
        }

        if (!_cfg.Memory.Enabled || _onCompact is null)
        {
            return RpcResponse.Json(
                200,
                new JsonObject
                {
                    ["ok"] = true,
                    ["status"] = "skipped",
                    ["reason"] = "disabled",
                });
        }

        string? result;
        try
        {
            result = await _onCompact(when).ConfigureAwait(false);
        }
        catch (MemoryOpError error) when (string.Equals(error.Code, MemoryErrorCodes.Busy, StringComparison.Ordinal))
        {
            return BusyResponse(error.Message);
        }

        return CompactResultResponse(result, when);
    }

    private static RpcResponse CompactResultResponse(string? result, string when)
    {
        if (string.Equals(result, "busy", StringComparison.Ordinal))
        {
            return BusyResponse("Compaction is already running");
        }

        if (result is "started" or "scheduled")
        {
            return RpcResponse.Json(
                202,
                new JsonObject
                {
                    ["ok"] = true,
                    ["status"] = result,
                });
        }

        if (string.Equals(result, "skipped", StringComparison.Ordinal))
        {
            return RpcResponse.Json(
                200,
                new JsonObject
                {
                    ["ok"] = true,
                    ["status"] = "skipped",
                    ["reason"] = "nothing_to_compact",
                });
        }

        string status = string.Equals(when, "now", StringComparison.Ordinal) ? "started" : "scheduled";
        return RpcResponse.Json(
            202,
            new JsonObject
            {
                ["ok"] = true,
                ["status"] = status,
            });
    }

    private static RpcResponse BusyResponse(string message) =>
        RpcResponse.Json(
            409,
            new JsonObject
            {
                ["ok"] = false,
                ["code"] = MemoryErrorCodes.Busy,
                ["message"] = string.IsNullOrEmpty(message) ? "Compaction is already running" : message,
            });

    private RpcResponse GetHandoff(RpcRequest request)
    {
        RequireEnabled();
        IMemoryService memory = RequireMemory();
        string profile = ResolveHandoffProfile(request);
        HandoffInfo? handoff = memory.GetHandoff(profile);
        return RpcResponse.Json(200, MemoryJson.HandoffJson(handoff));
    }

    private RpcResponse DeleteHandoff(RpcRequest request)
    {
        RequireEnabled();
        IMemoryService memory = RequireMemory();
        string profile = ResolveHandoffProfile(request);
        ApplyResult? result = memory.ClearHandoff(profile, MemoryOrigin.Agent);
        int rev = result?.Rev ?? 0;
        return RpcResponse.Json(
            200,
            new JsonObject
            {
                ["ok"] = true,
                ["rev"] = rev,
            });
    }

    private RpcResponse GetMemoryFiles(RpcRequest request)
    {
        RequireEnabled();
        IMemoryService memory = RequireMemory();
        string profile = ResolveReadProfile(memory, request);
        IReadOnlyList<MemoryFileEntry> files = memory.ListMemoryFiles(profile);
        return RpcResponse.Json(
            200,
            new JsonObject
            {
                ["ok"] = true,
                ["profile"] = profile,
                ["files"] = MemoryJson.MemoryFilesJson(files),
            });
    }

    private RpcResponse GetMemoryFile(RpcRequest request)
    {
        RequireEnabled();
        IMemoryService memory = RequireMemory();
        string profile = ResolveReadProfile(memory, request);
        string? targetRaw = request.QueryParam("target");
        if (string.IsNullOrWhiteSpace(targetRaw))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                "target is required",
                "Pass target=MEMORY.md, a topic slug, or journal/YYYY-MM.");
        }

        string target = targetRaw.Trim();
        string content = memory.ReadMemoryFile(profile, target);
        return RpcResponse.Json(
            200,
            new JsonObject
            {
                ["ok"] = true,
                ["profile"] = profile,
                ["target"] = target,
                ["content"] = content,
            });
    }

    private RpcResponse SearchMemory(RpcRequest request)
    {
        RequireEnabled();
        IMemoryService memory = RequireMemory();
        string profile = ResolveReadProfile(memory, request);
        string? query = request.QueryParam("q");
        if (string.IsNullOrWhiteSpace(query))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                "q is required",
                "Pass q with a literal search text.");
        }

        int limit = MemoryGuardrails.DefaultSearchLimit;
        string? limitRaw = request.QueryParam("limit");
        if (!string.IsNullOrEmpty(limitRaw))
        {
            if (!int.TryParse(limitRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out limit))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    "limit must be an integer",
                    "Pass a limit between 1 and 50.");
            }

            if (limit < 1)
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    "limit must be at least 1",
                    "Pass a limit between 1 and 50.");
            }

            limit = Math.Min(limit, MemoryGuardrails.MaxSearchLimit);
        }

        IReadOnlyList<MemorySearchHit> hits = memory.SearchMemory(profile, query, limit);
        return RpcResponse.Json(
            200,
            new JsonObject
            {
                ["ok"] = true,
                ["profile"] = profile,
                ["query"] = query,
                ["hits"] = MemoryJson.MemorySearchHitsJson(hits),
            });
    }

    private string ResolveReadProfile(IMemoryService memory, RpcRequest request)
    {
        string? rawProfile = request.QueryParam("profile");
        string? sessionRaw = ResolveQuerySessionId(request);
        if (!string.IsNullOrWhiteSpace(sessionRaw))
        {
            (string profile, _) = AgentProfile(memory, sessionRaw);
            if (!string.IsNullOrEmpty(rawProfile)
                && !string.Equals(rawProfile, profile, StringComparison.Ordinal))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ProfileMismatch,
                    $"Session is bound to profile '{profile}', not '{rawProfile}'",
                    "Pass the session's bound profile or omit profile.");
            }

            return profile;
        }

        if (!string.IsNullOrEmpty(rawProfile))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.UnknownSession,
                "Missing session_id for agent memory read",
                "Run the helper from a live Backseat agent session.");
        }

        return _cfg.ActiveProfile().Key;
    }

    private string ResolveHandoffProfile(RpcRequest request)
    {
        return ExplicitProfile(request.QueryParam("profile"));
    }

    private string ResolveValidateProfile(RpcRequest request, JsonObject payload)
    {
        string? profileRaw = null;
        bool hasBodyProfile = false;
        if (payload.TryGetPropertyValue("profile", out JsonNode? profileNode) && profileNode is not null)
        {
            hasBodyProfile = true;
            if (profileNode is JsonValue profileValue
                && profileValue.TryGetValue<string>(out string? bodyProfile))
            {
                profileRaw = bodyProfile;
            }
            else
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    "profile must be a string",
                    "Pass a configured profile key.");
            }
        }

        if (!hasBodyProfile)
        {
            profileRaw = request.QueryParam("profile");
        }

        string? headerSession = request.HeaderOrNull(SessionHeader);
        string? bodySession = null;
        if (payload.TryGetPropertyValue("session_id", out JsonNode? sessionNode)
            && sessionNode is JsonValue sessionValue
            && sessionValue.TryGetValue<string>(out string? parsedSession))
        {
            bodySession = parsedSession;
        }

        string? sessionRaw = !string.IsNullOrWhiteSpace(bodySession) ? bodySession : headerSession;
        if (!string.IsNullOrWhiteSpace(sessionRaw))
        {
            (string boundProfile, _) = AgentProfile(RequireMemory(), sessionRaw);
            if (!string.IsNullOrEmpty(profileRaw)
                && !string.Equals(profileRaw, boundProfile, StringComparison.Ordinal))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ProfileMismatch,
                    $"Session is bound to profile '{boundProfile}', not '{profileRaw}'",
                    "Pass the session's bound profile or omit profile.");
            }

            return boundProfile;
        }

        return ExplicitProfile(profileRaw);
    }

    private static string? ResolveQuerySessionId(RpcRequest request)
    {
        string? query = request.QueryParam("session_id");
        string? header = request.HeaderOrNull(SessionHeader);
        if (!string.IsNullOrWhiteSpace(query))
        {
            if (!string.IsNullOrWhiteSpace(header)
                && !string.Equals(query.Trim(), header.Trim(), StringComparison.Ordinal))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ProfileMismatch,
                    "Session header does not match session_id",
                    "Send one session id.");
            }

            return query;
        }

        return string.IsNullOrWhiteSpace(header) ? null : header;
    }

    private static string? ResolveBodySessionId(RpcRequest request, JsonObject payload)
    {
        string? body = null;
        if (payload.TryGetPropertyValue("session_id", out JsonNode? sessionNode)
            && sessionNode is JsonValue sessionValue
            && sessionValue.TryGetValue<string>(out string? parsedSession))
        {
            body = parsedSession;
        }

        string? header = request.HeaderOrNull(SessionHeader);
        if (!string.IsNullOrWhiteSpace(body))
        {
            if (!string.IsNullOrWhiteSpace(header)
                && !string.Equals(body.Trim(), header.Trim(), StringComparison.Ordinal))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ProfileMismatch,
                    "Session header does not match session_id",
                    "Send one session id.");
            }

            return body;
        }

        return string.IsNullOrWhiteSpace(header) ? null : header;
    }

    private (string Profile, string SessionId) AgentProfile(IMemoryService memory, string? sessionRaw)
    {
        if (string.IsNullOrWhiteSpace(sessionRaw))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.UnknownSession,
                "Missing session_id for agent memory update",
                "Run the helper from a live Backseat agent session.");
        }

        string sessionId = sessionRaw.Trim();
        string? profile = memory.SessionProfile(sessionId);
        if (string.IsNullOrEmpty(profile))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.UnknownSession,
                $"Unknown session: {sessionId}",
                "The agent session is not bound to a profile. Retry from a live session.");
        }

        if (!_cfg.Profiles.ContainsKey(profile))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.UnknownSession,
                $"Session {sessionId} is bound to an unknown profile: {profile}",
                "Retry from a live Backseat session.");
        }

        return (profile, sessionId);
    }

    private string ExplicitProfile(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return _cfg.ActiveProfile().Key;
        }

        if (!_cfg.Profiles.ContainsKey(raw))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.NotApplicable,
                $"Unknown profile: {raw}",
                "Use a configured profile key.");
        }

        return raw;
    }

    internal static OpsRequest ParseOpsRequest(JsonObject payload)
    {
        if (!payload.TryGetPropertyValue("ops", out JsonNode? opsNode) || opsNode is not JsonArray opsArray)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                "ops must be a list of op objects",
                "Send {\"ops\": [ ... ]} with one object per op.");
        }

        var ops = new List<JsonObject>();
        for (int index = 0; index < opsArray.Count; index++)
        {
            if (opsArray[index] is not JsonObject opObject)
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    $"ops[{index}] must be an object",
                    "Each entry in ops must be a JSON object with an op key.");
            }

            ops.Add((JsonObject)opObject.DeepClone());
        }

        string reason = "";
        if (payload.TryGetPropertyValue("reason", out JsonNode? reasonNode) && reasonNode is not null)
        {
            if (reasonNode is JsonValue reasonValue
                && reasonValue.TryGetValue<string>(out string? parsedReason))
            {
                reason = parsedReason;
            }
            else
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    "reason must be a string",
                    "Omit reason or pass a plain string.");
            }
        }

        bool confirm = ParseBoolOption(
            payload,
            "confirm",
            defaultValue: false,
            "confirm must be a boolean",
            "Pass true or false for confirm.");
        bool dryRun = ParseBoolOption(
            payload,
            "dry_run",
            defaultValue: false,
            "dry_run must be a boolean",
            "Pass true or false for dry_run.");
        return new OpsRequest
        {
            Ops = ops,
            Reason = reason,
            Confirm = confirm,
            DryRun = dryRun,
        };
    }

    internal static SoulUpdateRequest ParseSoulUpdateRequest(JsonObject payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return new SoulUpdateRequest
        {
            Tone = ReadOptionalString(payload, "tone"),
            ReplyLength = ReadOptionalString(payload, "reply_length"),
            SpoilerGuard = ReadOptionalString(payload, "spoiler_guard"),
            AddFocusAreas = ReadOptionalStringArray(payload, "add_focus_areas"),
            RemoveFocusAreas = ReadOptionalStringArray(payload, "remove_focus_areas"),
            AddCustomInstruction = ReadOptionalString(payload, "add_custom_instruction"),
            RemoveCustomInstruction = ReadOptionalString(payload, "remove_custom_instruction"),
            SetCustomInstructions = ReadOptionalString(payload, "set_custom_instructions"),
            Reason = ReadOptionalString(payload, "reason"),
        };
    }

    private RpcResponse GetSoul(RpcRequest request)
    {
        SoulStore store = RequireSoulStore();
        string profile = ResolveSoulProfile(request);
        SoulStyleState state = store.ReadStyleState(profile);
        return RpcResponse.Json(
            200,
            new JsonObject
            {
                ["ok"] = true,
                ["soul_rev"] = store.CurrentRevision,
                ["summary"] = SoulStyleCodec.FormatSummary(state),
                ["soul"] = MemoryJson.SoulStyleJson(state),
            });
    }

    private RpcResponse PostSoul(RpcRequest request)
    {
        SoulStore store = RequireSoulStore();
        JsonObject payload = ReadJsonObject(request, allowEmpty: false);
        string profile = ResolveSoulProfile(request, payload);
        SoulUpdateRequest update = ParseSoulUpdateRequest(payload);
        string? turnId = _bus?.ActiveTurnId();
        if (!string.IsNullOrEmpty(turnId))
        {
            _bus!.EmitToolStep(turnId, SoulToolStepLabel, done: false);
        }

        try
        {
            SoulUpdateResult result = store.ApplyStructuredUpdate(
                update,
                MemoryOrigin.Agent,
                string.IsNullOrEmpty(turnId) ? null : turnId,
                profileKey: profile);
            return RpcResponse.Json(200, MemoryJson.SoulUpdateResultJson(result));
        }
        finally
        {
            if (!string.IsNullOrEmpty(turnId))
            {
                _bus?.EmitToolStep(turnId, SoulToolStepLabel, done: true);
            }
        }
    }

    private RpcResponse PostSoulUndo(RpcRequest request)
    {
        SoulStore store = RequireSoulStore();
        JsonObject payload = ReadJsonObject(request, allowEmpty: true);
        _ = ResolveSoulProfile(request, payload);
        int? soulRev = null;
        JsonNode? revNode = null;
        if (payload.TryGetPropertyValue("soul_rev", out JsonNode? soulRevNode) && soulRevNode is not null)
        {
            revNode = soulRevNode;
        }
        else if (payload.TryGetPropertyValue("rev", out JsonNode? revNodeValue) && revNodeValue is not null)
        {
            revNode = revNodeValue;
        }

        if (revNode is not null)
        {
            if (!TryGetInt(revNode, out int parsedRev) || parsedRev < 1)
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    "soul_rev must be an integer of at least 1",
                    "Pass the Soul revision number to undo.");
            }

            soulRev = parsedRev;
        }

        string? turnId = _bus?.ActiveTurnId();
        SoulUpdateResult result = store.Undo(
            soulRev,
            MemoryOrigin.Agent,
            string.IsNullOrEmpty(turnId) ? null : turnId);
        return RpcResponse.Json(200, MemoryJson.SoulUpdateResultJson(result));
    }

    private string ResolveSoulProfile(RpcRequest request, JsonObject? payload = null)
    {
        string? explicitProfile = ResolveSoulExplicitProfile(request, payload);
        string? sessionRaw = ResolveSoulSessionId(request, payload);
        if (!string.IsNullOrWhiteSpace(sessionRaw)
            && _memory is not null
            && _cfg.Memory.Enabled)
        {
            (string boundProfile, _) = AgentProfile(_memory, sessionRaw);
            if (!string.IsNullOrEmpty(explicitProfile)
                && !string.Equals(explicitProfile, boundProfile, StringComparison.Ordinal))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ProfileMismatch,
                    $"Session is bound to profile '{boundProfile}', not '{explicitProfile}'",
                    "Use the session's bound profile or omit profile.");
            }

            return boundProfile;
        }

        return ExplicitProfile(explicitProfile);
    }

    private static string? ResolveSoulExplicitProfile(RpcRequest request, JsonObject? payload)
    {
        string? query = request.QueryParam("profile");
        string? body = null;
        if (payload is not null
            && payload.TryGetPropertyValue("profile", out JsonNode? profileNode)
            && profileNode is not null)
        {
            if (profileNode is JsonValue profileValue
                && profileValue.TryGetValue<string>(out string? bodyProfile))
            {
                body = bodyProfile;
            }
            else
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    "profile must be a string",
                    "Pass a configured profile key.");
            }
        }

        string? queryTrim = string.IsNullOrWhiteSpace(query) ? null : query.Trim();
        string? bodyTrim = string.IsNullOrWhiteSpace(body) ? null : body.Trim();
        if (queryTrim is not null
            && bodyTrim is not null
            && !string.Equals(queryTrim, bodyTrim, StringComparison.Ordinal))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ProfileMismatch,
                "profile query parameter does not match body profile",
                "Send one profile key.");
        }

        return bodyTrim ?? queryTrim;
    }

    private static string? ResolveSoulSessionId(RpcRequest request, JsonObject? payload)
    {
        string? header = request.HeaderOrNull(SessionHeader);
        string? query = request.QueryParam("session_id");
        string? body = null;
        if (payload is not null
            && payload.TryGetPropertyValue("session_id", out JsonNode? sessionNode)
            && sessionNode is not null
            && sessionNode is JsonValue sessionValue
            && sessionValue.TryGetValue<string>(out string? parsedSession))
        {
            body = parsedSession;
        }

        string? resolved = null;
        foreach (string? candidateRaw in new[] { header, query, body })
        {
            if (string.IsNullOrWhiteSpace(candidateRaw))
            {
                continue;
            }

            string candidate = candidateRaw.Trim();
            if (resolved is not null
                && !string.Equals(resolved, candidate, StringComparison.Ordinal))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ProfileMismatch,
                    "Session header does not match session_id",
                    "Send one session id.");
            }

            resolved = candidate;
        }

        return resolved;
    }

    private SoulStore RequireSoulStore()
    {
        if (_soulStore is null)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.NotApplicable,
                "Soul store is not available",
                "Restart Backseat to load Soul support.");
        }

        return _soulStore;
    }

    private static string? ReadOptionalString(JsonObject payload, string name)
    {
        if (!payload.TryGetPropertyValue(name, out JsonNode? node) || node is null)
        {
            return null;
        }

        if (node is JsonValue value && value.TryGetValue<string>(out string? text))
        {
            return text;
        }

        throw new MemoryOpError(
            MemoryErrorCodes.ValidationError,
            $"{name} must be a string",
            "Pass a plain string.");
    }

    private static IReadOnlyList<string>? ReadOptionalStringArray(JsonObject payload, string name)
    {
        if (!payload.TryGetPropertyValue(name, out JsonNode? node) || node is null)
        {
            return null;
        }

        if (node is not JsonArray array)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"{name} must be a list of strings",
                "Pass a JSON array of strings.");
        }

        var list = new List<string>(array.Count);
        for (int index = 0; index < array.Count; index++)
        {
            JsonNode? item = array[index];
            if (item is not JsonValue value
                || !value.TryGetValue<string>(out string? text))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    $"{name}[{index}] must be a string",
                    "Pass a JSON array of strings.");
            }

            list.Add(text ?? string.Empty);
        }

        return list;
    }

    private static bool ParseBoolOption(
        JsonObject payload,
        string name,
        bool defaultValue,
        string errorMessage,
        string hint)
    {
        if (!payload.TryGetPropertyValue(name, out JsonNode? node))
        {
            return defaultValue;
        }

        if (node is JsonValue value && value.TryGetValue<bool>(out bool parsed))
        {
            return parsed;
        }

        throw new MemoryOpError(MemoryErrorCodes.ValidationError, errorMessage, hint);
    }

    private static JsonObject ReadJsonObject(RpcRequest request, bool allowEmpty)
    {
        byte[] body = request.Body;
        if (body.Length > LoopbackHttpServer.MaxRequestBodyBytes)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.PayloadTooLarge,
                "Request body exceeds the 64 KB limit",
                "Send a smaller ops payload.");
        }

        if (body.Length == 0 || IsWhitespace(body))
        {
            if (allowEmpty)
            {
                return new JsonObject();
            }

            throw new MemoryOpError(
                MemoryErrorCodes.InvalidJson,
                "Request body is required",
                "Send one JSON object.");
        }

        string text;
        try
        {
            text = StrictUtf8.GetString(body);
        }
        catch (DecoderFallbackException)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.InvalidJson,
                "Request body is not valid UTF-8",
                "Send UTF-8 JSON.");
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            if (allowEmpty)
            {
                return new JsonObject();
            }

            throw new MemoryOpError(
                MemoryErrorCodes.InvalidJson,
                "Request body is required",
                "Send one JSON object.");
        }

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(text);
        }
        catch (JsonException ex)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.InvalidJson,
                $"Request body is not valid JSON: {ex.Message}",
                "Send one JSON object.");
        }

        if (node is not JsonObject obj)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                "Request body must be a JSON object",
                "Send a single JSON object.");
        }

        return obj;
    }

    private static bool IsWhitespace(byte[] body)
    {
        foreach (byte value in body)
        {
            if (value is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool TryGetInt(JsonNode node, out int value)
    {
        value = 0;
        if (node is not JsonValue jsonValue)
        {
            return false;
        }

        if (jsonValue.TryGetValue<int>(out value))
        {
            return true;
        }

        if (jsonValue.TryGetValue<long>(out long longValue)
            && longValue is >= int.MinValue and <= int.MaxValue)
        {
            value = (int)longValue;
            return true;
        }

        return false;
    }

    private static bool IsFalsyRawFlag(string raw)
    {
        string trimmed = raw.Trim().ToLowerInvariant();
        return trimmed is "" or "0" or "false" or "no";
    }

    private static string SafeReadText(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return "";
        }

        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            return "";
        }
    }
}
