using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Tests.Ui;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Audio;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Backseat.Core.Llm;
using Backseat.Core.Security;
using Backseat.Core.State;
using Backseat.Windows.Capture;
using Xunit;

namespace Backseat.App.Tests.Services;

public sealed class AppHostOnboardingTests
{
    private const char EmDash = '\u2014';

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

    [Fact]
    public void Fresh_onboarding_flag_parses_and_usage_lists_it()
    {
        AppCliArgs args = AppCliArgs.Parse(["--fresh-onboarding"]);

        Assert.True(args.FreshOnboarding);
        Assert.Contains("--fresh-onboarding", AppCliArgs.UsageLine, StringComparison.Ordinal);
        Assert.Contains("--fresh-onboarding", AppCliArgs.UsageText, StringComparison.Ordinal);
        Assert.DoesNotContain(EmDash, AppCliArgs.UsageText);
    }

    [Fact]
    public async Task Fresh_onboarding_forces_full_wizard_even_when_cli_and_completed_state_exist()
    {
        using var fx = new OnboardingFixture();
        fx.Detector.Map[LlmProviderCatalog.Agy] = new ProviderAvailability(
            LlmProviderCatalog.Agy,
            "Antigravity (agy)",
            true,
            @"C:\fake\agy.exe",
            "Installed");
        fx.Secrets.SetSecret(SecretKeys.GeminiApiKey, "AIzaSySavedKey01234567890123456789012");
        fx.Temp.WriteFile(
            UiWindowStateStore.FileName,
            "{\"version\":1,\"onboarding_completed\":true,\"onboarding_dismissed\":true}");
        AppHost host = CreateHost(fx, args: ["--fresh-onboarding"]);
        try
        {
            Assert.True(host.Shell.IsOnboardingOpen);
            OnboardingViewModel onboarding = Assert.IsType<OnboardingViewModel>(host.Shell.Onboarding);
            Assert.False(onboarding.IsAiOnlyReentry);
            Assert.False(onboarding.IsReentry);
            Assert.True(onboarding.ShowStepper);
            Assert.True(onboarding.IsAiStage);
            Assert.Equal(OnboardingWizardStage.Ai, onboarding.CurrentStage);
            Assert.Equal(OnboardingStep.Choice, onboarding.CurrentStep);
            Assert.Same(onboarding, host.Onboarding);
            Assert.Same(onboarding.GameStep, host.Onboarding.GameStep);
            Assert.True(onboarding.GameStep.AutoStageCopiedItems);
            Assert.Equal("or automatic on Ctrl+C", onboarding.ControlsStep.KeyboardRows[3].SecondaryKeyLabel);

            onboarding.Skip();

            Assert.False(host.Shell.IsOnboardingOpen);
            UiWindowState state = host.WindowStateStore.Load().State;
            Assert.True(state.OnboardingDismissed);
            Assert.True(state.OnboardingCompleted);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Full_4_step_wizard_wires_ai_game_voice_and_controls_through_AppHost()
    {
        using var fx = new OnboardingFixture();
        fx.Detector.Map[LlmProviderCatalog.Claude] = new ProviderAvailability(
            LlmProviderCatalog.Claude,
            "Claude Code (claude)",
            true,
            @"C:\fake\claude.exe",
            "Installed");
        const string mobalyticsUrl = "https://mobalytics.gg/poe-2/builds/lightning-arrow";
        fx.Fetcher.Result = new MobalyticsFetchResult(
            true,
            "Lightning Arrow Deadeye",
            "# Lightning Arrow Deadeye\n\n## Passives\n- Take bow nodes\n\n## Gear\n- Stormrider Bow\n",
            mobalyticsUrl,
            null);
        string clientLogPath = fx.Temp.WriteFile("logs/Client.txt", "[INFO] Client log");
        AppHost host = CreateHost(fx, freshOnboarding: true);
        try
        {
            Assert.True(host.Shell.IsOnboardingOpen);
            OnboardingViewModel onboarding = Assert.IsType<OnboardingViewModel>(host.Shell.Onboarding);
            Assert.False(onboarding.IsAiOnlyReentry);
            Assert.True(onboarding.IsAiStage);

            // AI stage: detect and connect an installed assistant.
            onboarding.OpenDetectPath();
            await onboarding.DetectAssistantsAsync();
            DetectedCliProvider detected = Assert.Single(onboarding.DetectedProviders);
            onboarding.SelectDetectedProvider(detected);
            Assert.Equal(OnboardingStep.Connected, onboarding.CurrentStep);
            Assert.True(onboarding.IsAiStageCompleted);
            Assert.Equal(LlmProviderCatalog.Claude, host.Config.Llm.Provider);
            Assert.Contains("Claude Code (claude)", onboarding.LaunchSummaryText, StringComparison.Ordinal);
            Assert.DoesNotContain(EmDash, onboarding.LaunchSummaryText);

            await onboarding.ContinueFromAiCommand.ExecuteAsync();
            Assert.True(onboarding.IsGameStage);
            Assert.Equal(OnboardingWizardStage.Game, onboarding.CurrentStage);

            // Game stage: download a Mobalytics build into the active guide service and
            // patch PoE2 client log and auto-stage settings.
            string localGuidePath = fx.Temp.WriteFile(
                "guides/starter.md",
                "# Starter Notes\n\n## Passives\n- Take bow nodes\n\n## Gear\n- Stormrider Bow\n");
            Assert.True(await onboarding.GameStep.ImportGuideFileAsync(localGuidePath));
            Assert.Contains(
                host.Guides.List("poe2"),
                guide => string.Equals(guide.Source, "Imported file", StringComparison.Ordinal));
            onboarding.GameStep.MobalyticsUrl = mobalyticsUrl;
            Assert.True(await onboarding.GameStep.DownloadMobalyticsAsync());
            Assert.Equal(mobalyticsUrl, Assert.Single(fx.Fetcher.RequestedUrls));
            Assert.Equal("Lightning Arrow Deadeye", onboarding.GameStep.ImportedGuideTitle);
            Assert.True(onboarding.GameStep.ImportedGuideSectionCount >= 2);
            IReadOnlyList<GuideSummary> guides = host.Guides.List("poe2");
            GuideSummary activeGuide = Assert.Single(
                guides,
                guide => guide.Name == "Lightning Arrow Deadeye" && guide.IsActive);
            Assert.Equal("Lightning Arrow Deadeye", activeGuide.Name);
            Assert.Contains(fx.Orchestrator.ReloadPromptCalls, call => call.Key == "poe2");

            onboarding.GameStep.SetClientLogPath(clientLogPath);
            onboarding.GameStep.AutoStageCopiedItems = true;
            await onboarding.ContinueFromGameCommand.ExecuteAsync();
            Assert.True(onboarding.IsGameStageCompleted);
            Assert.True(onboarding.IsVoiceStage);
            Assert.Equal(clientLogPath, host.Config.Poe2.ClientLogPath);
            Assert.True(host.Config.Poe2.AutoStageCopiedItems);
            AppConfig persistedAfterGame = new ConfigLoader().Load(fx.ConfigPath);
            Assert.Equal(clientLogPath, persistedAfterGame.Poe2.ClientLogPath);
            Assert.True(persistedAfterGame.Poe2.AutoStageCopiedItems);
            Assert.Equal("poe2", host.WindowStateStore.Load().State.ActiveProfile);
            OnboardingHotkeyRow autoStageRow =
                onboarding.ControlsStep.KeyboardRows[onboarding.ControlsStep.KeyboardRows.Count - 1];
            Assert.Equal("or automatic on Ctrl+C", autoStageRow.SecondaryKeyLabel);

            // Voice stage: an active mic test is stopped when leaving the stage, and
            // audio/tts settings are patched.
            onboarding.VoiceStep.ToggleMicTestCommand.Execute(null);
            Assert.True(onboarding.VoiceStep.IsMicTesting);
            Assert.Equal(1, fx.AudioTest.StartCalls);
            onboarding.VoiceStep.SelectedInputDevice = "Microphone";
            onboarding.VoiceStep.SelectedEngineId = TtsEngineCatalog.Supertonic;
            onboarding.VoiceStep.SelectedSupertonicLanguage = "ja";
            onboarding.VoiceStep.IsTextOnlyMuted = true;

            await onboarding.ContinueFromVoiceCommand.ExecuteAsync();
            Assert.False(onboarding.VoiceStep.IsMicTesting);
            Assert.Equal(1, fx.AudioTest.StopMicTestCalls);
            Assert.True(onboarding.IsVoiceStageCompleted);
            Assert.True(onboarding.IsControlsStage);
            Assert.Equal("Microphone", host.Config.Audio.InputDevice);
            Assert.True(host.Config.Audio.TtsMuted);
            Assert.Equal(TtsEngineCatalog.Supertonic, host.Config.Tts.Engine);
            Assert.Equal("ja", host.Config.Tts.SupertonicLanguage);
            AppConfig persistedAfterVoice = new ConfigLoader().Load(fx.ConfigPath);
            Assert.True(persistedAfterVoice.Audio.TtsMuted);
            Assert.Equal(TtsEngineCatalog.Supertonic, persistedAfterVoice.Tts.Engine);
            Assert.Equal("ja", persistedAfterVoice.Tts.SupertonicLanguage);

            // Controls stage: enable controller hotkeys, apply the safe preset chords,
            // and persist wizard completion state.
            fx.Controller.RaiseStatus(new ControllerStatusSnapshot(
                true,
                true,
                "xinput-0",
                "Xbox Controller",
                "xbox",
                []));
            onboarding.ControlsStep.ControllerEnabled = true;
            onboarding.ControlsStep.GlyphStyle = "xbox";
            await onboarding.ContinueFromControlsCommand.ExecuteAsync();

            Assert.True(onboarding.IsControlsStageCompleted);
            Assert.True(onboarding.IsPersonalizeStage);
            Assert.Equal(OnboardingWizardStage.Personalize, onboarding.CurrentStage);
            Assert.True(onboarding.CanPersonalizeSelectedGame);
            Assert.Equal("Personalize Path of Exile 2", onboarding.PersonalizeHeading);
            Assert.Equal("Personalize Path of Exile 2", onboarding.PersonalizePrimaryButtonText);
            Assert.True(host.Config.ControllerHotkeys.Enabled);
            Assert.Equal("xbox", host.Config.ControllerHotkeys.GlyphStyle);
            Assert.Equal("VIEW+DPAD_UP", host.Config.ControllerHotkeys.Conversation);
            Assert.Equal("VIEW+DPAD_RIGHT", host.Config.ControllerHotkeys.PttVision);
            ControllerHotkeysConfig safePreset = ControllerHotkeysConfig.CreateSafePreset();
            Assert.Equal(safePreset.StopSpeaking, host.Config.ControllerHotkeys.StopSpeaking);
            AppConfig persistedAfterControls = new ConfigLoader().Load(fx.ConfigPath);
            Assert.True(persistedAfterControls.ControllerHotkeys.Enabled);
            Assert.Equal("xbox", persistedAfterControls.ControllerHotkeys.GlyphStyle);
            Assert.Equal(safePreset.Conversation, persistedAfterControls.ControllerHotkeys.Conversation);

            // Step 5 (Personalize): Skip to Live completes wizard without starting the interview.
            await onboarding.CompleteWizardCommand.ExecuteAsync();

            Assert.False(host.Shell.IsOnboardingOpen);
            Assert.True(onboarding.IsPersonalizeStageCompleted);
            Assert.True(onboarding.IsWizardCompleted);
            Assert.Empty(fx.Orchestrator.PlayerProfileInterviewCalls);

            UiWindowState state = host.WindowStateStore.Load().State;
            Assert.True(state.OnboardingCompleted);
            Assert.Equal(2, state.OnboardingVersion);
            Assert.False(state.OnboardingDismissed);
            Assert.Equal("poe2", state.ActiveProfile);
            Assert.Equal(LlmProviderCatalog.Claude, state.LastSelectedOnboardingPath);

            string summary = onboarding.LaunchSummaryText;
            Assert.Contains("Path of Exile 2", summary, StringComparison.Ordinal);
            Assert.Contains("Text-only (muted)", summary, StringComparison.Ordinal);
            Assert.Contains("Keyboard + Xbox", summary, StringComparison.Ordinal);
            Assert.DoesNotContain(EmDash, summary);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Personalize_primary_button_finishes_onboarding_switches_to_live_and_starts_interview()
    {
        using var fx = new OnboardingFixture();
        AppHost host = CreateHost(fx, freshOnboarding: true);
        try
        {
            host.Shell.Live.ApplySnapshot(new UiSnapshot
            {
                State = UiState.Ready,
                ActiveProfile = "poe2",
                Profiles = [new ProfileSummary { Key = "poe2", DisplayName = "Path of Exile 2" }],
            });
            ((DrainingUiDispatcher)host.Dispatcher).Drain();
            host.Shell.ShowGuides();

            OnboardingViewModel onboarding = Assert.IsType<OnboardingViewModel>(host.Shell.Onboarding);
            onboarding.SelectDetectedProvider(new DetectedCliProvider("claude", "Claude Code", @"C:\bin\claude.exe", "sonnet"));
            await onboarding.ContinueFromAiCommand.ExecuteAsync();
            onboarding.SkipGameStep();
            onboarding.SkipVoiceStep();
            onboarding.SkipControlsStep();

            Assert.Equal(OnboardingWizardStage.Personalize, onboarding.CurrentStage);
            Assert.True(onboarding.CanPersonalizeSelectedGame);
            await onboarding.CompleteAndPersonalizeCommand.ExecuteAsync();

            Assert.False(host.Shell.IsOnboardingOpen);
            Assert.Equal(AppView.Live, host.Shell.ActiveView);
            Assert.True(onboarding.IsWizardCompleted);
            Assert.Single(fx.Orchestrator.PlayerProfileInterviewCalls);
            UiWindowState state = host.WindowStateStore.Load().State;
            Assert.True(state.OnboardingCompleted);
            Assert.Equal(2, state.OnboardingVersion);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Local_llm_onboarding_tests_server_persists_loopback_url_and_first_model()
    {
        using var fx = new OnboardingFixture();
        fx.Handler.Responder = request =>
        {
            Assert.Equal("http://localhost:1234/v1/models", request.RequestUri!.AbsoluteUri);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"data\":[{\"id\":\"llama3.2:latest\"},{\"id\":\"qwen2.5vl:7b\"}]}",
                    Encoding.UTF8,
                    "application/json"),
            };
        };
        AppHost host = CreateHost(fx, freshOnboarding: true);
        try
        {
            OnboardingViewModel onboarding = host.Onboarding;
            onboarding.OpenLocalLlmPath();
            onboarding.SelectedLocalPreset = LlmModelCatalog.LocalPresetLmStudio;
            Assert.Equal(LlmProviderCatalog.LocalStudioBaseEndpoint, onboarding.LocalBaseUrl);

            Assert.True(await onboarding.TestAndConnectLocalServerAsync());

            Assert.Equal(OnboardingStep.Connected, onboarding.CurrentStep);
            Assert.Equal("Connected to Local LLM", onboarding.ConnectedTitle);
            Assert.Equal(LlmProviderCatalog.Local, onboarding.SelectedProviderKey);
            Assert.Equal("llama3.2:latest", onboarding.SelectedModel);
            Assert.Equal(LlmProviderCatalog.LocalStudioBaseEndpoint, onboarding.SelectedLocalBaseUrl);
            Assert.Equal(LlmProviderCatalog.Local, host.Config.Llm.Provider);
            Assert.Equal("llama3.2:latest", host.Config.Llm.Model);
            Assert.Equal(LlmProviderCatalog.LocalStudioBaseEndpoint, host.Config.Llm.ApiBaseUrl);
            Assert.Contains("Local LLM", onboarding.LaunchSummaryText, StringComparison.Ordinal);
            Assert.Contains("llama3.2:latest", onboarding.LaunchSummaryText, StringComparison.Ordinal);
            Assert.DoesNotContain(EmDash, onboarding.LaunchSummaryText);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Settings_run_full_and_run_ai_only_commands_open_prepopulated_wizard_modes()
    {
        using var fx = new OnboardingFixture();
        fx.Secrets.SetSecret(SecretKeys.GeminiApiKey, "AIzaSyReopenKey012345678901234567890");
        AppHost host = CreateHost(fx);
        try
        {
            Assert.False(host.Shell.IsOnboardingOpen);
            SettingsViewModel settings = host.Shell.Settings;
            Assert.True(settings.CanRunFullOnboarding);
            Assert.True(settings.RunFullOnboardingCommand.CanExecute(null));
            Assert.True(settings.CanRunOnboarding);
            Assert.True(settings.RunOnboardingCommand.CanExecute(null));

            await host.Settings.PatchAsync(new ConfigPatch
            {
                Audio = new AudioConfigPatch
                {
                    InputDevice = "Microphone",
                    TtsMuted = true,
                },
                Tts = new TtsConfigPatch
                {
                    Engine = TtsEngineCatalog.PocketTts,
                    SupertonicLanguage = "ko",
                },
                ControllerHotkeys = new ControllerHotkeysConfigPatch
                {
                    Enabled = true,
                    GlyphStyle = "xbox",
                },
            });

            settings.RunFullOnboardingCommand.Execute(null);

            Assert.True(host.Shell.IsOnboardingOpen);
            OnboardingViewModel onboarding = Assert.IsType<OnboardingViewModel>(host.Shell.Onboarding);
            Assert.False(onboarding.IsAiOnlyReentry);
            Assert.True(onboarding.ShowStepper);
            Assert.True(onboarding.IsReentry);
            Assert.True(onboarding.IsAiStage);
            Assert.Equal(OnboardingWizardStage.Ai, onboarding.CurrentStage);
            Assert.True(onboarding.IsAiStageCompleted);
            Assert.True(onboarding.GameStep.IsPoe2Selected);
            Assert.Equal("Microphone", onboarding.VoiceStep.SelectedInputDevice);
            Assert.True(onboarding.VoiceStep.IsTextOnlyMuted);
            Assert.Equal(TtsEngineCatalog.PocketTts, onboarding.VoiceStep.SelectedEngineId);
            Assert.Equal("ko", onboarding.VoiceStep.SelectedSupertonicLanguage);
            Assert.True(onboarding.ControlsStep.ControllerEnabled);
            Assert.Equal("xbox", onboarding.ControlsStep.GlyphStyle);

            onboarding.Skip();
            Assert.False(host.Shell.IsOnboardingOpen);

            settings.RunOnboardingCommand.Execute(null);
            Assert.True(host.Shell.IsOnboardingOpen);
            Assert.True(onboarding.IsAiOnlyReentry);
            Assert.False(onboarding.ShowStepper);
            Assert.True(onboarding.IsReentry);
            Assert.True(onboarding.IsAiStage);
            Assert.Equal(OnboardingStep.Choice, onboarding.CurrentStep);

            await onboarding.ContinueFromAiCommand.ExecuteAsync();
            Assert.False(host.Shell.IsOnboardingOpen);
            Assert.True(host.WindowStateStore.Load().State.OnboardingCompleted);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public void MainWindow_preserves_onboarding_window_state_fields_when_flushing()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var temp = new TempDirectory();
            var store = new UiWindowStateStore(temp.Root);
            Assert.True(store.Save(new UiWindowState
            {
                Left = 100,
                Top = 80,
                Width = 1000,
                Height = 700,
                WindowState = "normal",
                OnboardingCompleted = true,
                OnboardingDismissed = false,
                LastSelectedOnboardingPath = "gemini",
                OnboardingVersion = 2,
                FirstRunHintsDismissed = true,
            }));
            using var harness = new MainWindowStaTests.WindowHarness();
            var window = new MainWindow(harness.Shell, store);
            try
            {
                window.Left = 120;
                window.Top = 90;
                window.Width = 900;
                window.Height = 650;
                window.FlushWindowState();

                UiWindowState saved = store.Load().State;
                Assert.True(saved.OnboardingCompleted);
                Assert.False(saved.OnboardingDismissed);
                Assert.Equal("gemini", saved.LastSelectedOnboardingPath);
                Assert.Equal(2, saved.OnboardingVersion);
                Assert.True(saved.FirstRunHintsDismissed);
            }
            finally
            {
                if (window.IsLoaded)
                {
                    window.Close();
                }
                else
                {
                    window.Close();
                }
            }
        });
    }

    private static AppHost CreateHost(
        OnboardingFixture fixture,
        bool freshOnboarding = false,
        IReadOnlyList<string>? args = null)
    {
        var dispatcher = new DrainingUiDispatcher();
        return CompositionRoot.Create(
            new StartupOptions
            {
                Args = args ?? [],
                FreshOnboarding = freshOnboarding,
                ConfigPath = fixture.ConfigPath,
                RepositoryRoot = fixture.Temp.Root,
                SessionWorkdir = fixture.Temp.Combine("session"),
                LogDirectory = fixture.Temp.Combine("logs"),
            },
            new AppHostDependencies
            {
                Logger = fixture.Logger,
                Dispatcher = dispatcher,
                MemoryService = new AppTestMemoryService(),
                SpeechToText = new AppTestSpeechToText(),
                TextToSpeech = new AppTestTextToSpeech(),
                LlmModelDiscoveryService = new FakeLlmModelDiscoveryService(),
                Hotkeys = new AppTestHotkeyService(),
                ControllerHotkeys = fixture.Controller,
                Recorder = new AppTestRecorder(),
                Player = new AppTestPlayer(),
                ScreenCapture = new AppTestScreenCapture(),
                Clipboard = new AppTestClipboard(),
                ClipboardWatcher = new FakeClipboardWatcher(),
                AudioDeviceService = fixture.AudioDevices,
                AudioTestService = fixture.AudioTest,
                VoicePreviewService = fixture.VoicePreview,
                PocketTtsModelManager = fixture.PocketModels,
                SupertonicModelManager = fixture.SupertonicModels,
                Orchestrator = fixture.Orchestrator,
                DisableChimes = true,
                DisableClientLog = true,
                PrepareCuda = _ => Task.CompletedTask,
                CliProviderDetector = fixture.Detector,
                CodexRuntimeManager = fixture.Codex,
                SecretStore = fixture.Secrets,
                HttpMessageHandler = fixture.Handler,
                MobalyticsBuildFetcher = fixture.Fetcher,
            });
    }

    private sealed class OnboardingFixture : IDisposable
    {
        public OnboardingFixture()
        {
            ConfigPath = WriteConfig(Temp);
            Logger = new RotatingFileLogger(Temp.Combine("logs"));
            Controller.CurrentStatus = new ControllerStatusSnapshot(
                false,
                false,
                null,
                string.Empty,
                "xbox",
                []);
        }

        public TempDirectory Temp { get; } = new();

        public FakeProviderDetector Detector { get; } = new();

        public FakeCodexRuntime Codex { get; } = new();

        public InMemorySecretStore Secrets { get; } = new();

        public FakeMobalyticsBuildFetcher Fetcher { get; } = new();

        public AppTestAudioDeviceService AudioDevices { get; } = new();

        public AppTestAudioTestService AudioTest { get; } = new();

        public AppTestVoicePreviewService VoicePreview { get; } = new();

        public FakePocketTtsModelManager PocketModels { get; } = new();

        public FakeSupertonicModelManager SupertonicModels { get; } = new();

        public FakeControllerHotkeyService Controller { get; } = new();

        public InterviewTrackingOrchestrator Orchestrator { get; } = new();

        public FakeApiHttpHandler Handler { get; } = new();

        public RotatingFileLogger Logger { get; }

        public string ConfigPath { get; }

        public void Dispose()
        {
            Logger.Dispose();
            Temp.Dispose();
        }

        private static string WriteConfig(TempDirectory temp)
        {
            string configPath = temp.WriteFile("config.toml", ConfigText);
            temp.WriteFile("profiles/poe2.md", "# Path of Exile 2");
            temp.WriteFile("profiles/general.md", "# General Gaming");
            return configPath;
        }
    }

    private sealed class FakeMobalyticsBuildFetcher : IMobalyticsBuildFetcher
    {
        public MobalyticsFetchResult Result { get; set; } = new(
            false,
            null,
            null,
            null,
            "No build configured.");

        public List<string> RequestedUrls { get; } = [];

        public Task<MobalyticsFetchResult> FetchBuildAsync(
            string url,
            CancellationToken cancellationToken = default)
        {
            RequestedUrls.Add(url);
            return Task.FromResult(Result);
        }
    }

    private sealed class FakeControllerHotkeyService : IControllerHotkeyService
    {
        private Action<ControllerStatusSnapshot>? _statusChanged;

        public event Action<PttEvent>? PttReceived
        {
            add { }
            remove { }
        }

        public event Action<ActionEvent>? ActionReceived
        {
            add { }
            remove { }
        }

        public event Action<ControllerStatusSnapshot>? StatusChanged
        {
            add => _statusChanged += value;
            remove => _statusChanged -= value;
        }

        public event Action<GamepadSlotSnapshot>? RawInputSampled
        {
            add { }
            remove { }
        }

        public bool IsRunning { get; private set; }

        public ControllerStatusSnapshot CurrentStatus { get; set; } = new(
            false,
            false,
            null,
            string.Empty,
            "xbox",
            []);

        public bool SuppressDispatch { get; set; }

        public List<ControllerHotkeysConfig> Reloads { get; } = [];

        public void Start() => IsRunning = true;

        public void Stop() => IsRunning = false;

        public void Reload(ControllerHotkeysConfig cfg)
        {
            Reloads.Add(cfg);
            CurrentStatus = CurrentStatus with { Enabled = cfg.Enabled };
        }

        public void RaiseStatus(ControllerStatusSnapshot status)
        {
            CurrentStatus = status;
            _statusChanged?.Invoke(status);
        }

        public void Dispose()
        {
            IsRunning = false;
            _statusChanged = null;
        }
    }

    private sealed class FakeCodexRuntime : ICodexRuntimeManager
    {
        public bool IsInstalled { get; set; }

        public Task<CodexRuntimeStatus> GetStatusAsync(CancellationToken ct = default)
            => Task.FromResult(BuildStatus());

        public Task<CodexRuntimeStatus> InstallOrUpdateAsync(
            IProgress<CodexDownloadProgress>? progress = null,
            CancellationToken ct = default)
            => Task.FromResult(BuildStatus());

        public void CancelActiveDownload()
        {
        }

        public Task<CodexLoginResult> StartBrowserLoginAsync(CancellationToken ct = default)
            => Task.FromResult(new CodexLoginResult(false, CodexAuthState.SignedOut, "Not signed in."));

        public Task<CodexLoginResult> StartDeviceAuthLoginAsync(
            Action<string>? onDeviceCodeLine = null,
            CancellationToken ct = default)
            => Task.FromResult(new CodexLoginResult(false, CodexAuthState.SignedOut, "Not signed in."));

        public Task<CodexLoginResult> CheckLoginStatusAsync(CancellationToken ct = default)
            => Task.FromResult(new CodexLoginResult(false, CodexAuthState.SignedOut, "Not signed in."));

        public Task<CodexLoginResult> LogoutAsync(CancellationToken ct = default)
            => Task.FromResult(new CodexLoginResult(true, CodexAuthState.SignedOut, "Signed out."));

        public Task<CodexUpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
            => Task.FromResult(new CodexUpdateCheckResult(false, false, null, null));

        public string? ResolveExecutablePath() => null;

        private CodexRuntimeStatus BuildStatus() => new(
            IsInstalled ? CodexRuntimeInstallState.Installed : CodexRuntimeInstallState.NotInstalled,
            IsInstalled,
            string.Empty,
            "none",
            null,
            IsInstalled ? CodexAuthState.SignedOut : CodexAuthState.NotInstalled,
            "Not installed");
    }

    private sealed class FakeApiHttpHandler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage>? Responder { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (Responder is not null)
            {
                return Task.FromResult(Responder(request));
            }

            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class InterviewTrackingOrchestrator : IOrchestrator
    {
        private readonly AppTestOrchestrator _inner = new();

        public IReadOnlyList<(string Key, string Content)> ReloadPromptCalls => _inner.ReloadPromptCalls;

        public List<bool> PlayerProfileInterviewCalls { get; } = [];

        public CopilotOrchestratorSnapshot Snapshot => _inner.Snapshot;

        public Task StartAsync(CancellationToken ct) => _inner.StartAsync(ct);

        public Task HandlePttAsync(PttEvent evt) => _inner.HandlePttAsync(evt);

        public Task HandleActionAsync(ActionEvent evt) => _inner.HandleActionAsync(evt);

        public int StageClipboardText(string text) => _inner.StageClipboardText(text);

        public bool RemoveStagedItem(string itemId) => _inner.RemoveStagedItem(itemId);

        public void ClearStaging() => _inner.ClearStaging();

        public StagingState GetStagingState() => _inner.GetStagingState();

        public IReadOnlyList<GearSlotInfo> GetGearSlots() => _inner.GetGearSlots();

        public Task<string> RequestCompactionAsync(CompactionReason reason, string when = "now") =>
            _inner.RequestCompactionAsync(reason, when);

        public Task<GameProfile> SwitchProfileToAsync(string key) => _inner.SwitchProfileToAsync(key);

        public Task ResetSessionAsync() => _inner.ResetSessionAsync();

        public Task StopSpeakingAsync() => _inner.StopSpeakingAsync();

        public Task CancelCurrentTurnAsync() => _inner.CancelCurrentTurnAsync();

        public Task ReloadProfilePromptAsync(string key, string content) =>
            _inner.ReloadProfilePromptAsync(key, content);

        public void HandleBackendRecycle(string reason) => _inner.HandleBackendRecycle(reason);

        public Task<bool> StartPlayerProfileInterviewAsync(bool speakReply, CancellationToken ct = default)
        {
            PlayerProfileInterviewCalls.Add(speakReply);
            return Task.FromResult(true);
        }

        public Task CloseAsync() => _inner.CloseAsync();

        public ValueTask DisposeAsync() => _inner.DisposeAsync();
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
}
