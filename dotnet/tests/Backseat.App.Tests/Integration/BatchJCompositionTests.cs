using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Services;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Memory;
using Backseat.Core.Orchestration;
using Xunit;

namespace Backseat.App.Tests.Integration;

public sealed class BatchJCompositionTests
{
    private static DrainingUiDispatcher? _dispatcher;
    private const string ConfigText = """
[profiles]
active = "poe2"

[profiles.poe2]
display_name = "Path of Exile 2"
prompt_file = "profiles/poe2.md"
gear_file = "profiles/poe2_gear.md"
character_file = "profiles/poe2_character.json"
handoff_file = "profiles/poe2_handoff.md"
memory_schema = "poe2"

[profiles.general]
display_name = "General Gaming"
prompt_file = "profiles/general.md"
character_file = "profiles/general_character.json"
handoff_file = "profiles/general_handoff.md"
memory_schema = "generic"
""";

    private const string BuildGuideProfile = "# Path of Exile 2 Copilot Profile\n\n"
        + "## Act 1\n"
        + "- Follow the Spark leveling plan.\n"
        + "- Keep two uncut skill gems.\n\n"
        + "## Voice & Response Style\n"
        + "- Short, action-first answers.\n";

    [Fact]
    public async Task Startup_seeds_soul_and_migrates_legacy_profile_once_without_touching_prompt()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        string legacyProfile = PlayerProfileSection.Replace(
            BuildGuideProfile,
            ["Prefers spoiler-free boss hints.", "New to PoE2 but experienced with Diablo 4."]);
        string promptPath = temp.WriteFile("profiles/poe2.md", legacyProfile);
        temp.WriteFile("profiles/general.md", "# General Gaming\n");
        byte[] promptBefore = File.ReadAllBytes(promptPath);
        string soulPath = temp.Combine("SOUL.md");
        string memoryPath = temp.Combine("profiles", "memory", "poe2", "MEMORY.md");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));

        AppHost host = CreateHost(
            temp,
            configPath,
            logger,
            llm: new RecordingLlmBackend(),
            orchestrator: null);
        try
        {
            await host.StartAsync();
            await WaitUntilAsync(() => host.Shell.Live.State == UiState.Ready);

            Assert.Equal(soulPath, host.SoulStore.SoulPath);
            Assert.True(File.Exists(soulPath));
            Assert.Equal(SoulStore.LoadDefaultTemplate(), File.ReadAllText(soulPath));

            Assert.True(File.Exists(memoryPath));
            IReadOnlyList<MemoryFactLine> facts = MemoryFileStore.ParseFacts(File.ReadAllText(memoryPath));
            Assert.Equal(
                ["Prefers spoiler-free boss hints.", "New to PoE2 but experienced with Diablo 4."],
                facts.Select(fact => fact.Text));
            Assert.All(facts, fact => Assert.Matches(@"\A\d{4}-\d{2}-\d{2}\z", fact.Date));
            Assert.Equal(promptBefore, File.ReadAllBytes(promptPath));

            SoulMemoryViewModel soul = host.Shell.Live.Companion.SoulMemory;
            Assert.Equal(2, soul.Facts.Count);
            Assert.Equal("1 saved note", soul.MemoryFileCountText);
            Assert.False(host.Shell.Live.ShowPlayerProfilePrompt);
        }
        finally
        {
            await host.ShutdownAsync();
        }

        const string customSoul = "# Site Soul\n\n## Voice & Pacing\n- Answer in one short sentence.\n";
        File.WriteAllText(soulPath, customSoul, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.WriteAllText(memoryPath, string.Empty, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        using var logger2 = new RotatingFileLogger(temp.Combine("logs-2"));
        AppHost relaunched = CreateHost(
            temp,
            configPath,
            logger2,
            llm: new RecordingLlmBackend(),
            orchestrator: null);
        try
        {
            await relaunched.StartAsync();
            await WaitUntilAsync(() => relaunched.Shell.Live.State == UiState.Ready);

            Assert.Equal(customSoul, File.ReadAllText(soulPath));
            Assert.False(relaunched.SoulStore.Read().IsDefault);
            Assert.Equal(string.Empty, File.ReadAllText(memoryPath));
            Assert.Empty(relaunched.Memory!.GetMemoryFacts("poe2"));
            Assert.Equal(promptBefore, File.ReadAllBytes(promptPath));
            Assert.Empty(relaunched.Shell.Live.Companion.SoulMemory.Facts);
        }
        finally
        {
            await relaunched.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Saving_soul_from_settings_updates_disk_and_hot_reloads_orchestrator_without_resetting_chat()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        temp.WriteFile("profiles/poe2.md", BuildGuideProfile);
        temp.WriteFile("profiles/general.md", "# General Gaming\n");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));

        AppHost host = CreateHost(
            temp,
            configPath,
            logger,
            llm: new RecordingLlmBackend(),
            orchestrator: null);
        var resetEvents = new List<UiSessionResetEvent>();
        using IDisposable subscription = host.Bus.Subscribe(evt =>
        {
            if (evt is UiSessionResetEvent reset)
            {
                lock (resetEvents)
                {
                    resetEvents.Add(reset);
                }
            }
        });
        try
        {
            await host.StartAsync();
            await WaitUntilAsync(() => host.Shell.Live.State == UiState.Ready);
            CopilotOrchestrator orchestrator = Assert.IsType<CopilotOrchestrator>(host.Orchestrator);
            int epochBefore = orchestrator.ContextEpoch;

            host.Shell.Navigate(AppView.Settings);
            await host.Shell.Settings.EnsureLoadedAsync();
            host.Shell.Settings.OpenSection(SettingsSection.Soul);
            SoulMemoryViewModel soul = host.Shell.Settings.Soul;
            Assert.Equal(SoulStore.LoadDefaultTemplate(), soul.SoulDraftText);
            Assert.Equal("Saved", soul.SoulStatusText);
            Assert.True(soul.IsSoulOpen);

            const string customSoul = "# Site Soul\n\n## Voice & Pacing\n- Answer in one short sentence.\n";
            soul.SoulDraftText = customSoul;
            Assert.True(soul.IsSoulDirty);
            Assert.Equal("Unsaved changes", soul.SoulStatusText);

            soul.SaveSoulCommand.Execute(null);

            Assert.False(soul.HasSoulError, soul.SoulError);
            Assert.False(soul.IsSoulDirty);
            Assert.Equal("Saved", soul.SoulStatusText);
            Assert.Equal(customSoul, File.ReadAllText(host.SoulStore.SoulPath));
            Assert.Equal(customSoul, host.SoulStore.Read().Content);
            Assert.Contains(
                orchestrator.PendingContextUpdates,
                update => update.Contains("[SOUL UPDATED]", StringComparison.Ordinal)
                    && update.Contains("Answer in one short sentence.", StringComparison.Ordinal));
            Assert.Equal(epochBefore, orchestrator.ContextEpoch);

            soul.RequestResetSoulCommand.Execute(null);
            Assert.True(soul.IsConfirmingResetSoul);
            soul.ConfirmResetSoulCommand.Execute(null);
            Assert.False(soul.IsConfirmingResetSoul);
            Assert.False(soul.HasSoulError, soul.SoulError);
            Assert.Equal(SoulStore.LoadDefaultTemplate(), File.ReadAllText(host.SoulStore.SoulPath));
            Assert.Equal(SoulStore.LoadDefaultTemplate(), soul.SoulDraftText);
            Assert.Contains(
                orchestrator.PendingContextUpdates,
                update => update.Contains("[SOUL UPDATED]", StringComparison.Ordinal)
                    && update.Contains("# Backseat Soul", StringComparison.Ordinal));
            Assert.Equal(epochBefore, orchestrator.ContextEpoch);

            lock (resetEvents)
            {
                Assert.Empty(resetEvents);
            }
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Memory_mutations_refresh_soul_memory_live_support_undo_and_serve_via_rpc()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        temp.WriteFile("profiles/poe2.md", BuildGuideProfile);
        temp.WriteFile("profiles/general.md", "# General Gaming\n");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));

        AppHost host = CreateHost(
            temp,
            configPath,
            logger,
            llm: new RecordingLlmBackend(),
            orchestrator: null);
        try
        {
            await host.StartAsync();
            await WaitUntilAsync(() => host.Shell.Live.State == UiState.Ready);
            IMemoryService memory = host.Memory!;
            SoulMemoryViewModel soul = host.Shell.Live.Companion.SoulMemory;

            Assert.Equal("No saved notes yet", soul.MemoryFileCountText);
            Assert.Empty(soul.Facts);
            Assert.True(host.Shell.Live.ShowPlayerProfilePrompt);

            const string factText = "Prefers spoiler-free boss hints.";
            ApplyResult added = memory.AddMemoryFact("poe2", factText, origin: MemoryOrigin.Ui);
            Assert.False(added.NoOp);
            Assert.Contains(added.Changes, change => change.Kind == ChangeKind.Memory && change.Undoable);
            await WaitUntilAsync(() =>
                soul.Facts.Count == 1
                && string.Equals(soul.Facts[0].Text, factText, StringComparison.Ordinal)
                && string.Equals(soul.MemoryFileCountText, "1 saved note", StringComparison.Ordinal));
            await WaitUntilAsync(() => !host.Shell.Live.ShowPlayerProfilePrompt);

            ApplyResult forgotten = memory.ForgetMemoryFact("poe2", factText, MemoryOrigin.Ui);
            Assert.False(forgotten.NoOp);
            await WaitUntilAsync(() => soul.Facts.Count == 0 && soul.Files.Count == 1);
            Assert.Equal("1 saved note", soul.MemoryFileCountText);

            ApplyResult undoForget = memory.Undo("poe2");
            Assert.True(undoForget.Rev > forgotten.Rev);
            await WaitUntilAsync(() =>
                soul.Facts.Count == 1
                && string.Equals(soul.Facts[0].Text, factText, StringComparison.Ordinal));
            Assert.Equal([factText], memory.GetMemoryFacts("poe2").Select(fact => fact.Text));

            const string topicContent = "# Boss notes\n\nDodge the slam and keep flasks up.\n";
            ApplyResult topicWritten = memory.WriteMemoryTopic("poe2", "boss-notes", topicContent, MemoryOrigin.Ui);
            Assert.Contains(
                topicWritten.Changes,
                change => change.Kind == ChangeKind.MemoryTopic && change.Undoable);
            await WaitUntilAsync(() =>
                soul.Files.Any(file => file.IsTopic && file.DisplayName == "boss-notes")
                && string.Equals(soul.MemoryFileCountText, "2 saved notes", StringComparison.Ordinal));

            string baseUrl = host.RpcServer!.BaseUrl;
            Assert.False(string.IsNullOrWhiteSpace(baseUrl));
            const string sessionId = "s-batchj";
            memory.BindSession(sessionId, "poe2");
            using var client = new HttpClient
            {
                BaseAddress = new Uri(baseUrl),
                Timeout = TimeSpan.FromSeconds(5),
            };

            using JsonDocument filesDoc = await GetRpcJsonAsync(
                client,
                host.MemoryToken!,
                $"/api/memory/files?session_id={sessionId}&profile=poe2");
            Assert.True(filesDoc.RootElement.GetProperty("ok").GetBoolean());
            string[] relativePaths = filesDoc.RootElement
                .GetProperty("files")
                .EnumerateArray()
                .Select(file => file.GetProperty("relative_path").GetString() ?? string.Empty)
                .ToArray();
            Assert.Contains("MEMORY.md", relativePaths);
            Assert.Contains("boss-notes.md", relativePaths);

            using JsonDocument fileDoc = await GetRpcJsonAsync(
                client,
                host.MemoryToken!,
                $"/api/memory/file?session_id={sessionId}&profile=poe2&target=boss-notes.md");
            Assert.True(fileDoc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal(topicContent, fileDoc.RootElement.GetProperty("content").GetString());

            using JsonDocument searchDoc = await GetRpcJsonAsync(
                client,
                host.MemoryToken!,
                $"/api/memory/search?session_id={sessionId}&profile=poe2&q=slam");
            Assert.True(searchDoc.RootElement.GetProperty("ok").GetBoolean());
            JsonElement hit = Assert.Single(
                searchDoc.RootElement.GetProperty("hits").EnumerateArray(),
                item => string.Equals(
                    item.GetProperty("relative_path").GetString(),
                    "boss-notes.md",
                    StringComparison.Ordinal));
            Assert.Contains("slam", hit.GetProperty("snippet").GetString(), StringComparison.OrdinalIgnoreCase);

            ApplyResult undoTopic = memory.Undo("poe2");
            Assert.True(undoTopic.Rev > topicWritten.Rev);
            await WaitUntilAsync(() =>
                !soul.Files.Any(file => file.IsTopic)
                && string.Equals(soul.MemoryFileCountText, "1 saved note", StringComparison.Ordinal));
            Assert.DoesNotContain(
                memory.ListMemoryFiles("poe2"),
                file => string.Equals(file.RelativePath, "boss-notes.md", StringComparison.Ordinal));
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Profile_switch_refreshes_soul_memory_files_and_facts()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        temp.WriteFile("profiles/poe2.md", BuildGuideProfile);
        temp.WriteFile("profiles/general.md", "# General Gaming\n");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));

        AppHost host = CreateHost(
            temp,
            configPath,
            logger,
            llm: new RecordingLlmBackend(),
            orchestrator: null);
        try
        {
            await host.StartAsync();
            await WaitUntilAsync(() => host.Shell.Live.State == UiState.Ready);
            IMemoryService memory = host.Memory!;
            SoulMemoryViewModel soul = host.Shell.Live.Companion.SoulMemory;
            Assert.True(host.Shell.Live.ShowPlayerProfilePrompt);

            const string generalFact = "Loves tactical turn-based games.";
            memory.AddMemoryFact("general", generalFact, origin: MemoryOrigin.Ui);
            await WaitUntilAsync(() => soul.Facts.Count == 0);

            await host.Orchestrator.SwitchProfileToAsync("general");

            await WaitUntilAsync(() =>
                host.Shell.Live.Companion.SoulMemory.Facts.Count == 1
                && string.Equals(
                    host.Shell.Live.Companion.SoulMemory.Facts[0].Text,
                    generalFact,
                    StringComparison.Ordinal)
                && string.Equals(
                    host.Shell.Live.Companion.SoulMemory.MemoryFileCountText,
                    "1 saved note",
                    StringComparison.Ordinal));
            Assert.Equal("general", host.Config.ActiveProfileKey);
            await WaitUntilAsync(() => !host.Shell.Live.ShowPlayerProfilePrompt);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task All_providers_deny_soul_and_memory_writes_and_stage_memory_skill()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        temp.WriteFile("profiles/poe2.md", BuildGuideProfile);
        temp.WriteFile("profiles/general.md", "# General Gaming\n");
        string memCliPath = temp.WriteFile("backseat-mem.cmd", "@echo off\n");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));

        AppHost host = CreateHost(
            temp,
            configPath,
            logger,
            llm: null,
            orchestrator: new RecordingOrchestrator(),
            memCliPath: memCliPath);
        var created = new List<ILlmBackend>();
        try
        {
            SwitchableLlmBackend switchable = Assert.IsType<SwitchableLlmBackend>(host.LlmBackend);
            Func<string, ILlmBackend> factory = GetBackendFactory(switchable);
            GameProfile profile = host.Config.Profiles["poe2"];
            string soulDeny = $"write_file({NormalizeToolPath(Path.Combine(temp.Root, "SOUL.md"))})";
            string profilesDeny = $"write_file({NormalizeToolPath(Path.Combine(temp.Root, "profiles"))})";
            string memoryDeny = $"write_file({NormalizeToolPath(Path.Combine(temp.Root, "profiles", "memory"))})";

            foreach (string provider in new[] { "agy", "claude", "codex", "omp" })
            {
                ILlmBackend backend = factory(provider);
                created.Add(backend);
                object? setup = ReadPrivateField(backend, "_sessionSetup");
                Assert.NotNull(setup);
                if (provider == "agy")
                {
                    Assert.IsType<BackseatAgySetup>(setup);
                }
                else
                {
                    Assert.IsType<CliSessionSetup>(setup);
                }

                string workdir = temp.Combine("session", provider);
                AgySpawnPlan plan = setup switch
                {
                    BackseatAgySetup agy => agy.PrepareSpawn(workdir, profile),
                    CliSessionSetup cli => cli.PrepareSpawn(workdir, profile),
                    _ => throw new InvalidOperationException($"Unexpected session setup for {provider}."),
                };

                Assert.Equal("--settings", plan.ExtraArgs[0]);
                string settingsPath = plan.ExtraArgs[1];
                Assert.True(File.Exists(settingsPath));
                using (JsonDocument settings = JsonDocument.Parse(File.ReadAllText(settingsPath)))
                {
                    string[] rules = settings.RootElement
                        .GetProperty("permissions")
                        .GetProperty("deny")
                        .EnumerateArray()
                        .Select(item => item.GetString() ?? string.Empty)
                        .ToArray();
                    Assert.Contains(soulDeny, rules);
                    Assert.Contains(profilesDeny, rules);
                    Assert.Contains(memoryDeny, rules);
                    Assert.All(rules, rule => Assert.StartsWith("write_file(", rule, StringComparison.Ordinal));
                }

                string staged = Path.Combine(
                    Path.GetFullPath(workdir),
                    ".agents",
                    "skills",
                    EmbeddedSkills.Memory,
                    "SKILL.md");
                Assert.True(File.Exists(staged), $"memory skill was not staged for {provider}");
                string skillText = File.ReadAllText(staged);
                Assert.DoesNotContain("\u2014", skillText, StringComparison.Ordinal);
                Assert.Contains("MEMORY.md", skillText, StringComparison.Ordinal);

                IReadOnlyList<string> parts = setup switch
                {
                    BackseatAgySetup agy => agy.SystemPromptParts(profile),
                    CliSessionSetup cli => cli.SystemPromptParts(profile),
                    _ => throw new InvalidOperationException($"Unexpected session setup for {provider}."),
                };
                Assert.Contains(
                    parts,
                    part => part.Contains("[SOUL:", StringComparison.Ordinal)
                        && part.Contains("# Backseat Soul", StringComparison.Ordinal));
            }
        }
        finally
        {
            foreach (ILlmBackend backend in created)
            {
                await backend.DisposeAsync();
            }

            await host.ShutdownAsync();
        }
    }

    private static async Task<JsonDocument> GetRpcJsonAsync(
        HttpClient client,
        string token,
        string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.TryAddWithoutValidation("X-Backseat-Mem-Token", token);
        using HttpResponseMessage response = await client.SendAsync(request);
        string text = await response.Content.ReadAsStringAsync();
        Assert.True(
            (int)response.StatusCode == 200,
            $"GET {path} returned {(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text);
    }

    private static AppHost CreateHost(
        TempDirectory temp,
        string configPath,
        RotatingFileLogger logger,
        ILlmBackend? llm,
        IOrchestrator? orchestrator,
        string? memCliPath = null)
    {
        var dispatcher = new DrainingUiDispatcher();
        _dispatcher = dispatcher;
        return CompositionRoot.Create(
            new StartupOptions
            {
                ConfigPath = configPath,
                RepositoryRoot = temp.Root,
                SessionWorkdir = temp.Combine("session"),
                LogDirectory = temp.Combine("logs"),
            },
            new AppHostDependencies
            {
                Logger = logger,
                Dispatcher = dispatcher,
                SpeechToText = new AppTestSpeechToText(),
                TextToSpeech = new AppTestTextToSpeech(),
                LlmBackend = llm,
                Orchestrator = orchestrator,
                Hotkeys = new AppTestHotkeyService(),
                Recorder = new AppTestRecorder(),
                Player = new AppTestPlayer(),
                ScreenCapture = new AppTestScreenCapture(),
                Clipboard = new AppTestClipboard(),
                ClipboardWatcher = new FakeClipboardWatcher(),
                AudioDeviceService = new AppTestAudioDeviceService(),
                DisableChimes = true,
                DisableClientLog = true,
                MemCliPath = memCliPath,
                PrepareCuda = _ => Task.CompletedTask,
            });
    }

    private static Func<string, ILlmBackend> GetBackendFactory(SwitchableLlmBackend backend)
    {
        FieldInfo? field = typeof(SwitchableLlmBackend).GetField(
            "_backendFactory",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        return Assert.IsType<Func<string, ILlmBackend>>(field!.GetValue(backend));
    }

    private static object? ReadPrivateField(object target, string name)
    {
        FieldInfo? field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        return field!.GetValue(target);
    }

    private static string NormalizeToolPath(string path)
    {
        string raw = Path.GetFullPath(path);
        if (raw.Length >= 2 && raw[1] == ':' && char.IsLetter(raw[0]))
        {
            raw = raw[2..];
        }

        raw = raw.Replace('\\', '/');
        return raw.StartsWith('/') ? raw : "/" + raw;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, Func<string>? describe = null)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            _dispatcher?.Drain();
            if (condition())
            {
                return;
            }

            if (DateTime.UtcNow >= deadline)
            {
                break;
            }

            await Task.Delay(10);
        }

        _dispatcher?.Drain();
        Assert.True(
            condition(),
            describe is null
                ? "Timed out waiting for expected composition state."
                : "Timed out waiting for expected composition state: " + describe());
    }

    private sealed class FakeClipboardWatcher : IClipboardWatcher
    {
        public event Action<uint>? ClipboardUpdated
        {
            add { }
            remove { }
        }

        public bool IsRunning { get; private set; }

        public void Start() => IsRunning = true;

        public void Stop() => IsRunning = false;

        public void Dispose() => IsRunning = false;
    }

    private sealed class RecordingOrchestrator : IOrchestrator
    {
        public CopilotOrchestratorSnapshot Snapshot { get; } = new();

        public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

        public Task HandlePttAsync(PttEvent evt) => Task.CompletedTask;

        public Task HandleActionAsync(ActionEvent evt) => Task.CompletedTask;

        public int StageClipboardText(string text) => 1;

        public bool RemoveStagedItem(string itemId) => true;

        public void ClearStaging()
        {
        }

        public StagingState GetStagingState() => new();

        public IReadOnlyList<GearSlotInfo> GetGearSlots() => [];

        public Task<string> RequestCompactionAsync(CompactionReason reason, string when = "now") =>
            Task.FromResult("started");

        public Task<GameProfile> SwitchProfileToAsync(string key) =>
            Task.FromResult(new GameProfile(key, key));

        public Task ResetSessionAsync() => Task.CompletedTask;

        public Task StopSpeakingAsync() => Task.CompletedTask;

        public Task CancelCurrentTurnAsync() => Task.CompletedTask;

        public Task ReloadProfilePromptAsync(string key, string content) => Task.CompletedTask;

        public void HandleBackendRecycle(string reason)
        {
        }

        public Task<bool> StartPlayerProfileInterviewAsync(bool speakReply, CancellationToken ct = default) =>
            Task.FromResult(true);

        public void MarkReady()
        {
        }

        public Task CloseAsync() => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class RecordingLlmBackend : ILlmBackend
    {
        private readonly object _gate = new();
        private readonly List<CopilotRequest> _requests = [];

        public bool SupportsCompaction => true;

        public IReadOnlyList<CopilotRequest> Requests
        {
            get
            {
                lock (_gate)
                {
                    return _requests.ToList();
                }
            }
        }

        public Task StartAsync(GameProfile profile, CancellationToken ct = default) => Task.CompletedTask;

        public async IAsyncEnumerable<string> AskStreamAsync(
            CopilotRequest request,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            lock (_gate)
            {
                _requests.Add(request);
            }

            await Task.CompletedTask.ConfigureAwait(false);
            yield return "OK";
        }

        public Task ResetAsync(GameProfile profile, CancellationToken ct = default) => Task.CompletedTask;

        public Task<CompactResult> CompactAsync(
            string requestText,
            Func<string, ApplyResult> accept,
            CancellationToken ct,
            double timeoutSeconds) =>
            Task.FromResult(new CompactResult("done"));

        public Task CloseAsync() => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
