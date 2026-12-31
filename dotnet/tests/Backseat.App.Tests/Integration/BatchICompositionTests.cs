using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Services;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Memory;
using Xunit;

namespace Backseat.App.Tests.Integration;

public sealed class BatchICompositionTests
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
    public async Task Empty_profile_shows_welcome_prompt_skip_persists_ui_state_and_leaves_config_untouched()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        temp.WriteFile("profiles/poe2.md", "# Path of Exile 2\n\n## Act 1\n- Spark\n");
        temp.WriteFile("profiles/general.md", "# General Gaming\n");
        byte[] configBefore = File.ReadAllBytes(configPath);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        AppHost host = CreateHost(
            temp,
            configPath,
            logger,
            realMemory: true,
            llm: new RecordingLlmBackend(),
            orchestrator: null);
        try
        {
            await host.StartAsync();
            await WaitUntilAsync(() => host.Shell.Live.State == UiState.Ready);
            Assert.True(host.Shell.Live.ShowPlayerProfilePrompt);
            Assert.Equal("Personalize Path of Exile 2", host.Shell.Live.PlayerProfilePromptTitle);
            Assert.True(host.Shell.Live.SkipPlayerProfilePromptCommand.CanExecute(null));

            host.Shell.Live.SkipPlayerProfilePromptCommand.Execute(null);

            Assert.False(host.Shell.Live.ShowPlayerProfilePrompt);
        }
        finally
        {
            await host.ShutdownAsync();
        }

        Assert.Equal(configBefore, File.ReadAllBytes(configPath));
        string statePath = temp.Combine(".backseat-ui-state.json");
        Assert.True(File.Exists(statePath));
        using (JsonDocument state = JsonDocument.Parse(File.ReadAllText(statePath)))
        {
            string[] dismissed = state.RootElement
                .GetProperty("dismissed_player_profile_prompts")
                .EnumerateArray()
                .Select(item => item.GetString() ?? string.Empty)
                .ToArray();
            Assert.Equal(["poe2"], dismissed);
        }

        using var logger2 = new RotatingFileLogger(temp.Combine("logs"));
        AppHost relaunched = CreateHost(
            temp,
            configPath,
            logger2,
            realMemory: true,
            llm: new RecordingLlmBackend(),
            orchestrator: null);
        try
        {
            await relaunched.StartAsync();
            Assert.False(relaunched.Shell.Live.ShowPlayerProfilePrompt);
        }
        finally
        {
            await relaunched.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Character_view_player_profile_add_and_remove_only_edits_managed_section_and_emits_undoable_event()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        string promptPath = temp.WriteFile("profiles/poe2.md", BuildGuideProfile);
        temp.WriteFile("profiles/general.md", "# General Gaming\n");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        AppHost host = CreateHost(
            temp,
            configPath,
            logger,
            realMemory: true,
            llm: new RecordingLlmBackend(),
            orchestrator: null);
        var memoryEvents = new List<UiMemoryUpdatedEvent>();
        using IDisposable subscription = host.Bus.Subscribe(evt =>
        {
            if (evt is UiMemoryUpdatedEvent memoryEvent)
            {
                lock (memoryEvents)
                {
                    memoryEvents.Add(memoryEvent);
                }
            }
        });

        try
        {
            await host.StartAsync();
            CharacterViewModel character = host.Shell.Character;
            Assert.Empty(character.PlayerProfileBullets);

            character.NewPlayerProfileBulletText = "Prefers short answers.";
            character.AddPlayerProfileBulletCommand.Execute(null);

            Assert.Equal(["Prefers short answers."], host.Memory!.GetPlayerProfile("poe2"));
            const string expectedSection = "## Player Profile\n"
                + "<!-- backseat:player-profile:start -->\n"
                + "- Prefers short answers.\n"
                + "<!-- backseat:player-profile:end -->\n";
            Assert.Equal(BuildGuideProfile + "\n" + expectedSection, File.ReadAllText(promptPath));

            await WaitUntilAsync(() =>
            {
                lock (memoryEvents)
                {
                    return memoryEvents.Any(evt => evt.Changes.Any(item => item.Kind == ChangeKind.PlayerProfile));
                }
            });
            MemoryChangeInfo change;
            lock (memoryEvents)
            {
                UiMemoryUpdatedEvent updated = Assert.Single(
                    memoryEvents,
                    evt => evt.Changes.Any(item => item.Kind == ChangeKind.PlayerProfile));
                change = Assert.Single(
                    updated.Changes,
                    item => item.Kind == ChangeKind.PlayerProfile);
            }

            Assert.Equal("Saved player profile", change.Label);
            Assert.True(change.Undoable);
            Assert.Null(change.Undoes);
            Assert.Equal(MemoryOrigin.Ui, change.Origin);

            PlayerProfileBulletViewModel bullet = Assert.Single(character.PlayerProfileBullets);
            bullet.RemoveCommand.Execute(null);

            Assert.Empty(host.Memory.GetPlayerProfile("poe2"));
            Assert.Equal(BuildGuideProfile, File.ReadAllText(promptPath));
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Undo_restores_prior_player_profile_without_reverting_later_manual_build_guide_edits()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        string initialProfile = PlayerProfileSection.Replace(BuildGuideProfile, ["Prefers short answers."]);
        string promptPath = temp.WriteFile("profiles/poe2.md", initialProfile);
        temp.WriteFile("profiles/general.md", "# General Gaming\n");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        AppHost host = CreateHost(
            temp,
            configPath,
            logger,
            realMemory: true,
            llm: new RecordingLlmBackend(),
            orchestrator: null);
        try
        {
            await host.StartAsync();
            await WaitUntilAsync(() => host.Shell.Character.PlayerProfileBullets.Count == 1);
            CharacterViewModel character = host.Shell.Character;
            Assert.Equal(["Prefers short answers."], character.PlayerProfileBullets.Select(item => item.Text));

            character.NewPlayerProfileBulletText = "Avoids boss spoilers.";
            character.AddPlayerProfileBulletCommand.Execute(null);
            Assert.Equal(
                ["Prefers short answers.", "Avoids boss spoilers."],
                host.Memory!.GetPlayerProfile("poe2"));
            Assert.True(character.ShowPlayerProfileUndo);

            const string manualEditLine = "- Swap to Cast on Critical later.";
            string withEditedGuide = File.ReadAllText(promptPath).Replace(
                "- Follow the Spark leveling plan.",
                "- Follow the Spark leveling plan.\n" + manualEditLine,
                StringComparison.Ordinal);
            File.WriteAllText(promptPath, withEditedGuide);

            character.UndoLastPlayerProfileCommand.Execute(null);

            Assert.Equal(["Prefers short answers."], host.Memory.GetPlayerProfile("poe2"));
            string afterUndo = File.ReadAllText(promptPath);
            string expected = withEditedGuide.Replace(
                "- Prefers short answers.\n- Avoids boss spoilers.",
                "- Prefers short answers.",
                StringComparison.Ordinal);
            Assert.Equal(expected, afterUndo);
            Assert.Contains(manualEditLine, afterUndo, StringComparison.Ordinal);
            Assert.DoesNotContain("Avoids boss spoilers.", afterUndo, StringComparison.Ordinal);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Personalize_from_live_companion_and_profile_manager_navigates_live_and_starts_interview()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        temp.WriteFile("profiles/poe2.md", BuildGuideProfile);
        temp.WriteFile("profiles/general.md", "# General Gaming\n");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var orchestrator = new RecordingOrchestrator();
        AppHost host = CreateHost(
            temp,
            configPath,
            logger,
            realMemory: true,
            llm: new RecordingLlmBackend(),
            orchestrator: orchestrator);
        try
        {
            await host.StartAsync();
            await WaitUntilAsync(
                () => host.Shell.Live.State == UiState.Ready,
                () => $"bus={host.Bus.Snapshot.State} shell={host.Shell.Snapshot.State} live={host.Shell.Live.State} error={host.Bus.Snapshot.Error?.Code}:{host.Bus.Snapshot.Error?.Message}");
            host.Bus.EmitEngine(host.Bus.Snapshot.Engine);
            await WaitUntilAsync(
                () => host.Shell.Live.Companion.SoulMemory.StartInterviewCommand.CanExecute(null));
            host.Shell.Live.SpeakTypedReplies = true;

            host.Shell.Navigate(AppView.Live);
            host.Shell.Live.IsCompanionOpen = true;
            host.Shell.Live.Companion.NavigateTo(CompanionSubView.Memory);
            Assert.Equal(AppView.Live, host.Shell.ActiveView);
            host.Shell.Live.Companion.SoulMemory.StartInterviewCommand.Execute(null);
            await WaitUntilAsync(() => orchestrator.InterviewCalls.Count == 1);
            Assert.Equal(AppView.Live, host.Shell.ActiveView);
            Assert.True(orchestrator.InterviewCalls[0]);

            ProfileManagerViewModel profiles = host.Shell.Settings.Profiles;
            host.Shell.Navigate(AppView.Settings);
            profiles.ToggleNewProfileCommand.Execute(null);
            profiles.NewDisplayName = "Cozy Farm";
            profiles.NewActivate = false;
            profiles.CreateProfileCommand.Execute(null);
            await profiles.PendingOperation;
            Assert.True(profiles.HasPostCreatePrompt);
            Assert.Equal("cozy-farm", profiles.PostCreatePromptKey);

            host.Shell.Navigate(AppView.Settings);
            profiles.PersonalizeNewProfileCommand.Execute(null);

            await WaitUntilAsync(() => orchestrator.InterviewCalls.Count == 2);
            Assert.Contains("cozy-farm", orchestrator.SwitchProfileCalls);
            Assert.Equal("cozy-farm", host.Config.ActiveProfileKey);
            Assert.Equal(AppView.Live, host.Shell.ActiveView);
            Assert.True(orchestrator.InterviewCalls[1]);
            Assert.False(profiles.HasPostCreatePrompt);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Backseat_agy_setup_denies_profiles_writes_and_stages_player_profile_skill()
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
            realMemory: true,
            llm: null,
            orchestrator: new RecordingOrchestrator(),
            memCliPath: memCliPath);
        try
        {
            SwitchableLlmBackend switchable = Assert.IsType<SwitchableLlmBackend>(host.LlmBackend);
            Func<string, ILlmBackend> factory = GetBackendFactory(switchable);
            ILlmBackend agyBackend = factory("agy");
            try
            {
                BackseatAgySetup setup = Assert.IsType<BackseatAgySetup>(
                    ReadPrivateField(agyBackend, "_sessionSetup"));
                GameProfile poe2 = host.Config.Profiles["poe2"];
                string sessionWorkdir = temp.Combine("session");
                AgySpawnPlan plan = setup.PrepareSpawn(sessionWorkdir, poe2);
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
                    string profilesDeny = $"write_file({NormalizeToolPath(Path.Combine(temp.Root, "profiles"))})";
                    Assert.Contains(profilesDeny, rules);
                    Assert.All(rules, rule => Assert.StartsWith("write_file(", rule, StringComparison.Ordinal));
                }

                string staged = Path.Combine(
                    Path.GetFullPath(sessionWorkdir),
                    ".agents",
                    "skills",
                    EmbeddedSkills.PlayerProfile,
                    "SKILL.md");
                Assert.True(File.Exists(staged));
                string skillText = File.ReadAllText(staged);
                Assert.Contains("# Player Profile", skillText, StringComparison.Ordinal);
                Assert.Contains("## Interview flow", skillText, StringComparison.Ordinal);
                Assert.Contains("player_profile.set", skillText, StringComparison.Ordinal);
                Assert.DoesNotContain("{{", skillText, StringComparison.Ordinal);
                Assert.DoesNotContain("\u2014", skillText, StringComparison.Ordinal);
            }
            finally
            {
                await agyBackend.DisposeAsync();
            }
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    private static AppHost CreateHost(
        TempDirectory temp,
        string configPath,
        RotatingFileLogger logger,
        bool realMemory,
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
                MemoryService = realMemory ? null : new AppTestMemoryService(),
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
        private readonly object _gate = new();
        private readonly List<bool> _interviewCalls = [];
        private readonly List<string> _switchProfileCalls = [];

        public CopilotOrchestratorSnapshot Snapshot { get; } = new();

        public IReadOnlyList<bool> InterviewCalls
        {
            get
            {
                lock (_gate)
                {
                    return _interviewCalls.ToList();
                }
            }
        }

        public IReadOnlyList<string> SwitchProfileCalls
        {
            get
            {
                lock (_gate)
                {
                    return _switchProfileCalls.ToList();
                }
            }
        }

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

        public Task<GameProfile> SwitchProfileToAsync(string key)
        {
            lock (_gate)
            {
                _switchProfileCalls.Add(key);
            }

            return Task.FromResult(new GameProfile(key, key));
        }

        public Task ResetSessionAsync() => Task.CompletedTask;

        public Task StopSpeakingAsync() => Task.CompletedTask;

        public Task CancelCurrentTurnAsync() => Task.CompletedTask;

        public Task ReloadProfilePromptAsync(string key, string content) => Task.CompletedTask;

        public void HandleBackendRecycle(string reason)
        {
        }

        public Task<bool> StartPlayerProfileInterviewAsync(bool speakReply, CancellationToken ct = default)
        {
            lock (_gate)
            {
                _interviewCalls.Add(speakReply);
            }

            return Task.FromResult(true);
        }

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
