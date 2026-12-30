using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Rpc;

namespace Backseat.Core.Cli;

public sealed class MemCliRunnerOptions
{
    public TextWriter Stdout { get; init; } = Console.Out;

    public TextWriter Stderr { get; init; } = Console.Error;

    public TextReader Stdin { get; init; } = Console.In;

    public Func<string, string?> GetEnvironmentVariable { get; init; } =
        Environment.GetEnvironmentVariable;

    public IConfigLoader ConfigLoader { get; init; } = new ConfigLoader();

    public Func<AppConfig, bool, bool, IMemoryService>? ServiceFactory { get; init; }
}

/// <summary>
/// backseat-mem CLI runner mirroring Python memory/cli.py.
/// </summary>
public sealed class MemCliRunner
{
    private const int MaxOpsBytes = 64 * 1024;

    private static readonly Regex InboxNameRegex = new(
        @"\A[A-Za-z0-9_-]{1,64}\.json\z",
        RegexOptions.CultureInvariant);

    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // Loopback RPC should answer in milliseconds once warm, but each CLI
    // invocation is a cold process that JITs the HTTP client before the first
    // request. On 2-core CI runners under parallel load that cold start can take
    // several seconds, so keep a bounded timeout with headroom for CPU
    // contention instead of misreporting a slow response as a dead server.
    internal static readonly TimeSpan StandardTimeout = TimeSpan.FromSeconds(15.0);
    internal static readonly TimeSpan CompactTimeout = TimeSpan.FromSeconds(10.0);

    private readonly MemCliRunnerOptions _options;

    public MemCliRunner(MemCliRunnerOptions? options = null)
    {
        _options = options ?? new MemCliRunnerOptions();
    }

    public static Task<int> RunAsync(string[] args) =>
        new MemCliRunner().ExecuteAsync(args);

    public static Task<int> RunAsync(string[] args, CancellationToken cancellationToken) =>
        new MemCliRunner().ExecuteAsync(args, cancellationToken);

    public static Task<int> RunAsync(string[] args, MemCliRunnerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new MemCliRunner(options).ExecuteAsync(args);
    }

    public async Task<int> ExecuteAsync(string[] args, CancellationToken cancellationToken = default)
    {
        CliParseResult parsed = CliParser.Parse(args ?? []);
        if (parsed.IsHelp)
        {
            _options.Stdout.Write(CliParser.HelpText);
            _options.Stdout.Flush();
            return ExitCodes.Ok;
        }

        if (parsed.IsVersion)
        {
            _options.Stdout.Write(CliParser.VersionText);
            _options.Stdout.Flush();
            return ExitCodes.Ok;
        }

        if (parsed.Error is not null || parsed.Options is null)
        {
            _options.Stderr.Write(parsed.Error ?? "Invalid arguments");
            _options.Stderr.Write("\n");
            _options.Stderr.Write(CliParser.UsageText);
            _options.Stderr.Flush();
            return ExitCodes.Invalid;
        }

        CliOptions options = parsed.Options;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.Equals(options.Command, "validate", StringComparison.Ordinal))
            {
                return ExecuteValidate(options, cancellationToken);
            }

            string memUrl = Env("BACKSEAT_MEM_URL").Trim();
            bool offline = options.Offline || memUrl.Length == 0;
            if (offline)
            {
                return ExecuteOffline(options, cancellationToken);
            }

            return await ExecuteOnlineAsync(options, memUrl, cancellationToken).ConfigureAwait(false);
        }
        catch (MemoryOpError error)
        {
            EmitJson(MemoryJson.ErrorPayload(error, includeDetailsWhenNull: false));
            return error.ExitCode;
        }
        catch (RemoteError error)
        {
            EmitJson(error.Payload);
            return error.ExitCode;
        }
        catch (OperationCanceledException)
        {
            var error = new MemoryOpError(
                MemoryErrorCodes.InternalError,
                "Interrupted",
                "Run the command again.");
            EmitJson(MemoryJson.ErrorPayload(error, includeDetailsWhenNull: false));
            return error.ExitCode;
        }
        catch (Exception ex)
        {
            var error = new MemoryOpError(
                MemoryErrorCodes.InternalError,
                $"Unexpected error: {ex.Message}",
                "Check the Backseat logs for details.");
            EmitJson(MemoryJson.ErrorPayload(error, includeDetailsWhenNull: false));
            return error.ExitCode;
        }
    }

    private async Task<int> ExecuteOnlineAsync(
        CliOptions options,
        string memUrl,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CheckProfileMismatch(options);

        string baseUrl = memUrl.TrimEnd('/');
        string profileEnv = Env("BACKSEAT_PROFILE").Trim();
        string profileKey = profileEnv.Length > 0 ? profileEnv : options.Profile ?? "";
        string token = Env("BACKSEAT_MEM_TOKEN").Trim();
        using var client = new MemoryRpcClient(baseUrl, token);
        switch (options.Command)
        {
            case "show":
                return await OnlineShowAsync(options, client, profileKey, cancellationToken).ConfigureAwait(false);
            case "apply":
                return await OnlineApplyAsync(options, client, cancellationToken).ConfigureAwait(false);
            case "undo":
                return await OnlineUndoAsync(options, client, cancellationToken).ConfigureAwait(false);
            case "history":
                return await OnlineHistoryAsync(options, client, profileKey, cancellationToken).ConfigureAwait(false);
            case "session":
                return await OnlineCompactAsync(options, client, cancellationToken).ConfigureAwait(false);
            case "memory":
                return await OnlineMemoryAsync(options, client, profileKey, cancellationToken).ConfigureAwait(false);
            case "soul":
                return await OnlineSoulAsync(options, client, profileKey, cancellationToken).ConfigureAwait(false);
            default:
                throw new MemoryOpError(
                    MemoryErrorCodes.InternalError,
                    $"Unsupported command: {options.Command}",
                    "Run backseat-mem --help for supported commands.");
        }
    }

    private async Task<int> OnlineShowAsync(
        CliOptions options,
        MemoryRpcClient client,
        string profileKey,
        CancellationToken cancellationToken)
    {
        var query = new List<string>();
        if (profileKey.Length > 0)
        {
            query.Add("profile=" + Uri.EscapeDataString(profileKey));
        }

        string sessionId = Env("BACKSEAT_SESSION_ID").Trim();
        if (sessionId.Length > 0)
        {
            query.Add("session_id=" + Uri.EscapeDataString(sessionId));
        }

        if (options.Raw)
        {
            query.Add("raw=1");
        }

        string path = "/api/memory" + (query.Count > 0 ? "?" + string.Join("&", query) : "");
        RpcHttpResult result = await client
            .GetAsync(path, StandardTimeout, cancellationToken)
            .ConfigureAwait(false);
        JsonObject response = ParseRemoteResponse(result.Status, result.Body);
        JsonObject payload = ShowFormatter.BuildOnlinePayload(profileKey, response, options.Section, options.Raw);
        WriteShowPayload(payload, options.Format);
        return ExitCodes.Ok;
    }

    private async Task<int> OnlineApplyAsync(
        CliOptions options,
        MemoryRpcClient client,
        CancellationToken cancellationToken)
    {
        OpsInput input = LoadOpsForApply(options, online: true, cancellationToken);
        string reason = options.Reason ?? input.Reason;
        var body = new JsonObject
        {
            ["ops"] = ToJsonArray(input.Ops),
            ["reason"] = reason,
            ["confirm"] = options.Confirm,
            ["dry_run"] = options.DryRun,
        };
        string sessionId = Env("BACKSEAT_SESSION_ID").Trim();
        if (sessionId.Length > 0)
        {
            body["session_id"] = sessionId;
        }

        string profileEnv = Env("BACKSEAT_PROFILE").Trim();
        if (profileEnv.Length > 0)
        {
            body["profile"] = profileEnv;
        }

        RpcHttpResult result = await client
            .PostJsonAsync("/api/memory/ops", body, StandardTimeout, cancellationToken)
            .ConfigureAwait(false);
        if (result.Status is >= 200 and < 300 && input.InboxFilePath is not null)
        {
            try
            {
                File.Delete(input.InboxFilePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        JsonObject response = ParseRemoteResponse(result.Status, result.Body);
        EmitJson(response);
        return ExitCodes.Ok;
    }

    private async Task<int> OnlineUndoAsync(
        CliOptions options,
        MemoryRpcClient client,
        CancellationToken cancellationToken)
    {
        var body = new JsonObject();
        if (options.Rev is int rev)
        {
            body["rev"] = rev;
        }

        string sessionId = Env("BACKSEAT_SESSION_ID").Trim();
        if (sessionId.Length > 0)
        {
            body["session_id"] = sessionId;
        }

        string profileEnv = Env("BACKSEAT_PROFILE").Trim();
        if (profileEnv.Length > 0)
        {
            body["profile"] = profileEnv;
        }

        RpcHttpResult result = await client
            .PostJsonAsync("/api/memory/undo", body, StandardTimeout, cancellationToken)
            .ConfigureAwait(false);
        JsonObject response = ParseRemoteResponse(result.Status, result.Body);
        EmitJson(response);
        return ExitCodes.Ok;
    }

    private async Task<int> OnlineHistoryAsync(
        CliOptions options,
        MemoryRpcClient client,
        string profileKey,
        CancellationToken cancellationToken)
    {
        int limit = NormalizeLimit(options.Limit);
        var query = new List<string>
        {
            "limit=" + limit.ToString(CultureInfo.InvariantCulture),
        };
        if (profileKey.Length > 0)
        {
            query.Add("profile=" + Uri.EscapeDataString(profileKey));
        }

        string sessionId = Env("BACKSEAT_SESSION_ID").Trim();
        if (sessionId.Length > 0)
        {
            query.Add("session_id=" + Uri.EscapeDataString(sessionId));
        }

        RpcHttpResult result = await client
            .GetAsync("/api/memory/history?" + string.Join("&", query), StandardTimeout, cancellationToken)
            .ConfigureAwait(false);
        JsonObject response = ParseRemoteResponse(result.Status, result.Body);
        JsonArray entries = response.TryGetPropertyValue("entries", out JsonNode? entriesNode)
            && entriesNode is JsonArray entriesArray
                ? (JsonArray)entriesArray.DeepClone()
                : new JsonArray();
        EmitJson(new JsonObject
        {
            ["ok"] = true,
            ["profile"] = profileKey,
            ["entries"] = entries,
        });
        return ExitCodes.Ok;
    }

    private async Task<int> OnlineMemoryAsync(
        CliOptions options,
        MemoryRpcClient client,
        string profileKey,
        CancellationToken cancellationToken)
    {
        var query = new List<string>();
        if (profileKey.Length > 0)
        {
            query.Add("profile=" + Uri.EscapeDataString(profileKey));
        }

        string sessionId = Env("BACKSEAT_SESSION_ID").Trim();
        if (sessionId.Length > 0)
        {
            query.Add("session_id=" + Uri.EscapeDataString(sessionId));
        }

        string path;
        switch (options.MemoryCommand)
        {
            case "list":
                path = "/api/memory/files";
                break;
            case "read":
                string target = options.MemoryTarget
                    ?? throw new MemoryOpError(
                        MemoryErrorCodes.ValidationError,
                        "target is required",
                        "Pass a target such as MEMORY.md, a topic slug, or journal/YYYY-MM.");
                query.Add("target=" + Uri.EscapeDataString(target));
                path = "/api/memory/file";
                break;
            case "search":
                string q = options.MemoryQuery
                    ?? throw new MemoryOpError(
                        MemoryErrorCodes.ValidationError,
                        "query is required",
                        "Pass a literal search query.");
                int limit = NormalizeMemorySearchLimit(options.Limit);
                query.Add("q=" + Uri.EscapeDataString(q));
                query.Add("limit=" + limit.ToString(CultureInfo.InvariantCulture));
                path = "/api/memory/search";
                break;
            default:
                throw new MemoryOpError(
                    MemoryErrorCodes.InternalError,
                    $"Unsupported memory command: {options.MemoryCommand}",
                    "Run backseat-mem --help for supported commands.");
        }

        RpcHttpResult result = await client
            .GetAsync(path + (query.Count > 0 ? "?" + string.Join("&", query) : ""), StandardTimeout, cancellationToken)
            .ConfigureAwait(false);
        JsonObject response = ParseRemoteResponse(result.Status, result.Body);
        EmitJson(response);
        return ExitCodes.Ok;
    }

    private async Task<int> OnlineCompactAsync(
        CliOptions options,
        MemoryRpcClient client,
        CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["when"] = options.When,
        };
        RpcHttpResult result = await client
            .PostJsonAsync("/api/session/compact", body, CompactTimeout, cancellationToken)
            .ConfigureAwait(false);
        JsonObject response = ParseRemoteResponse(result.Status, result.Body);
        EmitJson(response);
        return ExitCodes.Ok;
    }

    private async Task<int> OnlineSoulAsync(
        CliOptions options,
        MemoryRpcClient client,
        string profileKey,
        CancellationToken cancellationToken)
    {
        string sessionId = Env("BACKSEAT_SESSION_ID").Trim();
        switch (options.SoulCommand)
        {
            case "show":
            {
                var query = new List<string>();
                if (profileKey.Length > 0)
                {
                    query.Add("profile=" + Uri.EscapeDataString(profileKey));
                }

                if (sessionId.Length > 0)
                {
                    query.Add("session_id=" + Uri.EscapeDataString(sessionId));
                }

                string path = "/api/soul" + (query.Count > 0 ? "?" + string.Join("&", query) : "");
                RpcHttpResult result = await client
                    .GetAsync(path, StandardTimeout, cancellationToken)
                    .ConfigureAwait(false);
                JsonObject response = ParseRemoteResponse(result.Status, result.Body);
                EmitJson(response);
                return ExitCodes.Ok;
            }

            case "update":
            {
                JsonObject body = BuildSoulUpdateBody(options);
                if (sessionId.Length > 0)
                {
                    body["session_id"] = sessionId;
                }

                if (profileKey.Length > 0)
                {
                    body["profile"] = profileKey;
                }

                RpcHttpResult result = await client
                    .PostJsonAsync("/api/soul", body, StandardTimeout, cancellationToken)
                    .ConfigureAwait(false);
                JsonObject response = ParseRemoteResponse(result.Status, result.Body);
                EmitJson(response);
                return ExitCodes.Ok;
            }

            case "undo":
            {
                var body = new JsonObject();
                if (options.Rev is int rev)
                {
                    body["soul_rev"] = rev;
                }

                if (sessionId.Length > 0)
                {
                    body["session_id"] = sessionId;
                }

                if (profileKey.Length > 0)
                {
                    body["profile"] = profileKey;
                }

                RpcHttpResult result = await client
                    .PostJsonAsync("/api/soul/undo", body, StandardTimeout, cancellationToken)
                    .ConfigureAwait(false);
                JsonObject response = ParseRemoteResponse(result.Status, result.Body);
                EmitJson(response);
                return ExitCodes.Ok;
            }

            default:
                throw new MemoryOpError(
                    MemoryErrorCodes.InternalError,
                    $"Unsupported soul command: {options.SoulCommand}",
                    "Run backseat-mem --help for supported commands.");
        }
    }

    private int ExecuteOffline(CliOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.Equals(options.Command, "session", StringComparison.Ordinal)
            && string.Equals(options.SessionCommand, "compact", StringComparison.Ordinal))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.NotApplicable,
                "Session compaction requires a running Backseat instance",
                "Start Backseat, then run backseat-mem session compact again.");
        }

        if (string.Equals(options.Command, "soul", StringComparison.Ordinal))
        {
            return OfflineSoul(options, cancellationToken);
        }

        AppConfig cfg = LoadOfflineConfig(options.ConfigPath);
        string profile = OfflineProfile(cfg, options);
        return options.Command switch
        {
            "show" => OfflineShow(options, cfg, profile),
            "apply" => OfflineApply(options, cfg, profile, cancellationToken),
            "undo" => OfflineUndo(options, cfg, profile),
            "history" => OfflineHistory(options, cfg, profile),
            "memory" => OfflineMemory(options, cfg, profile),
            _ => throw new MemoryOpError(
                MemoryErrorCodes.InternalError,
                $"Unsupported command: {options.Command}",
                "Run backseat-mem --help for supported commands."),
        };
    }

    private int OfflineSoul(CliOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        AppConfig cfg = LoadOfflineConfig(options.ConfigPath);
        string profile = OfflineProfile(cfg, options);
        string configDir = Path.GetDirectoryName(Path.GetFullPath(options.ConfigPath))
            ?? Directory.GetCurrentDirectory();
        var store = new SoulStore(Path.Combine(configDir, SoulStore.FileName));
        switch (options.SoulCommand)
        {
            case "show":
            {
                SoulStyleState state = store.ReadStyleState(profile);
                EmitJson(new JsonObject
                {
                    ["ok"] = true,
                    ["soul_rev"] = store.CurrentRevision,
                    ["summary"] = SoulStyleCodec.FormatSummary(state),
                    ["soul"] = MemoryJson.SoulStyleJson(state),
                });
                return ExitCodes.Ok;
            }

            case "update":
            {
                SoulUpdateResult result = store.ApplyStructuredUpdate(
                    BuildSoulUpdateRequest(options),
                    MemoryOrigin.Cli,
                    profileKey: profile);
                EmitJson(MemoryJson.SoulUpdateResultJson(result));
                return ExitCodes.Ok;
            }

            case "undo":
            {
                SoulUpdateResult result = store.Undo(options.Rev, MemoryOrigin.Cli);
                EmitJson(MemoryJson.SoulUpdateResultJson(result));
                return ExitCodes.Ok;
            }

            default:
                throw new MemoryOpError(
                    MemoryErrorCodes.InternalError,
                    $"Unsupported soul command: {options.SoulCommand}",
                    "Run backseat-mem --help for supported commands.");
        }
    }

    private static JsonObject BuildSoulUpdateBody(CliOptions options)
    {
        var body = new JsonObject();
        if (options.Tone is not null)
        {
            body["tone"] = options.Tone;
        }

        if (options.ReplyLength is not null)
        {
            body["reply_length"] = options.ReplyLength;
        }

        if (options.SpoilerGuard is not null)
        {
            body["spoiler_guard"] = options.SpoilerGuard;
        }

        if (options.AddFocusAreas.Count > 0)
        {
            body["add_focus_areas"] = StringArrayNode(options.AddFocusAreas);
        }

        if (options.RemoveFocusAreas.Count > 0)
        {
            body["remove_focus_areas"] = StringArrayNode(options.RemoveFocusAreas);
        }

        if (options.AddInstruction is not null)
        {
            body["add_custom_instruction"] = options.AddInstruction;
        }

        if (options.RemoveInstruction is not null)
        {
            body["remove_custom_instruction"] = options.RemoveInstruction;
        }

        if (options.SetInstructions is not null)
        {
            body["set_custom_instructions"] = options.SetInstructions;
        }

        if (options.Reason is not null)
        {
            body["reason"] = options.Reason;
        }

        return body;
    }

    private static SoulUpdateRequest BuildSoulUpdateRequest(CliOptions options) => new()
    {
        Tone = options.Tone,
        ReplyLength = options.ReplyLength,
        SpoilerGuard = options.SpoilerGuard,
        AddFocusAreas = options.AddFocusAreas.Count > 0 ? options.AddFocusAreas.ToArray() : null,
        RemoveFocusAreas = options.RemoveFocusAreas.Count > 0 ? options.RemoveFocusAreas.ToArray() : null,
        AddCustomInstruction = options.AddInstruction,
        RemoveCustomInstruction = options.RemoveInstruction,
        SetCustomInstructions = options.SetInstructions,
        Reason = options.Reason,
    };

    private static JsonArray StringArrayNode(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (string value in values)
        {
            array.Add(JsonValue.Create(value));
        }

        return array;
    }

    private int ExecuteValidate(CliOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        (List<JsonObject> ops, string reason) = LoadOpsForValidation(options, cancellationToken);
        string profileKey = !string.IsNullOrEmpty(options.Profile) ? options.Profile : "poe2";
        string schemaKey = string.Equals(profileKey, "poe2", StringComparison.Ordinal) ? "poe2" : "generic";
        AppConfig? cfg = null;
        try
        {
            cfg = _options.ConfigLoader.Load(options.ConfigPath, createIfMissing: false);
        }
        catch (Exception)
        {
            cfg = null;
        }

        if (cfg is not null)
        {
            profileKey = !string.IsNullOrEmpty(options.Profile) ? options.Profile : cfg.ActiveProfileKey;
            if (cfg.Profiles.TryGetValue(profileKey, out GameProfile? profile))
            {
                schemaKey = profile.MemorySchema;
            }
            else
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.NotApplicable,
                    $"Unknown profile: {profileKey}",
                    "Use a profile key from config.toml.");
            }
        }

        var validatePayload = new JsonObject
        {
            ["ops"] = ToJsonArray(ops),
            ["reason"] = reason,
        };
        try
        {
            MemSchema.ValidateOpsPayload(validatePayload, schemaKey);
        }
        catch (MemoryOpError error) when (string.IsNullOrEmpty(error.Hint))
        {
            throw new MemoryOpError(
                error.Code,
                error.Message,
                "Fix the ops JSON once and retry.",
                error.Details);
        }

        EmitJson(new JsonObject
        {
            ["ok"] = true,
            ["valid"] = true,
            ["profile"] = profileKey,
            ["ops"] = ops.Count,
        });
        return ExitCodes.Ok;
    }

    private int OfflineShow(CliOptions options, AppConfig cfg, string profileKey)
    {
        using IMemoryService service = CreateService(cfg, acquireLock: false, strictLock: false);
        MemoryView view = service.View(profileKey);
        IReadOnlyList<GearSlotInfo> slots = service.GearSlots(profileKey);
        HandoffInfo? handoff = service.GetHandoff(profileKey);
        string gearFile = "";
        string characterFile = "";
        string handoffFile = "";
        if (cfg.Profiles.TryGetValue(profileKey, out GameProfile? profile))
        {
            gearFile = profile.GearFile;
            characterFile = profile.CharacterFile;
            handoffFile = profile.HandoffFile;
        }

        Dictionary<string, string>? rawTexts = null;
        if (options.Raw)
        {
            rawTexts = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["gear"] = SafeReadText(gearFile),
                ["character"] = SafeReadText(characterFile),
                ["handoff"] = SafeReadText(handoffFile),
            };
        }

        JsonObject payload = ShowFormatter.BuildOfflinePayload(
            profileKey,
            view,
            slots,
            gearFile,
            handoff,
            options.Section,
            options.Raw,
            rawTexts);
        WriteShowPayload(payload, options.Format);
        return ExitCodes.Ok;
    }

    private int OfflineApply(
        CliOptions options,
        AppConfig cfg,
        string profileKey,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        OpsInput input = LoadOpsForApply(options, online: false, cancellationToken);
        string reason = options.Reason ?? input.Reason;
        var request = new OpsRequest
        {
            Ops = input.Ops,
            Reason = reason,
            Confirm = options.Confirm,
            DryRun = options.DryRun,
        };
        using IMemoryService service = CreateService(cfg, acquireLock: true, strictLock: true);
        ApplyResult result = service.Apply(profileKey, request, MemoryOrigin.Cli, sessionId: null);
        EmitJson(MemoryJson.ApplyResultJson(result, richChanges: false));
        return ExitCodes.Ok;
    }

    private int OfflineUndo(CliOptions options, AppConfig cfg, string profileKey)
    {
        using IMemoryService service = CreateService(cfg, acquireLock: true, strictLock: true);
        ApplyResult result = service.Undo(profileKey, options.Rev, MemoryOrigin.Cli);
        EmitJson(MemoryJson.ApplyResultJson(result, richChanges: false));
        return ExitCodes.Ok;
    }

    private int OfflineHistory(CliOptions options, AppConfig cfg, string profileKey)
    {
        int limit = NormalizeLimit(options.Limit);
        using IMemoryService service = CreateService(cfg, acquireLock: false, strictLock: false);
        IReadOnlyList<MemoryHistoryEntry> entries = service.History(profileKey, limit);
        EmitJson(new JsonObject
        {
            ["ok"] = true,
            ["profile"] = profileKey,
            ["entries"] = MemoryJson.HistoryEntriesJson(entries),
        });
        return ExitCodes.Ok;
    }

    private int OfflineMemory(CliOptions options, AppConfig cfg, string profileKey)
    {
        using IMemoryService service = CreateService(cfg, acquireLock: false, strictLock: false);
        switch (options.MemoryCommand)
        {
            case "list":
            {
                IReadOnlyList<MemoryFileEntry> files = service.ListMemoryFiles(profileKey);
                EmitJson(new JsonObject
                {
                    ["ok"] = true,
                    ["profile"] = profileKey,
                    ["files"] = MemoryJson.MemoryFilesJson(files),
                });
                return ExitCodes.Ok;
            }
            case "read":
            {
                string target = options.MemoryTarget
                    ?? throw new MemoryOpError(
                        MemoryErrorCodes.ValidationError,
                        "target is required",
                        "Pass a target such as MEMORY.md, a topic slug, or journal/YYYY-MM.");
                string content = service.ReadMemoryFile(profileKey, target);
                EmitJson(new JsonObject
                {
                    ["ok"] = true,
                    ["profile"] = profileKey,
                    ["target"] = target.Trim(),
                    ["content"] = content,
                });
                return ExitCodes.Ok;
            }
            case "search":
            {
                string query = options.MemoryQuery
                    ?? throw new MemoryOpError(
                        MemoryErrorCodes.ValidationError,
                        "query is required",
                        "Pass a literal search query.");
                int limit = NormalizeMemorySearchLimit(options.Limit);
                IReadOnlyList<MemorySearchHit> hits = service.SearchMemory(profileKey, query, limit);
                EmitJson(new JsonObject
                {
                    ["ok"] = true,
                    ["profile"] = profileKey,
                    ["query"] = query,
                    ["hits"] = MemoryJson.MemorySearchHitsJson(hits),
                });
                return ExitCodes.Ok;
            }
            default:
                throw new MemoryOpError(
                    MemoryErrorCodes.InternalError,
                    $"Unsupported memory command: {options.MemoryCommand}",
                    "Run backseat-mem --help for supported commands.");
        }
    }

    private static int NormalizeMemorySearchLimit(int value)
    {
        if (value < 1)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                "memory search limit must be at least 1",
                "Pass --limit between 1 and 50.");
        }

        return Math.Min(value, MemoryGuardrails.MaxSearchLimit);
    }

    private IMemoryService CreateService(AppConfig cfg, bool acquireLock, bool strictLock)
    {
        if (_options.ServiceFactory is not null)
        {
            return _options.ServiceFactory(cfg, acquireLock, strictLock);
        }

        return new MemoryService(cfg, acquireLock: acquireLock, strictLock: strictLock);
    }

    private AppConfig LoadOfflineConfig(string configPath)
    {
        try
        {
            return _options.ConfigLoader.Load(configPath, createIfMissing: false);
        }
        catch (Exception ex)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.IoError,
                $"Could not load config {configPath}: {ex.Message}",
                "Pass --config with the path to a valid config.toml.");
        }
    }

    private static string OfflineProfile(AppConfig cfg, CliOptions options)
    {
        string key = !string.IsNullOrEmpty(options.Profile) ? options.Profile : cfg.ActiveProfileKey;
        if (!cfg.Profiles.ContainsKey(key))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.NotApplicable,
                $"Unknown profile: {key}",
                "Use a profile key from config.toml.");
        }

        return key;
    }

    private void CheckProfileMismatch(CliOptions options)
    {
        string requested = options.Profile ?? "";
        string envProfile = Env("BACKSEAT_PROFILE").Trim();
        if (requested.Length > 0
            && envProfile.Length > 0
            && !string.Equals(requested, envProfile, StringComparison.Ordinal))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ProfileMismatch,
                $"Profile '{requested}' does not match the session profile '{envProfile}'",
                "Omit --profile or use the profile bound to this session.");
        }
    }

    private OpsInput LoadOpsForApply(CliOptions options, bool online, CancellationToken cancellationToken)
    {
        if (options.OpsJson is not null)
        {
            (List<JsonObject> ops, string reason) = ParseOpsJsonString(options.OpsJson, cancellationToken);
            return new OpsInput(ops, reason, null);
        }

        string? file = options.File;
        if (file is null || string.Equals(file, "-", StringComparison.Ordinal))
        {
            string text = ReadStdin(cancellationToken);
            (List<JsonObject> stdinOps, string stdinReason) =
                ParseOpsText(Encoding.UTF8.GetBytes(text), "<stdin>");
            return new OpsInput(stdinOps, stdinReason, null);
        }

        if (online)
        {
            string resolved = ResolveInboxPath(file);
            (List<JsonObject> fileOps, string fileReason) = LoadOpsFile(resolved);
            return new OpsInput(fileOps, fileReason, resolved);
        }

        (List<JsonObject> offlineOps, string offlineReason) = LoadOpsFile(file);
        return new OpsInput(offlineOps, offlineReason, null);
    }

    private (List<JsonObject> Ops, string Reason) LoadOpsForValidation(
        CliOptions options,
        CancellationToken cancellationToken)
    {
        if (options.OpsJson is not null)
        {
            return ParseOpsJsonString(options.OpsJson, cancellationToken);
        }

        string file = options.File ?? "-";
        if (string.Equals(file, "-", StringComparison.Ordinal))
        {
            string text = ReadStdin(cancellationToken);
            return ParseOpsText(Encoding.UTF8.GetBytes(text), "<stdin>");
        }

        cancellationToken.ThrowIfCancellationRequested();
        return LoadOpsFile(file);
    }

    private (List<JsonObject> Ops, string Reason) ParseOpsJsonString(
        string raw,
        CancellationToken cancellationToken)
    {
        if (string.Equals(raw, "-", StringComparison.Ordinal))
        {
            string text = ReadStdin(cancellationToken);
            return ParseOpsText(Encoding.UTF8.GetBytes(text), "<stdin>");
        }

        return ParseOpsText(Encoding.UTF8.GetBytes(raw), "<ops-json>");
    }

    private string ReadStdin(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Task<string> readTask = Task.Run(() => _options.Stdin.ReadToEnd(), CancellationToken.None);
        try
        {
            return readTask.WaitAsync(cancellationToken).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            _ = readTask.ContinueWith(
                static task => _ = task.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            throw;
        }
    }

    private static (List<JsonObject> Ops, string Reason) LoadOpsFile(string path)
    {
        string name = Path.GetFileName(path);
        byte[] raw;
        try
        {
            raw = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.IoError,
                $"Ops file not found: {name}",
                "Write the ops JSON file first, then run apply.");
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.IoError,
                $"Could not read ops file {name}: {ex.Message}",
                "Check that the file exists and is readable.");
        }

        return ParseOpsText(raw, name);
    }

    private static (List<JsonObject> Ops, string Reason) ParseOpsText(byte[] raw, string source)
    {
        if (raw.Length > MaxOpsBytes)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"{source} exceeds the 64 KB limit",
                "Split the batch into smaller op files of at most 64 KB.");
        }

        string text;
        try
        {
            text = StrictUtf8.GetString(raw);
        }
        catch (DecoderFallbackException)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.InvalidJson,
                $"{source} is not valid UTF-8",
                "Write the ops file as UTF-8 JSON.");
        }

        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(text);
        }
        catch (JsonException ex)
        {
            long line = (ex.LineNumber ?? 0) + 1;
            long column = (ex.BytePositionInLine ?? 0) + 1;
            string message = ex.Message;
            int detailIndex = message.IndexOf(" LineNumber:", StringComparison.Ordinal);
            if (detailIndex >= 0)
            {
                message = message[..detailIndex];
            }

            message = message.TrimEnd('.');
            throw new MemoryOpError(
                MemoryErrorCodes.InvalidJson,
                $"{source} is not valid JSON: {message} at line {line.ToString(CultureInfo.InvariantCulture)} column {column.ToString(CultureInfo.InvariantCulture)}",
                "Write one JSON object, for example {\"ops\": [{\"op\": \"gear.remove\", \"slot\": \"Ring 1\"}]}.");
        }

        if (parsed is not JsonObject obj)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"{source} must contain a JSON object at the top level",
                "Use {\"ops\": [...]} or a single op object with an \"op\" key.");
        }

        JsonArray opsRaw;
        string reason;
        if (obj.ContainsKey("ops"))
        {
            var extra = new List<string>();
            foreach (KeyValuePair<string, JsonNode?> pair in obj)
            {
                if (!string.Equals(pair.Key, "ops", StringComparison.Ordinal)
                    && !string.Equals(pair.Key, "reason", StringComparison.Ordinal))
                {
                    extra.Add(pair.Key);
                }
            }

            if (extra.Count > 0)
            {
                extra.Sort(StringComparer.Ordinal);
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    $"{source} has unknown top-level keys: {string.Join(", ", extra)}",
                    "Allowed top-level keys are \"ops\" and \"reason\".");
            }

            if (obj["ops"] is not JsonArray opsArray)
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    $"{source}: \"ops\" must be a list",
                    "Send {\"ops\": [ ... ]} with one object per op.");
            }

            opsRaw = opsArray;
            reason = "";
            if (obj.TryGetPropertyValue("reason", out JsonNode? reasonNode))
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
                        $"{source}: \"reason\" must be a string",
                        "Omit reason or pass a plain string.");
                }
            }
        }
        else
        {
            if (!obj.ContainsKey("op"))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    $"{source} must be an ops envelope or a single op object",
                    "Use {\"ops\": [...]} or an object with an \"op\" key.");
            }

            opsRaw = new JsonArray(obj.DeepClone());
            reason = "";
        }

        var ops = new List<JsonObject>();
        for (int index = 0; index < opsRaw.Count; index++)
        {
            if (opsRaw[index] is not JsonObject item)
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    $"ops[{index.ToString(CultureInfo.InvariantCulture)}] must be an object",
                    "Each entry in ops must be a JSON object with an op key.");
            }

            if (!item.TryGetPropertyValue("op", out JsonNode? opNode)
                || opNode is not JsonValue opValue
                || !opValue.TryGetValue<string>(out string? opName)
                || string.IsNullOrWhiteSpace(opName))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    $"ops[{index.ToString(CultureInfo.InvariantCulture)}] is missing a string 'op' key",
                    "Every op object needs an op name such as gear.set.");
            }

            ops.Add((JsonObject)item.DeepClone());
        }

        return (ops, reason);
    }

    private string ResolveInboxPath(string raw)
    {
        string trimmed = raw.TrimEnd('/', '\\');
        string name = Path.GetFileName(trimmed.Length > 0 ? trimmed : raw);
        if (!InboxNameRegex.IsMatch(name))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.BadInboxPath,
                $"Invalid ops file name: {name}",
                "Use a name like op-1.json (letters, digits, _ and -, up to 64 characters).");
        }

        string resolved = ResolveFinalPath(Path.GetFullPath(raw));
        string inboxEnv = Env("BACKSEAT_INBOX").Trim();
        if (inboxEnv.Length == 0)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.BadInboxPath,
                "BACKSEAT_INBOX is not set for this session",
                "Run apply from the Backseat session shim.");
        }

        string inbox = ResolveFinalPath(Path.GetFullPath(inboxEnv));
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        string normalizedResolved = TrimTrailingSeparators(resolved);
        string normalizedInbox = TrimTrailingSeparators(inbox);
        string inboxPrefix = normalizedInbox.EndsWith(Path.DirectorySeparatorChar)
            ? normalizedInbox
            : normalizedInbox + Path.DirectorySeparatorChar;
        bool inside = string.Equals(normalizedResolved, normalizedInbox, comparison)
            || normalizedResolved.StartsWith(inboxPrefix, comparison);
        if (!inside)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.BadInboxPath,
                $"Ops file must live inside the session inbox: {raw}",
                "Write the ops file inside BACKSEAT_INBOX and pass its path.");
        }

        if (string.Equals(normalizedResolved, normalizedInbox, comparison))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.BadInboxPath,
                "Ops path must name a file inside the session inbox",
                "Use a file name like op-1.json.");
        }

        return resolved;
    }

    private static string TrimTrailingSeparators(string path)
    {
        string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return trimmed.Length == 0 ? path : trimmed;
    }

    private static string ResolveFinalPath(string fullPath)
    {
        string? root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root))
        {
            return fullPath;
        }

        string current = root;
        string[] segments = fullPath[root.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        foreach (string segment in segments)
        {
            string candidate = Path.Combine(current, segment);
            string? target = null;
            try
            {
                FileSystemInfo? info = null;
                if (Directory.Exists(candidate))
                {
                    info = new DirectoryInfo(candidate);
                }
                else if (File.Exists(candidate))
                {
                    info = new FileInfo(candidate);
                }

                if (info?.LinkTarget is not null)
                {
                    FileSystemInfo? resolved = info.ResolveLinkTarget(returnFinalTarget: true);
                    if (resolved is not null)
                    {
                        target = resolved.FullName;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException
                or UnauthorizedAccessException
                or PlatformNotSupportedException)
            {
                target = null;
            }

            current = target ?? candidate;
        }

        return current;
    }

    private static int NormalizeLimit(int value)
    {
        if (value < 1)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                "history limit must be at least 1",
                "Pass --limit between 1 and 100.");
        }

        return Math.Min(value, 100);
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

    private void WriteShowPayload(JsonObject payload, string format)
    {
        if (string.Equals(format, "text", StringComparison.Ordinal))
        {
            _options.Stdout.Write(ShowFormatter.FormatText(payload));
            _options.Stdout.Flush();
            return;
        }

        EmitJson(payload);
    }

    private void EmitJson(JsonObject payload)
    {
        _options.Stdout.Write(MemoryJson.Serialize(payload));
        _options.Stdout.Write("\n");
        _options.Stdout.Flush();
    }

    private string Env(string name) => _options.GetEnvironmentVariable(name) ?? "";

    private static JsonArray ToJsonArray(IEnumerable<JsonObject> ops)
    {
        var array = new JsonArray();
        foreach (JsonObject op in ops)
        {
            array.Add(op.DeepClone());
        }

        return array;
    }

    private static JsonObject ParseRemoteResponse(int status, string raw)
    {
        JsonObject? obj = DecodeJsonObject(raw);
        if (status is >= 200 and < 300)
        {
            if (obj is null)
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.InternalError,
                    $"Backseat returned an invalid response (HTTP {status.ToString(CultureInfo.InvariantCulture)})",
                    "Check the Backseat logs for details.");
            }

            if (obj.TryGetPropertyValue("ok", out JsonNode? okNode)
                && okNode is JsonValue okValue
                && okValue.TryGetValue<bool>(out bool ok)
                && !ok)
            {
                throw RemoteErrorFrom(obj, status);
            }

            if (!obj.ContainsKey("ok"))
            {
                obj["ok"] = true;
            }

            return obj;
        }

        throw RemoteErrorFrom(obj ?? new JsonObject(), status);
    }

    private static JsonObject? DecodeJsonObject(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(raw) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static RemoteError RemoteErrorFrom(JsonObject obj, int status)
    {
        JsonObject payload = NormalizeRemoteError(obj, status);
        int exitCode = payload.TryGetPropertyValue("exit_code", out JsonNode? exitNode)
            && TryGetInt(exitNode, out int parsedExit)
                ? parsedExit
                : ExitCodes.Internal;
        string message = payload.TryGetPropertyValue("message", out JsonNode? messageNode)
            && messageNode is JsonValue messageValue
            && messageValue.TryGetValue<string>(out string? messageText)
                ? messageText
                : "Remote memory request failed";
        return new RemoteError(payload, exitCode, message);
    }

    private static JsonObject NormalizeRemoteError(JsonObject obj, int status)
    {
        string? code = null;
        if (obj.TryGetPropertyValue("code", out JsonNode? codeNode)
            && codeNode is JsonValue codeValue
            && codeValue.TryGetValue<string>(out string? codeText)
            && !string.IsNullOrEmpty(codeText))
        {
            code = codeText;
        }

        code ??= status switch
        {
            401 => MemoryErrorCodes.Unauthorized,
            504 => MemoryErrorCodes.Timeout,
            503 => MemoryErrorCodes.Unreachable,
            400 => MemoryErrorCodes.InvalidJson,
            409 or 422 => MemoryErrorCodes.ValidationError,
            _ => MemoryErrorCodes.InternalError,
        };

        int exitCode = MemoryErrorMap.ExitCodeFor(code);
        if (obj.TryGetPropertyValue("exit_code", out JsonNode? exitNode)
            && TryGetInt(exitNode, out int parsedExit))
        {
            exitCode = parsedExit;
        }

        string? message = null;
        if (obj.TryGetPropertyValue("message", out JsonNode? messageNode)
            && messageNode is JsonValue messageValue
            && messageValue.TryGetValue<string>(out string? messageText)
            && !string.IsNullOrEmpty(messageText))
        {
            message = messageText;
        }

        message ??= status == 401
            ? "Backseat rejected the memory capability token"
            : $"Backseat request failed (HTTP {status.ToString(CultureInfo.InvariantCulture)})";

        string hint = "";
        if (obj.TryGetPropertyValue("hint", out JsonNode? hintNode)
            && hintNode is JsonValue hintValue
            && hintValue.TryGetValue<string>(out string? hintText))
        {
            hint = hintText;
        }

        var payload = new JsonObject
        {
            ["ok"] = false,
            ["code"] = code,
            ["exit_code"] = exitCode,
            ["message"] = message,
            ["hint"] = hint,
        };
        if (obj.TryGetPropertyValue("details", out JsonNode? detailsNode)
            && detailsNode is JsonObject details)
        {
            payload["details"] = details.DeepClone();
        }

        return payload;
    }

    private static bool TryGetInt(JsonNode? node, out int value)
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

    private sealed record OpsInput(List<JsonObject> Ops, string Reason, string? InboxFilePath);

    private sealed class RemoteError : Exception
    {
        public RemoteError(JsonObject payload, int exitCode, string message)
            : base(message)
        {
            Payload = payload;
            ExitCode = exitCode;
        }

        public JsonObject Payload { get; }

        public int ExitCode { get; }
    }
}
