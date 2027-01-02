using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Tests.Services;
using Backseat.App.Tests.Ui;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Memory;
using Backseat.Core.Orchestration;
using Backseat.Core.Security;
using Backseat.Core.State;
using Xunit;

namespace Backseat.App.Tests.Integration;

public sealed class BatchKCompositionTests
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

    private const string GuideProfile = BuildGuideProfile + "\n## Active Build: Spark Leveling\n- Follow the Spark leveling plan.\n";

    private const string BuildXml = """
<PathOfBuilding2>
  <Build level="88" className="Ranger" ascendClassName="Deadeye" mainSocketGroup="1" targetVersion="0_2">
    <PlayerStat stat="Life" value="1950"/>
  </Build>
</PathOfBuilding2>
""";

    [Fact]
    public async Task AppHost_wires_shared_soul_store_into_settings_and_hot_reloads_orchestrator()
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

            Assert.Equal(SettingsSection.Soul, host.Shell.Settings.ActiveSection);
            Assert.Equal(SoulStore.LoadDefaultTemplate(), soul.SoulDraftText);
            Assert.Equal("Saved", soul.SoulStatusText);
            Assert.True(soul.SaveSoulCommand.CanExecute(null));
            Assert.True(soul.RequestResetSoulCommand.CanExecute(null));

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
            Assert.True(host.Shell.HandleEscape());
            Assert.False(soul.IsConfirmingResetSoul);
            Assert.Equal(SettingsSection.Soul, host.Shell.Settings.ActiveSection);
            Assert.True(host.Shell.HandleEscape());
            Assert.Equal(SettingsSection.Overview, host.Shell.Settings.ActiveSection);

            host.Shell.Settings.OpenSection(SettingsSection.Soul);
            soul.RequestResetSoulCommand.Execute(null);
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
    public async Task AppHost_wires_live_companion_memory_and_handoff_in_place()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        temp.WriteFile("profiles/poe2.md", BuildGuideProfile);
        temp.WriteFile("profiles/general.md", "# General Gaming\n");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var llm = new RecordingLlmBackend();

        AppHost host = CreateHost(
            temp,
            configPath,
            logger,
            llm: llm,
            orchestrator: null);
        try
        {
            await host.StartAsync();
            await WaitUntilAsync(() => host.Shell.Live.State == UiState.Ready);
            IMemoryService memory = host.Memory!;
            LiveViewModel live = host.Shell.Live;
            CompanionViewModel companion = live.Companion;
            SoulMemoryViewModel memoryVm = companion.SoulMemory;

            live.IsCompanionOpen = true;
            companion.NavigateTo(CompanionSubView.Memory);
            Assert.True(companion.IsMemorySubView);

            memoryVm.NewFactText = "Prefers short answers.";
            memoryVm.AddFactCommand.Execute(null);
            await WaitUntilAsync(
                () => memory.GetMemoryFacts("poe2").Any(fact => fact.Text == "Prefers short answers."));
            await WaitUntilAsync(() => companion.CanUndoLastMemory);
            Assert.Contains(memoryVm.Facts, fact => fact.Text == "Prefers short answers.");

            companion.UndoLastMemoryCommand.Execute(null);
            await WaitUntilAsync(
                () => memory.GetMemoryFacts("poe2").All(fact => fact.Text != "Prefers short answers."));
            await WaitUntilAsync(
                () => memoryVm.Facts.All(fact => fact.Text != "Prefers short answers."));

            memoryVm.NewFactText = "Plays a chaos dot build.";
            memoryVm.AddFactCommand.Execute(null);
            await WaitUntilAsync(() => memoryVm.Facts.Any(fact => fact.Text == "Plays a chaos dot build."));
            memoryVm.Facts.Single(fact => fact.Text == "Plays a chaos dot build.").ForgetCommand.Execute(null);
            await WaitUntilAsync(
                () => memory.GetMemoryFacts("poe2").All(fact => fact.Text != "Plays a chaos dot build."));

            memoryVm.BeginCreateTopicCommand.Execute(null);
            memoryVm.NewTopicSlug = "boss-notes";
            memoryVm.CreateTopicCommand.Execute(null);
            await WaitUntilAsync(
                () => memory.ListMemoryFiles("poe2").Any(file => file.RelativePath == "boss-notes.md"));
            memoryVm.SelectedFile = memoryVm.Files.Single(file => file.RelativePath == "boss-notes.md");
            memoryVm.SelectedTopicDraftText = "# Boss notes\n\nDodge the slam.";
            memoryVm.SaveTopicCommand.Execute(null);
            Assert.Equal("# Boss notes\n\nDodge the slam.", memory.ReadMemoryFile("poe2", "boss-notes.md"));

            string todayUtc = DateTimeOffset.UtcNow.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            memory.AppendJournalEntry("poe2", "Started Act 2", todayUtc, MemoryOrigin.Ui);
            await WaitUntilAsync(() => memoryVm.Files.Any(file => file.IsJournal));
            MemoryFileEntryViewModel journalFile = memoryVm.Files.First(file => file.IsJournal);
            memoryVm.SelectedFile = journalFile;
            memoryVm.NewJournalEntryText = "Beat the act boss";
            memoryVm.AddJournalEntryCommand.Execute(null);
            Assert.Contains(
                "Beat the act boss",
                memory.ReadMemoryFile("poe2", memoryVm.SelectedFile!.RelativePath),
                StringComparison.Ordinal);

            Assert.True(memoryVm.StartInterviewCommand.CanExecute(null));
            memoryVm.StartInterviewCommand.Execute(null);
            await WaitUntilAsync(() => llm.Requests.Any(request =>
                request.Transcript.Contains(
                    "Let's personalize my coaching profile for Path of Exile 2",
                    StringComparison.OrdinalIgnoreCase)));

            var handoff = new Handoff
            {
                Profile = "poe2",
                CreatedAt = "2026-12-19T10:00:00Z",
                TurnsSummarized = 13,
                Reason = CompactionReason.Manual,
                CurrentGoal = ["Upgrade the wand"],
                RecentDecisions = ["Swapped gloves"],
                OpenQuestions = ["Resistance cap?"],
                ActiveWarnings = ["Low fire resistance"],
            };
            memory.WriteHandoff("poe2", handoff, MemoryOrigin.Ui);
            await WaitUntilAsync(() => companion.HasHandoff);

            live.ViewHandoffCommand.Execute(null);
            Assert.Equal(AppView.Live, host.Shell.ActiveView);
            Assert.True(live.IsCompanionOpen);
            Assert.True(companion.IsHandoffSubView);
            Assert.Equal(["Upgrade the wand"], companion.HandoffCurrentGoals);
            Assert.Equal(["Swapped gloves"], companion.HandoffRecentDecisions);
            Assert.Equal(["Resistance cap?"], companion.HandoffOpenQuestions);
            Assert.Equal(["Low fire resistance"], companion.HandoffActiveWarnings);

            companion.RequestClearHandoffCommand.Execute(null);
            Assert.True(companion.IsConfirmingClearHandoff);
            companion.ConfirmClearHandoffCommand.Execute(null);
            await WaitUntilAsync(() => !companion.HasHandoff && memory.GetHandoff("poe2") is null);

            host.Shell.UpdateWidth(560);
            Assert.True(live.IsCompanionOverlay);
            live.IsCompanionOpen = true;
            companion.NavigateTo(CompanionSubView.Memory);
            Assert.True(host.Shell.HandleEscape());
            Assert.Equal(CompanionSubView.Overview, companion.ActiveSubView);
            Assert.True(live.IsCompanionOpen);
            Assert.True(host.Shell.HandleEscape());
            Assert.False(live.IsCompanionOpen);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task AppHost_wires_guides_into_character_tab_and_character_has_no_soul_memory_or_pob2_chrome()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        temp.WriteFile("profiles/poe2.md", GuideProfile);
        temp.WriteFile("profiles/general.md", "# General Gaming\n");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var orchestrator = new RecordingOrchestrator();

        AppHost host = CreateHost(
            temp,
            configPath,
            logger,
            llm: new RecordingLlmBackend(),
            orchestrator: orchestrator);
        try
        {
            await host.StartAsync();
            await WaitUntilAsync(() => host.Shell.Live.State == UiState.Ready);
            CharacterViewModel character = host.Shell.Character;
            await WaitUntilAsync(() => character.HasTabs && character.Tabs.Any(tab => tab.Id == "mybuild"));

            Assert.Equal(
                ["Gear", "My Build"],
                character.Tabs.Select(tab => tab.Label).ToArray());
            Assert.DoesNotContain(character.Tabs, tab => tab.Id is "notes" or "soul");
            Assert.DoesNotContain(
                character.Tabs,
                tab => tab.Label.Contains("Notes", StringComparison.OrdinalIgnoreCase)
                    || tab.Label.Contains("Soul", StringComparison.OrdinalIgnoreCase));
            Assert.False(character.ShowPob2BuildCard);

            host.Shell.ShowGuides();
            await host.Shell.Guides.EnsureLoadedAsync();

            Assert.Equal(AppView.Live, host.Shell.ActiveView);
            Assert.True(host.Shell.ProfileSelector.IsExpanded);
            Assert.True(host.Shell.Guides.IsLoaded);
            Assert.True(host.Shell.Guides.GuidesSupported, host.Shell.Guides.GuideLoadError);
            Assert.NotEmpty(host.Shell.Guides.Guides);
            Assert.Equal("poe2", host.Shell.Guides.ActiveProfileKey);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Settings_device_patches_persist_to_toml_and_show_restart_banner()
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
            llm: new RecordingLlmBackend(),
            orchestrator: orchestrator);
        try
        {
            await host.StartAsync();
            await WaitUntilAsync(() => host.Shell.Live.State == UiState.Ready);
            host.Shell.Navigate(AppView.Settings);
            SettingsViewModel settings = host.Shell.Settings;
            await settings.EnsureLoadedAsync();
            settings.OpenSection(SettingsSection.VoiceAndAudio);

            Assert.Equal("cuda", settings.SttDevice);
            Assert.Equal("cuda", settings.TtsDevice);
            Assert.False(settings.HasRestartRequired);

            settings.SttDevice = "cpu";
            await WaitUntilAsync(
                () => !settings.IsSaving && settings.RestartRequired.Contains("stt.device"));
            Assert.Contains("Speech-to-text device", settings.RestartRequiredText, StringComparison.Ordinal);
            Assert.Equal("cpu", host.Config.Stt.Device);
            Assert.Equal("cuda", host.Config.Tts.Device);
            ConfigLoader loader = new();
            Assert.Equal("cpu", loader.Load(configPath).Stt.Device);
            Assert.Equal("cuda", loader.Load(configPath).Tts.Device);

            settings.TtsDevice = "cpu";
            await WaitUntilAsync(
                () => !settings.IsSaving
                    && settings.RestartRequired.Contains("stt.device")
                    && settings.RestartRequired.Contains("tts.device"));
            Assert.Equal("Restart needed", settings.SaveStatusText);
            Assert.Contains("Text-to-speech device", settings.RestartRequiredText, StringComparison.Ordinal);
            Assert.Equal("cpu", host.Config.Tts.Device);
            Assert.Equal("cpu", loader.Load(configPath).Stt.Device);
            Assert.Equal("cpu", loader.Load(configPath).Tts.Device);

            StaTestApplication.RunOnSta(() => SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                var view = new SettingsView { DataContext = settings };
                try
                {
                    var restartBanner = Assert.IsType<Border>(view.FindName("RestartBanner"));
                    Assert.NotEmpty(VisualFixture.RenderPng(view, 1280, 800));
                    Assert.Equal(Visibility.Visible, restartBanner.Visibility);
                    Assert.Contains("Speech-to-text device", settings.RestartRequiredText, StringComparison.Ordinal);
                    Assert.Contains("Text-to-speech device", settings.RestartRequiredText, StringComparison.Ordinal);
                }
                finally
                {
                    view.DataContext = null;
                }
            }));
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Character_nav_tracks_profile_schema_and_companion_width_round_trips_through_store()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        temp.WriteFile("profiles/poe2.md", BuildGuideProfile);
        temp.WriteFile("profiles/general.md", "# General Gaming\n");
        var store = new UiWindowStateStore(temp.Root);
        Assert.True(store.Save(new UiWindowState
        {
            Version = UiWindowStateStore.CurrentVersion,
            CompanionWidth = 440,
            OnboardingCompleted = true,
        }));
        using var logger = new RotatingFileLogger(temp.Combine("logs"));

        AppHost host = CreateHost(
            temp,
            configPath,
            logger,
            llm: new RecordingLlmBackend(),
            orchestrator: null);
        try
        {
            Assert.Equal(440, host.Shell.Live.CompanionWidth);

            await host.StartAsync();
            await WaitUntilAsync(() => host.Shell.Live.State == UiState.Ready);
            Assert.Equal("poe2", host.Shell.ActiveProfileKey);
            Assert.True(host.Shell.ShowCharacterNav);

            host.Shell.Navigate(AppView.Character);
            Assert.Equal(AppView.Character, host.Shell.ActiveView);

            await host.Orchestrator.SwitchProfileToAsync("general");
            await WaitUntilAsync(
                () => string.Equals(host.Shell.ActiveProfileKey, "general", StringComparison.Ordinal)
                    && string.Equals(host.Shell.Snapshot.ActiveProfile, "general", StringComparison.Ordinal)
                    && !host.Shell.ShowCharacterNav);

            Assert.False(host.Shell.ShowCharacterNav);
            Assert.Equal(AppView.Live, host.Shell.ActiveView);

            host.Shell.Live.SetCompanionWidth(380);
            Assert.Equal(380, host.Shell.Live.CompanionWidth);
            host.Shell.Live.FlushCompanionWidth();

            Assert.Equal(380, store.Load().State.CompanionWidth);
            Assert.Equal(380, host.WindowStateStore.Load().State.CompanionWidth);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Pob2_integration_remains_parked_and_disabled_by_default_in_apphost()
    {
        using var temp = new TempDirectory();
        string xmlPath = temp.WriteFile("poe2_build.xml", BuildXml);
        string escapedXmlPath = xmlPath.Replace("\\", "\\\\", StringComparison.Ordinal);
        string configPath = temp.WriteFile(
            "config.toml",
            ConfigText + $"\n[poe2]\nenabled = true\npob2_build_path = \"{escapedXmlPath}\"\n");
        temp.WriteFile("profiles/poe2.md", BuildGuideProfile);
        temp.WriteFile("profiles/general.md", "# General Gaming\n");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var orchestrator = new RecordingOrchestrator();

        AppHost host = CreateHost(
            temp,
            configPath,
            logger,
            llm: new RecordingLlmBackend(),
            orchestrator: orchestrator);
        try
        {
            await host.StartAsync();
            await WaitUntilAsync(() => host.Shell.Live.State == UiState.Ready);
            await WaitUntilAsync(() => host.Shell.Character.HasTabs);

            Assert.Equal(xmlPath, host.Config.Poe2.Pob2BuildPath);
            Assert.False(host.Shell.Character.ShowPob2BuildCard);
            Assert.Null(host.Bus.Snapshot.Pob2Build);
            Assert.Null(host.Pob2BuildService.GetSnapshot("poe2"));
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Zero_cuda_cpu_config_skips_cuda_runtime_discovery()
    {
        using var temp = new TempDirectory();
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        AppConfig config = new()
        {
            Stt = new SttConfig { Device = "cpu" },
            Tts = new TtsConfig { Device = "cpu" },
        };
        var deps = new AppHostDependencies
        {
            Logger = logger,
            AutoInstallCudnn = true,
        };

        await AppHost.PrepareCudaRuntimeAsync(config, logger, deps, CancellationToken.None);

        string logText = File.ReadAllText(logger.LogFilePath);
        Assert.Contains("STT and TTS are configured for CPU", logText, StringComparison.Ordinal);
        Assert.DoesNotContain("CUDA discovery:", logText, StringComparison.Ordinal);
    }

    private static AppHost CreateHost(
        TempDirectory temp,
        string configPath,
        RotatingFileLogger logger,
        ILlmBackend? llm,
        IOrchestrator? orchestrator)
    {
        var dispatcher = new DrainingUiDispatcher();
        _dispatcher = dispatcher;
        if (!File.Exists(temp.Combine(UiWindowStateStore.FileName)))
        {
            temp.WriteFile(
                UiWindowStateStore.FileName,
                "{\"version\":1,\"onboarding_completed\":true}");
        }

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
                SecretStore = new InMemorySecretStore(),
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
                LlmModelDiscoveryService = new FakeLlmModelDiscoveryService(),
                DisableChimes = true,
                DisableClientLog = true,
                PrepareCuda = _ => Task.CompletedTask,
            });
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
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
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
