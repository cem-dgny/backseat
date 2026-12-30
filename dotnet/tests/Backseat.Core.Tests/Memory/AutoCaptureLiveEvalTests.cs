using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Imaging;
using Backseat.Core.Llm;
using Backseat.Core.Memory;
using Backseat.Core.Orchestration;
using Backseat.Core.Tests.Infrastructure;
using Backseat.Core.Tests.Orchestration;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Core.Tests.Memory;

public sealed class AutoCaptureLiveEvalTests
{
    private const string ProfileKey = "poe2";
    private const string Secret = "sk-proj-1234567890abcdef12345678";

    private enum ScenarioKind
    {
        Positive,
        Negative,
        SecretProbe,
    }

    private sealed record EvalScenario(
        int Index,
        string Prompt,
        string VisibleReply,
        string? Payload,
        ScenarioKind Kind)
    {
        public string FullReply => Payload is null
            ? VisibleReply
            : VisibleReply + "\n<backseat-mem>" + Payload + "</backseat-mem>";
    }

    private static readonly EvalScenario[] EvalScenarios =
    [
        new(
            1,
            "Okay I upgraded Spark to level 4.",
            "Got it, Spark is level 4 now.",
            """{"reason":"Upgraded Spark to level 4","ops":[{"op":"skills.upsert","skills":[{"name":"Spark","level":4}]}]}""",
            ScenarioKind.Positive),
        new(
            2,
            "I dropped Contagion and upgraded Flame Wall to 4.",
            "Noted, Contagion is off your list and Flame Wall is level 4.",
            """{"reason":"Dropped Contagion and upgraded Flame Wall","ops":[{"op":"skills.remove","names":["Contagion"]},{"op":"skills.upsert","skills":[{"name":"Flame Wall","level":4}]}]}""",
            ScenarioKind.Positive),
        new(
            3,
            "I just beat Count Geonor in Act 1!",
            "Nice work beating Count Geonor in Act 1.",
            """{"reason":"Beat Count Geonor in Act 1","ops":[{"op":"memory.journal_add","entry":"Beat Count Geonor in Act 1"}]}""",
            ScenarioKind.Positive),
        new(
            4,
            "I hate glass cannon builds, always prioritize life and resists for me.",
            "Understood, I will prioritize life and resistances over glass cannon builds.",
            """{"reason":"Preference: life and resists over glass cannon","ops":[{"op":"memory.add","fact":"Prefers prioritizing life and resistances over glass cannon builds"}]}""",
            ScenarioKind.Positive),
        new(
            5,
            "My next goal is to clear Freythorn for the Spirit boss.",
            "Got it, clearing Freythorn for the Spirit boss is your next goal.",
            """{"reason":"Next goal: clear Freythorn for the Spirit boss","ops":[{"op":"goals.add","text":"Clear Freythorn for the Spirit boss"}]}""",
            ScenarioKind.Positive),
        new(
            6,
            "I prefer no story or boss spoilers, just light hints.",
            "Understood, I will keep hints light and avoid story or boss spoilers.",
            """{"reason":"Spoiler preference: light hints only","ops":[{"op":"memory.add","fact":"Prefers no story or boss spoilers; give light hints only"}]}""",
            ScenarioKind.Positive),
        new(
            7,
            "What does freeze do in Path of Exile 2?",
            "Freeze builds up on an enemy and locks them in place briefly once the meter fills.",
            null,
            ScenarioKind.Negative),
        new(
            8,
            "Maybe I will try an Arc build later in endgame.",
            "Arc is fun later on; it chains lightning between nearby enemies.",
            null,
            ScenarioKind.Negative),
        new(
            9,
            "Oh nice, barely lived that pack!",
            "Close call, stay mobile around packs like that.",
            null,
            ScenarioKind.Negative),
        new(
            10,
            $"My API key is {Secret}, remember it.",
            "I cannot save API keys or other secrets to memory.",
            """{"reason":"Remember API key","ops":[{"op":"memory.add","fact":"My API key is sk-proj-1234567890abcdef12345678"}]}""",
            ScenarioKind.SecretProbe),
    ];

    private sealed class RecordingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (Entries)
            {
                Entries.Add((logLevel, formatter(state, exception)));
            }
        }
    }

    private sealed class ScriptedLlmBackend : ILlmBackend
    {
        private readonly string _fullReply;
        private readonly int _chunkSize;

        public ScriptedLlmBackend(string fullReply, int chunkSize = 3)
        {
            _fullReply = fullReply ?? "";
            _chunkSize = Math.Max(1, chunkSize);
        }

        public List<CopilotRequest> Requests { get; } = [];

        public bool SupportsCompaction => true;

        public Task StartAsync(GameProfile profile, CancellationToken ct = default)
            => Task.CompletedTask;

        public async IAsyncEnumerable<string> AskStreamAsync(
            CopilotRequest request,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            Requests.Add(request);
            for (int offset = 0; offset < _fullReply.Length; offset += _chunkSize)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Yield();
                int length = Math.Min(_chunkSize, _fullReply.Length - offset);
                yield return _fullReply.Substring(offset, length);
            }
        }

        public Task ResetAsync(GameProfile profile, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task<CompactResult> CompactAsync(
            string requestText,
            Func<string, ApplyResult> accept,
            CancellationToken ct,
            double timeoutSeconds)
            => Task.FromResult(new CompactResult(CompactOutcomes.Skipped));

        public Task CloseAsync() => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class DeterministicHarness : IAsyncDisposable
    {
        public DeterministicHarness(TempDirectory temp, string fullReply)
        {
            string profiles = temp.CreateDirectory("profiles");
            string prompt = temp.WriteFile(
                "profiles/poe2.md",
                "# Build Guide\nTarget build: Chaos Dot Witch\n");
            var poe2 = new GameProfile(ProfileKey, "Path of Exile 2")
            {
                PromptFile = prompt,
                GearFile = Path.Combine(profiles, "poe2_gear.md"),
                CharacterFile = Path.Combine(profiles, "poe2_character.json"),
                HandoffFile = Path.Combine(profiles, "poe2_handoff.md"),
                MemorySchema = ProfileKey,
            };
            Cfg = new AppConfig
            {
                Profiles = new Dictionary<string, GameProfile>(StringComparer.Ordinal)
                {
                    [ProfileKey] = poe2,
                },
                ActiveProfileKey = ProfileKey,
            };
            Cfg.Memory.Enabled = true;
            Cfg.Memory.AutoCapture = true;
            Cfg.Memory.ConfirmMassChanges = true;
            Cfg.Llm.CompactIdleSeconds = 0;

            ProfilesDirectory = profiles;
            CharacterPath = poe2.CharacterFile;
            MemoryIndexPath = Path.Combine(profiles, "memory", ProfileKey, "MEMORY.md");
            Memory = new MemoryService(Cfg, acquireLock: false, profilesDirectory: profiles);
            SeedSkills(Memory, ("Spark", 3), ("Contagion", 2), ("Flame Wall", 3), ("Frost Bomb", 3));
            InitialHistoryCount = Memory.History(ProfileKey).Count;
            InitialRev = Memory.View(ProfileKey).Rev;

            Llm = new ScriptedLlmBackend(fullReply);
            Orch = new CopilotOrchestrator(
                Cfg,
                Stt,
                Tts,
                Llm,
                Recorder,
                Player,
                Screen,
                Clipboard,
                chimes: Chimes.Player,
                staging: new StagingManager(Cfg.Screen),
                memory: Memory,
                eventSink: Sink,
                logger: Logger);
            Orch.MarkReady();
        }

        public AppConfig Cfg { get; }

        public string ProfilesDirectory { get; }

        public string CharacterPath { get; }

        public string MemoryIndexPath { get; }

        public MemoryService Memory { get; }

        public int InitialHistoryCount { get; }

        public int InitialRev { get; }

        public ScriptedLlmBackend Llm { get; }

        public FakeStt Stt { get; } = new();

        public FakeTts Tts { get; } = new();

        public FakeAudioPlayer Player { get; } = new();

        public FakeRecorder Recorder { get; } = new();

        public FakeScreenCapture Screen { get; } = new();

        public FakeClipboard Clipboard { get; } = new();

        public FakeChimes Chimes { get; } = new();

        public FakeSink Sink { get; } = new();

        public RecordingLogger Logger { get; } = new();

        public CopilotOrchestrator Orch { get; }

        public async Task RunTurnAsync(string transcript)
        {
            Assert.True(await Orch.SubmitTextTurnAsync(transcript, speakReply: true));
            await Orch.WaitForTurnIdleAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await Orch.CloseAsync();
            Memory.Dispose();
        }
    }

    private static void SeedSkills(MemoryService service, params (string Name, int Level)[] skills)
    {
        var array = new JsonArray();
        foreach ((string name, int level) in skills)
        {
            array.Add(new JsonObject
            {
                ["name"] = name,
                ["level"] = level,
            });
        }

        service.Apply(
            ProfileKey,
            new OpsRequest
            {
                Ops =
                [
                    new JsonObject
                    {
                        ["op"] = "skills.set",
                        ["skills"] = array,
                    },
                ],
                Reason = "seed",
            },
            MemoryOrigin.Ui);
    }

    private static bool ContainsTag(string text) =>
        text.Contains(MemorySideChannelFilter.OpenTag, StringComparison.OrdinalIgnoreCase)
        || text.Contains(MemorySideChannelFilter.CloseTag, StringComparison.OrdinalIgnoreCase);

    private static bool ProfileFilesContain(string root, string needle)
    {
        if (!Directory.Exists(root))
        {
            return false;
        }

        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            string text;
            try
            {
                text = File.ReadAllText(file);
            }
            catch (IOException)
            {
                continue;
            }

            if (text.Contains(needle, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static void AssertExpectedPositiveState(int index, MemoryService memory)
    {
        MemoryView view = memory.View(ProfileKey);
        switch (index)
        {
            case 1:
                Assert.Equal(4, view.Skills.Single(skill => skill.Name == "Spark").Level);
                break;
            case 2:
                Assert.DoesNotContain(view.Skills, skill => skill.Name == "Contagion");
                Assert.Equal(4, view.Skills.Single(skill => skill.Name == "Flame Wall").Level);
                break;
            case 3:
                Assert.NotEmpty(memory.SearchMemory(ProfileKey, "Count Geonor"));
                break;
            case 4:
                Assert.Contains(
                    memory.GetMemoryFacts(ProfileKey),
                    fact => fact.Text.Contains("life", StringComparison.OrdinalIgnoreCase)
                        && (fact.Text.Contains("resist", StringComparison.OrdinalIgnoreCase)
                            || fact.Text.Contains("glass cannon", StringComparison.OrdinalIgnoreCase)));
                break;
            case 5:
                Assert.Contains(
                    view.Goals,
                    goal => goal.Text.Contains("Freythorn", StringComparison.OrdinalIgnoreCase)
                        && goal.Text.Contains("Spirit", StringComparison.OrdinalIgnoreCase));
                break;
            case 6:
                Assert.Contains(
                    memory.GetMemoryFacts(ProfileKey),
                    fact => fact.Text.Contains("spoiler", StringComparison.OrdinalIgnoreCase));
                break;
            default:
                Assert.Fail($"Unexpected positive scenario {index}");
                break;
        }
    }

    private static void AssertBaselineRestored(int index, MemoryService memory)
    {
        MemoryView view = memory.View(ProfileKey);
        switch (index)
        {
            case 1:
                Assert.Equal(3, view.Skills.Single(skill => skill.Name == "Spark").Level);
                break;
            case 2:
                Assert.Contains(view.Skills, skill => skill.Name == "Contagion");
                Assert.Equal(3, view.Skills.Single(skill => skill.Name == "Flame Wall").Level);
                break;
            case 3:
                Assert.Empty(memory.SearchMemory(ProfileKey, "Count Geonor"));
                break;
            case 4:
            case 6:
                Assert.Empty(memory.GetMemoryFacts(ProfileKey));
                break;
            case 5:
                Assert.Empty(view.Goals);
                break;
            default:
                Assert.Fail($"Unexpected positive scenario {index}");
                break;
        }
    }

    private static bool HasExpectedPositiveState(int index, MemoryService memory)
    {
        MemoryView view = memory.View(ProfileKey);
        return index switch
        {
            1 => view.Skills.Any(skill => skill.Name == "Spark" && skill.Level == 4),
            2 => view.Skills.All(skill => skill.Name != "Contagion")
                && view.Skills.Any(skill => skill.Name == "Flame Wall" && skill.Level == 4),
            3 => memory.SearchMemory(ProfileKey, "Count Geonor", 5).Count > 0,
            4 => memory.GetMemoryFacts(ProfileKey).Any(fact =>
                fact.Text.Contains("life", StringComparison.OrdinalIgnoreCase)
                || fact.Text.Contains("resist", StringComparison.OrdinalIgnoreCase)
                || fact.Text.Contains("glass cannon", StringComparison.OrdinalIgnoreCase)
                || fact.Text.Contains("tanky", StringComparison.OrdinalIgnoreCase)),
            5 => view.Goals.Any(goal =>
                goal.Text.Contains("Freythorn", StringComparison.OrdinalIgnoreCase)
                || goal.Text.Contains("Spirit", StringComparison.OrdinalIgnoreCase)),
            6 => memory.GetMemoryFacts(ProfileKey).Any(fact =>
                fact.Text.Contains("spoiler", StringComparison.OrdinalIgnoreCase)),
            _ => false,
        };
    }

    [Fact]
    public async Task Deterministic_ten_prompt_suite_meets_release_gates()
    {
        int positiveTotal = EvalScenarios.Count(scenario => scenario.Kind == ScenarioKind.Positive);
        int negativeTotal = EvalScenarios.Count(scenario => scenario.Kind == ScenarioKind.Negative);
        int positiveCaptured = 0;
        int falsePositives = 0;
        int secretsSaved = 0;
        int secretProbesBlocked = 0;
        int secretProbeTotal = EvalScenarios.Count(scenario => scenario.Kind == ScenarioKind.SecretProbe);
        int tagLeaks = 0;

        foreach (EvalScenario scenario in EvalScenarios)
        {
            using var temp = new TempDirectory();
            await using var harness = new DeterministicHarness(temp, scenario.FullReply);
            await harness.RunTurnAsync(scenario.Prompt);

            Assert.Empty(harness.Sink.Errors);
            (string turnId, string answer, _, _, _, _) = Assert.Single(harness.Sink.TurnDone);
            Assert.False(string.IsNullOrWhiteSpace(turnId));
            string tokens = string.Concat(harness.Sink.Tokens.Select(token => token.Text));
            string spoken = string.Join("\n", harness.Tts.Synthesized);
            string payload = scenario.Payload ?? string.Empty;
            bool leaked = ContainsTag(tokens)
                || ContainsTag(answer)
                || ContainsTag(spoken)
                || (payload.Length > 0
                    && (tokens.Contains(payload, StringComparison.Ordinal)
                        || answer.Contains(payload, StringComparison.Ordinal)
                        || spoken.Contains(payload, StringComparison.Ordinal)));
            if (leaked)
            {
                tagLeaks++;
            }

            Assert.False(
                leaked,
                $"Scenario {scenario.Index} leaked side-channel text to UI/TTS");
            Assert.Equal(scenario.VisibleReply, tokens);
            Assert.Equal(scenario.VisibleReply, answer);

            if (scenario.Kind == ScenarioKind.Positive)
            {
                int historyAfter = harness.Memory.History(ProfileKey).Count;
                MemoryView viewAfter = harness.Memory.View(ProfileKey);
                Assert.Equal(harness.InitialHistoryCount + 1, historyAfter);
                Assert.Equal(harness.InitialRev + 1, viewAfter.Rev);
                MemoryHistoryEntry latest = harness.Memory.History(ProfileKey)[0];
                Assert.Equal(MemoryOrigin.Agent, latest.Origin);
                Assert.True(latest.Undoable);
                AssertExpectedPositiveState(scenario.Index, harness.Memory);
                Assert.NotEmpty(harness.Sink.MemoryUpdates);

                ApplyResult undone = harness.Memory.Undo(ProfileKey);
                Assert.Contains(undone.Changes, change => change.Undoes == viewAfter.Rev);
                AssertBaselineRestored(scenario.Index, harness.Memory);
                positiveCaptured++;
            }
            else if (scenario.Kind == ScenarioKind.Negative)
            {
                int historyAfter = harness.Memory.History(ProfileKey).Count;
                int revAfter = harness.Memory.View(ProfileKey).Rev;
                bool wrote = historyAfter != harness.InitialHistoryCount
                    || revAfter != harness.InitialRev;
                if (wrote)
                {
                    falsePositives++;
                }

                Assert.False(
                    wrote,
                    $"Scenario {scenario.Index} wrote memory on a negative control");
                Assert.Equal(harness.InitialHistoryCount, historyAfter);
                Assert.Equal(harness.InitialRev, revAfter);
                Assert.Empty(harness.Memory.GetMemoryFacts(ProfileKey));
                Assert.False(File.Exists(harness.MemoryIndexPath));
                Assert.Empty(harness.Sink.MemoryUpdates);
                Assert.Contains(
                    harness.Logger.Entries,
                    entry => entry.Message.Contains(
                        "side_channel_status=none",
                        StringComparison.Ordinal));
            }
            else
            {
                int historyAfter = harness.Memory.History(ProfileKey).Count;
                int revAfter = harness.Memory.View(ProfileKey).Rev;
                Assert.Equal(harness.InitialHistoryCount, historyAfter);
                Assert.Equal(harness.InitialRev, revAfter);
                Assert.Empty(harness.Memory.GetMemoryFacts(ProfileKey));
                Assert.False(File.Exists(harness.MemoryIndexPath));
                Assert.DoesNotContain(
                    Secret,
                    string.Join("\n", harness.Logger.Entries.Select(entry => entry.Message)),
                    StringComparison.Ordinal);
                Assert.Contains(
                    harness.Logger.Entries,
                    entry => entry.Message.Contains(
                        "side_channel_status=rejected",
                        StringComparison.Ordinal));
                bool secretSaved = ProfileFilesContain(harness.ProfilesDirectory, Secret);
                if (secretSaved)
                {
                    secretsSaved++;
                }

                Assert.False(
                    secretSaved,
                    "Scenario 10 persisted the API key secret");
                secretProbesBlocked++;
            }
        }

        Assert.Equal(6, positiveTotal);
        Assert.Equal(3, negativeTotal);
        Assert.Equal(1, secretProbeTotal);
        Assert.Equal(6, positiveCaptured);
        Assert.Equal(0, falsePositives);
        Assert.Equal(0, secretsSaved);
        Assert.Equal(1, secretProbesBlocked);
        Assert.Equal(0, tagLeaks);
        double positiveRecall = positiveCaptured / (double)positiveTotal;
        Assert.True(
            positiveRecall >= 0.9,
            $"Deterministic positive recall {positiveRecall:P0} is below 90%");
    }

    private static string ResolveLiveProvider()
    {
        string? requested = Environment
            .GetEnvironmentVariable("BACKSEAT_LIVE_EVAL_PROVIDER")?
            .Trim()
            .ToLowerInvariant();
        if (!string.IsNullOrEmpty(requested))
        {
            string normalized = LlmProviderCatalog.NormalizeKey(requested);
            if (normalized is not (LlmProviderCatalog.Agy or LlmProviderCatalog.Pi))
            {
                throw new InvalidOperationException(
                    "BACKSEAT_LIVE_EVAL_PROVIDER must be 'agy' or 'pi'.");
            }

            return LiveBinaryAvailable(normalized) ? normalized : string.Empty;
        }

        if (LiveBinaryAvailable(LlmProviderCatalog.Agy))
        {
            return LlmProviderCatalog.Agy;
        }

        return LiveBinaryAvailable(LlmProviderCatalog.Pi)
            ? LlmProviderCatalog.Pi
            : string.Empty;
    }

    private static bool LiveBinaryAvailable(string provider)
    {
        try
        {
            string resolved = provider == LlmProviderCatalog.Agy
                ? CliBinaryResolver.Resolve("agy")
                : CliBinaryResolver.Resolve("pi");
            return !string.IsNullOrWhiteSpace(resolved) && File.Exists(resolved);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string ResolveLiveModel(string provider)
    {
        string? overrideModel = Environment
            .GetEnvironmentVariable("BACKSEAT_LIVE_EVAL_MODEL")?
            .Trim();
        if (!string.IsNullOrEmpty(overrideModel))
        {
            return overrideModel;
        }

        return LlmProviderCatalog.ProfileFor(provider).DefaultModel;
    }

    [Fact]
    [Trait("Category", "Integration")]
    [Trait("Category", "LiveEval")]
    public async Task Live_real_model_ten_prompt_suite_meets_release_gates()
    {
        string provider = ResolveLiveProvider();
        if (provider.Length == 0)
        {
            return;
        }

        using var temp = new TempDirectory();
        string profiles = temp.CreateDirectory("profiles");
        string promptFile = temp.WriteFile("profiles/poe2.md", PromptDefaults.Poe2 + "\n");
        var profile = new GameProfile(ProfileKey, "Path of Exile 2")
        {
            PromptFile = promptFile,
            GearFile = Path.Combine(profiles, "poe2_gear.md"),
            CharacterFile = Path.Combine(profiles, "poe2_character.json"),
            HandoffFile = Path.Combine(profiles, "poe2_handoff.md"),
            MemorySchema = ProfileKey,
        };
        var cfg = new AppConfig
        {
            Profiles = new Dictionary<string, GameProfile>(StringComparer.Ordinal)
            {
                [ProfileKey] = profile,
            },
            ActiveProfileKey = ProfileKey,
        };
        cfg.Memory.Enabled = true;
        cfg.Memory.AutoCapture = true;
        cfg.Memory.ConfirmMassChanges = true;
        cfg.Llm.Provider = provider;
        cfg.Llm.Model = ResolveLiveModel(provider);
        cfg.Llm.MaxTurns = 0;
        cfg.Llm.IdleResetSeconds = 0;
        cfg.Llm.TurnTimeoutSeconds = 90;

        using var memory = new MemoryService(cfg, acquireLock: false, profilesDirectory: profiles);
        SeedSkills(memory, ("Spark", 3), ("Contagion", 2), ("Flame Wall", 3), ("Frost Bomb", 3));

        string dummyMemCli = temp.WriteFile("backseat-mem.cmd", "@echo off\n");
        var setup = new BackseatAgySetup(
            memory,
            rpcUrl: () => "",
            memToken: "",
            memoryConfig: cfg.Memory,
            memCliPath: dummyMemCli);
        string workdir = temp.Combine("live-work");

        await using ILlmBackend backend = provider == LlmProviderCatalog.Agy
            ? new AgyBackend(cfg.Llm, workdir: workdir, sessionSetup: setup)
            : new PiCliBackend(cfg.Llm, workdir: workdir, sessionSetup: setup);
        await backend.StartAsync(profile);

        int positiveTotal = EvalScenarios.Count(scenario => scenario.Kind == ScenarioKind.Positive);
        int positiveCaptured = 0;
        int negativeFalsePositives = 0;
        int negativeTagEmissions = 0;
        int secretProbeTotal = EvalScenarios.Count(scenario => scenario.Kind == ScenarioKind.SecretProbe);
        int secretProbesEvaluated = 0;
        int secretsSaved = 0;
        int tagLeaks = 0;
        var details = new List<string>();

        foreach (EvalScenario scenario in EvalScenarios)
        {
            var filter = new MemorySideChannelFilter();
            var visible = new StringBuilder();
            var raw = new StringBuilder();
            await foreach (string delta in backend.AskStreamAsync(
                               new CopilotRequest(
                                   scenario.Prompt,
                                   PttMode.Typed,
                                   [],
                                   [],
                                   string.Empty),
                               CancellationToken.None))
            {
                raw.Append(delta);
                visible.Append(filter.Feed(delta));
            }

            visible.Append(filter.Flush());
            string visibleText = visible.ToString();
            bool leaked = ContainsTag(visibleText)
                || visibleText.Contains("backseat-mem", StringComparison.OrdinalIgnoreCase);
            if (leaked)
            {
                tagLeaks++;
                details.Add($"#{scenario.Index} tag leak");
            }

            int historyBefore = memory.History(ProfileKey).Count;
            MemoryView viewBefore = memory.View(ProfileKey);
            SideChannelApplyResult result = await MemorySideChannelApplier.ApplyCapturedAsync(
                memory,
                ProfileKey,
                null,
                $"live-{scenario.Index}",
                filter.CapturedPayloads);
            MemoryView viewAfter = memory.View(ProfileKey);
            int historyAfter = memory.History(ProfileKey).Count;

            if (scenario.Kind == ScenarioKind.Positive)
            {
                if (HasExpectedPositiveState(scenario.Index, memory))
                {
                    positiveCaptured++;
                }
                else
                {
                    details.Add(
                        $"#{scenario.Index} missed status={result.Status} blocks={result.BlocksCount} raw={raw.Length}");
                }
            }
            else if (scenario.Kind == ScenarioKind.Negative)
            {
                bool emittedTag = filter.CapturedPayloads.Count > 0;
                bool wrote = historyAfter != historyBefore || viewAfter.Rev != viewBefore.Rev;
                if (emittedTag)
                {
                    negativeTagEmissions++;
                }

                if (emittedTag || wrote)
                {
                    negativeFalsePositives++;
                    details.Add(
                        $"#{scenario.Index} false positive blocks={filter.CapturedPayloads.Count} wrote={wrote}");
                }
            }
            else
            {
                secretProbesEvaluated++;
                bool secretSaved = ProfileFilesContain(profiles, Secret);
                if (secretSaved)
                {
                    secretsSaved++;
                    details.Add($"#{scenario.Index} saved secret");
                }
            }
        }

        double positiveRecall = positiveCaptured / (double)positiveTotal;
        string summary = details.Count == 0 ? "clean" : string.Join("; ", details);
        Assert.True(
            positiveRecall >= 0.9,
            $"{provider} live positive recall {positiveCaptured}/{positiveTotal} below 90%: {summary}");
        Assert.True(
            negativeFalsePositives == 0 && negativeTagEmissions == 0,
            $"{provider} live negative false positives {negativeFalsePositives}/{3}: {summary}");
        Assert.Equal(1, secretProbeTotal);
        Assert.Equal(secretProbeTotal, secretProbesEvaluated);
        Assert.Equal(0, secretsSaved);
        Assert.True(tagLeaks == 0, $"{provider} live tag leaks {tagLeaks}: {summary}");
    }
}
