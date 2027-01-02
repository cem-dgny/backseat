using System.Globalization;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Rpc;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Rpc;

internal sealed class StubMemoryService : IMemoryService
{
    public Dictionary<string, string> Sessions { get; } = new(StringComparer.Ordinal);

    public MemoryOpError? ApplyError { get; set; }

    public MemoryOpError? UndoError { get; set; }

    public MemoryOpError? HistoryError { get; set; }

    public MemoryOpError? ViewError { get; set; }

    public MemoryOpError? ClearHandoffError { get; set; }

    public HandoffInfo? HandoffValue { get; set; }

    public int NextRev { get; set; } = 10;

    public List<(string Profile, OpsRequest Request, MemoryOrigin Origin, string? SessionId)> ApplyCalls { get; } = [];

    public List<(string Profile, int? Rev, MemoryOrigin Origin)> UndoCalls { get; } = [];

    public List<(string Profile, int Limit)> HistoryCalls { get; } = [];

    public List<(string Profile, MemoryOrigin Origin)> ClearHandoffCalls { get; } = [];

    public MemoryView View(string profileKey)
    {
        if (ViewError is not null)
        {
            throw ViewError;
        }

        return new MemoryView
        {
            Profile = profileKey,
            SchemaKey = "poe2",
            Rev = NextRev,
            Sections = ["gear", "skills", "character", "goals", "notes"],
            Character = new CharacterInfoView
            {
                Name = "Exile",
                CharClass = "Witch",
                Ascendancy = "Lich",
                Level = 42,
            },
            Skills = [],
            Passives = null,
            Loadout = [],
            Goals = [],
            Notes = [],
            UpdatedAt = "",
        };
    }

    public IReadOnlyList<GearSlotInfo> GearSlots(string profileKey) => [];

    public ApplyResult Apply(string profileKey, OpsRequest request, MemoryOrigin origin, string? sessionId = null)
    {
        if (ApplyError is not null)
        {
            throw ApplyError;
        }

        ApplyCalls.Add((profileKey, request, origin, sessionId));
        NextRev++;
        string summary = "Updated Weapon -> Brimstone Weaver";
        return new ApplyResult
        {
            Rev = NextRev,
            Summary = summary,
            Changes =
            [
                new ChangeSummary
                {
                    Kind = ChangeKind.Gear,
                    Label = summary,
                    Rev = NextRev,
                    Origin = origin,
                },
            ],
            DryRun = request.DryRun,
        };
    }

    public ApplyResult Undo(string profileKey, int? rev = null, MemoryOrigin origin = MemoryOrigin.Undo)
    {
        if (UndoError is not null)
        {
            throw UndoError;
        }

        UndoCalls.Add((profileKey, rev, origin));
        NextRev++;
        return new ApplyResult
        {
            Rev = NextRev,
            Summary = "Undid revision",
            Changes =
            [
                new ChangeSummary
                {
                    Kind = ChangeKind.Gear,
                    Label = "Undid revision",
                    Rev = NextRev,
                    Origin = origin,
                    Undoes = rev ?? 1,
                },
            ],
            DryRun = false,
        };
    }

    public IReadOnlyList<MemoryHistoryEntry> History(string profileKey, int limit = 20)
    {
        if (HistoryError is not null)
        {
            throw HistoryError;
        }

        HistoryCalls.Add((profileKey, limit));
        return
        [
            new MemoryHistoryEntry
            {
                Rev = 10,
                Ts = "2026-12-16T00:00:00Z",
                Origin = MemoryOrigin.Agent,
                Summary = "Updated Weapon",
                Kinds = [ChangeKind.Gear],
                Files = ["character"],
                Reason = "",
                Undone = false,
                Undoable = true,
            },
        ];
    }

    public HandoffInfo? GetHandoff(string profileKey) =>
        HandoffValue is null ? null : HandoffValue with { Profile = profileKey };

    public ApplyResult WriteHandoff(
        string profileKey,
        Handoff handoff,
        MemoryOrigin origin = MemoryOrigin.Compaction) =>
        throw new NotSupportedException();

    public ApplyResult? ClearHandoff(string profileKey, MemoryOrigin origin)
    {
        if (ClearHandoffError is not null)
        {
            throw ClearHandoffError;
        }

        ClearHandoffCalls.Add((profileKey, origin));
        if (HandoffValue is null)
        {
            return null;
        }

        HandoffValue = null;
        NextRev++;
        return new ApplyResult
        {
            Rev = NextRev,
            Summary = "Cleared session handoff",
            Changes =
            [
                new ChangeSummary
                {
                    Kind = ChangeKind.Handoff,
                    Label = "Cleared session handoff",
                    Rev = NextRev,
                    Origin = origin,
                },
            ],
        };
    }

    public IReadOnlyList<string> RenderPromptParts(string profileKey, string liveCharacter = "") => [];

    public string RenderUpdateContext(string profileKey, IReadOnlySet<ChangeKind> kinds) => "";

    public void BeginTurn(TurnContext ctx)
    {
    }

    public void EndTurn(string turnId)
    {
    }

    public void BindSession(string sessionId, string profileKey) => Sessions[sessionId] = profileKey;

    public string? SessionProfile(string sessionId) =>
        Sessions.TryGetValue(sessionId, out string? profile) ? profile : null;

    public MemoryEvent? Reconcile(string profileKey) => null;

    public void AddListener(Action<MemoryEvent> listener)
    {
    }

    public void Close()
    {
    }

    public void Dispose()
    {
    }
}

internal sealed class RecordingRpcBus : IMemoryRpcEventBus
{
    private readonly object _gate = new();

    public string? TurnId { get; set; }

    public List<(string TurnId, string Label, bool Done)> Steps { get; } = [];

    public List<(string TurnId, JsonObject Op)> AppliedMutations { get; } = [];

    public string? ActiveTurnId() => TurnId;

    public void EmitToolStep(string turnId, string label, bool done)
    {
        lock (_gate)
        {
            Steps.Add((turnId, label, done));
        }
    }

    public void RecordAppliedMutation(string turnId, JsonObject op)
    {
        lock (_gate)
        {
            AppliedMutations.Add((turnId, (JsonObject)op.DeepClone()));
        }
    }
}

internal static class RpcTestSupport
{
    public static JsonObject ToolCall(string name, JsonObject arguments, int id = 1) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["method"] = "tools/call",
        ["params"] = new JsonObject
        {
            ["name"] = name,
            ["arguments"] = arguments,
        },
    };

    public static async Task<JsonObject> PostToolCallAsync(
        RpcTestHost host,
        string name,
        JsonObject arguments)
    {
        (int status, JsonNode? body) = await host.SendAsync(
            HttpMethod.Post,
            MemoryMcpHandler.EndpointPath,
            ToolCall(name, arguments),
            configure: request =>
                request.Headers.TryAddWithoutValidation(MemoryRpcApp.SessionHeader, "s1"));
        Assert.Equal(200, status);
        return Assert.IsType<JsonObject>(body);
    }

    public static async Task<(bool IsError, JsonObject Payload)> CallToolResultAsync(
        RpcTestHost host,
        string name,
        JsonObject arguments)
    {
        JsonObject response = await PostToolCallAsync(host, name, arguments);
        JsonObject result = Assert.IsType<JsonObject>(response["result"]);
        bool isError = result["isError"]!.GetValue<bool>();
        string text = result["content"]!.AsArray()[0]!["text"]!.GetValue<string>();
        return (isError, Assert.IsType<JsonObject>(JsonNode.Parse(text)));
    }

    public static async Task<JsonObject> CallToolAsync(
        RpcTestHost host,
        string name,
        JsonObject arguments)
    {
        (bool isError, JsonObject payload) = await CallToolResultAsync(host, name, arguments);
        Assert.False(isError, payload.ToJsonString());
        return payload;
    }

    public static AppConfig CreateConfig(TempDirectory temp, bool memoryEnabled = true)
    {
        string profiles = temp.CreateDirectory("profiles");
        string poe2Prompt = temp.WriteFile(
            "profiles/poe2.md",
            "# Build Guide\nTarget build: Chaos Dot Witch\n");
        var poe2 = new GameProfile("poe2", "Path of Exile 2")
        {
            PromptFile = poe2Prompt,
            GearFile = Path.Combine(profiles, "poe2_gear.md"),
            CharacterFile = Path.Combine(profiles, "poe2_character.json"),
            HandoffFile = Path.Combine(profiles, "poe2_handoff.md"),
            MemorySchema = "poe2",
        };
        var general = new GameProfile("general", "General Gaming")
        {
            CharacterFile = Path.Combine(profiles, "general_character.json"),
            HandoffFile = Path.Combine(profiles, "general_handoff.md"),
            MemorySchema = "generic",
        };
        var cfg = new AppConfig
        {
            ActiveProfileKey = "poe2",
            Profiles = new Dictionary<string, GameProfile>(StringComparer.Ordinal)
            {
                ["poe2"] = poe2,
                ["general"] = general,
            },
        };
        cfg.Memory.Enabled = memoryEnabled;
        return cfg;
    }

    public static async Task<(int Status, string Body)> SendRawRequestAsync(
        string baseUrl,
        string rawRequest)
    {
        Uri uri = new(baseUrl);
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(uri.Host, uri.Port);
        using NetworkStream stream = tcp.GetStream();
        byte[] bytes = Encoding.ASCII.GetBytes(rawRequest);
        await stream.WriteAsync(bytes);
        await stream.FlushAsync();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string response = await reader.ReadToEndAsync();
        int split = response.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        string head = split >= 0 ? response[..split] : response;
        string body = split >= 0 ? response[(split + 4)..] : "";
        string[] statusParts = head.Split("\r\n")[0].Split(' ');
        int status = int.Parse(statusParts[1], CultureInfo.InvariantCulture);
        return (status, body);
    }
}

internal sealed class RpcTestHost : IAsyncDisposable
{
    private readonly TempDirectory _temp;

    private RpcTestHost(
        TempDirectory temp,
        AppConfig cfg,
        IMemoryService memory,
        MemoryRpcApp app,
        LoopbackHttpServer server,
        HttpClient client,
        string token)
    {
        _temp = temp;
        Cfg = cfg;
        Memory = memory;
        App = app;
        Server = server;
        Client = client;
        Token = token;
    }

    public TempDirectory Temp => _temp;

    public AppConfig Cfg { get; }

    public IMemoryService Memory { get; }

    public MemoryRpcApp App { get; }

    public LoopbackHttpServer Server { get; }

    public HttpClient Client { get; }

    public string Token { get; }

    public string BaseUrl => Server.BaseUrl;

    public static RpcTestHost Start(
        bool memoryEnabled = true,
        IMemoryService? memory = null,
        Func<string, Task<string>>? onCompact = null,
        IMemoryRpcEventBus? bus = null)
    {
        var temp = new TempDirectory();
        AppConfig cfg = RpcTestSupport.CreateConfig(temp, memoryEnabled);
        IMemoryService service = memory ?? new MemoryService(cfg, acquireLock: false, strictLock: false);

        string token = MemoryRpcToken.Generate();
        var app = new MemoryRpcApp(service, cfg, token, onCompact, bus);
        LoopbackHttpServer server = app.CreateServer();
        server.Start();
        var client = new HttpClient
        {
            BaseAddress = new Uri(server.BaseUrl),
            Timeout = TimeSpan.FromSeconds(15),
        };
        return new RpcTestHost(temp, cfg, service, app, server, client, token);
    }

    public MemoryService RealService => (MemoryService)Memory;

    public async Task<(int Status, JsonNode? Body)> SendAsync(
        HttpMethod method,
        string path,
        JsonNode? jsonBody = null,
        Action<HttpRequestMessage>? configure = null,
        string? token = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (jsonBody is not null)
        {
            request.Content = new StringContent(
                MemoryJson.Serialize(jsonBody),
                Encoding.UTF8,
                "application/json");
        }

        string authToken = token ?? Token;
        if (authToken.Length > 0)
        {
            request.Headers.TryAddWithoutValidation("X-Backseat-Mem-Token", authToken);
        }

        configure?.Invoke(request);
        using HttpResponseMessage response = await Client.SendAsync(request);
        string text = await response.Content.ReadAsStringAsync();
        JsonNode? node = string.IsNullOrEmpty(text) ? null : JsonNode.Parse(text);
        return ((int)response.StatusCode, node);
    }

    public async Task<(int Status, JsonNode? Body)> SendRawBodyAsync(
        HttpMethod method,
        string path,
        string rawBody,
        string contentType = "application/json")
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = new StringContent(rawBody, Encoding.UTF8, contentType),
        };
        request.Headers.TryAddWithoutValidation("X-Backseat-Mem-Token", Token);
        using HttpResponseMessage response = await Client.SendAsync(request);
        string text = await response.Content.ReadAsStringAsync();
        JsonNode? node = string.IsNullOrEmpty(text) ? null : JsonNode.Parse(text);
        return ((int)response.StatusCode, node);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await Server.StopAsync();
        Memory.Dispose();
        _temp.Dispose();
    }
}
