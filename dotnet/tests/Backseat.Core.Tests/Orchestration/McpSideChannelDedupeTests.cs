using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Imaging;
using Backseat.Core.Memory;
using Backseat.Core.Orchestration;
using Backseat.Core.Rpc;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class McpSideChannelDedupeTests
{
    private sealed class CallbackLlm : FakeLlm
    {
        public Func<Task>? OnAsk { get; set; }

        public override async IAsyncEnumerable<string> AskStreamAsync(
            CopilotRequest request,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            lock (Requests)
            {
                Requests.Add(request);
            }

            if (OnAsk is not null)
            {
                Func<Task> callback = OnAsk;
                OnAsk = null;
                await callback();
            }

            foreach (string delta in Deltas)
            {
                if (ct.IsCancellationRequested)
                {
                    yield break;
                }

                await Task.Yield();
                yield return delta;
            }
        }
    }

    private sealed class TestRpcBus : IMemoryRpcEventBus
    {
        public Func<string?> ActiveTurnIdProvider { get; init; } = () => null;

        public Action<string, JsonObject> OnAppliedMutation { get; init; } = (_, _) => { };

        public string? ActiveTurnId() => ActiveTurnIdProvider();

        public void EmitToolStep(string turnId, string label, bool done)
        {
        }

        public void RecordAppliedMutation(string turnId, JsonObject op) => OnAppliedMutation(turnId, op);
    }

    private static RpcRequest McpToolCallRequest(JsonObject body) => new()
    {
        Method = "POST",
        Path = MemoryMcpHandler.EndpointPath,
        Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Authorization"] = "Bearer mem-token",
            [MemoryRpcApp.SessionHeader] = "s1",
        },
        Body = Encoding.UTF8.GetBytes(body.ToJsonString()),
    };

    [Fact]
    public async Task Mcp_support_mutation_dedupes_matching_side_channel_only_for_the_active_turn()
    {
        using var temp = new TempDirectory();
        string profiles = temp.CreateDirectory("profiles");
        string prompt = temp.WriteFile(
            "profiles/poe2.md",
            "# Build Guide\nTarget build: Chaos Dot Witch\n");
        var poe2 = new GameProfile("poe2", "Path of Exile 2")
        {
            PromptFile = prompt,
            GearFile = Path.Combine(profiles, "poe2_gear.md"),
            CharacterFile = Path.Combine(profiles, "poe2_character.json"),
            HandoffFile = Path.Combine(profiles, "poe2_handoff.md"),
            MemorySchema = "poe2",
        };
        var cfg = new AppConfig
        {
            Profiles = new Dictionary<string, GameProfile>(StringComparer.Ordinal)
            {
                ["poe2"] = poe2,
            },
            ActiveProfileKey = "poe2",
        };
        cfg.Memory.Enabled = true;
        cfg.Memory.ConfirmMassChanges = true;
        cfg.Llm.CompactIdleSeconds = 0;

        using var memory = new MemoryService(cfg, acquireLock: false, profilesDirectory: profiles);
        memory.Apply(
            "poe2",
            new OpsRequest
            {
                Ops =
                [
                    (JsonObject)JsonNode.Parse(
                        """
                        {"op":"skills.set","skills":[
                          {"name":"Spark","level":14,"supports":["Fork","Unleash"]}
                        ]}
                        """)!,
                ],
                Reason = "seed",
            },
            MemoryOrigin.Ui);
        memory.BindSession("s1", "poe2");
        int historyBaseline = memory.History("poe2").Count;

        var llm = new CallbackLlm();
        var sink = new FakeSink();
        var chimes = new FakeChimes();
        var orchestrator = new CopilotOrchestrator(
            cfg,
            new FakeStt(),
            new FakeTts(),
            llm,
            new FakeRecorder(),
            new FakeAudioPlayer(),
            new FakeScreenCapture(),
            new FakeClipboard(),
            chimes: chimes.Player,
            staging: new StagingManager(cfg.Screen),
            memory: memory,
            eventSink: sink);
        orchestrator.MarkReady();
        try
        {
            var bus = new TestRpcBus
            {
                ActiveTurnIdProvider = () => orchestrator.ActiveTurnId,
                OnAppliedMutation = (turnId, op) => orchestrator.RecordMcpMutationApplied(turnId, op),
            };
            var rpcApp = new MemoryRpcApp(memory, cfg, "mem-token", bus: bus);
            var mcp = new MemoryMcpHandler(rpcApp);
            RpcResponse? mcpResponse = null;
            const string repeatedPayload =
                """{"reason":"swap","ops":[{"op":"skills.support_mutate","action":"swap","skill":"Spark","support":"Unleash","replacement":"Rapid Casting I","reason":"player swapped"}]}""";

            llm.Deltas =
            [
                "Got it, Spark now uses Rapid Casting I.\n<backseat-mem>" + repeatedPayload + "</backseat-mem>",
            ];
            llm.OnAsk = async () =>
            {
                var call = new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = 1,
                    ["method"] = "tools/call",
                    ["params"] = new JsonObject
                    {
                        ["name"] = MemoryMcpHandler.MutateSkillSupportTool,
                        ["arguments"] = new JsonObject
                        {
                            ["action"] = "swap",
                            ["skill"] = "Spark",
                            ["support"] = "Unleash",
                            ["replacement"] = "Rapid Casting I",
                            ["reason"] = "took Unleash out and put Rapid Casting I in",
                            ["intent_origin"] = "explicit_player",
                        },
                    },
                };
                mcpResponse = await mcp.HandleAsync(McpToolCallRequest(call));
            };

            Assert.True(await orchestrator.SubmitTextTurnAsync(
                "I took Unleash out of Spark and put Rapid Casting I in.",
                speakReply: false));
            await orchestrator.WaitForTurnIdleAsync();

            Assert.NotNull(mcpResponse);
            JsonObject mcpBody = Assert.IsType<JsonObject>(mcpResponse!.Body);
            JsonObject mcpResult = Assert.IsType<JsonObject>(mcpBody["result"]);
            Assert.False(mcpResult["isError"]!.GetValue<bool>());
            JsonObject mcpPayload = Assert.IsType<JsonObject>(
                JsonNode.Parse(mcpResult["content"]!.AsArray()[0]!["text"]!.GetValue<string>()));
            Assert.True(mcpPayload["ok"]!.GetValue<bool>());
            Assert.Equal("explicit_player", mcpPayload["intent_origin"]!.GetValue<string>());

            Assert.Equal(
                ["Fork", "Rapid Casting I"],
                memory.View("poe2").Skills.Single(skill => skill.Name == "Spark").Supports);
            Assert.Equal(historyBaseline + 1, memory.History("poe2").Count);
            Assert.Equal(
                "Got it, Spark now uses Rapid Casting I.",
                string.Concat(sink.Tokens.Select(token => token.Text)));
            Assert.Empty(sink.Errors);
            Assert.DoesNotContain(
                orchestrator.PendingContextUpdates,
                note => note.Contains("[BACKSEAT MEMORY NOT SAVED", StringComparison.Ordinal));

            llm.Deltas = ["Next answer."];
            Assert.True(await orchestrator.SubmitTextTurnAsync("What does a waypoint do?", speakReply: false));
            await orchestrator.WaitForTurnIdleAsync();
            Assert.Equal(2, llm.Requests.Count);
            Assert.DoesNotContain(
                "[BACKSEAT MEMORY NOT SAVED",
                llm.Requests[1].ExtraContext ?? "",
                StringComparison.Ordinal);
            Assert.Equal(historyBaseline + 1, memory.History("poe2").Count);

            llm.Deltas =
            [
                "Sorry, that did not save.\n<backseat-mem>" + repeatedPayload + "</backseat-mem>",
            ];
            Assert.True(await orchestrator.SubmitTextTurnAsync("Again?", speakReply: false));
            await orchestrator.WaitForTurnIdleAsync();
            Assert.Contains(
                orchestrator.PendingContextUpdates,
                note => note.StartsWith("[BACKSEAT MEMORY NOT SAVED (validation_error):", StringComparison.Ordinal)
                    && note.Contains("not socketed", StringComparison.Ordinal));
            Assert.Equal(historyBaseline + 1, memory.History("poe2").Count);

            llm.Deltas = ["Done."];
            Assert.True(await orchestrator.SubmitTextTurnAsync("Thanks.", speakReply: false));
            await orchestrator.WaitForTurnIdleAsync();
            Assert.Equal(4, llm.Requests.Count);
            Assert.Contains(
                "[BACKSEAT MEMORY NOT SAVED (validation_error):",
                llm.Requests[3].ExtraContext ?? "",
                StringComparison.Ordinal);
        }
        finally
        {
            await orchestrator.CloseAsync();
        }
    }
}
