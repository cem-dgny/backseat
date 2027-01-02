using System.IO;
using System.Reflection;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Ui;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Xunit;

namespace Backseat.App.Tests.Services;

public sealed class AppHostProviderWiringTests
{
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
    public async Task Injected_model_discovery_service_is_shared_with_settings_and_companion()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var discovery = new FakeLlmModelDiscoveryService();
        discovery.Handler = (provider, _, _) => Task.FromResult(SettingsHarness.CreateDiscoverySnapshot(
            provider,
            ("gemini-live-test", "Gemini Live Test")));
        AppHost host = CreateHost(
            temp,
            configPath,
            logger,
            llm: null,
            orchestrator: null,
            modelDiscovery: discovery);
        try
        {
            Assert.Same(discovery, host.LlmModelDiscovery);

            await host.Shell.Settings.RefreshModelsCommand.ExecuteAsync();
            Assert.Contains(
                host.Shell.Settings.ModelPresetOptions,
                option => option.Value == "gemini-live-test" && option.Label == "Gemini Live Test");

            discovery.RaiseModelsChanged(SettingsHarness.CreateDiscoverySnapshot(
                LlmProviderCatalog.Agy,
                ("gemini-live-test", "Gemini Live Test")));
            Assert.Contains(
                host.Shell.Live.Companion.ModelOptions,
                option => option.Value == "gemini-live-test" && option.Label == "Gemini Live Test");
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Default_config_wires_switchable_backend_and_provider_detector()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var detector = new CliProviderDetector(
            new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["PATH"] = string.Empty,
                ["PATHEXT"] = ".EXE;.CMD",
            },
            isWindows: true);
        var orchestrator = new AppTestOrchestrator();
        AppHost host = CreateHost(
            temp,
            configPath,
            logger,
            llm: null,
            orchestrator: orchestrator,
            providerDetector: detector);
        try
        {
            SwitchableLlmBackend switchable = Assert.IsType<SwitchableLlmBackend>(host.LlmBackend);
            Assert.Equal(string.Empty, switchable.ActiveProvider);
            Assert.Same(detector, host.ProviderDetector);
            Assert.True(host.Shell.Settings.HasSelectedProviderStatus);
            Assert.Equal("Not found on PATH", host.Shell.Settings.SelectedProviderStatusText);
            Assert.False(host.Shell.Settings.SelectedProviderInstalled);

            ConfigPatchResult patch = await host.Settings.PatchAsync(new ConfigPatch
            {
                Llm = new LlmConfigPatch { Provider = "claude", Model = "sonnet" },
            });

            Assert.Empty(patch.RestartRequired);
            Assert.Same(switchable, host.LlmBackend);
            Assert.Equal(1, orchestrator.ReloadLlmCalls);
            Assert.Equal("claude", host.Config.Llm.Provider);
            Assert.Equal("sonnet", host.Config.Llm.Model);
            Assert.Equal("claude", new ConfigLoader().Load(configPath).Llm.Provider);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Default_config_reports_installed_provider_when_path_contains_fixture_binary()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        string fixtureBinary = temp.WriteFile("bin/agy.exe", "stub");
        var detector = new CliProviderDetector(
            new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["PATH"] = Path.GetDirectoryName(fixtureBinary)!,
                ["PATHEXT"] = ".EXE;.CMD",
            },
            isWindows: true);
        AppHost host = CreateHost(
            temp,
            configPath,
            logger,
            llm: null,
            orchestrator: new AppTestOrchestrator(),
            providerDetector: detector);
        try
        {
            SwitchableLlmBackend switchable = Assert.IsType<SwitchableLlmBackend>(host.LlmBackend);
            Assert.Equal(string.Empty, switchable.ActiveProvider);
            Assert.Same(detector, host.ProviderDetector);
            Assert.True(host.Shell.Settings.HasSelectedProviderStatus);
            Assert.Equal("Installed", host.Shell.Settings.SelectedProviderStatusText);
            Assert.True(host.Shell.Settings.SelectedProviderInstalled);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Default_backend_factory_maps_providers_to_workdirs_and_session_setup()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        AppHost host = CreateHost(temp, configPath, logger, llm: null, orchestrator: new AppTestOrchestrator());
        var created = new List<ILlmBackend>();
        try
        {
            SwitchableLlmBackend switchable = Assert.IsType<SwitchableLlmBackend>(host.LlmBackend);
            Func<string, ILlmBackend> factory = GetBackendFactory(switchable);

            ILlmBackend agy = factory("agy");
            created.Add(agy);
            AgyBackend agyBackend = Assert.IsType<AgyBackend>(agy);
            Assert.Equal(Path.GetFullPath(host.SessionWorkdir), agyBackend.Workdir);
            Assert.IsType<BackseatAgySetup>(ReadPrivateField(agyBackend, "_sessionSetup"));

            ILlmBackend claude = factory("claude");
            created.Add(claude);
            ClaudeCliBackend claudeBackend = Assert.IsType<ClaudeCliBackend>(claude);
            Assert.Equal(
                Path.GetFullPath(Path.Combine(host.SessionWorkdir, "claude")),
                claudeBackend.Workdir);
            Assert.IsType<CliSessionSetup>(ReadPrivateField(claudeBackend, "_sessionSetup"));

            ILlmBackend codex = factory("codex");
            created.Add(codex);
            CodexCliBackend codexBackend = Assert.IsType<CodexCliBackend>(codex);
            Assert.Equal(
                Path.GetFullPath(Path.Combine(host.SessionWorkdir, "codex")),
                codexBackend.Workdir);
            Assert.IsType<CliSessionSetup>(ReadPrivateField(codexBackend, "_sessionSetup"));

            ILlmBackend pi = factory("pi");
            created.Add(pi);
            PiCliBackend piBackend = Assert.IsType<PiCliBackend>(pi);
            Assert.Equal(
                Path.GetFullPath(Path.Combine(host.SessionWorkdir, "pi")),
                piBackend.Workdir);
            Assert.IsType<CliSessionSetup>(ReadPrivateField(piBackend, "_sessionSetup"));

            ILlmBackend local = factory("local");
            created.Add(local);
            OpenAiCompatibleBackend localBackend = Assert.IsType<OpenAiCompatibleBackend>(local);
            Assert.Equal("local", localBackend.ProviderKey);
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

    [Fact]
    public async Task Injected_llm_backend_bypasses_switchable_wrapper()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var injected = new AppTestLlmBackend();
        AppHost host = CreateHost(
            temp,
            configPath,
            logger,
            llm: injected,
            orchestrator: new AppTestOrchestrator());
        try
        {
            Assert.Same(injected, host.LlmBackend);
            Assert.IsNotType<SwitchableLlmBackend>(host.LlmBackend);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Provider_patch_through_host_updates_engine_and_resets_injected_backend_without_restart()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var backend = new RecordingProviderBackend();
        AppHost host = CreateHost(temp, configPath, logger, llm: backend, orchestrator: null);
        try
        {
            await host.StartAsync();
            Assert.Equal(UiState.Ready, host.Bus.Snapshot.State);
            Assert.Equal(1, backend.StartCalls);
            Assert.Equal("agy", host.Bus.Snapshot.Engine.LlmProvider);

            ConfigPatchResult patch = await host.Settings.PatchAsync(new ConfigPatch
            {
                Llm = new LlmConfigPatch
                {
                    Provider = "claude",
                    Model = "sonnet",
                    Effort = "low",
                },
            });

            Assert.Empty(patch.RestartRequired);
            Assert.Same(backend, host.LlmBackend);
            Assert.Equal(1, backend.StartCalls);
            Assert.Equal(1, backend.ResetCalls);
            Assert.Equal("claude", host.Config.Llm.Provider);
            Assert.Equal("sonnet", host.Config.Llm.Model);
            Assert.Equal("low", host.Config.Llm.Effort);
            AppConfig persisted = new ConfigLoader().Load(configPath);
            Assert.Equal("claude", persisted.Llm.Provider);
            Assert.Equal("sonnet", persisted.Llm.Model);
            Assert.Equal("low", persisted.Llm.Effort);
            Assert.Equal("claude", host.Bus.Snapshot.Engine.LlmProvider);
            Assert.Equal("sonnet", host.Bus.Snapshot.Engine.LlmModel);
            Assert.Equal("low", host.Bus.Snapshot.Engine.LlmEffort);
        }
        finally
        {
            await host.ShutdownAsync();
        }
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

    private static AppHost CreateHost(
        TempDirectory temp,
        string configPath,
        RotatingFileLogger logger,
        ILlmBackend? llm,
        IOrchestrator? orchestrator,
        ILlmModelDiscoveryService? modelDiscovery = null,
        ICliProviderDetector? providerDetector = null)
    {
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
                Dispatcher = new ImmediateUiDispatcher(),
                MemoryService = new AppTestMemoryService(),
                SpeechToText = new AppTestSpeechToText(),
                TextToSpeech = new AppTestTextToSpeech(),
                LlmBackend = llm,
                Orchestrator = orchestrator,
                Hotkeys = new AppTestHotkeyService(),
                Recorder = new AppTestRecorder(),
                Player = new AppTestPlayer(),
                ScreenCapture = new AppTestScreenCapture(),
                Clipboard = new AppTestClipboard(),
                AudioDeviceService = new AppTestAudioDeviceService(),
                DisableChimes = true,
                DisableClientLog = true,
                PrepareCuda = _ => Task.CompletedTask,
                LlmModelDiscoveryService = modelDiscovery,
                CliProviderDetector = providerDetector,
            });
    }

    private sealed class RecordingProviderBackend : ILlmBackend
    {
        public bool SupportsCompaction => true;

        public int StartCalls { get; private set; }

        public int ResetCalls { get; private set; }

        public Task StartAsync(GameProfile profile, CancellationToken ct = default)
        {
            StartCalls++;
            return Task.CompletedTask;
        }

        public Task ResetAsync(GameProfile profile, CancellationToken ct = default)
        {
            ResetCalls++;
            return Task.CompletedTask;
        }

        public async IAsyncEnumerable<string> AskStreamAsync(
            CopilotRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask.ConfigureAwait(false);
            yield break;
        }

        public Task<CompactResult> CompactAsync(
            string requestText,
            Func<string, ApplyResult> accept,
            CancellationToken ct,
            double timeoutSeconds)
        {
            return Task.FromResult(new CompactResult("done"));
        }

        public Task CloseAsync() => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
