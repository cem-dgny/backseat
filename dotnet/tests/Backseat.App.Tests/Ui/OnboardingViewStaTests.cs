using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Backseat.App.Controls.Common;
using Backseat.App.Controls.Onboarding;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Themes;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Security;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class OnboardingViewStaTests
{
    private const char EmDash = '\u2014';

    [Fact]
    public void OnboardingView_renders_all_states_at_wide_and_compact_without_binding_errors_overflow_or_clipping()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(async () =>
            {
                var fakeCodex = new FakeCodexRuntimeManager();
                var secrets = new InMemorySecretStore();
                using var vm = new OnboardingViewModel(
                    codexRuntime: fakeCodex,
                    secretStore: secrets,
                    testApiKeyAsync: (_, _, _) => Task.FromResult(new OnboardingApiKeyTestResult(
                        Ok: true,
                        Message: "Connected",
                        Models: ["gemini-2.5-flash"])),
                    detectClisAsync: _ => Task.FromResult<IReadOnlyList<DetectedCliProvider>>(
                    [
                        new DetectedCliProvider("agy", "Antigravity (agy)", @"C:\Tools\agy\agy.exe", "gemini-4-neon-low"),
                        new DetectedCliProvider("claude", "Claude Code (claude)", @"C:\Users\player\.local\bin\claude.exe", "sonnet"),
                    ]),
                    openUrl: _ => { },
                    copyText: _ => { });
                vm.BackgroundStatusText = "Preparing voice models in the background...";

                var view = new OnboardingView { DataContext = vm };

                // 1. Choice home (3-path overview)
                AssertStateVisualsClean(view, "choice", checkJargon: true);

                // 2. Path 1 idle (not installed -> Download & Sign in)
                vm.OpenChatGptPath();
                Assert.Equal("Download & Sign in with ChatGPT", vm.ChatGptPrimaryButtonText);
                AssertStateVisualsClean(view, "path1_idle", checkJargon: true);

                // 3. Path 1 downloading state (hold download open while rendering)
                fakeCodex.InstallStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                fakeCodex.InstallGate = new TaskCompletionSource<CodexRuntimeStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
                Task setupTask = vm.StartChatGptSetupAsync();
                await fakeCodex.InstallStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                fakeCodex.ReportProgress(new CodexDownloadProgress(
                    CodexDownloadPhase.Downloading,
                    BytesReceived: 69_700_000,
                    TotalBytes: CodexRuntimeManifest.AssetSizeBytes,
                    Fraction: 0.50));
                FlushDispatcher(view);
                Assert.Equal(ChatGptSetupPhase.Downloading, vm.ChatGptPhase);
                AssertStateVisualsClean(view, "path1_downloading", checkJargon: true);

                // 4. Path 1 browser waiting state
                fakeCodex.LoginStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                fakeCodex.LoginGate = new TaskCompletionSource<CodexLoginResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                fakeCodex.InstallGate.TrySetResult(CreateInstalledStatus());
                await fakeCodex.LoginStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                FlushDispatcher(view);
                Assert.Equal(ChatGptSetupPhase.BrowserWaiting, vm.ChatGptPhase);
                AssertStateVisualsClean(view, "path1_browser_waiting", checkJargon: true);

                // 5. Path 1 device code fallback state
                fakeCodex.DeviceStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                fakeCodex.DeviceGate = new TaskCompletionSource<CodexLoginResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                Task deviceTask = vm.StartDeviceCodeLoginAsync();
                await fakeCodex.DeviceStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                fakeCodex.EmitDeviceLine("Visit https://auth.openai.com/codex/device and enter code WXYZ-4829");
                FlushDispatcher(view);
                Assert.Equal(ChatGptSetupPhase.DeviceCode, vm.ChatGptPhase);
                Assert.Equal("WXYZ-4829", vm.DeviceCode);
                Assert.Equal("https://auth.openai.com/codex/device", vm.DeviceVerificationUrl);
                AssertStateVisualsClean(view, "path1_device_code", checkJargon: true);

                // 6. Path 1 free-account ineligible error state
                fakeCodex.DeviceGate.TrySetResult(new CodexLoginResult(
                    Success: false,
                    AuthState: CodexAuthState.Error,
                    Summary: "Upgrade required",
                    ErrorCode: CodexRuntimeErrorCodes.PlanIneligible,
                    FriendlyHint: "ChatGPT Plus or Pro required."));
                await deviceTask;
                await setupTask;
                FlushDispatcher(view);
                Assert.Equal(ChatGptSetupPhase.Error, vm.ChatGptPhase);
                Assert.True(vm.ShowSwitchToGeminiRecovery);
                AssertStateVisualsClean(view, "path1_plan_error", checkJargon: true);

                // 7. Path 2 Gemini API key state
                vm.SwitchToGeminiApiKeyCommand.Execute(null);
                FlushDispatcher(view);
                Assert.Equal(OnboardingStep.ApiKey, vm.CurrentStep);
                Assert.Equal("gemini", vm.SelectedApiProvider.Key);
                Assert.True(vm.HasApiProviderPrivacyNote);
                AssertStateVisualsClean(view, "path2_gemini", checkJargon: true);

                // 7b. Quiet Local LLM path (Ollama / LM Studio)
                vm.OpenLocalLlmPath();
                FlushDispatcher(view);
                Assert.Equal(OnboardingStep.LocalLlm, vm.CurrentStep);
                Assert.Equal(LlmModelCatalog.LocalPresetOllama, vm.SelectedLocalPreset);
                vm.SelectedLocalPreset = LlmModelCatalog.LocalPresetLmStudio;
                Assert.Equal(LlmProviderCatalog.LocalStudioBaseEndpoint, vm.LocalBaseUrl);
                Assert.False(vm.HasLocalBaseUrlError);
                AssertStateVisualsClean(view, "local_llm_ready", checkJargon: true);
                vm.LocalBaseUrl = "https://example.com/v1";
                Assert.True(vm.HasLocalBaseUrlError);
                FlushDispatcher(view);
                AssertStateVisualsClean(view, "local_llm_invalid", checkJargon: true);
                vm.SelectedLocalPreset = LlmModelCatalog.LocalPresetOllama;
                Assert.Equal(LlmProviderCatalog.LocalDefaultBaseEndpoint, vm.LocalBaseUrl);
                Assert.False(vm.HasLocalBaseUrlError);

                // 8. Path 3 detect existing assistants state
                vm.OpenDetectPath();
                await vm.DetectAssistantsAsync();
                FlushDispatcher(view);
                Assert.Equal(2, vm.DetectedProviders.Count);
                AssertStateVisualsClean(view, "path3_detected", checkJargon: false);

                // 9. Connected success state
                vm.SelectDetectedProvider(vm.DetectedProviders[0]);
                FlushDispatcher(view);
                Assert.Equal(OnboardingStep.Connected, vm.CurrentStep);
                AssertStateVisualsClean(view, "connected", checkJargon: false);
            });
        });
    }

    [Fact]
    public async Task Local_llm_step_validates_loopback_url_and_connects_with_first_discovered_model()
    {
        var calls = new List<string>();
        var selections = new List<(string Provider, string? Model)>();
        var secrets = new InMemorySecretStore();
        using var vm = new OnboardingViewModel(
            secretStore: secrets,
            testLocalServerAsync: (baseUrl, _) =>
            {
                calls.Add(baseUrl);
                return Task.FromResult(new OnboardingApiKeyTestResult(
                    Ok: true,
                    Message: "Local LLM reachable.",
                    Models: ["llama3.2:latest", "qwen2.5vl:7b"]));
            });
        vm.ProviderSelected += (provider, model) => selections.Add((provider, model));

        vm.OpenLocalLlmPath();
        Assert.Equal(OnboardingStep.LocalLlm, vm.CurrentStep);
        Assert.Equal("Use a local model", vm.CurrentStepTitle);
        Assert.Equal(LlmProviderCatalog.LocalDefaultBaseEndpoint, vm.LocalBaseUrl);

        vm.SelectedLocalPreset = LlmModelCatalog.LocalPresetLmStudio;
        Assert.Equal(LlmProviderCatalog.LocalStudioBaseEndpoint, vm.LocalBaseUrl);
        Assert.Equal(LlmModelCatalog.LocalPresetLmStudio, vm.SelectedLocalPreset);

        vm.LocalBaseUrl = "https://api.openai.com/v1";
        Assert.True(vm.HasLocalBaseUrlError);
        Assert.Contains("loopback", vm.LocalBaseUrlError, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            "Use a loopback URL like http://localhost:11434/v1, http://127.0.0.1:11434/v1, or http://[::1]:11434/v1.",
            vm.LocalBaseUrlError);
        Assert.DoesNotContain("llm.api_base_url", vm.LocalBaseUrlError, StringComparison.Ordinal);
        Assert.False(await vm.TestAndConnectLocalServerAsync());
        Assert.DoesNotContain("llm.api_base_url", vm.LocalErrorMessage, StringComparison.Ordinal);
        Assert.Empty(calls);
        Assert.Empty(selections);
        Assert.Equal(OnboardingStep.LocalLlm, vm.CurrentStep);

        vm.SelectedLocalPreset = LlmModelCatalog.LocalPresetLmStudio;
        Assert.False(vm.HasLocalBaseUrlError);
        Assert.True(await vm.TestAndConnectLocalServerAsync());
        Assert.Equal([LlmProviderCatalog.LocalStudioBaseEndpoint], calls);
        Assert.Equal([("local", "llama3.2:latest")], selections);
        Assert.Equal(OnboardingStep.Connected, vm.CurrentStep);
        Assert.Equal("Connected to Local LLM", vm.ConnectedTitle);
        Assert.Contains("llama3.2:latest", vm.ConnectedSummary, StringComparison.Ordinal);
        Assert.Equal("local", vm.SelectedProviderKey);
        Assert.Equal("llama3.2:latest", vm.SelectedModel);
        Assert.Equal(LlmProviderCatalog.LocalStudioBaseEndpoint, vm.SelectedLocalBaseUrl);
        Assert.Contains("Local LLM", vm.LaunchSummaryText, StringComparison.Ordinal);
        Assert.Contains("llama3.2:latest", vm.LaunchSummaryText, StringComparison.Ordinal);
        Assert.Null(secrets.GetSecret(SecretKeys.LocalApiKey));

        // Empty URL falls back to the default Ollama endpoint when testing.
        using var fallbackVm = new OnboardingViewModel(
            testLocalServerAsync: (baseUrl, _) =>
            {
                calls.Add(baseUrl);
                return Task.FromResult(new OnboardingApiKeyTestResult(
                    true,
                    "Local LLM reachable.",
                    ["custom-local-model"]));
            });
        fallbackVm.OpenLocalLlmPath();
        fallbackVm.LocalBaseUrl = string.Empty;
        Assert.False(fallbackVm.HasLocalBaseUrlError);
        Assert.True(await fallbackVm.TestAndConnectLocalServerAsync());
        Assert.Equal(LlmProviderCatalog.LocalDefaultBaseEndpoint, calls[^1]);
        Assert.Equal("custom-local-model", fallbackVm.SelectedModel);
    }

    [Fact]
    public async Task Local_llm_failure_and_empty_model_list_show_friendly_errors_without_connecting()
    {
        OnboardingApiKeyTestResult next = new(
            Ok: false,
            Message: "Connection refused");
        var selections = new List<(string Provider, string? Model)>();
        var secrets = new InMemorySecretStore();
        using var vm = new OnboardingViewModel(
            secretStore: secrets,
            testLocalServerAsync: (_, _) => Task.FromResult(next));
        vm.ProviderSelected += (provider, model) => selections.Add((provider, model));
        vm.OpenLocalLlmPath();
        vm.SelectedLocalPreset = LlmModelCatalog.LocalPresetOllama;

        Assert.False(await vm.TestAndConnectLocalServerAsync());
        Assert.True(vm.HasLocalError);
        Assert.Contains("Start Ollama or LM Studio", vm.LocalErrorMessage, StringComparison.Ordinal);
        Assert.Contains("Connection refused", vm.LocalErrorMessage, StringComparison.Ordinal);
        Assert.Equal(OnboardingStep.LocalLlm, vm.CurrentStep);
        Assert.Empty(selections);
        Assert.Equal(string.Empty, vm.SelectedLocalBaseUrl);
        Assert.Equal(string.Empty, vm.SelectedProviderKey);
        Assert.Null(secrets.GetSecret(SecretKeys.LocalApiKey));

        next = new OnboardingApiKeyTestResult(
            Ok: false,
            Message: "llm.api_base_url for Local LLM must be empty or a loopback URL, got 'https://example.com/v1'",
            Hint: "llm.api_base_url is invalid");
        Assert.False(await vm.TestAndConnectLocalServerAsync());
        Assert.DoesNotContain("llm.api_base_url", vm.LocalErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("llm.api_base_url", vm.LocalErrorHint, StringComparison.Ordinal);
        Assert.Contains("loopback", vm.LocalErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(selections);

        next = new OnboardingApiKeyTestResult(
            Ok: true,
            Message: "Local LLM reachable.",
            Models: []);
        Assert.False(await vm.TestAndConnectLocalServerAsync());
        Assert.True(vm.HasLocalError);
        Assert.Contains("no models", vm.LocalErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Load a model", vm.LocalErrorHint, StringComparison.Ordinal);
        Assert.Empty(selections);
        Assert.Equal(string.Empty, vm.SelectedProviderKey);
        Assert.Equal(OnboardingStep.LocalLlm, vm.CurrentStep);
    }

    [Fact]
    public void Onboarding_choice_and_local_llm_views_are_provider_neutral_and_stale_name_free()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(async () =>
            {
                await Task.CompletedTask;
                string? exportDir = Environment.GetEnvironmentVariable("BACKSEAT_EXPORT_BACK50_PNGS");
                using var vm = new OnboardingViewModel(codexRuntime: new FakeCodexRuntimeManager());
                var view = new OnboardingView { DataContext = vm };
                var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                string? previousTheme = ThemePaletteService.CurrentThemeKey;
                try
                {
                    foreach (string theme in new[] { ThemeCatalog.CarbonCobalt, ThemeCatalog.ObsidianAzure })
                    {
                        ThemePaletteService.ApplyTheme(theme, Application.Current!.Resources);
                        foreach (string state in new[] { "choice", "local" })
                        {
                            if (state == "local")
                            {
                                vm.OpenLocalLlmPath();
                            }

                            FlushDispatcher(view);
                            foreach (int width in new[] { 560, 760, 1280 })
                            {
                                byte[] png = VisualFixture.RenderPng(view, width, 800);
                                Assert.True(png.Length > 200, $"{state}/{theme}@{width}: PNG too small.");
                                if (!string.IsNullOrWhiteSpace(exportDir))
                                {
                                    Directory.CreateDirectory(exportDir);
                                    File.WriteAllBytes(
                                        Path.Combine(exportDir, $"onboarding-{state}-{theme}-{width}.png"),
                                        png);
                                }

                                FlushDispatcher(view);
                                AssertNoVisibleClippingOrOverflow(view, width, $"{state}/{theme}@{width}");
                                Assert.True(
                                    scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                                    $"{state}/{theme}@{width}: horizontal overflow.");
                                Assert.Equal(Visibility.Collapsed, scroll.ComputedHorizontalScrollBarVisibility);

                                string text = CollectVisibleText(view);
                                Assert.DoesNotContain(EmDash, text);
                                Assert.DoesNotContain("Oh My Pi", text, StringComparison.Ordinal);
                                Assert.DoesNotContain("(omp)", text, StringComparison.Ordinal);
                                Assert.DoesNotContain("Recommended", text, StringComparison.Ordinal);
                                Assert.DoesNotContain("Apache-2.0", text, StringComparison.OrdinalIgnoreCase);
                                Assert.DoesNotContain("PolyForm", text, StringComparison.OrdinalIgnoreCase);
                                Assert.DoesNotContain("open source", text, StringComparison.OrdinalIgnoreCase);
                                if (state == "choice")
                                {
                                    Assert.Contains("Sign in with ChatGPT", text, StringComparison.Ordinal);
                                    Assert.Contains("Use an installed assistant", text, StringComparison.Ordinal);
                                    Assert.Contains("Antigravity (agy), Claude Code, Codex, or pi", text, StringComparison.Ordinal);
                                    Assert.Contains("Use a free or paid API key", text, StringComparison.Ordinal);
                                    Assert.Contains("Use a local model (Ollama or LM Studio)", text, StringComparison.Ordinal);
                                }
                                else
                                {
                                    Assert.Contains("Use a local model", text, StringComparison.Ordinal);
                                    Assert.Contains("Server URL", text, StringComparison.Ordinal);
                                    Assert.Contains("Loopback only", text, StringComparison.Ordinal);
                                    Assert.Contains(LlmModelCatalog.LocalVisionCaption, text, StringComparison.Ordinal);
                                    Assert.Contains(
                                        "If your local server requires a token or has several models, choose it in Settings -> AI & Model after setup.",
                                        text,
                                        StringComparison.Ordinal);
                                    Assert.False(
                                        Regex.IsMatch(text, @"\b(CLI|PATH|OAuth|stdout|JSON|terminal)\b"),
                                        $"local@{width}: found technical jargon in visible text: {text}");
                                }
                            }
                        }

                        vm.BackToChoiceCommand.Execute(null);
                    }
                }
                finally
                {
                    ThemePaletteService.ApplyTheme(previousTheme, Application.Current!.Resources);
                }
            });
        });
    }

    [Fact]
    public void Onboarding_choice_title_and_detect_secondary_style_render_in_both_themes()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(async () =>
            {
                string? exportDir = Environment.GetEnvironmentVariable("BACKSEAT_EXPORT_BACK60_PNGS");
                string? previousTheme = ThemePaletteService.CurrentThemeKey;
                try
                {
                    foreach (string theme in new[] { ThemeCatalog.CarbonCobalt, ThemeCatalog.ObsidianAzure })
                    {
                        ThemePaletteService.ApplyTheme(theme, Application.Current!.Resources);
                        using var vm = new OnboardingViewModel(
                            codexRuntime: new FakeCodexRuntimeManager(),
                            detectClisAsync: _ => Task.FromResult<IReadOnlyList<DetectedCliProvider>>(
                            [
                                new DetectedCliProvider("agy", "Antigravity (agy)", @"C:\Tools\agy\agy.exe", "gemini-4-neon-low"),
                                new DetectedCliProvider("claude", "Claude Code (claude)", @"C:\Tools\claude.exe", "sonnet"),
                            ]));
                        var view = new OnboardingView { DataContext = vm };
                        var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                        var detectButton = Assert.IsType<Button>(view.FindName("DetectAssistantsButton"));

                        byte[] choicePng = VisualFixture.RenderPng(view, 560, 560);
                        Assert.True(choicePng.Length > 200);
                        if (!string.IsNullOrWhiteSpace(exportDir))
                        {
                            Directory.CreateDirectory(exportDir);
                            File.WriteAllBytes(
                                Path.Combine(exportDir, $"onboarding-choice-{theme}-560x560.png"),
                                choicePng);
                        }

                        AssertNoVisibleClippingOrOverflow(view, 560, $"choice@{theme}");
                        Assert.True(scroll.ExtentWidth <= scroll.ViewportWidth + 0.5);
                        string choiceText = CollectVisibleText(view);
                        Assert.Contains("Use an installed assistant", choiceText, StringComparison.Ordinal);
                        Assert.Contains(
                            "Auto-detect installed Antigravity (agy), Claude Code, Codex, or pi subscriptions.",
                            choiceText,
                            StringComparison.Ordinal);
                        Assert.DoesNotContain("Use Antigravity, Claude Code, Codex, or pi", choiceText, StringComparison.Ordinal);

                        vm.OpenDetectPath();
                        FlushDispatcher(view);
                        Assert.False(vm.DetectButtonIsSecondary);
                        Assert.Same(Application.Current!.FindResource("PrimaryButtonStyle"), detectButton.Style);

                        await vm.DetectAssistantsAsync();
                        FlushDispatcher(view);
                        Assert.True(vm.DetectButtonIsSecondary);
                        Assert.Equal(2, vm.DetectedProviders.Count);
                        Assert.Same(Application.Current!.FindResource("SecondaryButtonStyle"), detectButton.Style);

                        byte[] detectPng = VisualFixture.RenderPng(view, 560, 560);
                        Assert.True(detectPng.Length > 200);
                        if (!string.IsNullOrWhiteSpace(exportDir))
                        {
                            Directory.CreateDirectory(exportDir);
                            File.WriteAllBytes(
                                Path.Combine(exportDir, $"onboarding-detect-{theme}-560x560.png"),
                                detectPng);
                        }

                        AssertNoVisibleClippingOrOverflow(view, 560, $"detect@{theme}");
                        Assert.True(scroll.ExtentWidth <= scroll.ViewportWidth + 0.5);
                        string detectText = CollectVisibleText(view);
                        Assert.Contains("Detected on this PC", detectText, StringComparison.Ordinal);
                        Assert.Contains("Antigravity (agy)", detectText, StringComparison.Ordinal);
                        Assert.Contains("Claude Code (claude)", detectText, StringComparison.Ordinal);
                        Assert.Contains("Use this", detectText, StringComparison.Ordinal);
                        Assert.DoesNotContain(EmDash, detectText);
                    }
                }
                finally
                {
                    ThemePaletteService.ApplyTheme(previousTheme, Application.Current!.Resources);
                }
            });
        });
    }

    [Fact]
    public void Path1_downloading_cancel_returns_to_idle_with_quiet_notice()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(async () =>
            {
                var fakeCodex = new FakeCodexRuntimeManager
                {
                    InstallStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
                    InstallGate = new TaskCompletionSource<CodexRuntimeStatus>(TaskCreationOptions.RunContinuationsAsynchronously),
                };
                using var vm = new OnboardingViewModel(codexRuntime: fakeCodex);
                vm.OpenChatGptPath();

                Task setupTask = vm.StartChatGptSetupAsync();
                await fakeCodex.InstallStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(ChatGptSetupPhase.Downloading, vm.ChatGptPhase);

                vm.CancelActiveOperation();
                Assert.True(fakeCodex.CancelDownloadCalled);
                fakeCodex.InstallGate.TrySetCanceled();
                await setupTask;

                Assert.Equal(ChatGptSetupPhase.Idle, vm.ChatGptPhase);
                Assert.Contains("cancelled", vm.QuietNotice, StringComparison.OrdinalIgnoreCase);
            });
        });
    }

    [Fact]
    public void Path1_already_installed_shows_sign_in_cta_and_connects_on_login_success()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(async () =>
            {
                var fakeCodex = new FakeCodexRuntimeManager
                {
                    InitialStatus = CreateInstalledStatus("rust-v0.180.0"),
                    LoginResult = new CodexLoginResult(true, CodexAuthState.SignedIn, "Signed in with ChatGPT"),
                };
                string? selectedProvider = null;
                string? selectedModel = null;
                bool finished = false;

                using var vm = new OnboardingViewModel(codexRuntime: fakeCodex);
                vm.ProviderSelected += (provider, model) =>
                {
                    selectedProvider = provider;
                    selectedModel = model;
                };
                vm.OnboardingFinished += (_, _) => finished = true;

                await vm.RefreshCodexStatusAsync();
                vm.OpenChatGptPath();
                Assert.True(vm.IsCodexInstalled);
                Assert.Equal("Sign in with ChatGPT", vm.ChatGptPrimaryButtonText);

                await vm.StartChatGptSetupAsync();
                Assert.Equal(0, fakeCodex.InstallCalls);
                Assert.Equal(1, fakeCodex.BrowserLoginCalls);
                Assert.Equal(OnboardingStep.Connected, vm.CurrentStep);
                Assert.Equal("Connected to ChatGPT", vm.ConnectedTitle);
                Assert.Equal("codex", selectedProvider);
                Assert.Equal(LlmProviderCatalog.CodexDefaultModel, selectedModel);

                vm.Finish();
                Assert.True(finished);
            });
        });
    }

    [Fact]
    public void Path1_open_refreshes_signed_in_codex_and_continues_without_browser_login()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(async () =>
            {
                var fakeCodex = new FakeCodexRuntimeManager
                {
                    InitialStatus = CreateInstalledStatus("rust-v0.180.0", CodexAuthState.SignedIn),
                };
                var selections = new List<(string Provider, string? Model)>();
                using var vm = new OnboardingViewModel(codexRuntime: fakeCodex);
                vm.ProviderSelected += (provider, model) => selections.Add((provider, model));

                vm.OpenChatGptPath();
                Assert.True(vm.IsCodexInstalled);
                Assert.True(vm.IsCodexSignedIn);
                Assert.Equal("Continue with ChatGPT", vm.ChatGptPrimaryButtonText);
                Assert.Contains(
                    "ChatGPT Plus, Pro, Team, or Enterprise",
                    vm.ChatGptChoiceSubtitle,
                    StringComparison.Ordinal);

                await vm.StartChatGptSetupAsync();
                Assert.Equal(0, fakeCodex.InstallCalls);
                Assert.Equal(0, fakeCodex.BrowserLoginCalls);
                Assert.Equal(OnboardingStep.Connected, vm.CurrentStep);
                Assert.Equal("Connected to ChatGPT", vm.ConnectedTitle);
                Assert.Equal("codex", vm.SelectedProviderKey);
                Assert.Equal(LlmProviderCatalog.CodexDefaultModel, vm.SelectedModel);
                Assert.Single(selections);
                Assert.Equal(("codex", LlmProviderCatalog.CodexDefaultModel), selections[0]);
                Assert.True(vm.IsAiStageCompleted);
            });
        });
    }

    [Fact]
    public async Task Path1_open_survives_codex_status_refresh_failure()
    {
        var fakeCodex = new FakeCodexRuntimeManager
        {
            StatusException = new InvalidOperationException("Status probe failed"),
        };
        using var vm = new OnboardingViewModel(codexRuntime: fakeCodex);

        vm.OpenChatGptPath();
        await vm.RefreshCodexStatusAsync();

        Assert.False(vm.IsCodexInstalled);
        Assert.False(vm.IsCodexSignedIn);
        Assert.Equal("Download & Sign in with ChatGPT", vm.ChatGptPrimaryButtonText);
        Assert.Equal(OnboardingStep.ChatGpt, vm.CurrentStep);
    }

    [Fact]
    public void Path1_plan_ineligible_error_jumps_to_path2_gemini()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(async () =>
            {
                var fakeCodex = new FakeCodexRuntimeManager
                {
                    InitialStatus = CreateInstalledStatus(),
                    LoginResult = new CodexLoginResult(
                        Success: false,
                        AuthState: CodexAuthState.Error,
                        Summary: "Free plan",
                        ErrorCode: CodexRuntimeErrorCodes.PlanIneligible),
                };
                using var vm = new OnboardingViewModel(codexRuntime: fakeCodex);
                await vm.RefreshCodexStatusAsync();
                vm.OpenChatGptPath();

                await vm.StartChatGptSetupAsync();
                Assert.Equal(ChatGptSetupPhase.Error, vm.ChatGptPhase);
                Assert.True(vm.ShowSwitchToGeminiRecovery);
                Assert.Contains("Plus", vm.ChatGptErrorMessage, StringComparison.Ordinal);

                vm.SwitchToGeminiApiKeyCommand.Execute(null);
                Assert.Equal(OnboardingStep.ApiKey, vm.CurrentStep);
                Assert.Equal("gemini", vm.SelectedApiProvider.Key);
            });
        });
    }

    [Fact]
    public void Path1_plan_error_offers_provider_neutral_recovery_button_that_returns_to_choice()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(async () =>
            {
                var fakeCodex = new FakeCodexRuntimeManager
                {
                    InitialStatus = CreateInstalledStatus(),
                    LoginResult = new CodexLoginResult(
                        Success: false,
                        AuthState: CodexAuthState.Error,
                        Summary: "Free plan",
                        ErrorCode: CodexRuntimeErrorCodes.PlanIneligible),
                };
                using var vm = new OnboardingViewModel(codexRuntime: fakeCodex);
                var view = new OnboardingView { DataContext = vm };
                await vm.RefreshCodexStatusAsync();
                vm.OpenChatGptPath();
                await vm.StartChatGptSetupAsync();
                FlushDispatcher(view);

                Assert.True(vm.IsChatGptError);
                Assert.True(vm.ShowSwitchToGeminiRecovery);
                var useAnotherProvider = Assert.IsType<Button>(view.FindName("UseAnotherProviderButton"));
                Assert.Equal("Use another provider", useAnotherProvider.Content);
                Assert.Equal(Visibility.Visible, useAnotherProvider.Visibility);
                Assert.Same(Application.Current!.FindResource("SecondaryButtonStyle"), useAnotherProvider.Style);
                Assert.Equal(
                    Visibility.Visible,
                    Assert.IsType<Button>(view.FindName("SwitchToGeminiButton")).Visibility);

                useAnotherProvider.Command!.Execute(useAnotherProvider.CommandParameter);
                FlushDispatcher(view);
                Assert.Equal(OnboardingStep.Choice, vm.CurrentStep);
                Assert.False(vm.IsChatGptError);
                Assert.Equal(ChatGptSetupPhase.Idle, vm.ChatGptPhase);
                Assert.Equal(Visibility.Collapsed, useAnotherProvider.Visibility);
            });
        });
    }

    [Fact]
    public void Path1_callback_blocked_offers_device_code_and_copy_button_works()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(async () =>
            {
                string? copied = null;
                string? openedUrl = null;
                var fakeCodex = new FakeCodexRuntimeManager
                {
                    InitialStatus = CreateInstalledStatus(),
                    LoginResult = new CodexLoginResult(
                        Success: false,
                        AuthState: CodexAuthState.Error,
                        Summary: "Loopback blocked",
                        ErrorCode: CodexRuntimeErrorCodes.CallbackBlocked),
                    DeviceStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
                    DeviceGate = new TaskCompletionSource<CodexLoginResult>(TaskCreationOptions.RunContinuationsAsynchronously),
                };
                using var vm = new OnboardingViewModel(
                    codexRuntime: fakeCodex,
                    openUrl: url => openedUrl = url,
                    copyText: text => copied = text);
                await vm.RefreshCodexStatusAsync();
                vm.OpenChatGptPath();

                await vm.StartChatGptSetupAsync();
                Assert.True(vm.ShowDeviceCodeRecovery);

                Task deviceTask = vm.StartDeviceCodeLoginAsync();
                await fakeCodex.DeviceStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                fakeCodex.EmitDeviceLine("Open https://auth.openai.com/codex/device and enter ABCD-9876");

                Assert.Equal("https://auth.openai.com/codex/device", vm.DeviceVerificationUrl);
                Assert.Equal("ABCD-9876", vm.DeviceCode);

                vm.CopyDeviceCode();
                Assert.Equal("ABCD-9876", copied);
                Assert.True(vm.DeviceCodeCopied);
                Assert.Equal("Copied", vm.CopyDeviceCodeButtonText);

                vm.OpenDeviceVerificationUrl();
                Assert.Equal("https://auth.openai.com/codex/device", openedUrl);

                fakeCodex.DeviceGate.TrySetResult(new CodexLoginResult(true, CodexAuthState.SignedIn, "Signed in"));
                await deviceTask;
                Assert.Equal(OnboardingStep.Connected, vm.CurrentStep);
            });
        });
    }

    [Fact]
    public void Late_chatgpt_login_success_after_back_does_not_publish_provider_or_connect()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(async () =>
            {
                var fakeCodex = new FakeCodexRuntimeManager
                {
                    InitialStatus = CreateInstalledStatus(),
                    IgnoreCancellation = true,
                    LoginStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
                    LoginGate = new TaskCompletionSource<CodexLoginResult>(
                        TaskCreationOptions.RunContinuationsAsynchronously),
                };
                var selections = new List<(string Provider, string? Model)>();
                using var vm = new OnboardingViewModel(codexRuntime: fakeCodex);
                vm.ProviderSelected += (provider, model) => selections.Add((provider, model));

                vm.OpenChatGptPath();
                Task setupTask = vm.StartChatGptSetupAsync();
                await fakeCodex.LoginStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(ChatGptSetupPhase.BrowserWaiting, vm.ChatGptPhase);
                Assert.Equal(1, fakeCodex.BrowserLoginCalls);

                vm.BackToChoiceCommand.Execute(null);
                Assert.Equal(OnboardingStep.Choice, vm.CurrentStep);
                Assert.Equal(ChatGptSetupPhase.Idle, vm.ChatGptPhase);

                fakeCodex.LoginGate.TrySetResult(new CodexLoginResult(true, CodexAuthState.SignedIn, "Signed in"));
                await setupTask;
                Assert.Equal(string.Empty, vm.SelectedProviderKey);
                Assert.Null(vm.SelectedModel);
                Assert.Empty(selections);
                Assert.False(vm.IsAiStageCompleted);
                Assert.Equal(OnboardingStep.Choice, vm.CurrentStep);
                Assert.Equal(ChatGptSetupPhase.Idle, vm.ChatGptPhase);

                // Same protection for the device-code sign-in path.
                var deviceCodex = new FakeCodexRuntimeManager
                {
                    InitialStatus = CreateInstalledStatus(),
                    IgnoreCancellation = true,
                    DeviceStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
                    DeviceGate = new TaskCompletionSource<CodexLoginResult>(
                        TaskCreationOptions.RunContinuationsAsynchronously),
                };
                var deviceSelections = new List<(string Provider, string? Model)>();
                using var deviceVm = new OnboardingViewModel(codexRuntime: deviceCodex);
                deviceVm.ProviderSelected += (provider, model) => deviceSelections.Add((provider, model));
                deviceVm.OpenChatGptPath();
                Task deviceTask = deviceVm.StartDeviceCodeLoginAsync();
                await deviceCodex.DeviceStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(ChatGptSetupPhase.DeviceCode, deviceVm.ChatGptPhase);

                deviceVm.BackToChoiceCommand.Execute(null);
                Assert.Equal(OnboardingStep.Choice, deviceVm.CurrentStep);

                deviceCodex.DeviceGate.TrySetResult(new CodexLoginResult(true, CodexAuthState.SignedIn, "Signed in"));
                await deviceTask;
                Assert.Equal(string.Empty, deviceVm.SelectedProviderKey);
                Assert.Null(deviceVm.SelectedModel);
                Assert.Empty(deviceSelections);
                Assert.False(deviceVm.IsAiStageCompleted);
                Assert.Equal(OnboardingStep.Choice, deviceVm.CurrentStep);
            });
        });
    }

    [Fact]
    public void Queued_device_code_and_url_from_cancelled_attempt_do_not_overwrite_new_attempt()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(async () =>
            {
                var firstGate = new TaskCompletionSource<CodexLoginResult>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                var secondGate = new TaskCompletionSource<CodexLoginResult>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                var fakeCodex = new FakeCodexRuntimeManager
                {
                    InitialStatus = CreateInstalledStatus(),
                    IgnoreCancellation = true,
                    DeviceGates = new Queue<TaskCompletionSource<CodexLoginResult>>(),
                };
                fakeCodex.DeviceGates.Enqueue(firstGate);
                fakeCodex.DeviceGates.Enqueue(secondGate);
                var queuedUi = new QueuedSynchronizationContext();

                OnboardingViewModel vm;
                SynchronizationContext? previousContext = SynchronizationContext.Current;
                SynchronizationContext.SetSynchronizationContext(queuedUi);
                try
                {
                    vm = new OnboardingViewModel(codexRuntime: fakeCodex);
                }
                finally
                {
                    SynchronizationContext.SetSynchronizationContext(previousContext);
                }

                using (vm)
                {
                    vm.OpenChatGptPath();
                    Task firstAttempt = vm.StartDeviceCodeLoginAsync();
                    Assert.Equal(1, fakeCodex.DeviceAuthCalls);
                    Assert.Equal(ChatGptSetupPhase.DeviceCode, vm.ChatGptPhase);

                    // Queue the first attempt's code and URL without draining the UI dispatcher.
                    fakeCodex.EmitDeviceLine(
                        "Visit https://auth.openai.com/codex/device and enter code OLD1-1111");
                    Assert.Equal(1, queuedUi.PendingCount);

                    // Go Back and start a fresh attempt before the queued callback runs.
                    vm.BackToChoiceCommand.Execute(null);
                    Assert.Equal(OnboardingStep.Choice, vm.CurrentStep);
                    Assert.Equal(string.Empty, vm.DeviceCode);
                    Assert.Equal(string.Empty, vm.DeviceVerificationUrl);

                    vm.OpenChatGptPath();
                    Task secondAttempt = vm.StartDeviceCodeLoginAsync();
                    Assert.Equal(2, fakeCodex.DeviceAuthCalls);
                    Assert.Equal(ChatGptSetupPhase.DeviceCode, vm.ChatGptPhase);
                    Assert.Equal(string.Empty, vm.DeviceCode);
                    Assert.Equal(string.Empty, vm.DeviceVerificationUrl);
                    Assert.Equal("Requesting a one-time sign-in code...", vm.DeviceCodeStatusText);

                    queuedUi.Drain();

                    Assert.Equal(string.Empty, vm.DeviceCode);
                    Assert.Equal(string.Empty, vm.DeviceVerificationUrl);
                    Assert.Equal("Requesting a one-time sign-in code...", vm.DeviceCodeStatusText);
                    Assert.Equal(ChatGptSetupPhase.DeviceCode, vm.ChatGptPhase);

                    // The new attempt still renders its own code and URL.
                    fakeCodex.EmitDeviceLine(
                        "Visit https://auth.openai.com/codex/device and enter code NEW2-2222");
                    Assert.Equal(1, queuedUi.PendingCount);
                    queuedUi.Drain();
                    Assert.Equal("NEW2-2222", vm.DeviceCode);
                    Assert.Equal("https://auth.openai.com/codex/device", vm.DeviceVerificationUrl);

                    // Finish both attempts; stale success must not connect the provider.
                    vm.BackToChoiceCommand.Execute(null);
                    firstGate.TrySetResult(new CodexLoginResult(true, CodexAuthState.SignedIn, "Signed in"));
                    secondGate.TrySetResult(new CodexLoginResult(true, CodexAuthState.SignedIn, "Signed in"));
                    await firstAttempt;
                    await secondAttempt;

                    Assert.False(vm.IsAiStageCompleted);
                    Assert.Equal(string.Empty, vm.SelectedProviderKey);
                    Assert.Equal(ChatGptSetupPhase.Idle, vm.ChatGptPhase);
                    Assert.Equal(string.Empty, vm.DeviceCode);
                    Assert.Equal(OnboardingStep.Choice, vm.CurrentStep);
                }
            });
        });
    }

    [Fact]
    public void Stepper_stage_exit_clears_cancelled_device_code_login_state()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(async () =>
            {
                var fakeCodex = new FakeCodexRuntimeManager
                {
                    InitialStatus = CreateInstalledStatus(),
                    DeviceStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
                    DeviceGate = new TaskCompletionSource<CodexLoginResult>(
                        TaskCreationOptions.RunContinuationsAsynchronously),
                };
                using var vm = new OnboardingViewModel(codexRuntime: fakeCodex);

                // Unlock Game, return to AI, then start a device-code login.
                await vm.ContinueFromAiCommand.ExecuteAsync();
                Assert.True(vm.IsGameStage);
                vm.BackStage();
                Assert.True(vm.IsAiStage);
                vm.OpenChatGptPath();
                Task loginTask = vm.StartDeviceCodeLoginAsync();
                await fakeCodex.DeviceStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                fakeCodex.EmitDeviceLine(
                    "Visit https://auth.openai.com/codex/device and enter code WXYZ-4829");
                Assert.Equal("WXYZ-4829", vm.DeviceCode);
                Assert.Equal("https://auth.openai.com/codex/device", vm.DeviceVerificationUrl);
                Assert.Equal(ChatGptSetupPhase.DeviceCode, vm.ChatGptPhase);
                Assert.True(vm.IsChatGptBusy);

                // Stepper stage exit invalidates the login and clears its busy/code state.
                vm.GoToStage(OnboardingWizardStage.Game);
                Assert.True(vm.IsGameStage);
                Assert.False(vm.IsChatGptBusy);
                Assert.Equal(ChatGptSetupPhase.Idle, vm.ChatGptPhase);
                Assert.Equal(string.Empty, vm.DeviceCode);
                Assert.Equal(string.Empty, vm.DeviceVerificationUrl);
                Assert.Equal(
                    "Enter this one-time code in your browser to finish signing in.",
                    vm.DeviceCodeStatusText);
                Assert.True(vm.StartChatGptSetupCommand.CanExecute(null));
                await loginTask;

                // Returning to AI keeps the cleared idle state and Start enabled.
                vm.GoToStage(OnboardingWizardStage.Ai);
                Assert.True(vm.IsAiStage);
                Assert.Equal(ChatGptSetupPhase.Idle, vm.ChatGptPhase);
                Assert.False(vm.IsChatGptBusy);
                Assert.False(vm.HasDeviceCode);
                Assert.False(vm.HasDeviceVerificationUrl);
                Assert.Equal(
                    "Enter this one-time code in your browser to finish signing in.",
                    vm.DeviceCodeStatusText);
                Assert.True(vm.StartChatGptSetupCommand.CanExecute(null));
                Assert.False(vm.IsAiStageCompleted);
            });
        });
    }

    [Fact]
    public void Stepper_stage_exit_clears_cancelled_api_key_checking_state()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(async () =>
            {
                var gate = new TaskCompletionSource<OnboardingApiKeyTestResult>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var secrets = new InMemorySecretStore();
                using var vm = new OnboardingViewModel(
                    secretStore: secrets,
                    testApiKeyAsync: async (_, _, ct) =>
                    {
                        started.TrySetResult();
                        return await gate.Task.WaitAsync(ct).ConfigureAwait(false);
                    });

                // Unlock Game, return to AI, then start a Gemini check.
                await vm.ContinueFromAiCommand.ExecuteAsync();
                Assert.True(vm.IsGameStage);
                vm.BackStage();
                Assert.True(vm.IsAiStage);
                vm.OpenApiKeyPath("gemini");
                Task<bool> pending = vm.TestAndConnectApiKeyAsync("AIzaSyDelayedGeminiKey1234567890");
                await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.True(vm.IsTestingApiKey);
                Assert.False(vm.CanTestApiKey);
                Assert.Contains("Checking your key", vm.ApiKeyStatusMessage, StringComparison.Ordinal);

                // Stepper stage exit invalidates the check and clears its busy/status state.
                vm.GoToStage(OnboardingWizardStage.Game);
                Assert.True(vm.IsGameStage);
                Assert.False(vm.IsTestingApiKey);
                Assert.True(vm.CanTestApiKey);
                Assert.Equal("Test & Connect", vm.TestApiKeyButtonText);
                Assert.Equal(string.Empty, vm.ApiKeyStatusMessage);
                Assert.False(vm.HasApiKeyStatus);
                Assert.False(await pending);

                // Returning to AI keeps the cleared state and never saves the key.
                vm.GoToStage(OnboardingWizardStage.Ai);
                Assert.True(vm.IsAiStage);
                Assert.True(vm.IsApiKeyStep);
                Assert.False(vm.IsTestingApiKey);
                Assert.Equal(string.Empty, vm.ApiKeyStatusMessage);
                Assert.False(vm.HasApiKeyStatus);
                Assert.Equal(string.Empty, vm.ApiKeyErrorMessage);
                Assert.False(secrets.HasSecret(SecretKeys.GeminiApiKey));
                Assert.Equal(string.Empty, vm.SelectedProviderKey);
                Assert.False(vm.IsAiStageCompleted);
            });
        });
    }

    [Fact]
    public void Path2_gemini_invalid_key_does_not_save_and_valid_key_saves_to_secret_store()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(async () =>
            {
                var secrets = new InMemorySecretStore();
                string? openedUrl = null;
                string? selectedProvider = null;
                string? selectedModel = null;
                string fakeKey = "AIzaSyTestFakeKeyValue1234567890";

                using var vm = new OnboardingViewModel(
                    secretStore: secrets,
                    testApiKeyAsync: (_, key, _) =>
                    {
                        if (key == "bad-key")
                        {
                            return Task.FromResult(new OnboardingApiKeyTestResult(
                                Ok: false,
                                Message: "That key wasn't accepted (bad-key).",
                                Hint: "Double-check your key in Google AI Studio."));
                        }

                        return Task.FromResult(new OnboardingApiKeyTestResult(
                            Ok: true,
                            Message: "OK",
                            Models: ["gemini-2.5-flash", "gemini-2.5-pro"]));
                    },
                    openUrl: url => openedUrl = url);
                vm.ProviderSelected += (provider, model) =>
                {
                    selectedProvider = provider;
                    selectedModel = model;
                };

                var view = new OnboardingView { DataContext = vm };
                vm.OpenApiKeyPath("gemini");
                Assert.Contains("daily limits", vm.SelectedApiProviderPrivacyNote, StringComparison.OrdinalIgnoreCase);

                vm.OpenSelectedProviderKeyUrlCommand.Execute(null);
                Assert.Equal(OnboardingViewModel.GeminiKeyUrl, openedUrl);

                // Invalid key fails without storing anything and redacts raw key
                var passwordBox = Assert.IsType<PasswordBox>(view.FindName("ApiKeyPasswordBox"));
                passwordBox.Password = "bad-key";
                bool okInvalid = await vm.TestAndConnectApiKeyAsync(passwordBox.Password);
                Assert.False(okInvalid);
                Assert.False(secrets.HasSecret(SecretKeys.GeminiApiKey));
                Assert.True(vm.HasApiKeyError);
                Assert.DoesNotContain("bad-key", vm.ApiKeyErrorMessage, StringComparison.Ordinal);

                // Valid key saves to InMemorySecretStore, raises ProviderSelected, clears PasswordBox
                passwordBox.Password = fakeKey;
                bool okValid = await vm.TestAndConnectApiKeyAsync(passwordBox.Password);
                Assert.True(okValid);
                Assert.Equal(fakeKey, secrets.GetSecret(SecretKeys.GeminiApiKey));
                Assert.Equal("gemini", selectedProvider);
                Assert.Equal("gemini-2.5-flash", selectedModel);
                Assert.Equal(string.Empty, passwordBox.Password);
                Assert.Equal(OnboardingStep.Connected, vm.CurrentStep);
                Assert.Equal("Connected to Google Gemini", vm.ConnectedTitle);
            });
        });
    }

    [Fact]
    public async Task Path2_api_key_connect_prefers_provider_default_model_when_present()
    {
        using var geminiVm = new OnboardingViewModel(
            secretStore: new InMemorySecretStore(),
            testApiKeyAsync: (_, _, _) => Task.FromResult(new OnboardingApiKeyTestResult(
                Ok: true,
                Message: "OK",
                Models: ["gemini-2.5-flash-lite", "gemini-2.5-pro", "gemini-2.5-flash"])));
        string? selectedModel = null;
        geminiVm.ProviderSelected += (_, model) => selectedModel = model;
        geminiVm.OpenApiKeyPath("gemini");
        Assert.True(await geminiVm.TestAndConnectApiKeyAsync("AIzaSyFakeGeminiKey1234567890"));
        Assert.Equal("gemini-2.5-flash", geminiVm.SelectedModel);
        Assert.Equal("gemini-2.5-flash", selectedModel);

        using var openRouterVm = new OnboardingViewModel(
            testApiKeyAsync: (_, _, _) => Task.FromResult(new OnboardingApiKeyTestResult(
                Ok: true,
                Message: "OK",
                Models: ["anthropic/claude-sonnet-4.5", "openai/gpt-5.4-mini"])));
        openRouterVm.OpenApiKeyPath("openrouter");
        Assert.True(await openRouterVm.TestAndConnectApiKeyAsync("sk-or-test-key"));
        Assert.Equal("anthropic/claude-sonnet-4.5", openRouterVm.SelectedModel);

        using var emptyModelsVm = new OnboardingViewModel(
            testApiKeyAsync: (_, _, _) => Task.FromResult(new OnboardingApiKeyTestResult(
                Ok: true,
                Message: "OK",
                Models: [])));
        emptyModelsVm.OpenApiKeyPath("gemini");
        Assert.True(await emptyModelsVm.TestAndConnectApiKeyAsync("AIzaSyFakeGeminiKey1234567890"));
        Assert.Equal("gemini-2.5-flash", emptyModelsVm.SelectedModel);
    }

    [Fact]
    public void ResolvePreferredApiModel_falls_back_when_default_model_is_empty_or_absent()
    {
        var emptyDefault = new ApiKeyProviderOption(
            Key: "custom",
            DisplayName: "Custom provider",
            ShortName: "Custom",
            GetKeyUrl: "",
            GetKeyLabel: "",
            DefaultModel: string.Empty,
            PrivacyNote: null);
        Assert.Equal(
            "first-model",
            OnboardingViewModel.ResolvePreferredApiModel(emptyDefault, ["first-model", "second-model"]));
        Assert.Equal(string.Empty, OnboardingViewModel.ResolvePreferredApiModel(emptyDefault, null));
        Assert.Equal(string.Empty, OnboardingViewModel.ResolvePreferredApiModel(emptyDefault, []));

        var openRouter = new ApiKeyProviderOption(
            Key: "openrouter",
            DisplayName: "OpenRouter",
            ShortName: "OpenRouter",
            GetKeyUrl: "",
            GetKeyLabel: "",
            DefaultModel: "google/gemini-2.5-flash",
            PrivacyNote: null);
        Assert.Equal(
            "anthropic/claude-sonnet-4.5",
            OnboardingViewModel.ResolvePreferredApiModel(
                openRouter,
                ["anthropic/claude-sonnet-4.5", "openai/gpt-5.4-mini"]));
        Assert.Equal("google/gemini-2.5-flash", OnboardingViewModel.ResolvePreferredApiModel(openRouter, []));
        Assert.Equal("google/gemini-2.5-flash", OnboardingViewModel.ResolvePreferredApiModel(openRouter, null));
        Assert.Equal(
            "google/gemini-2.5-flash",
            OnboardingViewModel.ResolvePreferredApiModel(openRouter, ["first-model", "GOOGLE/GEMINI-2.5-FLASH"]));
    }

    [Fact]
    public void Path2_switching_providers_updates_key_link_and_hides_gemini_privacy_note()
    {
        StaTestApplication.RunOnSta(() =>
        {
            string? openedUrl = null;
            using var vm = new OnboardingViewModel(openUrl: url => openedUrl = url);
            vm.OpenApiKeyPath("gemini");
            Assert.True(vm.HasApiProviderPrivacyNote);

            vm.SelectedApiProvider = vm.ApiKeyProviders.First(p => p.Key == "openrouter");
            Assert.False(vm.HasApiProviderPrivacyNote);
            vm.OpenSelectedProviderKeyUrlCommand.Execute(null);
            Assert.Equal(OnboardingViewModel.OpenRouterKeyUrl, openedUrl);

            vm.SelectedApiProvider = vm.ApiKeyProviders.First(p => p.Key == "openai");
            vm.OpenSelectedProviderKeyUrlCommand.Execute(null);
            Assert.Equal(OnboardingViewModel.OpenAiKeyUrl, openedUrl);
        });
    }

    [Fact]
    public void Path2_switching_provider_and_reopening_api_key_step_clears_password_box()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var vm = new OnboardingViewModel();
            var view = new OnboardingView { DataContext = vm };
            vm.OpenApiKeyPath("gemini");
            var passwordBox = Assert.IsType<PasswordBox>(view.FindName("ApiKeyPasswordBox"));

            passwordBox.Password = "AIzaSyLeakyGeminiKey1234567890";
            vm.SelectedApiProvider = vm.ApiKeyProviders.First(p => p.Key == "openai");
            Assert.Equal(string.Empty, passwordBox.Password);

            passwordBox.Password = "sk-openai-leaky-key";
            vm.ReturnToChoice();
            vm.OpenApiKeyPath("openrouter");
            Assert.Equal(string.Empty, passwordBox.Password);

            passwordBox.Password = "sk-openrouter-leaky-key";
            vm.OpenApiKeyPath("openrouter");
            Assert.Equal(string.Empty, passwordBox.Password);
        });
    }

    [Fact]
    public void Path3_detect_and_select_raises_provider_selected_and_handles_empty_results()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(async () =>
            {
                bool returnEmpty = true;
                string? selectedProvider = null;
                string? selectedModel = null;

                using var vm = new OnboardingViewModel(
                    detectClisAsync: _ => Task.FromResult<IReadOnlyList<DetectedCliProvider>>(
                        returnEmpty
                            ? []
                            : [new DetectedCliProvider("claude", "Claude Code (claude)", @"C:\bin\claude.exe", "sonnet")]));
                vm.ProviderSelected += (provider, model) =>
                {
                    selectedProvider = provider;
                    selectedModel = model;
                };

                vm.OpenDetectPath();
                await vm.DetectAssistantsAsync();
                Assert.True(vm.ShowNoClisFoundState);
                Assert.Empty(vm.DetectedProviders);

                returnEmpty = false;
                await vm.DetectAssistantsAsync();
                Assert.False(vm.ShowNoClisFoundState);
                Assert.Single(vm.DetectedProviders);

                vm.SelectDetectedProvider(vm.DetectedProviders[0]);
                Assert.Equal("claude", selectedProvider);
                Assert.Equal("sonnet", selectedModel);
                Assert.Equal(OnboardingStep.Connected, vm.CurrentStep);
            });
        });
    }

    [Fact]
    public void Path3_detect_button_secondary_style_tracks_results_and_resets_after_leaving_step()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(async () =>
            {
                int mode = 0;
                using var vm = new OnboardingViewModel(
                    detectClisAsync: _ => mode switch
                    {
                        1 => Task.FromException<IReadOnlyList<DetectedCliProvider>>(
                            new InvalidOperationException("Assistant probe failed.")),
                        2 => Task.FromResult<IReadOnlyList<DetectedCliProvider>>(
                        [
                            new DetectedCliProvider("claude", "Claude Code (claude)", @"C:\Tools\claude.exe", "sonnet"),
                        ]),
                        _ => Task.FromResult<IReadOnlyList<DetectedCliProvider>>([]),
                    });
                var view = new OnboardingView { DataContext = vm };
                var detectButton = Assert.IsType<Button>(view.FindName("DetectAssistantsButton"));
                var changed = new List<string?>();
                vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

                vm.OpenDetectPath();
                FlushDispatcher(view);
                Assert.False(vm.DetectButtonIsSecondary);
                Assert.Same(Application.Current!.FindResource("PrimaryButtonStyle"), detectButton.Style);

                // Empty discovery results keep the primary Detect styling.
                await vm.DetectAssistantsAsync();
                FlushDispatcher(view);
                Assert.Empty(vm.DetectedProviders);
                Assert.True(vm.ShowNoClisFoundState);
                Assert.False(vm.DetectButtonIsSecondary);
                Assert.Same(Application.Current!.FindResource("PrimaryButtonStyle"), detectButton.Style);

                // Discovery errors keep the primary Detect styling.
                mode = 1;
                await vm.DetectAssistantsAsync();
                FlushDispatcher(view);
                Assert.True(vm.HasDetectError);
                Assert.Empty(vm.DetectedProviders);
                Assert.False(vm.DetectButtonIsSecondary);
                Assert.Same(Application.Current!.FindResource("PrimaryButtonStyle"), detectButton.Style);

                // One or more detected providers flip to secondary styling.
                changed.Clear();
                mode = 2;
                await vm.DetectAssistantsAsync();
                FlushDispatcher(view);
                Assert.Single(vm.DetectedProviders);
                Assert.True(vm.DetectButtonIsSecondary);
                Assert.Contains(nameof(OnboardingViewModel.DetectButtonIsSecondary), changed);
                Assert.Same(Application.Current!.FindResource("SecondaryButtonStyle"), detectButton.Style);

                // A later error clears the stale providers and reverts to primary styling.
                mode = 1;
                await vm.DetectAssistantsAsync();
                FlushDispatcher(view);
                Assert.True(vm.HasDetectError);
                Assert.Empty(vm.DetectedProviders);
                Assert.False(vm.DetectButtonIsSecondary);
                Assert.Same(Application.Current!.FindResource("PrimaryButtonStyle"), detectButton.Style);

                // Leaving the step clears providers and resets the button.
                mode = 2;
                await vm.DetectAssistantsAsync();
                Assert.Single(vm.DetectedProviders);
                Assert.True(vm.DetectButtonIsSecondary);
                vm.ReturnToChoice();
                FlushDispatcher(view);
                Assert.Empty(vm.DetectedProviders);
                Assert.False(vm.HasSearchedClis);
                Assert.False(vm.HasDetectError);
                Assert.False(vm.DetectButtonIsSecondary);
                Assert.Same(Application.Current!.FindResource("PrimaryButtonStyle"), detectButton.Style);

                // Re-entering starts clean and re-opens clean after a successful search.
                vm.OpenDetectPath();
                FlushDispatcher(view);
                Assert.Empty(vm.DetectedProviders);
                Assert.False(vm.DetectButtonIsSecondary);
                Assert.False(vm.HasSearchedClis);
                await vm.DetectAssistantsAsync();
                FlushDispatcher(view);
                Assert.Single(vm.DetectedProviders);
                Assert.True(vm.DetectButtonIsSecondary);
                Assert.Same(Application.Current!.FindResource("SecondaryButtonStyle"), detectButton.Style);
                vm.OpenDetectPath();
                FlushDispatcher(view);
                Assert.Empty(vm.DetectedProviders);
                Assert.False(vm.DetectButtonIsSecondary);
                Assert.False(vm.HasSearchedClis);
                Assert.Same(Application.Current!.FindResource("PrimaryButtonStyle"), detectButton.Style);

                // Full wizard re-entry also clears stale detected assistants.
                await vm.DetectAssistantsAsync();
                Assert.True(vm.DetectButtonIsSecondary);
                vm.PrepareForFullReentry(
                    new AppConfig(),
                    aiAlreadyConnected: false,
                    providerLabel: null,
                    modelLabel: null);
                Assert.Empty(vm.DetectedProviders);
                Assert.False(vm.HasSearchedClis);
                Assert.False(vm.HasDetectError);
                Assert.False(vm.DetectButtonIsSecondary);
            });
        });
    }

    [Fact]
    public void Skip_button_raises_skipped_event_and_cancels_active_download()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(async () =>
            {
                var fakeCodex = new FakeCodexRuntimeManager
                {
                    InstallStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
                    InstallGate = new TaskCompletionSource<CodexRuntimeStatus>(TaskCreationOptions.RunContinuationsAsynchronously),
                };
                bool skipped = false;
                using var vm = new OnboardingViewModel(codexRuntime: fakeCodex);
                vm.OnboardingSkipped += (_, _) => skipped = true;

                vm.OpenChatGptPath();
                Task setupTask = vm.StartChatGptSetupAsync();
                await fakeCodex.InstallStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

                vm.SkipCommand.Execute(null);
                Assert.True(skipped);
                Assert.True(fakeCodex.CancelDownloadCalled);

                fakeCodex.InstallGate.TrySetCanceled();
                await setupTask;
            });
        });
    }

    [Fact]
    public void Late_gemini_check_after_back_and_skip_keeps_personalize_summary_skipped()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(async () =>
            {
                var checkGate = new TaskCompletionSource<OnboardingApiKeyTestResult>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                CancellationToken checkToken = default;
                var secrets = new InMemorySecretStore();
                int fullWizardCompletions = 0;
                int interviewsStarted = 0;
                using var vm = new OnboardingViewModel(
                    secretStore: secrets,
                    testApiKeyAsync: (_, _, ct) =>
                    {
                        checkToken = ct;
                        return checkGate.Task;
                    },
                    onFullWizardCompleted: () => fullWizardCompletions++,
                    onCompleteAndPersonalize: () => interviewsStarted++);

                var view = new OnboardingView { DataContext = vm };
                Assert.NotEmpty(VisualFixture.RenderPng(view, 1280, 800));
                FlushDispatcher(view);
                var summary = Assert.IsType<OnboardingPersonalizeStepControl>(view.FindName("PersonalizeStepView"));
                var stepper = Assert.IsType<OnboardingStepperControl>(view.FindName("WizardStepper"));
                var aiCheck = EnumerateVisualTree(stepper).OfType<IconView>().First(icon => icon.Icon == "IconCheck");
                var connect = Assert.IsType<Button>(summary.FindName("ConnectCoachButton"));
                var interview = Assert.IsType<Button>(summary.FindName("PersonalizePrimaryButton"));
                var goToLive = Assert.IsType<Button>(summary.FindName("GoToLiveButton"));
                var skipAi = Assert.IsType<Button>(view.FindName("SkipAiStageButton"));

                // First skip AI to reach Personalize, then come back through Connect AI provider.
                skipAi.Command.Execute(skipAi.CommandParameter);
                vm.GameStep.SelectedChoice = OnboardingGameChoice.Poe2;
                vm.VoiceStep.SelectedEngineId = TtsEngineCatalog.Supertonic;
                vm.SkipGameStep();
                vm.SkipVoiceStep();
                vm.ControlsStep.ControllerEnabled = true;
                vm.SkipControlsStep();
                FlushDispatcher(view);
                Assert.True(vm.IsPersonalizeStage);
                Assert.Equal(Visibility.Visible, goToLive.Visibility);
                Assert.Equal(Visibility.Visible, connect.Visibility);

                connect.Command.Execute(connect.CommandParameter);
                Assert.True(vm.IsAiStage);
                Assert.False(vm.IsPersonalizeStageCompleted);

                vm.OpenApiKeyPath("gemini");
                Task<bool> pending = vm.TestAndConnectApiKeyAsync("AIzaSyDelayedGeminiKey1234567890");
                Assert.True(checkToken.CanBeCanceled);
                Assert.False(checkToken.IsCancellationRequested);

                // Go Back from the API key sub-view, skip AI again, and reach Personalize.
                vm.BackToChoiceCommand.Execute(null);
                Assert.True(checkToken.IsCancellationRequested);
                await vm.ContinueFromAiCommand.ExecuteAsync();
                vm.SkipGameStep();
                vm.SkipVoiceStep();
                vm.SkipControlsStep();
                FlushDispatcher(view);
                Assert.True(vm.IsPersonalizeStage);

                // The stale Gemini success arrives after AI was skipped again.
                checkGate.SetResult(new OnboardingApiKeyTestResult(true, "Connected", ["gemini-2.5-flash"]));
                Assert.False(await pending);
                FlushDispatcher(view);

                Assert.False(vm.IsAiStageCompleted);
                Assert.False(vm.CanPersonalizeSelectedGame);
                Assert.Equal(Visibility.Collapsed, aiCheck.Visibility);
                Assert.Equal(Visibility.Collapsed, interview.Visibility);
                Assert.Equal(Visibility.Visible, connect.Visibility);
                Assert.Equal(Visibility.Visible, goToLive.Visibility);
                string text = CollectVisibleText(view);
                Assert.Contains("AI setup skipped", text, StringComparison.Ordinal);
                Assert.DoesNotContain("Ready to launch", text, StringComparison.Ordinal);
                Assert.DoesNotContain("Quick voice or chat check-in", text, StringComparison.Ordinal);
                Assert.DoesNotContain("Recommended", text, StringComparison.Ordinal);
                Assert.Contains(
                    "Connect an AI provider now or anytime in Settings > AI & Model. You can personalize your game after that.",
                    vm.PersonalizeDescription,
                    StringComparison.Ordinal);
                Assert.DoesNotContain("General Gaming is ready", vm.PersonalizeDescription, StringComparison.Ordinal);
                Assert.False(secrets.HasSecret(SecretKeys.GeminiApiKey));
                Assert.Equal(string.Empty, vm.SelectedProviderKey);
                Assert.Equal(0, fullWizardCompletions);
                Assert.Equal(0, interviewsStarted);

                // The bound Go to Live command still completes without an interview.
                Assert.True(goToLive.Command.CanExecute(goToLive.CommandParameter));
                goToLive.Command.Execute(goToLive.CommandParameter);
                FlushDispatcher(view);
                Assert.True(vm.IsWizardCompleted);
                Assert.True(vm.IsPersonalizeStageCompleted);
                Assert.Equal(1, fullWizardCompletions);
                Assert.Equal(0, interviewsStarted);
            });
        });
    }

    [Fact]
    public void OnboardingView_centers_header_skip_and_card_within_page_bounds_on_wide_displays()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(async () =>
            {
                await Task.CompletedTask;
                double pageMaxWidth = (double)Application.Current!.FindResource("PageMaxWidth");
                Assert.Equal(1080, pageMaxWidth);

                using var vm = new OnboardingViewModel(codexRuntime: new FakeCodexRuntimeManager())
                {
                    BackgroundStatusText = "Preparing voice models in the background...",
                };
                var view = new OnboardingView { DataContext = vm };

                var choiceHeader = Assert.IsType<Border>(view.FindName("ChoiceHeaderBorder"));
                var headerSkip = Assert.IsType<Button>(view.FindName("HeaderSkipButton"));
                var subHeaderHost = Assert.IsType<Grid>(view.FindName("SubStepHeaderHost"));
                var subHeader = Assert.IsType<Backseat.App.Controls.Common.SubViewHeaderControl>(view.FindName("SubStepHeader"));
                var choicePanel = Assert.IsType<StackPanel>(view.FindName("ChoicePanel"));
                Assert.Equal("Your AI gaming companion.", vm.ChoiceTitle);
                var footer = Assert.IsType<Border>(view.FindName("FooterBorder"));
                var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));

                foreach ((int width, int height) in new[] { (2560, 1440), (1600, 900), (1280, 800), (560, 800) })
                {
                    double expectedHeaderHalf = Math.Min(width, pageMaxWidth) / 2.0;
                    double expectedHeaderLeft = (width / 2.0) - expectedHeaderHalf;
                    double expectedHeaderRight = (width / 2.0) + expectedHeaderHalf;

                    // Choice step
                    vm.BackToChoiceCommand.Execute(null);
                    byte[] choicePng = VisualFixture.RenderPng(view, width, height);
                    Assert.NotEmpty(choicePng);
                    FlushDispatcher(view);

                    Assert.Equal(width, choiceHeader.ActualWidth, 1.0);
                    Assert.Equal(52, choiceHeader.ActualHeight, 1.0);
                    Assert.Equal(width, footer.ActualWidth, 1.0);

                    Rect skipBounds = headerSkip.TransformToAncestor(view).TransformBounds(
                        new Rect(0, 0, headerSkip.ActualWidth, headerSkip.ActualHeight));
                    Assert.InRange(skipBounds.Right, expectedHeaderLeft, expectedHeaderRight + 1.0);
                    if (width > pageMaxWidth)
                    {
                        Assert.True(
                            width - skipBounds.Right >= (width - pageMaxWidth) / 2.0 - 1.0,
                            $"Choice@{width}: Skip button stranded near right edge (right={skipBounds.Right:F1}).");
                    }

                    TextBlock footerText = EnumerateVisualTree(footer).OfType<TextBlock>().First();
                    Rect footerTextBounds = footerText.TransformToAncestor(view).TransformBounds(
                        new Rect(0, 0, footerText.ActualWidth, footerText.ActualHeight));
                    Assert.InRange(footerTextBounds.Left, expectedHeaderLeft - 1.0, expectedHeaderRight);

                    Rect choiceBounds = choicePanel.TransformToAncestor(view).TransformBounds(
                        new Rect(0, 0, choicePanel.ActualWidth, choicePanel.ActualHeight));
                    Assert.True(choiceBounds.Width <= 560 + 1.0, $"Choice@{width}: card width {choiceBounds.Width:F1} > 560.");
                    Assert.True(Math.Abs((choiceBounds.Left + choiceBounds.Width / 2.0) - (width / 2.0)) <= 12.0, $"Choice@{width}: card not centered.");

                    AssertNoVisibleClippingOrOverflow(view, width, $"Choice@{width}");
                    Assert.True(scroll.ExtentWidth <= scroll.ViewportWidth + 0.5, $"Choice@{width}: horizontal overflow.");

                    // Sub-step (ChatGPT path)
                    vm.OpenChatGptPath();
                    byte[] subPng = VisualFixture.RenderPng(view, width, height);
                    Assert.NotEmpty(subPng);
                    FlushDispatcher(view);

                    Assert.Equal(width, subHeaderHost.ActualWidth, 1.0);
                    Assert.Equal(52, subHeaderHost.ActualHeight, 1.0);
                    Assert.Equal(52, subHeader.ActualHeight, 1.0);

                    Rect subHeaderBounds = subHeader.TransformToAncestor(view).TransformBounds(
                        new Rect(0, 0, subHeader.ActualWidth, subHeader.ActualHeight));
                    Assert.True(subHeaderBounds.Width <= pageMaxWidth + 1.0, $"SubStep@{width}: SubStepHeader width {subHeaderBounds.Width:F1} > {pageMaxWidth}.");
                    Assert.True(Math.Abs((subHeaderBounds.Left + subHeaderBounds.Width / 2.0) - (width / 2.0)) <= 2.0, $"SubStep@{width}: SubStepHeader not centered.");

                    Button subSkip = EnumerateVisualTree(subHeader)
                        .OfType<Button>()
                        .Single(button => ReferenceEquals(button.Command, vm.SkipCommand));
                    Rect subSkipBounds = subSkip.TransformToAncestor(view).TransformBounds(
                        new Rect(0, 0, subSkip.ActualWidth, subSkip.ActualHeight));
                    Assert.InRange(subSkipBounds.Right, expectedHeaderLeft, expectedHeaderRight + 1.0);
                    if (width > pageMaxWidth)
                    {
                        Assert.True(
                            width - subSkipBounds.Right >= (width - pageMaxWidth) / 2.0 - 1.0,
                            $"SubStep@{width}: Skip button stranded near right edge (right={subSkipBounds.Right:F1}).");
                    }

                    AssertNoVisibleClippingOrOverflow(view, width, $"SubStep@{width}");
                    Assert.True(scroll.ExtentWidth <= scroll.ViewportWidth + 0.5, $"SubStep@{width}: horizontal overflow.");
                }
            });
        });
    }

    [Fact]
    public void OnboardingView_renders_all_four_stages_at_2560_1280_and_560_with_mobalytics_tip_controller_and_both_themes()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(async () =>
            {
                string? exportDir = Environment.GetEnvironmentVariable("BACKSEAT_EXPORT_ONBOARDING_PNGS");
                bool exportPngs = !string.IsNullOrWhiteSpace(exportDir);
                if (exportPngs)
                {
                    Directory.CreateDirectory(exportDir!);
                }

                void MaybeExport(FrameworkElement element, int width, int height, string filename)
                {
                    byte[] png = VisualFixture.RenderPng(element, width, height);
                    Assert.True(png.Length > 200, $"{filename}: rendered PNG was unexpectedly tiny.");
                    if (exportPngs)
                    {
                        File.WriteAllBytes(Path.Combine(exportDir!, filename), png);
                    }
                }

                var config = new AppConfig
                {
                    ActiveProfileKey = "poe2",
                    Hotkeys = new HotkeysConfig
                    {
                        Conversation = "F8",
                        PttVision = "F9",
                        SnapClipboard = "ctrl+f10",
                        StopSpeaking = "F10",
                    },
                    Poe2 = new Poe2Config
                    {
                        ClientLogPath = @"C:\Games\Path of Exile 2\logs\Client.txt",
                        AutoStageCopiedItems = false,
                    },
                    ControllerHotkeys = new ControllerHotkeysConfig
                    {
                        Enabled = false,
                        GlyphStyle = "xbox",
                    },
                };

                var gameStep = new OnboardingGameStepViewModel(
                    discoverClientLog: () => @"C:\Games\Path of Exile 2\logs\Client.txt",
                    importGuideFileAsync: (_, _) => Task.FromResult(
                        new OnboardingGuideImportResult(true, "Lightning Arrow Deadeye", 6, "Imported")),
                    downloadMobalyticsGuideAsync: (_, _) => Task.FromResult(
                        new OnboardingGuideImportResult(true, "Mobalytics Spark Stormweaver", 5, "Imported")),
                    openExternalUrl: _ => { });
                gameStep.LoadFromConfig(config);

                using var voiceStep = new OnboardingVoiceStepViewModel();
                voiceStep.LoadFromConfig(config);

                using var controlsStep = new OnboardingControlsStepViewModel();
                controlsStep.LoadFromConfig(config);

                var fakeCodex = new FakeCodexRuntimeManager();
                int fullWizardCompletions = 0;
                int interviewsStarted = 0;
                using var vm = new OnboardingViewModel(
                    codexRuntime: fakeCodex,
                    secretStore: new InMemorySecretStore(),
                    testApiKeyAsync: (_, _, _) => Task.FromResult(
                        new OnboardingApiKeyTestResult(true, "Connected", ["gemini-2.5-flash"])),
                    gameStep: gameStep,
                    voiceStep: voiceStep,
                    controlsStep: controlsStep,
                    onFullWizardCompleted: () => fullWizardCompletions++,
                    onCompleteAndPersonalize: () => interviewsStarted++);

                var view = new OnboardingView { DataContext = vm };
                var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                var finishBtn = Assert.IsType<Button>(view.FindName("StartUsingBackseatButton"));
                var gameView = Assert.IsType<OnboardingGameStepControl>(view.FindName("GameStepView"));

                string? previousTheme = ThemePaletteService.CurrentThemeKey;
                try
                {
                    ThemePaletteService.ApplyTheme(ThemeCatalog.CarbonCobalt, Application.Current!.Resources);

                    // Stage 1: AI (provider-neutral choice + connected CTA switches between full and AI-only mode)
                    Assert.True(vm.ShowStepper);
                    foreach ((int w, int h) in new[] { (2560, 1440), (1280, 800), (560, 800) })
                    {
                        MaybeExport(view, w, h, $"step1_ai_{w}.png");
                        FlushDispatcher(view);
                        AssertNoVisibleClippingOrOverflow(view, w, $"Step1@{w}");
                        Assert.True(scroll.ExtentWidth <= scroll.ViewportWidth + 0.5, $"Step1@{w}: horizontal overflow.");
                    }
                    string step1Text = CollectVisibleText(view);
                    Assert.DoesNotContain("Recommended", step1Text, StringComparison.Ordinal);
                    Assert.Contains("Sign in with ChatGPT", step1Text, StringComparison.Ordinal);
                    Assert.Contains("Use an installed assistant", step1Text, StringComparison.Ordinal);
                    Assert.Contains("Antigravity (agy), Claude Code, Codex, or pi", step1Text, StringComparison.Ordinal);

                    var summary = Assert.IsType<OnboardingPersonalizeStepControl>(view.FindName("PersonalizeStepView"));
                    var stepper = Assert.IsType<OnboardingStepperControl>(view.FindName("WizardStepper"));
                    var aiCheck = EnumerateVisualTree(stepper).OfType<IconView>().First(icon => icon.Icon == "IconCheck");
                    var connect = Assert.IsType<Button>(summary.FindName("ConnectCoachButton"));
                    var interview = Assert.IsType<Button>(summary.FindName("PersonalizePrimaryButton"));
                    var goToLive = Assert.IsType<Button>(summary.FindName("GoToLiveButton"));
                    var skipAi = Assert.IsType<Button>(view.FindName("SkipAiStageButton"));
                    Assert.Equal("Set up game & voice first", skipAi.Content);
                    skipAi.Command.Execute(skipAi.CommandParameter);
                    vm.GameStep.SelectedChoice = OnboardingGameChoice.Poe2;
                    await vm.ContinueFromGameAsync();
                    vm.VoiceStep.SelectedEngineId = TtsEngineCatalog.Supertonic;
                    vm.SkipVoiceStep();
                    vm.ControlsStep.ControllerEnabled = true;
                    vm.SkipControlsStep();
                    FlushDispatcher(view);

                    void CheckSummary(bool connected)
                    {
                        foreach (string theme in new[] { ThemeCatalog.CarbonCobalt, ThemeCatalog.ObsidianAzure })
                        {
                            ThemePaletteService.ApplyTheme(theme, Application.Current!.Resources);
                            foreach ((int w, int h) in new[] { (760, 800), (1280, 820) })
                            {
                                FlushDispatcher(view);
                                MaybeExport(view, w, h, $"summary_{connected}_{theme}_{w}.png");
                                AssertNoVisibleClippingOrOverflow(view, w, $"Summary@{w}");
                                Assert.True(scroll.ExtentWidth <= scroll.ViewportWidth + 0.5);
                                string text = CollectVisibleText(view);
                                Assert.Equal(connected, vm.IsAiStageCompleted);
                                Assert.Equal(connected, aiCheck.Visibility == Visibility.Visible);
                                Assert.Equal(connected, interview.Visibility == Visibility.Visible);
                                Assert.Equal(!connected, connect.Visibility == Visibility.Visible);
                                Assert.Equal(connected, text.Contains("Ready to launch", StringComparison.Ordinal));
                                Assert.Equal(connected, text.Contains("Quick voice or chat check-in", StringComparison.Ordinal));
                                Assert.Equal(connected, text.Contains("Recommended", StringComparison.Ordinal));
                                Assert.Equal(!connected, text.Contains("AI setup skipped", StringComparison.Ordinal));
                                Assert.Equal(!connected, text.Contains("Connect AI provider", StringComparison.Ordinal));
                                Assert.Equal(!connected, text.Contains("Go to Live", StringComparison.Ordinal));
                            }
                        }
                        ThemePaletteService.ApplyTheme(ThemeCatalog.CarbonCobalt, Application.Current!.Resources);
                    }

                    CheckSummary(false);
                    Assert.Equal(Visibility.Visible, goToLive.Visibility);
                    Assert.True(connect.IsEnabled);
                    // The bound Go to Live command completes the wizard without starting an interview.
                    goToLive.Command.Execute(goToLive.CommandParameter);
                    FlushDispatcher(view);
                    Assert.True(vm.IsWizardCompleted);
                    Assert.True(vm.IsPersonalizeStageCompleted);
                    Assert.False(vm.CanPersonalizeSelectedGame);
                    Assert.Equal(1, fullWizardCompletions);
                    Assert.Equal(0, interviewsStarted);
                    connect.Command.Execute(connect.CommandParameter);
                    Assert.True(vm.IsAiStage);
                    Assert.True(vm.GameStep.IsPoe2Selected);
                    Assert.Equal(TtsEngineCatalog.Supertonic, vm.VoiceStep.SelectedEngineId);
                    Assert.True(vm.ControlsStep.ControllerEnabled);

                    // Connected card CTA text in full 4-step mode
                    vm.OpenApiKeyPath("gemini");
                    Assert.True(await vm.TestAndConnectApiKeyAsync("AIzaTestKey1234567890"));
                    FlushDispatcher(view);
                    Assert.Equal("Continue to Game", finishBtn.Content);
                    vm.GoToStage(OnboardingWizardStage.Personalize);
                    Assert.True(vm.GameStep.IsPoe2Selected);
                    Assert.Equal(TtsEngineCatalog.Supertonic, vm.VoiceStep.SelectedEngineId);
                    Assert.True(vm.ControlsStep.ControllerEnabled);
                    Assert.Contains(vm.GameStep.SummaryLabel, vm.LaunchSummaryText, StringComparison.Ordinal);
                    Assert.Contains(vm.VoiceStep.SummaryLabel, vm.LaunchSummaryText, StringComparison.Ordinal);
                    Assert.Contains(vm.ControlsStep.SummaryLabel, vm.LaunchSummaryText, StringComparison.Ordinal);
                    Assert.Contains("Google Gemini", vm.LaunchSummaryText, StringComparison.Ordinal);
                    CheckSummary(true);
                    vm.GoToStage(OnboardingWizardStage.Ai);

                    // AI-only reentry hides stepper and keeps Start using Backseat
                    vm.IsAiOnlyReentry = true;
                    FlushDispatcher(view);
                    Assert.False(vm.ShowStepper);
                    Assert.Equal("Start using Backseat", finishBtn.Content);
                    vm.IsAiOnlyReentry = false;
                    FlushDispatcher(view);

                    // Advance to Stage 2: Game (PoE2)
                    await vm.ContinueFromAiAsync();
                    Assert.Equal(OnboardingWizardStage.Game, vm.CurrentStage);

                    // Verify Mobalytics controls & collapsed-by-default help tip
                    var mobUrlBox = Assert.IsType<TextBox>(gameView.FindName("MobalyticsUrlTextBox"));
                    var mobDownloadBtn = Assert.IsType<Button>(gameView.FindName("DownloadMobalyticsButton"));
                    var uploadBtn = Assert.IsType<Button>(gameView.FindName("UploadBuildFileButton"));
                    var hintToggle = Assert.IsType<Button>(gameView.FindName("BuildFileHintToggleButton"));
                    var hintCard = Assert.IsType<Border>(gameView.FindName("BuildFileHintCard"));
                    var copyPromptBtn = Assert.IsType<Button>(gameView.FindName("CopyBuildPromptButton"));
                    Assert.NotNull(mobUrlBox);
                    Assert.NotNull(mobDownloadBtn);
                    Assert.NotNull(uploadBtn);
                    Assert.NotNull(hintToggle);
                    Assert.Equal(Visibility.Collapsed, hintCard.Visibility);
                    Assert.False(gameView.IsBuildFileHintExpanded);
                    Assert.NotNull(gameView.FindName("AutoStageRecommendedBadge"));

                    foreach ((int w, int h) in new[] { (2560, 1440), (1280, 800), (560, 800) })
                    {
                        MaybeExport(view, w, h, $"step2_game_poe2_{w}.png");
                        FlushDispatcher(view);
                        AssertNoVisibleClippingOrOverflow(view, w, $"Step2@{w}");
                        Assert.True(scroll.ExtentWidth <= scroll.ViewportWidth + 0.5, $"Step2@{w}: horizontal overflow.");
                    }

                    // Expand help tip, verify Copy prompt copies GuidesViewModel.BuildGuidePromptText
                    string? copiedPrompt = null;
                    gameView.CopyTextAction = text => copiedPrompt = text;
                    gameView.SetBuildFileHintExpanded(true);
                    FlushDispatcher(view);
                    Assert.Equal(Visibility.Visible, hintCard.Visibility);
                    string step2TipText = CollectVisibleText(gameView);
                    Assert.Contains("Upload guide file", step2TipText, StringComparison.Ordinal);
                    Assert.Contains("format a clean build guide", step2TipText, StringComparison.Ordinal);
                    Assert.DoesNotContain("build.md", step2TipText, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("profiles/poe2.md", step2TipText, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("Edit Markdown", step2TipText, StringComparison.OrdinalIgnoreCase);
                    copyPromptBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    FlushDispatcher(view);
                    Assert.Equal(GuidesViewModel.BuildGuidePromptText, copiedPrompt);
                    var copyLabel = Assert.IsType<TextBlock>(gameView.FindName("CopyBuildPromptLabel"));
                    Assert.Equal("Copied", copyLabel.Text);

                    MaybeExport(view, 1280, 800, "step2_game_poe2_tip_1280.png");
                    MaybeExport(view, 560, 800, "step2_game_poe2_tip_560.png");
                    AssertNoVisibleClippingOrOverflow(view, 560, "Step2Tip@560");
                    Assert.True(scroll.ExtentWidth <= scroll.ViewportWidth + 0.5, "Step2Tip@560: horizontal overflow.");

                    // Another game choice also renders cleanly
                    vm.GameStep.SelectedChoice = OnboardingGameChoice.AnotherGame;
                    FlushDispatcher(view);
                    AssertNoVisibleClippingOrOverflow(view, 560, "Step2Another@560");
                    vm.GameStep.SelectedChoice = OnboardingGameChoice.Poe2;

                    // Advance to Stage 3: Voice (capture Kokoro top-row highlight first, then Supertonic so language picker shows too)
                    await vm.ContinueFromGameAsync();
                    Assert.Equal(OnboardingWizardStage.Voice, vm.CurrentStage);
                    vm.VoiceStep.SelectedEngineId = TtsEngineCatalog.Kokoro;
                    FlushDispatcher(view);
                    MaybeExport(view, 1280, 800, "step3_voice_kokoro_1280.png");
                    MaybeExport(view, 560, 800, "step3_voice_kokoro_560.png");
                    vm.VoiceStep.SelectedEngineId = TtsEngineCatalog.Supertonic;
                    FlushDispatcher(view);
                    var voiceView = Assert.IsType<OnboardingVoiceStepControl>(view.FindName("VoiceStepView"));
                    var inputCombo = Assert.IsType<ComboBox>(voiceView.FindName("InputDeviceComboBox"));
                    foreach ((int w, int h) in new[] { (2560, 1440), (1280, 800), (560, 800) })
                    {
                        MaybeExport(view, w, h, $"step3_voice_{w}.png");
                        FlushDispatcher(view);
                        Assert.Equal(OnboardingVoiceStepViewModel.WindowsDefaultDeviceLabel, inputCombo.SelectedItem);
                        Assert.Equal(OnboardingVoiceStepViewModel.WindowsDefaultDeviceLabel, inputCombo.SelectionBoxItem?.ToString());
                        AssertNoVisibleClippingOrOverflow(view, w, $"Step3@{w}");
                        Assert.True(scroll.ExtentWidth <= scroll.ViewportWidth + 0.5, $"Step3@{w}: horizontal overflow.");
                    }

                    // Advance to Stage 4: Controls
                    await vm.ContinueFromVoiceAsync();
                    Assert.Equal(OnboardingWizardStage.Controls, vm.CurrentStage);
                    vm.ControlsStep.ControllerEnabled = true;
                    FlushDispatcher(view);

                    string step4Text = CollectVisibleText(view);
                    Assert.Contains("Ctrl+F9", step4Text, StringComparison.Ordinal);
                    Assert.Contains("Ctrl+F10", step4Text, StringComparison.Ordinal);
                    Assert.Contains("Screenshot only", step4Text, StringComparison.Ordinal);
                    Assert.Contains("Read-only passive gamepad polling", step4Text, StringComparison.Ordinal);

                    foreach ((int w, int h) in new[] { (2560, 1440), (1280, 800), (560, 800) })
                    {
                        MaybeExport(view, w, h, $"step4_controls_{w}.png");
                        FlushDispatcher(view);
                        AssertNoVisibleClippingOrOverflow(view, w, $"Step4@{w}");
                        Assert.True(scroll.ExtentWidth <= scroll.ViewportWidth + 0.5, $"Step4@{w}: horizontal overflow.");
                    }

                    // Advance to Stage 5: Personalize
                    await vm.ContinueFromControlsCommand.ExecuteAsync();
                    Assert.Equal(OnboardingWizardStage.Personalize, vm.CurrentStage);
                    FlushDispatcher(view);

                    string step5Text = CollectVisibleText(view);
                    Assert.Contains("Personalize Path of Exile 2", step5Text, StringComparison.Ordinal);
                    Assert.Contains("Recommended", step5Text, StringComparison.Ordinal);
                    Assert.Contains("Ready to launch", step5Text, StringComparison.Ordinal);
                    Assert.Contains("Skip to Live", step5Text, StringComparison.Ordinal);

                    foreach ((int w, int h) in new[] { (2560, 1440), (1280, 800), (560, 800) })
                    {
                        MaybeExport(view, w, h, $"step5_personalize_{w}.png");
                        FlushDispatcher(view);
                        AssertNoVisibleClippingOrOverflow(view, w, $"Step5@{w}");
                        Assert.True(scroll.ExtentWidth <= scroll.ViewportWidth + 0.5, $"Step5@{w}: horizontal overflow.");
                    }

                    // Live theme switch check: Obsidian Azure across Step 5, Step 4 and Step 2
                    ThemePaletteService.ApplyTheme(ThemeCatalog.ObsidianAzure, Application.Current!.Resources);
                    FlushDispatcher(view);
                    MaybeExport(view, 1280, 800, "step5_personalize_obsidian_1280.png");
                    AssertNoVisibleClippingOrOverflow(view, 1280, "Step5Obsidian@1280");

                    vm.GoToStage(OnboardingWizardStage.Controls);
                    FlushDispatcher(view);
                    MaybeExport(view, 1280, 800, "step4_controls_obsidian_1280.png");
                    AssertNoVisibleClippingOrOverflow(view, 1280, "Step4Obsidian@1280");

                    vm.GoToStage(OnboardingWizardStage.Game);
                    FlushDispatcher(view);
                    MaybeExport(view, 1280, 800, "step2_game_obsidian_1280.png");
                    AssertNoVisibleClippingOrOverflow(view, 1280, "Step2Obsidian@1280");
                }
                finally
                {
                    ThemePaletteService.ApplyTheme(previousTheme, Application.Current!.Resources);
                }
            });
        });
    }

    [Fact]
    public void Choice_privacy_promise_copy_is_accurate_and_renders_cleanly_in_both_themes()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(async () =>
            {
                await Task.CompletedTask;

                string xamlPath = Path.Combine(
                    LocateRepoRoot(),
                    "dotnet",
                    "src",
                    "Backseat.App",
                    "Views",
                    "OnboardingView.xaml");
                string xaml = File.ReadAllText(xamlPath);
                Assert.DoesNotContain("Nothing is sent to any server", xaml, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("until you press Talk", xaml, StringComparison.OrdinalIgnoreCase);

                using var vm = new OnboardingViewModel(codexRuntime: new FakeCodexRuntimeManager());
                var view = new OnboardingView { DataContext = vm };
                var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                var setupNote = Assert.IsType<TextBlock>(view.FindName("PrivacySetupNoteText"));
                var liveNote = Assert.IsType<TextBlock>(view.FindName("PrivacyLiveNoteText"));

                string? previousTheme = ThemePaletteService.CurrentThemeKey;
                try
                {
                    foreach (string theme in new[] { ThemeCatalog.CarbonCobalt, ThemeCatalog.ObsidianAzure })
                    {
                        ThemePaletteService.ApplyTheme(theme, Application.Current!.Resources);
                        foreach ((int width, int height) in new[] { (760, 800), (1280, 820) })
                        {
                            string label = $"{theme}@{width}x{height}";
                            byte[] png = VisualFixture.RenderPng(view, width, height);
                            Assert.True(png.Length > 200, $"{label}: rendered PNG was unexpectedly tiny.");
                            FlushDispatcher(view);

                            AssertNoVisibleClippingOrOverflow(view, width, label);
                            Assert.Equal(Visibility.Collapsed, scroll.ComputedHorizontalScrollBarVisibility);
                            Assert.True(
                                scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                                $"{label}: ScrollViewer ExtentWidth {scroll.ExtentWidth} > ViewportWidth {scroll.ViewportWidth}.");

                            Assert.Equal(TextWrapping.Wrap, setupNote.TextWrapping);
                            Assert.Equal(TextWrapping.Wrap, liveNote.TextWrapping);
                            Assert.Equal(TextTrimming.None, setupNote.TextTrimming);
                            Assert.Equal(TextTrimming.None, liveNote.TextTrimming);
                            Assert.True(setupNote.ActualWidth > 0 && setupNote.ActualHeight > 0, $"{label}: setup note collapsed.");
                            Assert.True(liveNote.ActualWidth > 0 && liveNote.ActualHeight > 0, $"{label}: live note collapsed.");
                            Assert.True(
                                setupNote.ActualHeight + setupNote.Margin.Top + setupNote.Margin.Bottom
                                    >= setupNote.DesiredSize.Height - 0.5,
                                $"{label}: setup note height {setupNote.ActualHeight:F1} clipped below desired {setupNote.DesiredSize.Height:F1}.");
                            Assert.True(
                                liveNote.ActualHeight + liveNote.Margin.Top + liveNote.Margin.Bottom
                                    >= liveNote.DesiredSize.Height - 0.5,
                                $"{label}: live note height {liveNote.ActualHeight:F1} clipped below desired {liveNote.DesiredSize.Height:F1}.");

                            string visibleText = CollectVisibleText(view);
                            Assert.DoesNotContain(EmDash, visibleText);
                            Assert.DoesNotContain("Nothing is sent to any server", visibleText, StringComparison.OrdinalIgnoreCase);
                            Assert.DoesNotContain("until you press Talk", visibleText, StringComparison.OrdinalIgnoreCase);
                            Assert.Contains(OnboardingViewModel.SetupPrivacyNoteText, visibleText, StringComparison.Ordinal);
                            Assert.Contains(OnboardingViewModel.LivePrivacyNoteText, visibleText, StringComparison.Ordinal);
                            Assert.Contains("Setup:", visibleText, StringComparison.Ordinal);
                            Assert.Contains("Test & Connect", visibleText, StringComparison.Ordinal);
                            Assert.Contains("Live:", visibleText, StringComparison.Ordinal);
                            Assert.Contains("\"Send\"", visibleText, StringComparison.Ordinal);
                            Assert.Contains("voice shortcut", visibleText, StringComparison.Ordinal);
                            Assert.Contains("screenshots", visibleText, StringComparison.Ordinal);
                            Assert.Contains("clipboard items", visibleText, StringComparison.Ordinal);
                            Assert.Contains("Nothing is captured or sent in the background", visibleText, StringComparison.Ordinal);
                        }
                    }
                }
                finally
                {
                    ThemePaletteService.ApplyTheme(previousTheme, Application.Current!.Resources);
                }
            });
        });
    }

    [Fact]
    public void Ai_surface_source_files_have_no_stale_omp_names_em_dashes_or_license_ids()
    {
        string repoRoot = LocateRepoRoot();
        string[] paths =
        [
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "Views", "OnboardingView.xaml"),
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "Views", "OnboardingView.xaml.cs"),
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "Views", "SettingsView.xaml"),
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "Views", "SettingsView.xaml.cs"),
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "Views", "LiveView.xaml"),
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "Views", "LiveView.xaml.cs"),
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "ViewModels", "OnboardingViewModel.cs"),
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "ViewModels", "SettingsViewModel.cs"),
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "ViewModels", "LlmModelCatalog.cs"),
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "ViewModels", "CompanionViewModel.cs"),
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "ViewModels", "LiveViewModel.cs"),
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "Controls", "Live", "CompanionPanelControl.xaml"),
        ];

        foreach (string path in paths)
        {
            string text = File.ReadAllText(path);
            Assert.DoesNotContain(EmDash, text);
            Assert.DoesNotContain("Oh My Pi", text, StringComparison.OrdinalIgnoreCase);
            Assert.False(Regex.IsMatch(text, @"\bomp\b", RegexOptions.IgnoreCase), $"{path} mentions omp.");
            Assert.DoesNotContain("Apache-2.0", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("PolyForm", text, StringComparison.OrdinalIgnoreCase);
            Assert.False(Regex.IsMatch(text, @"\bMIT\b"), $"{path} mentions MIT.");
        }
    }

    [Fact]
    public void Source_files_contain_no_em_dashes_or_personal_paths()
    {
        string repoRoot = LocateRepoRoot();
        string[] paths =
        [
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "ViewModels", "OnboardingViewModel.cs"),
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "Views", "OnboardingView.xaml"),
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "Views", "OnboardingView.xaml.cs"),
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "Controls", "Onboarding", "OnboardingStepperControl.xaml"),
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "Controls", "Onboarding", "OnboardingStepperControl.xaml.cs"),
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "Controls", "Onboarding", "OnboardingGameStepControl.xaml"),
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "Controls", "Onboarding", "OnboardingGameStepControl.xaml.cs"),
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "Controls", "Onboarding", "OnboardingVoiceStepControl.xaml"),
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "Controls", "Onboarding", "OnboardingVoiceStepControl.xaml.cs"),
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "Controls", "Onboarding", "OnboardingControlsStepControl.xaml"),
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "Controls", "Onboarding", "OnboardingControlsStepControl.xaml.cs"),
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "Controls", "Onboarding", "OnboardingPersonalizeStepControl.xaml"),
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "Controls", "Onboarding", "OnboardingPersonalizeStepControl.xaml.cs"),
            Path.Combine(repoRoot, "dotnet", "tests", "Backseat.App.Tests", "Ui", "OnboardingViewStaTests.cs"),
        ];

        string forbiddenUser = new(['d', 'o', 'g', 'a', 'n']);
        foreach (string path in paths)
        {
            string text = File.ReadAllText(path);
            Assert.DoesNotContain(EmDash, text);
            Assert.DoesNotContain(forbiddenUser, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static void AssertStateVisualsClean(OnboardingView view, string stateName, bool checkJargon)
    {
        foreach ((int width, int height) in new[] { (VisualFixture.WideWidth, VisualFixture.WideHeight), (VisualFixture.CompactWidth, VisualFixture.CompactHeight) })
        {
            byte[] png = VisualFixture.RenderPng(view, width, height);
            Assert.True(png.Length > 200, $"{stateName}@{width}: rendered PNG was unexpectedly tiny.");

            Assert.True(
                view.ActualWidth <= width + 0.5,
                $"{stateName}@{width}: view ActualWidth {view.ActualWidth} overflowed {width}.");
            Assert.True(
                view.DesiredSize.Width <= width + 0.5,
                $"{stateName}@{width}: view DesiredSize.Width {view.DesiredSize.Width} overflowed {width}.");

            var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
            Assert.Equal(Visibility.Collapsed, scroll.ComputedHorizontalScrollBarVisibility);
            Assert.True(
                scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                $"{stateName}@{width}: ScrollViewer ExtentWidth {scroll.ExtentWidth} > ViewportWidth {scroll.ViewportWidth}.");

            AssertNoVisibleClippingOrOverflow(view, width, $"{stateName}@{width}");

            string visibleText = CollectVisibleText(view);
            Assert.DoesNotContain("Oh My Pi", visibleText, StringComparison.Ordinal);
            Assert.DoesNotContain("(omp)", visibleText, StringComparison.Ordinal);
            if (checkJargon)
            {
                Assert.DoesNotContain(EmDash, visibleText);
                Assert.False(
                    Regex.IsMatch(visibleText, @"\b(CLI|PATH|OAuth|stdout|JSON|terminal)\b"),
                    $"{stateName}@{width}: found technical jargon in visible text: {visibleText}");
            }
        }
    }

    private static void AssertNoVisibleClippingOrOverflow(FrameworkElement root, double maxWidth, string label)
    {
        foreach (FrameworkElement element in EnumerateVisualTree(root))
        {
            if (!IsEffectivelyVisible(element) || element.ActualWidth <= 0 || element.ActualHeight <= 0)
            {
                continue;
            }

            if (element is Button or TextBlock or ComboBox or PasswordBox or ProgressBar)
            {
                Rect bounds = element.TransformToAncestor(root).TransformBounds(
                    new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                Assert.True(
                    bounds.Right <= maxWidth + 1.0,
                    $"{label}: {element.GetType().Name} ('{element.Name}') right edge {bounds.Right:0.0} exceeded {maxWidth}.");
                Assert.True(
                    bounds.Left >= -1.0,
                    $"{label}: {element.GetType().Name} ('{element.Name}') left edge {bounds.Left:0.0} clipped.");
            }
        }
    }

    private static string CollectVisibleText(FrameworkElement root)
    {
        var sb = new StringBuilder();
        foreach (FrameworkElement element in EnumerateVisualTree(root))
        {
            if (!IsEffectivelyVisible(element))
            {
                continue;
            }

            if (element is TextBlock tb)
            {
                if (!string.IsNullOrWhiteSpace(tb.Text))
                {
                    sb.AppendLine(tb.Text);
                }
                else if (tb.Inlines.Count > 0)
                {
                    foreach (System.Windows.Documents.Inline inline in tb.Inlines)
                    {
                        if (inline is System.Windows.Documents.Run run && !string.IsNullOrEmpty(run.Text))
                        {
                            sb.Append(run.Text);
                        }
                    }

                    sb.AppendLine();
                }
            }
            else if (element is Button btn && btn.Content is string content && !string.IsNullOrWhiteSpace(content))
            {
                sb.AppendLine(content);
            }
        }

        return sb.ToString();
    }

    private static bool IsEffectivelyVisible(FrameworkElement element)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is UIElement ui && ui.Visibility != Visibility.Visible)
            {
                return false;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return true;
    }

    private static IEnumerable<FrameworkElement> EnumerateVisualTree(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement fe)
            {
                yield return fe;
            }

            foreach (FrameworkElement nested in EnumerateVisualTree(child))
            {
                yield return nested;
            }
        }
    }

    private static void FlushDispatcher(FrameworkElement element)
    {
        element.UpdateLayout();
        DispatcherFrame frame = new();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
        element.UpdateLayout();
    }

    private static void RunWithBindingTrace(Func<Task> body)
    {
        var captured = new StringBuilder();
        var listener = new StringBuilderTraceListener(captured);
        PresentationTraceSources.Refresh();
        SourceLevels previousLevel = PresentationTraceSources.DataBindingSource.Switch.Level;
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
        try
        {
            Task task = body();
            while (!task.IsCompleted)
            {
                DispatcherFrame frame = new();
                Dispatcher.CurrentDispatcher.BeginInvoke(
                    DispatcherPriority.Background,
                    new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
            }

            task.GetAwaiter().GetResult();
        }
        finally
        {
            PresentationTraceSources.DataBindingSource.Listeners.Remove(listener);
            PresentationTraceSources.DataBindingSource.Switch.Level = previousLevel;
        }

        string errors = captured.ToString();
        Assert.True(string.IsNullOrWhiteSpace(errors), $"WPF binding errors detected:{Environment.NewLine}{errors}");
    }

    private static CodexRuntimeStatus CreateInstalledStatus(
        string tag = CodexRuntimeManifest.Tag,
        CodexAuthState authState = CodexAuthState.SignedOut)
    {
        return new CodexRuntimeStatus(
            InstallState: CodexRuntimeInstallState.Installed,
            IsInstalled: true,
            BinaryPath: @"C:\LocalAppData\game-copilot\runtimes\codex\codex.exe",
            Source: CodexBinaryLocator.ManagedSource,
            InstalledVersion: new CodexInstalledVersionMetadata
            {
                Tag = tag,
                AssetName = CodexRuntimeManifest.AssetName,
            },
            AuthState: authState,
            AuthSummary: authState == CodexAuthState.SignedIn ? "Signed in with ChatGPT" : "Not signed in");
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "dotnet", "Backseat.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root.");
    }

    private sealed class QueuedSynchronizationContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> _pending = new();

        public int PendingCount => _pending.Count;

        public override void Post(SendOrPostCallback d, object? state)
        {
            _pending.Enqueue((d, state));
        }

        public void Drain()
        {
            while (_pending.Count > 0)
            {
                (SendOrPostCallback callback, object? state) = _pending.Dequeue();
                callback(state);
            }
        }
    }

    private sealed class StringBuilderTraceListener(StringBuilder builder) : TraceListener
    {
        public override void Write(string? message)
        {
            if (!string.IsNullOrEmpty(message))
            {
                builder.Append(message);
            }
        }

        public override void WriteLine(string? message)
        {
            if (!string.IsNullOrEmpty(message))
            {
                builder.AppendLine(message);
            }
        }
    }

    private sealed class FakeCodexRuntimeManager : ICodexRuntimeManager
    {
        private IProgress<CodexDownloadProgress>? _activeProgress;
        private Action<string>? _activeDeviceLine;

        public CodexRuntimeStatus InitialStatus { get; set; } = new(
            InstallState: CodexRuntimeInstallState.NotInstalled,
            IsInstalled: false,
            BinaryPath: string.Empty,
            Source: CodexBinaryLocator.NoneSource,
            InstalledVersion: null,
            AuthState: CodexAuthState.NotInstalled,
            AuthSummary: "Not installed");

        public Exception? StatusException { get; set; }

        public CodexLoginResult LoginResult { get; set; } =
            new(true, CodexAuthState.SignedIn, "Signed in with ChatGPT");

        public TaskCompletionSource? InstallStarted { get; set; }

        public TaskCompletionSource<CodexRuntimeStatus>? InstallGate { get; set; }

        public TaskCompletionSource? LoginStarted { get; set; }

        public TaskCompletionSource<CodexLoginResult>? LoginGate { get; set; }

        public TaskCompletionSource? DeviceStarted { get; set; }

        public TaskCompletionSource<CodexLoginResult>? DeviceGate { get; set; }

        public Queue<TaskCompletionSource<CodexLoginResult>>? DeviceGates { get; set; }

        public bool IgnoreCancellation { get; set; }

        public bool CancelDownloadCalled { get; private set; }

        public int InstallCalls { get; private set; }

        public int BrowserLoginCalls { get; private set; }

        public int DeviceAuthCalls { get; private set; }

        public void ReportProgress(CodexDownloadProgress progress)
            => _activeProgress?.Report(progress);

        public void EmitDeviceLine(string line)
            => _activeDeviceLine?.Invoke(line);

        public Task<CodexRuntimeStatus> GetStatusAsync(CancellationToken ct = default)
            => StatusException is not null
                ? Task.FromException<CodexRuntimeStatus>(StatusException)
                : Task.FromResult(InitialStatus);

        public async Task<CodexRuntimeStatus> InstallOrUpdateAsync(
            IProgress<CodexDownloadProgress>? progress = null,
            CancellationToken ct = default)
        {
            InstallCalls++;
            _activeProgress = progress;
            InstallStarted?.TrySetResult();
            if (InstallGate is not null)
            {
                return await InstallGate.Task.WaitAsync(ct).ConfigureAwait(false);
            }

            InitialStatus = CreateInstalledStatus();
            return InitialStatus;
        }

        public void CancelActiveDownload()
        {
            CancelDownloadCalled = true;
        }

        public async Task<CodexLoginResult> StartBrowserLoginAsync(CancellationToken ct = default)
        {
            BrowserLoginCalls++;
            LoginStarted?.TrySetResult();
            if (LoginGate is not null)
            {
                return IgnoreCancellation
                    ? await LoginGate.Task.ConfigureAwait(false)
                    : await LoginGate.Task.WaitAsync(ct).ConfigureAwait(false);
            }

            return LoginResult;
        }

        public async Task<CodexLoginResult> StartDeviceAuthLoginAsync(
            Action<string>? onDeviceCodeLine = null,
            CancellationToken ct = default)
        {
            DeviceAuthCalls++;
            _activeDeviceLine = onDeviceCodeLine;
            DeviceStarted?.TrySetResult();
            TaskCompletionSource<CodexLoginResult>? gate = DeviceGate;
            if (DeviceGates is { Count: > 0 })
            {
                gate = DeviceGates.Dequeue();
            }

            if (gate is not null)
            {
                return IgnoreCancellation
                    ? await gate.Task.ConfigureAwait(false)
                    : await gate.Task.WaitAsync(ct).ConfigureAwait(false);
            }

            return LoginResult;
        }

        public Task<CodexLoginResult> CheckLoginStatusAsync(CancellationToken ct = default)
            => Task.FromResult(LoginResult);

        public Task<CodexLoginResult> LogoutAsync(CancellationToken ct = default)
            => Task.FromResult(new CodexLoginResult(true, CodexAuthState.SignedOut, "Signed out"));

        public Task<CodexUpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
            => Task.FromResult(new CodexUpdateCheckResult(true, false, CodexRuntimeManifest.Tag, CodexRuntimeManifest.Tag));

        public string? ResolveExecutablePath()
            => InitialStatus.IsInstalled ? InitialStatus.BinaryPath : null;
    }
}
