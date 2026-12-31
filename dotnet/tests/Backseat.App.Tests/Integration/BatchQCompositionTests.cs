using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Services;
using Backseat.App.Tests.Ui;
using Backseat.App.ViewModels;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Llm;
using Backseat.Core.Security;
using Backseat.Core.State;
using Xunit;

namespace Backseat.App.Tests.Integration;

public sealed class BatchQCompositionTests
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
    public async Task First_run_shows_onboarding_and_skip_persists_dismissed_and_hides_overlay()
    {
        using var fx = new AutoSkipFixture();
        AppHost host = CreateHost(fx);
        try
        {
            Assert.True(host.Shell.IsOnboardingOpen);
            OnboardingViewModel onboarding = Assert.IsType<OnboardingViewModel>(host.Shell.Onboarding);
            Assert.False(onboarding.IsReentry);
            Assert.Equal(OnboardingStep.Choice, onboarding.CurrentStep);

            onboarding.Skip();

            Assert.False(host.Shell.IsOnboardingOpen);
            UiWindowState state = host.WindowStateStore.Load().State;
            Assert.True(state.OnboardingDismissed);
            Assert.False(state.OnboardingCompleted);
            string stateJson = File.ReadAllText(host.WindowStateStore.StatePath);
            Assert.Contains("\"onboarding_dismissed\": true", stateJson, StringComparison.Ordinal);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Existing_cli_saved_key_or_prior_decision_auto_skips_onboarding()
    {
        using (var cli = new AutoSkipFixture())
        {
            cli.Detector.Map[LlmProviderCatalog.Agy] = new ProviderAvailability(
                LlmProviderCatalog.Agy,
                "Antigravity (agy)",
                true,
                @"C:\fake\agy.exe",
                "Installed");
            await AssertSkipsOnboardingAsync(cli);
        }

        using (var managed = new AutoSkipFixture())
        {
            string codexPath = managed.Temp.WriteFile("runtimes/codex/codex.exe", "managed-codex");
            managed.Codex.IsInstalled = true;
            managed.Codex.ExecutablePath = codexPath;
            await AssertSkipsOnboardingAsync(managed);
        }

        using (var savedKey = new AutoSkipFixture())
        {
            savedKey.Secrets.SetSecret(SecretKeys.GeminiApiKey, "AIzaSySavedKey01234567890123456789012");
            await AssertSkipsOnboardingAsync(savedKey);
        }

        using (var completed = new AutoSkipFixture())
        {
            completed.Temp.WriteFile(
                UiWindowStateStore.FileName,
                "{\"version\":1,\"onboarding_completed\":true}");
            await AssertSkipsOnboardingAsync(completed);
        }

        using (var dismissed = new AutoSkipFixture())
        {
            dismissed.Temp.WriteFile(
                UiWindowStateStore.FileName,
                "{\"version\":1,\"onboarding_dismissed\":true}");
            await AssertSkipsOnboardingAsync(dismissed);
        }
    }

    [Fact]
    public async Task Settings_run_setup_wizard_reopens_onboarding_after_auto_skip_skip_and_completion()
    {
        using var fx = new AutoSkipFixture();
        fx.Secrets.SetSecret(SecretKeys.GeminiApiKey, "AIzaSyReopenKey012345678901234567890");
        AppHost host = CreateHost(fx);
        try
        {
            Assert.False(host.Shell.IsOnboardingOpen);
            Assert.True(host.Shell.Settings.HasRunOnboardingWizard);

            host.Shell.Settings.OpenOnboardingWizardCommand.Execute(null);
            Assert.True(host.Shell.IsOnboardingOpen);
            OnboardingViewModel onboarding = Assert.IsType<OnboardingViewModel>(host.Shell.Onboarding);
            Assert.True(onboarding.IsReentry);
            Assert.Equal(OnboardingStep.Choice, onboarding.CurrentStep);

            onboarding.Skip();
            Assert.False(host.Shell.IsOnboardingOpen);

            host.Shell.Settings.OpenOnboardingWizardCommand.Execute(null);
            Assert.True(host.Shell.IsOnboardingOpen);
            onboarding.Finish();
            Assert.False(host.Shell.IsOnboardingOpen);
            Assert.True(host.WindowStateStore.Load().State.OnboardingCompleted);

            host.Shell.Settings.OpenOnboardingWizardCommand.Execute(null);
            Assert.True(host.Shell.IsOnboardingOpen);
            onboarding.Skip();
            Assert.False(host.Shell.IsOnboardingOpen);

            host.Shell.Settings.OpenOnboardingWizardCommand.Execute(null);
            Assert.True(host.Shell.IsOnboardingOpen);
            onboarding.Skip();
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Onboarding_chatgpt_path_completes_codex_config_and_routes_managed_executable()
    {
        using var fx = new AutoSkipFixture();
        string managedPath = fx.Temp.Combine("runtimes", "codex", "codex.exe");
        fx.Codex.ExecutablePath = managedPath;
        fx.Codex.LoginSucceeds = true;
        fx.Codex.OnInstall = _ =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(managedPath)!);
            File.WriteAllBytes(managedPath, [1, 2, 3]);
            fx.Codex.IsInstalled = true;
            fx.Codex.InstalledTag = "rust-v0.180.0";
            return Task.FromResult(fx.Codex.BuildStatus());
        };

        AppHost host = CreateHost(fx);
        try
        {
            Assert.True(host.Shell.IsOnboardingOpen);
            OnboardingViewModel onboarding = Assert.IsType<OnboardingViewModel>(host.Shell.Onboarding);
            onboarding.OpenChatGptPath();
            await onboarding.StartChatGptSetupAsync();

            Assert.Equal(ChatGptSetupPhase.Connected, onboarding.ChatGptPhase);
            Assert.Equal(1, fx.Codex.InstallCalls);
            Assert.Equal(1, fx.Codex.BrowserLoginCalls);
            Assert.Equal(LlmProviderCatalog.Codex, host.Config.Llm.Provider);
            Assert.Equal(LlmProviderCatalog.CodexDefaultModel, host.Config.Llm.Model);

            AppConfig persisted = new ConfigLoader().Load(fx.ConfigPath);
            Assert.Equal(LlmProviderCatalog.Codex, persisted.Llm.Provider);
            Assert.Equal(LlmProviderCatalog.CodexDefaultModel, persisted.Llm.Model);

            UiWindowState state = host.WindowStateStore.Load().State;
            Assert.True(state.OnboardingCompleted);
            Assert.Equal(LlmProviderCatalog.Codex, state.LastSelectedOnboardingPath);

            SwitchableLlmBackend switchable = Assert.IsType<SwitchableLlmBackend>(host.LlmBackend);
            Assert.Equal(LlmProviderCatalog.Codex, switchable.ActiveProvider);
            CodexCliBackend backend = Assert.IsType<CodexCliBackend>(
                ReadNonPublic(switchable, "ActiveBackend"));
            Assert.Equal(managedPath, ReadNonPublic(backend, "_resolvedBinary"));

            onboarding.Finish();
            Assert.False(host.Shell.IsOnboardingOpen);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Theory]
    [InlineData("gemini", "AIzaSyD3m0GeminiKey0123456789abcdef", "gemini-2.5-flash")]
    [InlineData("openai", "sk-proj-DemoKey0123456789abcdefghijkl", "gpt-5.4-mini")]
    [InlineData("openrouter", "sk-or-v1-DemoKey0123456789abcdefghijk", "google/gemini-2.5-flash")]
    public async Task Onboarding_api_key_paths_store_key_only_in_secret_store_and_stream_real_turns(
        string providerKey,
        string apiKey,
        string expectedModel)
    {
        using var fx = new AutoSkipFixture();
        AppHost host = CreateHost(fx);
        try
        {
            Assert.True(host.Shell.IsOnboardingOpen);
            OnboardingViewModel onboarding = Assert.IsType<OnboardingViewModel>(host.Shell.Onboarding);
            onboarding.OpenApiKeyPath(providerKey);
            Assert.Equal(providerKey, onboarding.SelectedApiProvider.Key);

            bool connected = await onboarding.TestAndConnectApiKeyAsync(apiKey);
            Assert.True(
                connected,
                $"API key connect failed: {onboarding.ApiKeyErrorMessage} {onboarding.ApiKeyErrorHint}");
            Assert.Equal(OnboardingStep.Connected, onboarding.CurrentStep);

            string secretKey = SecretKeys.ForLlmProvider(providerKey);
            Assert.Equal(apiKey, fx.Secrets.GetSecret(secretKey));
            Assert.Equal(providerKey, host.Config.Llm.Provider);
            Assert.Equal(expectedModel, host.Config.Llm.Model);

            AppConfig persisted = new ConfigLoader().Load(fx.ConfigPath);
            Assert.Equal(providerKey, persisted.Llm.Provider);
            Assert.Equal(expectedModel, persisted.Llm.Model);

            string configText = File.ReadAllText(fx.ConfigPath);
            Assert.DoesNotContain(apiKey, configText, StringComparison.Ordinal);
            string stateText = File.ReadAllText(host.WindowStateStore.StatePath);
            Assert.DoesNotContain(apiKey, stateText, StringComparison.Ordinal);

            host.Logger.Info("onboarding-test", $"accidental key log {apiKey}");
            string logText = File.ReadAllText(fx.Logger.LogFilePath);
            Assert.DoesNotContain(apiKey, logText, StringComparison.Ordinal);
            Assert.Contains("[REDACTED]", logText, StringComparison.Ordinal);
            Assert.DoesNotContain(
                apiKey,
                SecretRedactor.Shared.Redact($"value={apiKey}"),
                StringComparison.Ordinal);

            SwitchableLlmBackend switchable = Assert.IsType<SwitchableLlmBackend>(host.LlmBackend);
            Assert.Equal(providerKey, switchable.ActiveProvider);
            object active = Assert.IsAssignableFrom<IHttpLlmBackend>(
                ReadNonPublic(switchable, "ActiveBackend"));
            Assert.Equal(providerKey, ((IHttpLlmBackend)active).ProviderKey);
            if (providerKey == LlmProviderCatalog.Gemini)
            {
                Assert.IsType<GeminiApiBackend>(active);
            }
            else
            {
                Assert.IsType<OpenAiCompatibleBackend>(active);
            }

            string reply = await CollectAsync(host.LlmBackend, Request("Should I exalt this ring?"));
            Assert.Equal("Spark is great.", reply);

            FakeApiHttpHandler.RequestSnapshot request = fx.Handler.Requests.Last(
                item => item.Method == HttpMethod.Post);
            if (providerKey == LlmProviderCatalog.Gemini)
            {
                Assert.Contains(":streamGenerateContent", request.Uri.AbsolutePath, StringComparison.Ordinal);
                Assert.Equal(apiKey, request.Header("x-goog-api-key"));
                Assert.DoesNotContain(apiKey, request.Uri.ToString(), StringComparison.Ordinal);
                Assert.DoesNotContain(apiKey, request.Body, StringComparison.Ordinal);
                Assert.Contains(
                    "User question: Should I exalt this ring?",
                    request.Body,
                    StringComparison.Ordinal);
            }
            else
            {
                string expectedHost = providerKey == LlmProviderCatalog.OpenRouter
                    ? "openrouter.ai"
                    : "api.openai.com";
                Assert.Equal(expectedHost, request.Uri.Host);
                Assert.EndsWith("/chat/completions", request.Uri.AbsolutePath, StringComparison.Ordinal);
                Assert.Equal($"Bearer {apiKey}", request.Header("Authorization"));
                Assert.DoesNotContain(apiKey, request.Uri.ToString(), StringComparison.Ordinal);
                Assert.Contains("Should I exalt this ring?", request.Body, StringComparison.Ordinal);
                Assert.Contains("\"stream\":true", request.Body, StringComparison.Ordinal);
            }

            onboarding.Finish();
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Settings_adapter_hot_reloads_providers_grounding_base_url_and_rolls_back_failures()
    {
        using var fx = new AutoSkipFixture();
        fx.Temp.WriteFile(
            "config.toml",
            ConfigText + "\n[llm]\nprovider = \"gemini\"\nmodel = \"gemini-2.5-flash\"\n");
        string codexPath = fx.Temp.WriteFile("runtimes/codex/codex.exe", "managed-codex");
        fx.Codex.IsInstalled = true;
        fx.Codex.ExecutablePath = codexPath;
        fx.Secrets.SetSecret(SecretKeys.GeminiApiKey, FakeApiHttpHandler.GeminiKey);
        fx.Secrets.SetSecret(SecretKeys.OpenAiApiKey, FakeApiHttpHandler.OpenAiKey);
        fx.Secrets.SetSecret(SecretKeys.OpenRouterApiKey, FakeApiHttpHandler.OpenRouterKey);

        AppHost host = CreateHost(fx);
        try
        {
            await host.StartAsync();
            Assert.Equal(UiState.Ready, host.Bus.Snapshot.State);
            Assert.True(host.Bus.Snapshot.Engine.LlmReady);
            SwitchableLlmBackend switchable = Assert.IsType<SwitchableLlmBackend>(host.LlmBackend);
            Assert.Equal(LlmProviderCatalog.Gemini, switchable.ActiveProvider);
            Assert.IsType<GeminiApiBackend>(ReadNonPublic(switchable, "ActiveBackend"));

            ConfigPatchResult toCodex = await host.Settings.PatchAsync(new ConfigPatch
            {
                Llm = new LlmConfigPatch
                {
                    Provider = LlmProviderCatalog.Codex,
                    Model = LlmProviderCatalog.CodexDefaultModel,
                },
            });
            Assert.Empty(toCodex.RestartRequired);
            Assert.Equal(LlmProviderCatalog.Codex, host.Config.Llm.Provider);
            Assert.Equal(LlmProviderCatalog.Codex, switchable.ActiveProvider);
            Assert.IsType<CodexCliBackend>(ReadNonPublic(switchable, "ActiveBackend"));

            ConfigPatchResult backToGemini = await host.Settings.PatchAsync(new ConfigPatch
            {
                Llm = new LlmConfigPatch
                {
                    Provider = LlmProviderCatalog.Gemini,
                    Model = LlmProviderCatalog.GeminiDefaultModel,
                },
            });
            Assert.Empty(backToGemini.RestartRequired);
            Assert.Equal(LlmProviderCatalog.Gemini, switchable.ActiveProvider);

            ConfigPatchResult grounding = await host.Settings.PatchAsync(new ConfigPatch
            {
                Llm = new LlmConfigPatch { GeminiSearchGrounding = true },
            });
            Assert.Empty(grounding.RestartRequired);
            Assert.True(host.Config.Llm.GeminiSearchGrounding);
            Assert.Equal(LlmProviderCatalog.Gemini, switchable.ActiveProvider);
            string geminiReply = await CollectAsync(host.LlmBackend, Request("Does Burning Arrow ignite?"));
            Assert.Equal("Spark is great.", geminiReply);
            FakeApiHttpHandler.RequestSnapshot geminiRequest = fx.Handler.Requests.Last(
                item => item.Method == HttpMethod.Post);
            Assert.Contains("\"google_search\"", geminiRequest.Body, StringComparison.Ordinal);

            ConfigPatchResult toOpenAi = await host.Settings.PatchAsync(new ConfigPatch
            {
                Llm = new LlmConfigPatch
                {
                    Provider = LlmProviderCatalog.OpenAi,
                    Model = LlmProviderCatalog.OpenAiDefaultModel,
                    ApiBaseUrl = "https://gateway.example.test/v1",
                },
            });
            Assert.Empty(toOpenAi.RestartRequired);
            Assert.Equal(LlmProviderCatalog.OpenAi, host.Config.Llm.Provider);
            Assert.Equal("https://gateway.example.test/v1", host.Config.Llm.ApiBaseUrl);
            Assert.Equal(LlmProviderCatalog.OpenAi, switchable.ActiveProvider);
            Assert.IsType<OpenAiCompatibleBackend>(ReadNonPublic(switchable, "ActiveBackend"));
            string openAiReply = await CollectAsync(host.LlmBackend, Request("What is this ring?"));
            Assert.Equal("Spark is great.", openAiReply);
            FakeApiHttpHandler.RequestSnapshot openAiRequest = fx.Handler.Requests.Last(
                item => item.Method == HttpMethod.Post);
            Assert.Equal("gateway.example.test", openAiRequest.Uri.Host);
            Assert.Equal("/v1/chat/completions", openAiRequest.Uri.AbsolutePath);
            Assert.Equal($"Bearer {FakeApiHttpHandler.OpenAiKey}", openAiRequest.Header("Authorization"));

            ConfigPatchResult changeBaseUrl = await host.Settings.PatchAsync(new ConfigPatch
            {
                Llm = new LlmConfigPatch { ApiBaseUrl = "https://gateway2.example.test/v1" },
            });
            Assert.Empty(changeBaseUrl.RestartRequired);
            Assert.Equal("https://gateway2.example.test/v1", host.Config.Llm.ApiBaseUrl);
            string openAiReply2 = await CollectAsync(host.LlmBackend, Request("Should I sell it?"));
            Assert.Equal("Spark is great.", openAiReply2);
            FakeApiHttpHandler.RequestSnapshot openAiRequest2 = fx.Handler.Requests.Last(
                item => item.Method == HttpMethod.Post);
            Assert.Equal("gateway2.example.test", openAiRequest2.Uri.Host);

            fx.Codex.ExecutablePath = fx.Temp.Combine("missing-codex.exe");
            InvalidOperationException thrown = await Assert.ThrowsAsync<InvalidOperationException>(
                () => host.Settings.PatchAsync(new ConfigPatch
                {
                    Llm = new LlmConfigPatch
                    {
                        Provider = LlmProviderCatalog.Codex,
                        Model = LlmProviderCatalog.CodexDefaultModel,
                        ApiBaseUrl = "https://should-rollback.example.test/v1",
                    },
                }));
            Assert.Contains("codex", thrown.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(LlmProviderCatalog.OpenAi, host.Config.Llm.Provider);
            Assert.Equal(LlmProviderCatalog.OpenAiDefaultModel, host.Config.Llm.Model);
            Assert.Equal("https://gateway2.example.test/v1", host.Config.Llm.ApiBaseUrl);
            AppConfig persistedRollback = new ConfigLoader().Load(fx.ConfigPath);
            Assert.Equal(LlmProviderCatalog.OpenAi, persistedRollback.Llm.Provider);
            Assert.Equal(LlmProviderCatalog.OpenAiDefaultModel, persistedRollback.Llm.Model);
            Assert.Equal("https://gateway2.example.test/v1", persistedRollback.Llm.ApiBaseUrl);
            Assert.Equal(LlmProviderCatalog.OpenAi, switchable.ActiveProvider);
            Assert.IsType<OpenAiCompatibleBackend>(ReadNonPublic(switchable, "ActiveBackend"));
            UiErrorInfo? error = host.Bus.Snapshot.Error;
            Assert.NotNull(error);
            Assert.Equal("llm_reload_failed", error!.Code);
            Assert.True(error.Recoverable);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Startup_http_provider_missing_key_is_nonfatal_and_ready_with_settings_hint()
    {
        using var fx = new AutoSkipFixture();
        fx.Temp.WriteFile(
            "config.toml",
            ConfigText + "\n[llm]\nprovider = \"gemini\"\nmodel = \"gemini-2.5-flash\"\n");
        fx.Detector.Map[LlmProviderCatalog.Agy] = new ProviderAvailability(
            LlmProviderCatalog.Agy,
            "Antigravity (agy)",
            true,
            @"C:\fake\agy.exe",
            "Installed");
        var events = new ConcurrentQueue<UiEvent>();
        AppHost host = CreateHost(fx);
        using IDisposable subscription = host.Bus.Subscribe(events.Enqueue);
        try
        {
            await host.StartAsync();

            Assert.Equal(UiState.Ready, host.Bus.Snapshot.State);
            Assert.Equal("LLM unavailable; hotkeys active", host.Bus.Snapshot.Detail);
            Assert.False(host.Bus.Snapshot.Engine.LlmReady);
            UiErrorEvent errorEvent = Assert.Single(
                events.OfType<UiErrorEvent>(),
                item => item.Error?.Code == "llm_startup_failed");
            UiErrorInfo error = Assert.IsType<UiErrorInfo>(errorEvent.Error);
            Assert.Equal("API key needed", error.Title);
            Assert.Contains("Google Gemini", error.Message, StringComparison.Ordinal);
            Assert.Contains("Settings -> AI & Model", error.Hint, StringComparison.Ordinal);
            Assert.Contains("setup wizard", error.Hint, StringComparison.Ordinal);
            Assert.True(error.Recoverable);
            Assert.Empty(fx.Handler.Requests);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    private static async Task AssertSkipsOnboardingAsync(AutoSkipFixture fixture)
    {
        AppHost host = CreateHost(fixture);
        try
        {
            Assert.False(host.Shell.IsOnboardingOpen);
            Assert.NotNull(host.Shell.Onboarding);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    private static AppHost CreateHost(AutoSkipFixture fixture)
    {
        var dispatcher = new DrainingUiDispatcher();
        return CompositionRoot.Create(
            new StartupOptions
            {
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
                Recorder = new AppTestRecorder(),
                Player = new AppTestPlayer(),
                ScreenCapture = new AppTestScreenCapture(),
                Clipboard = new AppTestClipboard(),
                ClipboardWatcher = new FakeClipboardWatcher(),
                AudioDeviceService = new AppTestAudioDeviceService(),
                DisableChimes = true,
                DisableClientLog = true,
                PrepareCuda = _ => Task.CompletedTask,
                CliProviderDetector = fixture.Detector,
                CodexRuntimeManager = fixture.Codex,
                SecretStore = fixture.Secrets,
                HttpMessageHandler = fixture.Handler,
            });
    }

    private static string WriteConfig(TempDirectory temp, string? extra = null)
    {
        string configPath = temp.WriteFile("config.toml", ConfigText + (extra ?? string.Empty));
        temp.WriteFile("profiles/poe2.md", "# Path of Exile 2");
        temp.WriteFile("profiles/general.md", "# General Gaming");
        return configPath;
    }

    private static CopilotRequest Request(string transcript)
        => new(transcript, PttMode.Vision, [], [], string.Empty);

    private static async Task<string> CollectAsync(ILlmBackend backend, CopilotRequest request)
    {
        var builder = new StringBuilder();
        await foreach (string token in backend.AskStreamAsync(request, CancellationToken.None))
        {
            builder.Append(token);
        }

        return builder.ToString();
    }

    private static object? ReadNonPublic(object target, string name)
    {
        Type type = target.GetType();
        PropertyInfo? property = type.GetProperty(
            name,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (property is not null)
        {
            return property.GetValue(target);
        }

        FieldInfo? field = type.GetField(
            name,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (field is not null)
        {
            return field.GetValue(target);
        }

        FieldInfo? backing = type.GetField(
            $"<{name}>k__BackingField",
            BindingFlags.Instance | BindingFlags.NonPublic);
        return backing?.GetValue(target);
    }

    private sealed class AutoSkipFixture : IDisposable
    {
        public AutoSkipFixture()
        {
            ConfigPath = WriteConfig(Temp);
            Logger = new RotatingFileLogger(Temp.Combine("logs"));
        }

        public TempDirectory Temp { get; } = new();

        public FakeProviderDetector Detector { get; } = new();

        public FakeCodexRuntime Codex { get; } = new();

        public InMemorySecretStore Secrets { get; } = new();

        public FakeApiHttpHandler Handler { get; } = new();

        public RotatingFileLogger Logger { get; }

        public string ConfigPath { get; }

        public void Dispose()
        {
            Logger.Dispose();
            Temp.Dispose();
        }
    }

    private sealed class FakeCodexRuntime : ICodexRuntimeManager
    {
        public bool IsInstalled { get; set; }

        public bool SignedIn { get; set; }

        public bool LoginSucceeds { get; set; }

        public string? ExecutablePath { get; set; }

        public string? InstalledTag { get; set; }

        public Func<CancellationToken, Task<CodexRuntimeStatus>>? OnInstall { get; set; }

        public int InstallCalls { get; private set; }

        public int BrowserLoginCalls { get; private set; }

        public Task<CodexRuntimeStatus> GetStatusAsync(CancellationToken ct = default)
            => Task.FromResult(BuildStatus());

        public async Task<CodexRuntimeStatus> InstallOrUpdateAsync(
            IProgress<CodexDownloadProgress>? progress = null,
            CancellationToken ct = default)
        {
            InstallCalls++;
            if (OnInstall is not null)
            {
                return await OnInstall(ct).ConfigureAwait(false);
            }

            IsInstalled = !string.IsNullOrWhiteSpace(ExecutablePath);
            return BuildStatus();
        }

        public void CancelActiveDownload()
        {
        }

        public Task<CodexLoginResult> StartBrowserLoginAsync(CancellationToken ct = default)
        {
            BrowserLoginCalls++;
            if (LoginSucceeds)
            {
                SignedIn = true;
            }

            return Task.FromResult(BuildLoginResult());
        }

        public Task<CodexLoginResult> StartDeviceAuthLoginAsync(
            Action<string>? onDeviceCodeLine = null,
            CancellationToken ct = default)
        {
            if (LoginSucceeds)
            {
                SignedIn = true;
            }

            return Task.FromResult(BuildLoginResult());
        }

        public Task<CodexLoginResult> CheckLoginStatusAsync(CancellationToken ct = default)
            => StartBrowserLoginAsync(ct);

        public Task<CodexLoginResult> LogoutAsync(CancellationToken ct = default)
        {
            SignedIn = false;
            return Task.FromResult(new CodexLoginResult(true, CodexAuthState.SignedOut, "Signed out of ChatGPT."));
        }

        public Task<CodexUpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
            => Task.FromResult(new CodexUpdateCheckResult(false, false, InstalledTag, null));

        public string? ResolveExecutablePath()
            => IsInstalled && !string.IsNullOrWhiteSpace(ExecutablePath) ? ExecutablePath : null;

        public CodexRuntimeStatus BuildStatus()
        {
            CodexInstalledVersionMetadata? metadata = IsInstalled
                ? new CodexInstalledVersionMetadata
                {
                    Tag = InstalledTag ?? "rust-v0.180.0",
                    Source = "openai/codex",
                }
                : null;
            return new CodexRuntimeStatus(
                IsInstalled ? CodexRuntimeInstallState.Installed : CodexRuntimeInstallState.NotInstalled,
                IsInstalled,
                IsInstalled ? ExecutablePath ?? string.Empty : string.Empty,
                IsInstalled ? "managed" : "none",
                metadata,
                IsInstalled
                    ? (SignedIn ? CodexAuthState.SignedIn : CodexAuthState.SignedOut)
                    : CodexAuthState.NotInstalled,
                IsInstalled
                    ? (SignedIn ? "Signed in with ChatGPT." : "Not signed in yet.")
                    : "The ChatGPT helper isn't installed yet.");
        }

        private CodexLoginResult BuildLoginResult()
            => SignedIn
                ? new CodexLoginResult(true, CodexAuthState.SignedIn, "Signed in with ChatGPT.")
                : new CodexLoginResult(false, CodexAuthState.SignedOut, "Not signed in yet.");
    }

    private sealed class FakeApiHttpHandler : HttpMessageHandler
    {
        public const string GeminiKey = "AIzaSyHandlerGeminiKey0123456789abcd";
        public const string OpenAiKey = "sk-proj-HandlerOpenAiKey0123456789abcdef";
        public const string OpenRouterKey = "sk-or-v1-HandlerOpenRouterKey0123456789ab";

        private readonly object _gate = new();
        private readonly List<RequestSnapshot> _requests = [];

        public IReadOnlyList<RequestSnapshot> Requests
        {
            get
            {
                lock (_gate)
                {
                    return [.. _requests];
                }
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, IEnumerable<string>> header in request.Headers)
            {
                headers[header.Key] = string.Join(",", header.Value);
            }

            if (request.Content is not null)
            {
                foreach (KeyValuePair<string, IEnumerable<string>> header in request.Content.Headers)
                {
                    headers[header.Key] = string.Join(",", header.Value);
                }
            }

            lock (_gate)
            {
                _requests.Add(new RequestSnapshot(
                    request.Method,
                    request.RequestUri ?? new Uri("http://invalid.local/"),
                    headers,
                    body));
            }

            return Respond(request, body);
        }

        private static HttpResponseMessage Respond(HttpRequestMessage request, string body)
        {
            _ = body;
            string path = request.RequestUri?.AbsolutePath ?? string.Empty;
            string host = request.RequestUri?.Host ?? string.Empty;
            if (request.Method == HttpMethod.Get
                && path.EndsWith("/models", StringComparison.Ordinal))
            {
                string json;
                if (host.Contains("generativelanguage", StringComparison.OrdinalIgnoreCase))
                {
                    json = """
{
  "models": [
    {
      "name": "models/gemini-2.5-flash",
      "displayName": "Gemini 2.5 Flash",
      "supportedGenerationMethods": ["generateContent"],
      "inputTokenLimit": 1048576
    },
    {
      "name": "models/gemini-2.5-pro",
      "displayName": "Gemini 2.5 Pro",
      "supportedGenerationMethods": ["generateContent"],
      "inputTokenLimit": 1048576
    }
  ]
}
""";
                }
                else if (host.Contains("openrouter", StringComparison.OrdinalIgnoreCase))
                {
                    json = """
{"data":[{"id":"google/gemini-2.5-flash"},{"id":"openai/gpt-5.4-mini"}]}
""";
                }
                else
                {
                    json = """
{"data":[{"id":"gpt-5.4-mini"},{"id":"gpt-4o"}]}
""";
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json"),
                };
            }

            if (path.Contains("streamGenerateContent", StringComparison.Ordinal))
            {
                return SseResponse(GeminiChunk("Spark is great."));
            }

            if (path.EndsWith("/chat/completions", StringComparison.Ordinal))
            {
                return SseResponse(OpenAiChunk("Spark is great."), "[DONE]");
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            };
        }

        private static HttpResponseMessage SseResponse(params string[] payloads)
        {
            var builder = new StringBuilder();
            foreach (string payload in payloads)
            {
                builder.Append("data: ").Append(payload).Append("\n\n");
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(builder.ToString(), Encoding.UTF8, "text/event-stream"),
            };
        }

        private static string GeminiChunk(string text)
        {
            var root = new JsonObject
            {
                ["candidates"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["content"] = new JsonObject
                        {
                            ["role"] = "model",
                            ["parts"] = new JsonArray
                            {
                                new JsonObject { ["text"] = text },
                            },
                        },
                    },
                },
                ["usageMetadata"] = new JsonObject
                {
                    ["promptTokenCount"] = 8,
                    ["candidatesTokenCount"] = 3,
                    ["totalTokenCount"] = 11,
                },
            };
            return root.ToJsonString();
        }

        private static string OpenAiChunk(string? content)
        {
            var root = new JsonObject();
            if (content is null)
            {
                root["choices"] = new JsonArray();
            }
            else
            {
                root["choices"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["index"] = 0,
                        ["delta"] = new JsonObject { ["content"] = content },
                    },
                };
            }

            return root.ToJsonString();
        }

        public sealed record RequestSnapshot(
            HttpMethod Method,
            Uri Uri,
            IReadOnlyDictionary<string, string> Headers,
            string Body)
        {
            public string? Header(string name)
                => Headers.TryGetValue(name, out string? value) ? value : null;
        }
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
