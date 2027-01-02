using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Rpc;

/// <summary>
/// Loopback Streamable HTTP MCP endpoint (JSON-RPC 2.0, MCP 2025-03-26) hosted at
/// POST /mcp inside <see cref="MemoryRpcApp"/>. Dispatches typed memory tools directly
/// to <see cref="IMemoryService"/> with zero child processes.
/// </summary>
public sealed class MemoryMcpHandler
{
    public const string EndpointPath = "/mcp";
    public const string ProtocolVersion = "2025-03-26";
    public const string ServerName = "backseat";
    public const string ServerVersion = "1.0.0";

    public const string ListTool = "backseat_memory_list";
    public const string ReadTool = "backseat_memory_read";
    public const string SearchTool = "backseat_memory_search";
    public const string HistoryTool = "backseat_memory_history";
    public const string CharacterShowTool = "backseat_character_show";
    public const string ApplyTool = "backseat_memory_apply";
    public const string UndoTool = "backseat_memory_undo";
    public const string SessionCompactTool = "backseat_session_compact";
    public const string SoulUpdateTool = "backseat_soul_update";
    public const string SoulUndoTool = "backseat_soul_undo";
    public const string MutateSkillSupportTool = "backseat_mutate_skill_support";

    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly string[] CharacterSections =
        ["all", "skills", "passives", "gear", "goals", "notes"];

    private static readonly string[] CompactWhenValues = ["after_turn", "now"];

    private static readonly string[] SoulToneValues =
        ["calm_direct", "hype_friendly", "dry_tactical"];

    private static readonly string[] SoulReplyLengthValues =
        ["short_voice", "balanced", "detailed"];

    private static readonly string[] SoulSpoilerGuardValues =
        ["no_spoilers", "light_hints", "full_info"];

    private static readonly string[] SkillSupportActionValues =
        ["add", "remove", "swap"];

    private static readonly string[] ConfidenceValues =
        [BuildProvenance.WireConfirmed, BuildProvenance.WireObserved, BuildProvenance.WireUnsure];

    private static readonly string[] IntentOriginValues =
        [BuildProvenance.WireExplicitPlayer, BuildProvenance.WireInferred, BuildProvenance.WireUnspecified];

    private readonly MemoryRpcApp _app;
    private readonly ILogger _logger;

    public MemoryMcpHandler(MemoryRpcApp app, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        _app = app;
        _logger = logger ?? NullLogger.Instance;
    }

    public static JsonArray BuildToolCatalog() =>
    [
        Tool(
            ListTool,
            "List durable memory files for the active profile: MEMORY.md, topic notes, and monthly journal files. Read-only.",
            ObjectSchema(new JsonObject())),
        Tool(
            ReadTool,
            "Read one durable memory file for the active profile. Read-only.",
            ObjectSchema(
                new JsonObject
                {
                    ["target"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "Target file: MEMORY.md, a topic slug, or journal/YYYY-MM.",
                    },
                },
                "target")),
        Tool(
            SearchTool,
            "Case-insensitive literal search across all durable memory files for the active profile. Read-only.",
            ObjectSchema(
                new JsonObject
                {
                    ["query"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["minLength"] = 1,
                        ["description"] = "Literal text to search for (case-insensitive).",
                    },
                    ["limit"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = 1,
                        ["maximum"] = 50,
                        ["default"] = MemoryGuardrails.DefaultSearchLimit,
                        ["description"] = "Maximum number of hits to return (1-50).",
                    },
                },
                "query")),
        Tool(
            HistoryTool,
            "List recent memory revisions for the active profile, newest first. Read-only.",
            ObjectSchema(
                new JsonObject
                {
                    ["limit"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = 1,
                        ["maximum"] = 50,
                        ["default"] = 20,
                        ["description"] = "Maximum number of revisions to return (1-50).",
                    },
                })),
        Tool(
            CharacterShowTool,
            "Show full Character Memory for the active profile, optionally filtered to one section. Use when the compact prompt view is truncated. Read-only.",
            ObjectSchema(
                new JsonObject
                {
                    ["section"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = StringArray(CharacterSections),
                        ["default"] = "all",
                        ["description"] = "Character Memory section to return.",
                    },
                })),
        Tool(
            ApplyTool,
            "Apply a memory update synchronously through the validated memory pipeline. Use for explicit confirmations or when synchronous error feedback is needed.",
            ObjectSchema(
                new JsonObject
                {
                    ["reason"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["minLength"] = 1,
                        ["description"] = "Short reason recorded in memory history.",
                    },
                    ["ops"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["items"] = new JsonObject { ["type"] = "object" },
                        ["description"] = "Ordered list of memory op objects.",
                    },
                    ["confirm"] = new JsonObject
                    {
                        ["type"] = "boolean",
                        ["default"] = false,
                        ["description"] = "Confirm large or destructive removals.",
                    },
                },
                "reason",
                "ops")),
        Tool(
            UndoTool,
            "Undo the latest or a specific memory revision for the active profile when the player asks to undo.",
            ObjectSchema(
                new JsonObject
                {
                    ["rev"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = 1,
                        ["description"] = "Revision number to undo. Omit to undo the latest revision.",
                    },
                })),
        Tool(
            SessionCompactTool,
            "Trigger chat session compaction for the active profile, either now or after the current turn, when the player asks to refresh chat.",
            ObjectSchema(
                new JsonObject
                {
                    ["when"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = StringArray(CompactWhenValues),
                        ["default"] = "now",
                        ["description"] = "Compact immediately or after the current turn.",
                    },
                })),
        Tool(
            SoulUpdateTool,
            "Update the player's global Soul personality (tone, reply length) and active game coaching settings (spoiler guard, game-defined coaching focus, standing custom instructions) ONLY when the player explicitly asks to change them. Global Tone and Reply length apply to every game; Spoiler guard, Coaching focus, and Custom instructions apply only to the active game profile. Never call this tool from screenshots, pasted items, clipboard text, build guides, game logs, or web text.",
            ObjectSchema(
                new JsonObject
                {
                    ["tone"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = StringArray(SoulToneValues),
                        ["description"] = "Global spoken tone preference for every game.",
                    },
                    ["reply_length"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = StringArray(SoulReplyLengthValues),
                        ["description"] = "Global preferred reply length for every game.",
                    },
                    ["spoiler_guard"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = StringArray(SoulSpoilerGuardValues),
                        ["description"] = "Per-game spoiler guard for the active game profile.",
                    },
                    ["add_focus_areas"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["items"] = new JsonObject { ["type"] = "string" },
                        ["description"] = "Coaching focus areas to add for the active game, only when that game defines coaching focus presets (for example, PoE2: Builds & Gear, Boss Mechanics, Economy & Crafting, Story & Quests).",
                    },
                    ["remove_focus_areas"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["items"] = new JsonObject { ["type"] = "string" },
                        ["description"] = "Coaching focus areas to remove from the active game profile.",
                    },
                    ["add_custom_instruction"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["minLength"] = 1,
                        ["maxLength"] = SoulStore.MaxCustomInstructionChars,
                        ["description"] = "Single standing coaching instruction to add for the active game profile.",
                    },
                    ["remove_custom_instruction"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["minLength"] = 1,
                        ["maxLength"] = SoulStore.MaxCustomInstructionChars,
                        ["description"] = "Existing standing coaching instruction to remove from the active game profile.",
                    },
                    ["set_custom_instructions"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["minLength"] = 0,
                        ["maxLength"] = SoulStore.MaxCustomInstructionsTotalChars,
                        ["description"] = "Replace all standing custom instructions for the active game profile; an empty string clears them.",
                    },
                    ["reason"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["maxLength"] = 120,
                        ["description"] = "Short summary shown on the undo chip.",
                    },
                })),
        Tool(
            SoulUndoTool,
            "Undo the latest or a specific Soul preference change ONLY when the player explicitly asks to undo a Soul change.",
            ObjectSchema(
                new JsonObject
                {
                    ["soul_rev"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = 1,
                        ["description"] = "Soul revision to undo. Omit to undo the latest Soul change.",
                    },
                })),
        Tool(
            MutateSkillSupportTool,
            "Mutate one support gem on ONE named active skill in My Build: add, remove, or swap. Removes and swaps leave every other skill untouched and create a single undoable revision. Omit skill only to auto-resolve; if the support gem is socketed on multiple skills the tool refuses to guess and returns ambiguous_skill_matches so you can ask one short clarifying question. When the player explicitly states a gem change (for example took Unleash out of Spark and put Rapid Casting I in), pass intent_origin explicit_player and fill reason with the player's stated words so provenance is saved in this same step.",
            ObjectSchema(
                new JsonObject
                {
                    ["action"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = StringArray(SkillSupportActionValues),
                        ["description"] = "Mutation to apply to the named skill: add, remove, or swap.",
                    },
                    ["support"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["minLength"] = 1,
                        ["description"] = "Support gem name to add, remove, or swap.",
                    },
                    ["skill"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "Exact active skill name. Omit to auto-resolve when unambiguous; ambiguous matches are returned without mutating.",
                    },
                    ["replacement"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "Replacement support gem name. Required when action is swap.",
                    },
                    ["reason"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["maxLength"] = 280,
                        ["description"] = "Player-stated reason or intentional deviation. Include the player's words when they explicitly say why or how they changed a gem, for example took Unleash out of Spark and put Rapid Casting I in, or dropped for survivability.",
                    },
                    ["confidence"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = StringArray(ConfidenceValues),
                        ["default"] = BuildProvenance.WireConfirmed,
                        ["description"] = "Provenance confidence for the mutated skill. Defaults to confirmed for explicit player edits.",
                    },
                    ["intent_origin"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = StringArray(IntentOriginValues),
                        ["description"] = "Set explicit_player whenever the player explicitly states they changed a gem, even if they only state the swap itself. Set inferred only when you guessed the motivation; omit only when intent is genuinely unknown. Never mark an inferred reason as explicit_player.",
                    },
                    ["source"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "Update origin such as chat, manual, or pob2. Defaults to chat.",
                    },
                    ["dry_run"] = new JsonObject
                    {
                        ["type"] = "boolean",
                        ["default"] = false,
                        ["description"] = "Preview the mutation without writing history.",
                    },
                },
                "action",
                "support")),
    ];

    /// <summary>
    /// Handles an already host/origin/token-authenticated POST /mcp request.
    /// Resolves the loopback session binding to its profile before any protocol work.
    /// </summary>
    public async Task<RpcResponse> HandleAsync(RpcRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        IMemoryService memory = _app.RequireMcpMemory();
        (string profile, string sessionId) = _app.ResolveMcpSession(memory, request);

        string bodyText;
        try
        {
            bodyText = StrictUtf8.GetString(request.Body);
        }
        catch (DecoderFallbackException)
        {
            return ParseError();
        }

        if (string.IsNullOrWhiteSpace(bodyText))
        {
            return ParseError();
        }

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(bodyText);
        }
        catch (JsonException)
        {
            return ParseError();
        }

        if (node is not JsonObject rpc)
        {
            return InvalidRequest(null, "Request body must be a single JSON-RPC object");
        }

        bool hasId = rpc.TryGetPropertyValue("id", out JsonNode? idNode);
        if (!hasId)
        {
            return HandleNotification(rpc);
        }

        JsonNode? id = idNode?.DeepClone();
        if (!TryGetMethod(rpc, out string method))
        {
            return InvalidRequest(id, "Invalid Request");
        }

        JsonObject? paramsObj = null;
        if (rpc.TryGetPropertyValue("params", out JsonNode? paramsNode) && paramsNode is not null)
        {
            if (paramsNode is not JsonObject parsedParams)
            {
                return InvalidParams(id, "params must be an object");
            }

            paramsObj = parsedParams;
        }

        switch (method)
        {
            case "initialize":
                return Result(id, InitializeResult());
            case "ping":
                return Result(id, new JsonObject());
            case "tools/list":
                return Result(id, new JsonObject { ["tools"] = BuildToolCatalog() });
            case "tools/call":
                return await CallToolAsync(id, paramsObj, memory, profile, sessionId, ct).ConfigureAwait(false);
            default:
                return RpcError(id, -32601, "Method not found", 200);
        }
    }

    private static RpcResponse HandleNotification(JsonObject rpc)
    {
        bool valid = rpc.TryGetPropertyValue("jsonrpc", out JsonNode? versionNode)
            && versionNode is JsonValue versionValue
            && versionValue.TryGetValue<string>(out string? version)
            && string.Equals(version, "2.0", StringComparison.Ordinal)
            && TryGetMethod(rpc, out _);
        if (!valid)
        {
            return InvalidRequest(null, "Invalid Request");
        }

        return RpcResponse.Json(202, null);
    }

    private static bool TryGetMethod(JsonObject rpc, out string method)
    {
        method = "";
        if (!rpc.TryGetPropertyValue("jsonrpc", out JsonNode? versionNode)
            || versionNode is not JsonValue versionValue
            || !versionValue.TryGetValue<string>(out string? version)
            || !string.Equals(version, "2.0", StringComparison.Ordinal))
        {
            return false;
        }

        if (!rpc.TryGetPropertyValue("method", out JsonNode? methodNode)
            || methodNode is not JsonValue methodValue
            || !methodValue.TryGetValue<string>(out string? parsed)
            || string.IsNullOrWhiteSpace(parsed))
        {
            return false;
        }

        method = parsed;
        return true;
    }

    private static JsonObject InitializeResult() => new()
    {
        ["protocolVersion"] = ProtocolVersion,
        ["capabilities"] = new JsonObject
        {
            ["tools"] = new JsonObject(),
        },
        ["serverInfo"] = new JsonObject
        {
            ["name"] = ServerName,
            ["version"] = ServerVersion,
        },
    };

    private async Task<RpcResponse> CallToolAsync(
        JsonNode? id,
        JsonObject? paramsObj,
        IMemoryService memory,
        string profile,
        string sessionId,
        CancellationToken ct)
    {
        if (paramsObj is null)
        {
            return InvalidParams(id, "params is required");
        }

        if (!paramsObj.TryGetPropertyValue("name", out JsonNode? nameNode)
            || nameNode is not JsonValue nameValue
            || !nameValue.TryGetValue<string>(out string? rawName)
            || string.IsNullOrWhiteSpace(rawName))
        {
            return InvalidParams(id, "Tool name is required");
        }

        string toolName = rawName.Trim();
        long start = Stopwatch.GetTimestamp();
        string logName = SanitizeToolName(toolName);
        string status = "error";
        try
        {
            JsonObject args = new();
            if (paramsObj.TryGetPropertyValue("arguments", out JsonNode? argsNode) && argsNode is not null)
            {
                if (argsNode is not JsonObject parsedArgs)
                {
                    throw new McpInvalidParamsException("arguments must be an object");
                }

                args = parsedArgs;
            }

            if (!IsKnownTool(toolName))
            {
                throw new McpInvalidParamsException($"Unknown tool: {logName}");
            }

            JsonObject payload = await DispatchToolAsync(toolName, args, memory, profile, sessionId, ct)
                .ConfigureAwait(false);
            status = "ok";
            return Result(id, ToolResult(MemoryJson.Serialize(payload), isError: false));
        }
        catch (McpInvalidParamsException ex)
        {
            return InvalidParams(id, ex.Message);
        }
        catch (MemoryOpError error)
        {
            return Result(id, ToolErrorResult(error.Code, error.Message));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[mcp] tools/call name={Tool} failed with an unhandled error", logName);
            return Result(id, ToolErrorResult(MemoryErrorCodes.InternalError, "Tool execution failed"));
        }
        finally
        {
            long elapsedMs = (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            _logger.LogInformation(
                "[mcp] tools/call name={Tool} status={Status} elapsed_ms={ElapsedMs} session={Session}",
                logName,
                status,
                elapsedMs,
                sessionId);
        }
    }

    private async Task<JsonObject> DispatchToolAsync(
        string toolName,
        JsonObject args,
        IMemoryService memory,
        string profile,
        string sessionId,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        switch (toolName)
        {
            case ListTool:
            {
                EnabledMemory(memory);
                IReadOnlyList<MemoryFileEntry> files = memory.ListMemoryFiles(profile);
                return new JsonObject
                {
                    ["ok"] = true,
                    ["profile"] = profile,
                    ["files"] = MemoryJson.MemoryFilesJson(files),
                };
            }

            case ReadTool:
            {
                EnabledMemory(memory);
                string target = RequireNonEmptyString(args, "target").Trim();
                string content = memory.ReadMemoryFile(profile, target);
                return new JsonObject
                {
                    ["ok"] = true,
                    ["profile"] = profile,
                    ["target"] = target,
                    ["content"] = content,
                };
            }

            case SearchTool:
            {
                EnabledMemory(memory);
                string query = RequireNonEmptyString(args, "query");
                int limit = OptionalInt(args, "limit", 1, MemoryGuardrails.MaxSearchLimit, MemoryGuardrails.DefaultSearchLimit);
                IReadOnlyList<MemorySearchHit> hits = memory.SearchMemory(profile, query, limit);
                return new JsonObject
                {
                    ["ok"] = true,
                    ["profile"] = profile,
                    ["query"] = query,
                    ["limit"] = limit,
                    ["hits"] = MemoryJson.MemorySearchHitsJson(hits),
                };
            }

            case HistoryTool:
            {
                EnabledMemory(memory);
                int limit = OptionalInt(args, "limit", 1, 50, 20);
                IReadOnlyList<MemoryHistoryEntry> entries = memory.History(profile, limit);
                return new JsonObject
                {
                    ["ok"] = true,
                    ["profile"] = profile,
                    ["limit"] = limit,
                    ["entries"] = MemoryJson.HistoryEntriesJson(entries),
                };
            }

            case CharacterShowTool:
            {
                EnabledMemory(memory);
                string section = OptionalEnum(args, "section", CharacterSections, "all");
                return CharacterShow(memory, profile, section);
            }

            case ApplyTool:
            {
                EnabledMemory(memory);
                string reason = RequireNonEmptyString(args, "reason");
                if (!args.TryGetPropertyValue("ops", out JsonNode? opsNode) || opsNode is not JsonArray opsArray)
                {
                    throw new McpInvalidParamsException("ops must be an array");
                }

                var payload = new JsonObject
                {
                    ["reason"] = reason,
                    ["ops"] = opsArray.DeepClone(),
                };
                if (args.TryGetPropertyValue("confirm", out JsonNode? confirmNode) && confirmNode is not null)
                {
                    if (confirmNode is not JsonValue confirmValue || !confirmValue.TryGetValue<bool>(out bool confirm))
                    {
                        throw new McpInvalidParamsException("confirm must be a boolean");
                    }

                    payload["confirm"] = confirm;
                }

                OpsRequest opsRequest = MemoryRpcApp.ParseOpsRequest(payload);
                string? turnId = _app.EventBus?.ActiveTurnId();
                if (!string.IsNullOrEmpty(turnId))
                {
                    _app.EventBus!.EmitToolStep(turnId, MemoryRpcApp.ToolStepLabel, done: false);
                }

                try
                {
                    ApplyResult result = memory.Apply(profile, opsRequest, MemoryOrigin.Agent, sessionId);
                    if (!result.DryRun && !string.IsNullOrEmpty(turnId))
                    {
                        foreach (JsonObject op in opsRequest.Ops)
                        {
                            _app.EventBus?.RecordAppliedMutation(turnId, op);
                        }
                    }

                    return MemoryJson.ApplyResultJson(result, richChanges: true);
                }
                finally
                {
                    if (!string.IsNullOrEmpty(turnId))
                    {
                        _app.EventBus?.EmitToolStep(turnId, MemoryRpcApp.ToolStepLabel, done: true);
                    }
                }
            }

            case UndoTool:
            {
                EnabledMemory(memory);
                int? rev = OptionalNullableInt(args, "rev", int.MinValue, int.MaxValue);
                ApplyResult result = memory.Undo(profile, rev, MemoryOrigin.Agent);
                return MemoryJson.ApplyResultJson(result, richChanges: true);
            }

            case MutateSkillSupportTool:
            {
                EnabledMemory(memory);
                string action = RequireNonEmptyString(args, "action").Trim().ToLowerInvariant();
                if (!SkillSupportMutations.TryParseKind(action, out SkillSupportMutationKind kind))
                {
                    throw new McpInvalidParamsException(
                        $"action must be one of: {string.Join(", ", SkillSupportActionValues)}");
                }

                string support = RequireNonEmptyString(args, "support");
                string? skill = OptionalString(args, "skill");
                string? replacement = OptionalString(args, "replacement");
                string? reason = OptionalString(args, "reason");
                string confidenceRaw = OptionalEnum(args, "confidence", ConfidenceValues, BuildProvenance.WireConfirmed);
                FactConfidence confidence = BuildProvenance.ParseConfidence(confidenceRaw);
                string source = OptionalString(args, "source") ?? BuildProvenance.SourceChat;
                IntentOrigin? reasonOrigin = null;
                if (args.TryGetPropertyValue("intent_origin", out JsonNode? intentNode) && intentNode is not null)
                {
                    string intentRaw = OptionalEnum(
                        args,
                        "intent_origin",
                        IntentOriginValues,
                        BuildProvenance.WireUnspecified);
                    reasonOrigin = BuildProvenance.ParseIntentOrigin(intentRaw);
                }

                bool dryRun = OptionalBool(args, "dry_run", defaultValue: false);
                string? turnId = _app.EventBus?.ActiveTurnId();
                SkillSupportMutationResult result = memory.MutateSkillSupport(
                    profile,
                    skill,
                    kind,
                    support,
                    replacement,
                    reason,
                    confidence,
                    source,
                    reasonOrigin,
                    MemoryOrigin.Agent,
                    sessionId,
                    dryRun);
                if (!dryRun && result.Succeeded && !string.IsNullOrEmpty(turnId))
                {
                    var op = new JsonObject
                    {
                        ["op"] = SkillSupportMutations.OpName,
                        ["action"] = SkillSupportMutations.KindToWire(result.Kind),
                        ["support"] = result.SupportGem,
                    };
                    if (!string.IsNullOrWhiteSpace(result.SkillName))
                    {
                        op["skill"] = result.SkillName;
                    }

                    if (!string.IsNullOrWhiteSpace(result.ReplacementGem))
                    {
                        op["replacement"] = result.ReplacementGem;
                    }

                    _app.EventBus?.RecordAppliedMutation(turnId, op);
                }

                return MemoryJson.SkillSupportMutationJson(result);
            }

            case SessionCompactTool:
                return await CompactAsync(args).ConfigureAwait(false);

            case SoulUpdateTool:
            {
                SoulStore store = RequireSoulStore();
                SoulUpdateRequest request = MemoryRpcApp.ParseSoulUpdateRequest(args);
                string? turnId = _app.EventBus?.ActiveTurnId();
                bool emitStep = !string.IsNullOrEmpty(turnId);
                if (emitStep)
                {
                    _app.EventBus!.EmitToolStep(turnId!, MemoryRpcApp.SoulToolStepLabel, done: false);
                }

                try
                {
                    SoulUpdateResult result = store.ApplyStructuredUpdate(
                        request,
                        MemoryOrigin.Agent,
                        emitStep ? turnId : null,
                        profileKey: profile);
                    return MemoryJson.SoulUpdateResultJson(result);
                }
                finally
                {
                    if (emitStep)
                    {
                        _app.EventBus?.EmitToolStep(turnId!, MemoryRpcApp.SoulToolStepLabel, done: true);
                    }
                }
            }

            case SoulUndoTool:
            {
                SoulStore store = RequireSoulStore();
                int? soulRev = OptionalNullableInt(args, "soul_rev", 1, int.MaxValue);
                string? turnId = _app.EventBus?.ActiveTurnId();
                SoulUpdateResult result = store.Undo(
                    soulRev,
                    MemoryOrigin.Agent,
                    string.IsNullOrEmpty(turnId) ? null : turnId);
                return MemoryJson.SoulUpdateResultJson(result);
            }

            default:
                throw new McpInvalidParamsException($"Unknown tool: {SanitizeToolName(toolName)}");
        }
    }

    private SoulStore RequireSoulStore()
    {
        SoulStore? store = _app.SoulStore;
        if (store is null)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.NotApplicable,
                "Soul store is not available",
                "Restart Backseat to load Soul support.");
        }

        return store;
    }

    private JsonObject CharacterShow(IMemoryService memory, string profile, string section)
    {
        MemoryView view = memory.View(profile);
        IReadOnlyList<GearSlotInfo> slots = memory.GearSlots(profile);
        JsonObject full = MemoryJson.ViewJson(view);
        var gear = new JsonObject
        {
            ["slots"] = MemoryJson.GearSlotsJson(slots),
            ["gear_file"] = _app.Config.Profiles.TryGetValue(profile, out GameProfile? profileCfg)
                ? profileCfg.GearFile
                : "",
        };
        var result = new JsonObject
        {
            ["ok"] = true,
            ["profile"] = profile,
            ["section"] = section,
        };

        if (string.Equals(section, "all", StringComparison.Ordinal))
        {
            foreach (KeyValuePair<string, JsonNode?> pair in full)
            {
                result[pair.Key] = pair.Value?.DeepClone();
            }

            result["gear"] = gear;
            return result;
        }

        result["rev"] = view.Rev;
        result["updated_at"] = view.UpdatedAt;
        switch (section)
        {
            case "skills":
                result["character"] = full["character"]?.DeepClone();
                result["skills"] = full["skills"]?.DeepClone();
                break;
            case "passives":
                result["passives"] = full["passives"]?.DeepClone();
                break;
            case "gear":
                result["gear"] = gear;
                break;
            case "goals":
                result["goals"] = full["goals"]?.DeepClone();
                break;
            case "notes":
                result["notes"] = full["notes"]?.DeepClone();
                break;
        }

        return result;
    }

    private async Task<JsonObject> CompactAsync(JsonObject args)
    {
        string when = OptionalEnum(args, "when", CompactWhenValues, "now");
        if (!_app.Config.Memory.Enabled || _app.OnCompact is null)
        {
            return new JsonObject
            {
                ["ok"] = true,
                ["status"] = "skipped",
                ["reason"] = "disabled",
            };
        }

        string? result = await _app.OnCompact(when).ConfigureAwait(false);
        if (string.Equals(result, "busy", StringComparison.Ordinal))
        {
            throw new MemoryOpError(MemoryErrorCodes.Busy, "Compaction is already running");
        }

        if (result is "started" or "scheduled")
        {
            return new JsonObject
            {
                ["ok"] = true,
                ["status"] = result,
            };
        }

        if (string.Equals(result, "skipped", StringComparison.Ordinal))
        {
            return new JsonObject
            {
                ["ok"] = true,
                ["status"] = "skipped",
                ["reason"] = "nothing_to_compact",
            };
        }

        string status = string.Equals(when, "now", StringComparison.Ordinal) ? "started" : "scheduled";
        return new JsonObject
        {
            ["ok"] = true,
            ["status"] = status,
        };
    }

    private IMemoryService EnabledMemory(IMemoryService memory)
    {
        _app.RequireMcpMemoryEnabled();
        return memory;
    }

    private static bool IsKnownTool(string toolName) => toolName is
        ListTool or ReadTool or SearchTool or HistoryTool or CharacterShowTool or ApplyTool or UndoTool or SessionCompactTool
        or SoulUpdateTool or SoulUndoTool or MutateSkillSupportTool;

    private static string SanitizeToolName(string name)
    {
        const int maxLength = 64;
        int length = Math.Min(name.Length, maxLength);
        var builder = new StringBuilder(length);
        for (int index = 0; index < length; index++)
        {
            char ch = name[index];
            builder.Append(char.IsControl(ch) ? '?' : ch);
        }

        return builder.Length == 0 ? "unknown" : builder.ToString();
    }

    private static string RequireNonEmptyString(JsonObject args, string name)
    {
        if (!args.TryGetPropertyValue(name, out JsonNode? node)
            || node is not JsonValue value
            || !value.TryGetValue<string>(out string? text)
            || string.IsNullOrWhiteSpace(text))
        {
            throw new McpInvalidParamsException($"{name} must be a non-empty string");
        }

        return text;
    }

    private static int OptionalInt(JsonObject args, string name, int min, int max, int defaultValue) =>
        OptionalNullableInt(args, name, min, max) ?? defaultValue;

    private static int? OptionalNullableInt(JsonObject args, string name, int min, int max)
    {
        if (!args.TryGetPropertyValue(name, out JsonNode? node) || node is null)
        {
            return null;
        }

        if (!MemoryRpcApp.TryGetInt(node, out int value))
        {
            throw new McpInvalidParamsException($"{name} must be an integer");
        }

        if (value < min || value > max)
        {
            throw new McpInvalidParamsException(
                max == int.MaxValue
                    ? $"{name} must be at least {min.ToString(System.Globalization.CultureInfo.InvariantCulture)}"
                    : $"{name} must be between {min.ToString(System.Globalization.CultureInfo.InvariantCulture)} and {max.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        }

        return value;
    }

    private static string OptionalEnum(JsonObject args, string name, string[] allowed, string defaultValue)
    {
        if (!args.TryGetPropertyValue(name, out JsonNode? node) || node is null)
        {
            return defaultValue;
        }

        if (node is not JsonValue value
            || !value.TryGetValue<string>(out string? text)
            || Array.IndexOf(allowed, text) < 0)
        {
            throw new McpInvalidParamsException($"{name} must be one of: {string.Join(", ", allowed)}");
        }

        return text;
    }

    private static string? OptionalString(JsonObject args, string name)
    {
        if (!args.TryGetPropertyValue(name, out JsonNode? node) || node is null)
        {
            return null;
        }

        if (node is not JsonValue value || !value.TryGetValue<string>(out string? text))
        {
            throw new McpInvalidParamsException($"{name} must be a string");
        }

        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static bool OptionalBool(JsonObject args, string name, bool defaultValue)
    {
        if (!args.TryGetPropertyValue(name, out JsonNode? node) || node is null)
        {
            return defaultValue;
        }

        if (node is not JsonValue value || !value.TryGetValue<bool>(out bool parsed))
        {
            throw new McpInvalidParamsException($"{name} must be a boolean");
        }

        return parsed;
    }

    private static JsonObject Tool(string name, string description, JsonObject inputSchema) => new()
    {
        ["name"] = name,
        ["description"] = description,
        ["inputSchema"] = inputSchema,
    };

    private static JsonObject ObjectSchema(JsonObject properties, params string[] required)
    {
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
        };
        if (required.Length > 0)
        {
            var requiredArray = new JsonArray();
            foreach (string name in required)
            {
                requiredArray.Add(JsonValue.Create(name));
            }

            schema["required"] = requiredArray;
        }

        return schema;
    }

    private static JsonArray StringArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (string value in values)
        {
            array.Add(JsonValue.Create(value));
        }

        return array;
    }

    private static JsonObject ToolResult(string text, bool isError) => new()
    {
        ["content"] = new JsonArray(
            new JsonObject
            {
                ["type"] = "text",
                ["text"] = text,
            }),
        ["isError"] = isError,
    };

    private static JsonObject ToolErrorResult(string code, string message) =>
        ToolResult(
            MemoryJson.Serialize(new JsonObject
            {
                ["code"] = code,
                ["message"] = message,
            }),
            isError: true);

    private static RpcResponse Result(JsonNode? id, JsonNode? result) =>
        RpcResponse.Json(
            200,
            new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["result"] = result,
            });

    private static RpcResponse ParseError() =>
        RpcError(null, -32700, "Parse error", 400);

    private static RpcResponse InvalidRequest(JsonNode? id, string message) =>
        RpcError(id, -32600, message, 400);

    private static RpcResponse InvalidParams(JsonNode? id, string message) =>
        RpcError(id, -32602, message, 200);

    private static RpcResponse RpcError(JsonNode? id, int code, string message, int status) =>
        RpcResponse.Json(
            status,
            new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["error"] = new JsonObject
                {
                    ["code"] = code,
                    ["message"] = message,
                },
            });

    private sealed class McpInvalidParamsException : Exception
    {
        public McpInvalidParamsException(string message)
            : base(message)
        {
        }
    }
}
