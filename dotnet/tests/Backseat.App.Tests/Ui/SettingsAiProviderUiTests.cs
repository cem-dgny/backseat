using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Backseat.App.Controls.Common;
using Backseat.App.Controls.Settings;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Tests.Services;
using Backseat.App.Themes;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Security;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class SettingsAiProviderUiTests
{
    private const char EmDash = '\u2014';

    [Fact]
    public async Task Switching_providers_updates_mode_flags_and_hides_cli_warnings_for_http_providers()
    {
        var detector = new FakeProviderDetector();
        detector.Map[LlmProviderCatalog.Agy] = new ProviderAvailability("agy", "Antigravity", true, @"C:\agy.exe", "Installed");
        detector.Map[LlmProviderCatalog.Codex] = new ProviderAvailability("codex", "Codex", false, "", "Not installed");

        var secrets = new InMemorySecretStore();
        using ToastService toasts = SettingsHarness.CreateToasts();
        var configService = new FakeConfigService(ConfigDefaultsCatalog.CreateDefaultView());
        var deviceService = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            deviceService,
            providerDetector: detector,
            secretStore: secrets,
            autoSaveDebounceDelay: TimeSpan.Zero);
        await vm.EnsureLoadedAsync();

        Assert.True(vm.IsCliProvider);
        Assert.False(vm.IsHttpApiProvider);
        Assert.False(vm.ShowCodexSection);
        Assert.False(vm.ShowHttpApiKeySection);
        Assert.False(vm.ShowGeminiSearchGrounding);
        Assert.False(vm.ShowApiBaseUrl);
        Assert.True(vm.HasSelectedProviderStatus);

        vm.Provider = LlmProviderCatalog.Codex;
        Assert.True(vm.IsCliProvider);
        Assert.True(vm.IsCodexProvider);
        Assert.True(vm.ShowCodexSection);
        Assert.False(vm.ShowHttpApiKeySection);
        Assert.True(vm.HasSelectedProviderStatus);
        Assert.Equal("Not installed", vm.SelectedProviderStatusText);

        vm.Provider = LlmProviderCatalog.Gemini;
        Assert.True(vm.IsHttpApiProvider);
        Assert.False(vm.IsCliProvider);
        Assert.False(vm.ShowCodexSection);
        Assert.True(vm.ShowHttpApiKeySection);
        Assert.True(vm.ShowGeminiSearchGrounding);
        Assert.False(vm.ShowApiBaseUrl);
        Assert.False(vm.HasSelectedProviderStatus);
        Assert.True(vm.SelectedProviderInstalled);
        Assert.Equal(string.Empty, vm.SelectedProviderStatusText);
        Assert.Equal(OnboardingViewModel.GeminiKeyUrl, vm.ApiKeyGetKeyUrl);
        Assert.True(vm.HasApiKeyPrivacyNote);

        vm.Provider = LlmProviderCatalog.OpenAi;
        Assert.True(vm.ShowHttpApiKeySection);
        Assert.False(vm.ShowGeminiSearchGrounding);
        Assert.True(vm.ShowApiBaseUrl);
        Assert.Equal(OnboardingViewModel.OpenAiKeyUrl, vm.ApiKeyGetKeyUrl);
        Assert.False(vm.HasApiKeyPrivacyNote);

        vm.Provider = LlmProviderCatalog.OpenRouter;
        Assert.True(vm.ShowHttpApiKeySection);
        Assert.False(vm.ShowGeminiSearchGrounding);
        Assert.True(vm.ShowApiBaseUrl);
        Assert.Equal(OnboardingViewModel.OpenRouterKeyUrl, vm.ApiKeyGetKeyUrl);
    }

    [Fact]
    public async Task Local_provider_is_not_cli_shows_loopback_settings_and_tests_without_key()
    {
        var secrets = new InMemorySecretStore();
        using ToastService toasts = SettingsHarness.CreateToasts();
        var configService = new FakeConfigService(ConfigDefaultsCatalog.CreateDefaultView());
        var deviceService = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
        string? testedProvider = null;
        string? testedKey = null;
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            deviceService,
            secretStore: secrets,
            testHttpApiConnectionAsync: (provider, key, _) =>
            {
                testedProvider = provider;
                testedKey = key;
                return Task.FromResult(new HttpConnectionTestResult(
                    Ok: true,
                    Summary: "Local LLM reachable. 1 models available.",
                    Models: [new DiscoveredLlmModel("local", "llama3.2:latest", "Llama 3.2")]));
            },
            autoSaveDebounceDelay: TimeSpan.Zero);
        await vm.EnsureLoadedAsync();

        vm.Provider = LlmProviderCatalog.Local;
        await vm.FlushPendingSaveAsync();

        Assert.False(vm.IsCliProvider);
        Assert.True(vm.IsLocalProvider);
        Assert.False(vm.IsHttpApiProvider);
        Assert.True(vm.ShowApiBaseUrl);
        Assert.True(vm.ShowHttpApiKeySection);
        Assert.True(vm.CanTestApiKey);
        Assert.False(vm.HasSelectedProviderStatus);
        Assert.True(vm.SelectedProviderInstalled);
        Assert.Equal(LlmProviderCatalog.LocalDefaultBaseEndpoint, vm.ApiBaseUrl);
        Assert.Equal("local", configService.View.Llm.Provider);
        Assert.Equal(LlmProviderCatalog.LocalDefaultBaseEndpoint, configService.View.Llm.ApiBaseUrl);

        vm.ApiBaseUrl = "https://api.openai.com/v1";
        Assert.NotNull(vm.ApiBaseUrlError);
        Assert.Equal(
            "Use a loopback URL like http://localhost:11434/v1, http://127.0.0.1:11434/v1, or http://[::1]:11434/v1.",
            vm.ApiBaseUrlError);
        Assert.DoesNotContain("llm.api_base_url", vm.ApiBaseUrlError!, StringComparison.Ordinal);
        vm.ApiBaseUrl = "http://127.0.0.1:1234/v1";
        Assert.Null(vm.ApiBaseUrlError);
        await vm.FlushPendingSaveAsync();
        Assert.Equal("http://127.0.0.1:1234/v1", configService.View.Llm.ApiBaseUrl);

        HttpConnectionTestResult? result = await vm.TestApiKeyConnectionAsync();
        Assert.NotNull(result);
        Assert.True(result!.Ok);
        Assert.Equal("local", testedProvider);
        Assert.Equal(string.Empty, testedKey);

        vm.Provider = LlmProviderCatalog.OpenAi;
        await vm.FlushPendingSaveAsync();
        Assert.Equal(string.Empty, configService.View.Llm.ApiBaseUrl);
    }

    [Fact]
    public async Task Clear_api_key_command_is_enabled_for_local_saved_optional_key()
    {
        const string localKey = "local-optional-secret";
        var secrets = new InMemorySecretStore();
        using ToastService toasts = SettingsHarness.CreateToasts();
        var configService = new FakeConfigService(ConfigDefaultsCatalog.CreateDefaultView());
        var deviceService = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            deviceService,
            secretStore: secrets,
            autoSaveDebounceDelay: TimeSpan.Zero);
        await vm.EnsureLoadedAsync();

        vm.Provider = LlmProviderCatalog.Local;
        await vm.FlushPendingSaveAsync();
        Assert.False(vm.HasSavedApiKey);
        Assert.False(vm.ClearApiKeyCommand.CanExecute(null));

        Assert.True(vm.SaveApiKey(localKey));

        Assert.True(vm.HasSavedApiKey);
        Assert.Equal(localKey, secrets.GetSecret(SecretKeys.LocalApiKey));
        Assert.True(vm.ClearApiKeyCommand.CanExecute(null));

        vm.ClearApiKey();

        Assert.False(vm.HasSavedApiKey);
        Assert.Null(secrets.GetSecret(SecretKeys.LocalApiKey));
        Assert.False(vm.ClearApiKeyCommand.CanExecute(null));
    }

    [Fact]
    public async Task Api_key_save_test_populates_live_models_scrubs_errors_and_clears_secret()
    {
        var secrets = new InMemorySecretStore();
        int clearRequestedCount = 0;
        const string fakeKey = "AIzaSyTestSecretKeyValue1234567890";
        HttpConnectionTestResult nextResult = new(
            Ok: true,
            Summary: "OK",
            Models:
            [
                new DiscoveredLlmModel("gemini", "gemini-2.5-flash-live", "Gemini 2.5 Flash Live"),
                new DiscoveredLlmModel("gemini", "gemini-2.5-pro-live", "Gemini 2.5 Pro Live"),
            ]);

        using ToastService toasts = SettingsHarness.CreateToasts();
        var configService = new FakeConfigService(ConfigDefaultsCatalog.CreateDefaultView());
        var deviceService = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            deviceService,
            secretStore: secrets,
            testHttpApiConnectionAsync: (_, _, _) => Task.FromResult(nextResult),
            autoSaveDebounceDelay: TimeSpan.Zero);
        vm.ClearApiKeyInputRequested += (_, _) => clearRequestedCount++;
        await vm.EnsureLoadedAsync();

        vm.Provider = LlmProviderCatalog.Gemini;
        Assert.False(vm.HasSavedApiKey);
        Assert.Equal("Not saved", vm.ApiKeyStatusText);

        Assert.True(vm.SaveApiKey(fakeKey));
        Assert.True(vm.HasSavedApiKey);
        Assert.Equal(fakeKey, secrets.GetSecret(SecretKeys.GeminiApiKey));
        Assert.Contains("Saved in", vm.ApiKeyStatusText, StringComparison.Ordinal);
        Assert.True(clearRequestedCount >= 2); // switch + save

        HttpConnectionTestResult? okResult = await vm.TestApiKeyConnectionAsync();
        Assert.NotNull(okResult);
        Assert.True(okResult!.Ok);
        Assert.True(vm.ApiKeyStatusIsVerified);
        Assert.False(vm.ApiKeyStatusIsError);
        Assert.Contains("2 models loaded", vm.ApiKeyStatusText, StringComparison.Ordinal);
        Assert.Equal(
            ["gemini-2.5-flash-live", "gemini-2.5-pro-live"],
            vm.ModelPresets);
        Assert.Equal("Gemini 2.5 Flash Live", vm.ModelPresetOptions[0].Label);

        // Switching away and back preserves discovered HTTP models.
        vm.Provider = LlmProviderCatalog.Agy;
        vm.Provider = LlmProviderCatalog.Gemini;
        Assert.Equal(["gemini-2.5-flash-live", "gemini-2.5-pro-live"], vm.ModelPresets);

        // Failed test scrubs raw secret from UI status text.
        nextResult = new HttpConnectionTestResult(
            Ok: false,
            Summary: $"Rejected key {fakeKey}",
            Models: [],
            ErrorCode: HttpLlmErrorCodes.Unauthorized);
        await vm.TestApiKeyConnectionAsync();
        Assert.True(vm.ApiKeyStatusIsError);
        Assert.False(vm.ApiKeyStatusIsVerified);
        Assert.DoesNotContain(fakeKey, vm.ApiKeyStatusText, StringComparison.Ordinal);
        Assert.Contains(SecretRedactor.RedactedPlaceholder, vm.ApiKeyStatusText, StringComparison.Ordinal);

        vm.ClearApiKey();
        Assert.False(vm.HasSavedApiKey);
        Assert.Equal("Not saved", vm.ApiKeyStatusText);
        Assert.Null(secrets.GetSecret(SecretKeys.GeminiApiKey));
    }

    [Fact]
    public async Task Gemini_search_grounding_and_api_base_url_persist_validate_and_reset_to_defaults()
    {
        using ToastService toasts = SettingsHarness.CreateToasts();
        var configService = new FakeConfigService(ConfigDefaultsCatalog.CreateDefaultView());
        var deviceService = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            deviceService,
            autoSaveDebounceDelay: TimeSpan.Zero);
        await vm.EnsureLoadedAsync();

        Assert.False(vm.GeminiSearchGrounding);
        Assert.Equal(string.Empty, vm.ApiBaseUrl);
        Assert.False(vm.CanResetAiAndModel);

        vm.GeminiSearchGrounding = true;
        Assert.True(vm.GeminiSearchGrounding);
        Assert.True(vm.CanResetAiAndModel);
        Assert.True(configService.View.Llm.GeminiSearchGrounding);

        vm.ApiBaseUrl = "http://example.com/v1";
        Assert.NotNull(vm.ApiBaseUrlError);
        Assert.Equal("Use an https:// URL or a localhost http:// URL.", vm.ApiBaseUrlError);
        Assert.DoesNotContain("llm.api_base_url", vm.ApiBaseUrlError!, StringComparison.Ordinal);
        Assert.True(vm.HasValidationErrors);

        vm.ApiBaseUrl = "https://proxy.example.com/v1";
        Assert.Null(vm.ApiBaseUrlError);
        Assert.False(vm.HasValidationErrors);
        await vm.FlushPendingSaveAsync();
        Assert.Equal("https://proxy.example.com/v1", configService.View.Llm.ApiBaseUrl);

        vm.ResetAiAndModelCommand.Execute(null);
        Assert.False(vm.GeminiSearchGrounding);
        Assert.Equal(string.Empty, vm.ApiBaseUrl);
        Assert.False(vm.CanResetAiAndModel);
    }

    [Fact]
    public async Task Codex_sign_in_sign_out_update_badge_and_run_wizard_callback_work()
    {
        var fakeCodex = new FakeSettingsCodexRuntime();
        int wizardOpened = 0;
        using ToastService toasts = SettingsHarness.CreateToasts();
        var configService = new FakeConfigService(ConfigDefaultsCatalog.CreateDefaultView());
        var deviceService = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            deviceService,
            codexRuntime: fakeCodex,
            openOnboardingWizard: () => wizardOpened++,
            autoSaveDebounceDelay: TimeSpan.Zero);
        await vm.EnsureLoadedAsync();

        vm.Provider = LlmProviderCatalog.Codex;
        await vm.RefreshCodexStatusAsync();

        Assert.True(vm.CodexIsInstalled);
        Assert.False(vm.CodexIsSignedIn);
        Assert.Equal("Backseat managed v0.180.0", vm.CodexStatusText);
        Assert.Equal("Sign in with ChatGPT", vm.CodexPrimaryButtonText);
        Assert.True(vm.CodexUpdateAvailable);
        Assert.Equal("Update available (v0.181.0)", vm.CodexUpdateBadgeText);

        await vm.CodexSignInOrOutAsync();
        Assert.True(vm.CodexIsSignedIn);
        Assert.Equal("Sign out", vm.CodexPrimaryButtonText);

        await vm.CodexSignInOrOutAsync();
        Assert.False(vm.CodexIsSignedIn);
        Assert.Equal("Sign in with ChatGPT", vm.CodexPrimaryButtonText);

        Assert.True(vm.HasRunOnboardingWizard);
        vm.OpenOnboardingWizardCommand.Execute(null);
        Assert.Equal(1, wizardOpened);
    }

    [Fact]
    public async Task Codex_device_code_sign_in_surfaces_code_copy_and_success()
    {
        var gate = new TaskCompletionSource<CodexLoginResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fakeCodex = new FakeSettingsCodexRuntime
        {
            SignedIn = false,
            DeviceCodeLine = "Visit https://auth.openai.com/codex/device and enter code WXYZ-4829",
            DeviceStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            DeviceGate = gate,
        };
        string? copied = null;
        var opened = new List<string>();
        using ToastService toasts = SettingsHarness.CreateToasts();
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            new FakeConfigService(ConfigDefaultsCatalog.CreateDefaultView()),
            new FakeAudioDeviceService(SettingsHarness.CreateDevices()),
            codexRuntime: fakeCodex,
            copyToClipboard: text => copied = text,
            openExternalUri: uri => opened.Add(uri.AbsoluteUri),
            autoSaveDebounceDelay: TimeSpan.Zero);
        await vm.EnsureLoadedAsync();
        vm.Provider = LlmProviderCatalog.Codex;
        await vm.RefreshCodexStatusAsync();

        Assert.False(vm.CodexIsSignedIn);
        Assert.True(vm.ShowCodexUseDeviceCode);
        Assert.True(vm.CodexUseDeviceCodeCommand.CanExecute(null));

        Task loginTask = vm.CodexUseDeviceCodeAsync();
        await fakeCodex.DeviceStarted!.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(1, fakeCodex.DeviceAuthCalls);
        Assert.True(vm.CodexIsBusy);
        Assert.True(vm.ShowCodexDeviceCodePanel);
        Assert.Equal("https://auth.openai.com/codex/device", vm.CodexDeviceVerificationUrl);
        Assert.Equal("WXYZ-4829", vm.CodexDeviceCode);
        Assert.True(vm.HasCodexDeviceCode);
        Assert.True(vm.HasCodexDeviceVerificationUrl);
        Assert.True(vm.CodexCopyDeviceCodeCommand.CanExecute(null));

        vm.CodexCopyDeviceCodeCommand.Execute(null);
        Assert.Equal("WXYZ-4829", copied);
        Assert.True(vm.CodexDeviceCodeCopied);
        Assert.Equal("Copied", vm.CodexCopyDeviceCodeButtonText);

        vm.CodexOpenDeviceVerificationUrlCommand.Execute(null);
        Assert.Equal(["https://auth.openai.com/codex/device"], opened);

        gate.TrySetResult(new CodexLoginResult(
            true,
            CodexAuthState.SignedIn,
            "Signed in with ChatGPT",
            VerificationUrl: "https://auth.openai.com/codex/device",
            DeviceCode: "WXYZ-4829"));
        await loginTask;

        Assert.False(vm.CodexIsBusy);
        Assert.True(vm.CodexIsSignedIn);
        Assert.Equal("Sign out", vm.CodexPrimaryButtonText);
        Assert.False(vm.ShowCodexUseDeviceCode);
        Assert.False(vm.ShowCodexDeviceCodePanel);
        Assert.Equal(string.Empty, vm.CodexDeviceCode);
        Assert.False(vm.HasCodexError);
    }

    [Fact]
    public async Task Codex_callback_blocked_error_offers_one_time_code_action()
    {
        var fakeCodex = new FakeSettingsCodexRuntime
        {
            SignedIn = false,
            BrowserLoginResult = new CodexLoginResult(
                false,
                CodexAuthState.Error,
                "Loopback blocked",
                ErrorCode: CodexRuntimeErrorCodes.CallbackBlocked,
                FriendlyHint: "Sign in with a one-time code instead."),
        };
        using ToastService toasts = SettingsHarness.CreateToasts();
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            new FakeConfigService(ConfigDefaultsCatalog.CreateDefaultView()),
            new FakeAudioDeviceService(SettingsHarness.CreateDevices()),
            codexRuntime: fakeCodex,
            autoSaveDebounceDelay: TimeSpan.Zero);
        await vm.EnsureLoadedAsync();
        vm.Provider = LlmProviderCatalog.Codex;
        await vm.RefreshCodexStatusAsync();

        await vm.CodexSignInOrOutAsync();

        Assert.Equal(1, fakeCodex.BrowserLoginCalls);
        Assert.False(vm.CodexIsSignedIn);
        Assert.True(vm.HasCodexError);
        Assert.Contains("one-time code", vm.CodexErrorText, StringComparison.OrdinalIgnoreCase);
        Assert.True(vm.ShowCodexUseDeviceCode);
        Assert.True(vm.CodexUseDeviceCodeCommand.CanExecute(null));
    }

    [Fact]
    public async Task Codex_device_code_auth_can_be_canceled_and_retried()
    {
        var gate = new TaskCompletionSource<CodexLoginResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fakeCodex = new FakeSettingsCodexRuntime
        {
            SignedIn = false,
            DeviceCodeLine = "Visit https://auth.openai.com/codex/device and enter code WXYZ-4829",
            DeviceStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            DeviceGate = gate,
        };
        using ToastService toasts = SettingsHarness.CreateToasts();
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            new FakeConfigService(ConfigDefaultsCatalog.CreateDefaultView()),
            new FakeAudioDeviceService(SettingsHarness.CreateDevices()),
            codexRuntime: fakeCodex,
            autoSaveDebounceDelay: TimeSpan.Zero);
        await vm.EnsureLoadedAsync();
        vm.Provider = LlmProviderCatalog.Codex;
        await vm.RefreshCodexStatusAsync();

        var useDeviceCommand = Assert.IsType<AsyncRelayCommand>(vm.CodexUseDeviceCodeCommand);
        Task loginTask = useDeviceCommand.ExecuteAsync();
        await fakeCodex.DeviceStarted!.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(vm.CodexIsBusy);
        Assert.True(vm.CodexCancelAuthCommand.CanExecute(null));
        Assert.Equal("WXYZ-4829", vm.CodexDeviceCode);
        Assert.Equal("https://auth.openai.com/codex/device", vm.CodexDeviceVerificationUrl);

        vm.CodexCancelAuthCommand.Execute(null);
        await loginTask.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.True(fakeCodex.DeviceAuthCancelled);
        Assert.True(fakeCodex.LastDeviceAuthToken.IsCancellationRequested);
        Assert.False(vm.CodexIsBusy);
        Assert.False(vm.CodexCancelAuthCommand.CanExecute(null));
        Assert.Equal(string.Empty, vm.CodexDeviceCode);
        Assert.Equal(string.Empty, vm.CodexDeviceVerificationUrl);
        Assert.False(vm.ShowCodexDeviceCodePanel);
        Assert.Equal("Sign-in canceled.", vm.CodexAuthSummaryText);
        Assert.Equal("Sign in with ChatGPT", vm.CodexPrimaryButtonText);
        Assert.True(vm.ShowCodexUseDeviceCode);
        Assert.True(vm.CodexUseDeviceCodeCommand.CanExecute(null));

        fakeCodex.DeviceGate = null;
        await vm.CodexUseDeviceCodeAsync();
        Assert.False(vm.CodexIsBusy);
        Assert.True(vm.CodexIsSignedIn);
        Assert.Equal("Sign out", vm.CodexPrimaryButtonText);
    }

    [Fact]
    public async Task Codex_browser_sign_in_can_be_canceled_and_retried()
    {
        var gate = new TaskCompletionSource<CodexLoginResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fakeCodex = new FakeSettingsCodexRuntime
        {
            SignedIn = false,
            LoginStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            LoginGate = gate,
        };
        using ToastService toasts = SettingsHarness.CreateToasts();
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            new FakeConfigService(ConfigDefaultsCatalog.CreateDefaultView()),
            new FakeAudioDeviceService(SettingsHarness.CreateDevices()),
            codexRuntime: fakeCodex,
            autoSaveDebounceDelay: TimeSpan.Zero);
        await vm.EnsureLoadedAsync();
        vm.Provider = LlmProviderCatalog.Codex;
        await vm.RefreshCodexStatusAsync();

        var signInCommand = Assert.IsType<AsyncRelayCommand>(vm.CodexSignInOrOutCommand);
        Task loginTask = signInCommand.ExecuteAsync();
        await fakeCodex.LoginStarted!.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(vm.CodexIsBusy);
        Assert.Equal("Working...", vm.CodexPrimaryButtonText);

        vm.CodexCancelAuthCommand.Execute(null);
        await loginTask.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.True(fakeCodex.BrowserLoginCancelled);
        Assert.True(fakeCodex.LastBrowserLoginToken.IsCancellationRequested);
        Assert.False(vm.CodexIsBusy);
        Assert.Equal("Sign-in canceled.", vm.CodexAuthSummaryText);
        Assert.Equal("Sign in with ChatGPT", vm.CodexPrimaryButtonText);
        Assert.True(vm.CodexSignInOrOutCommand.CanExecute(null));

        fakeCodex.LoginGate = null;
        await vm.CodexSignInOrOutAsync();
        Assert.True(vm.CodexIsSignedIn);
        Assert.Equal("Sign out", vm.CodexPrimaryButtonText);
    }

    [Fact]
    public async Task Codex_device_code_auth_is_canceled_by_provider_switch_away_and_back()
    {
        var gate = new TaskCompletionSource<CodexLoginResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fakeCodex = new FakeSettingsCodexRuntime
        {
            SignedIn = false,
            DeviceCodeLine = "Visit https://auth.openai.com/codex/device and enter code WXYZ-4829",
            DeviceStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            DeviceGate = gate,
        };
        using ToastService toasts = SettingsHarness.CreateToasts();
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            new FakeConfigService(ConfigDefaultsCatalog.CreateDefaultView()),
            new FakeAudioDeviceService(SettingsHarness.CreateDevices()),
            codexRuntime: fakeCodex,
            autoSaveDebounceDelay: TimeSpan.Zero);
        await vm.EnsureLoadedAsync();
        vm.Provider = LlmProviderCatalog.Codex;
        await vm.RefreshCodexStatusAsync();

        var useDeviceCommand = Assert.IsType<AsyncRelayCommand>(vm.CodexUseDeviceCodeCommand);
        Task loginTask = useDeviceCommand.ExecuteAsync();
        await fakeCodex.DeviceStarted!.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(vm.CodexIsBusy);
        Assert.Equal("WXYZ-4829", vm.CodexDeviceCode);

        vm.Provider = LlmProviderCatalog.Gemini;
        await loginTask.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.True(fakeCodex.DeviceAuthCancelled);
        Assert.True(fakeCodex.LastDeviceAuthToken.IsCancellationRequested);
        Assert.False(vm.CodexIsBusy);
        Assert.Equal(string.Empty, vm.CodexDeviceCode);
        Assert.Equal(string.Empty, vm.CodexDeviceVerificationUrl);
        Assert.False(vm.ShowCodexDeviceCodePanel);
        Assert.NotEqual("Working...", vm.CodexPrimaryButtonText);
        Assert.True(vm.CodexUseDeviceCodeCommand.CanExecute(null));

        vm.Provider = LlmProviderCatalog.Codex;
        await vm.RefreshCodexStatusAsync();

        Assert.False(vm.CodexIsBusy);
        Assert.Equal("Sign in with ChatGPT", vm.CodexPrimaryButtonText);
        Assert.True(vm.ShowCodexUseDeviceCode);
        Assert.True(vm.CodexUseDeviceCodeCommand.CanExecute(null));
        Assert.True(vm.CodexSignInOrOutCommand.CanExecute(null));
        Assert.Equal(string.Empty, vm.CodexDeviceCode);
        Assert.Equal(string.Empty, vm.CodexDeviceVerificationUrl);
        Assert.False(vm.ShowCodexDeviceCodePanel);
    }

    [Fact]
    public async Task Codex_device_code_auth_is_canceled_cleanly_by_dispose()
    {
        var gate = new TaskCompletionSource<CodexLoginResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fakeCodex = new FakeSettingsCodexRuntime
        {
            SignedIn = false,
            DeviceCodeLine = "Visit https://auth.openai.com/codex/device and enter code WXYZ-4829",
            DeviceStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            DeviceGate = gate,
        };
        using ToastService toasts = SettingsHarness.CreateToasts();
        var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            new FakeConfigService(ConfigDefaultsCatalog.CreateDefaultView()),
            new FakeAudioDeviceService(SettingsHarness.CreateDevices()),
            codexRuntime: fakeCodex,
            autoSaveDebounceDelay: TimeSpan.Zero);
        try
        {
            await vm.EnsureLoadedAsync();
            vm.Provider = LlmProviderCatalog.Codex;
            await vm.RefreshCodexStatusAsync();

            Task loginTask = vm.CodexUseDeviceCodeAsync();
            await fakeCodex.DeviceStarted!.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(vm.CodexIsBusy);
            Assert.Equal("WXYZ-4829", vm.CodexDeviceCode);

            Exception? disposeError = Record.Exception(vm.Dispose);
            Assert.Null(disposeError);
            await loginTask.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.True(fakeCodex.DeviceAuthCancelled);
            Assert.True(fakeCodex.LastDeviceAuthToken.IsCancellationRequested);
            Assert.False(vm.CodexIsBusy);
            Assert.Equal(string.Empty, vm.CodexDeviceCode);
            Assert.Equal(string.Empty, vm.CodexDeviceVerificationUrl);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public void Shell_onboarding_overlay_opens_handles_escape_and_closes_on_finish_or_skip()
    {
        using var harness = CreateShellHarness();
        using var onboarding = new OnboardingViewModel();

        Assert.False(harness.Shell.IsOnboardingOpen);
        Assert.Null(harness.Shell.Onboarding);

        harness.Shell.ShowOnboarding(onboarding);
        Assert.True(harness.Shell.IsOnboardingOpen);
        Assert.Same(onboarding, harness.Shell.Onboarding);

        // Escape inside a sub-step returns to Choice and keeps overlay open.
        onboarding.OpenApiKeyPath("gemini");
        Assert.Equal(OnboardingStep.ApiKey, onboarding.CurrentStep);
        Assert.True(harness.Shell.HandleEscape());
        Assert.Equal(OnboardingStep.Choice, onboarding.CurrentStep);
        Assert.True(harness.Shell.IsOnboardingOpen);

        // Escape on Choice skips and closes overlay.
        Assert.True(harness.Shell.HandleEscape());
        Assert.False(harness.Shell.IsOnboardingOpen);

        // Finishing closes overlay cleanly too.
        harness.Shell.ShowOnboarding();
        Assert.True(harness.Shell.IsOnboardingOpen);
        onboarding.Finish();
        Assert.False(harness.Shell.IsOnboardingOpen);
    }

    [Fact]
    public async Task Local_presets_sync_with_api_base_url_and_refresh_discovery_for_selected_endpoint()
    {
        var discovery = new FakeLlmModelDiscoveryService
        {
            Handler = (provider, _, _) => Task.FromResult(SettingsHarness.CreateDiscoverySnapshot(
                provider,
                ("llama3.2:latest", "Llama 3.2"),
                ("qwen2.5vl:7b", "Qwen 2.5 VL 7B"))),
        };
        var configService = new FakeConfigService(ConfigDefaultsCatalog.CreateDefaultView());
        using ToastService toasts = SettingsHarness.CreateToasts();
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            new FakeAudioDeviceService(SettingsHarness.CreateDevices()),
            modelDiscovery: discovery,
            autoSaveDebounceDelay: TimeSpan.Zero);
        await vm.EnsureLoadedAsync();

        vm.Provider = LlmProviderCatalog.Local;
        await vm.FlushPendingSaveAsync();

        Assert.Equal(["Ollama", "LM Studio", "Custom local"], vm.LocalServerPresets.Select(preset => preset.Label));
        Assert.Equal(
            [
                LlmProviderCatalog.LocalDefaultBaseEndpoint,
                LlmProviderCatalog.LocalStudioBaseEndpoint,
                string.Empty,
            ],
            vm.LocalServerPresets.Select(preset => preset.BaseUrl));
        Assert.Equal(LlmModelCatalog.LocalPresetOllama, vm.SelectedLocalPreset);
        Assert.Equal(LlmProviderCatalog.LocalDefaultBaseEndpoint, vm.ApiBaseUrl);
        Assert.Equal("Detect models", vm.ModelRefreshButtonText);
        Assert.Equal("Detect models", vm.ModelRefreshButtonAccessibleName);
        Assert.True(vm.ModelRefreshButtonUsesSecondaryStyle);
        Assert.Equal(
            "Local server on this PC. No key needed for Ollama or LM Studio; add one only if your server requires a token.",
            vm.ProviderRowDescription);
        Assert.DoesNotContain("No API key required", vm.ProviderRowDescription, StringComparison.Ordinal);
        Assert.Equal("Local server reachable - 2 models", vm.ModelDiscoveryStatusText);
        Assert.Contains((LlmProviderCatalog.Local, true), discovery.RefreshCalls);

        discovery.RefreshCalls.Clear();
        vm.SelectedLocalPreset = LlmModelCatalog.LocalPresetLmStudio;
        Assert.Equal(LlmProviderCatalog.LocalStudioBaseEndpoint, vm.ApiBaseUrl);
        Assert.Equal(LlmModelCatalog.LocalPresetLmStudio, vm.SelectedLocalPreset);
        Assert.Contains((LlmProviderCatalog.Local, true), discovery.RefreshCalls);
        await vm.FlushPendingSaveAsync();
        Assert.Equal(LlmProviderCatalog.LocalStudioBaseEndpoint, configService.View.Llm.ApiBaseUrl);

        vm.ApiBaseUrl = "http://127.0.0.1:8080/v1";
        Assert.Equal(LlmModelCatalog.LocalPresetCustom, vm.SelectedLocalPreset);
        Assert.Null(vm.ApiBaseUrlError);
        await vm.FlushPendingSaveAsync();
        Assert.Equal("http://127.0.0.1:8080/v1", configService.View.Llm.ApiBaseUrl);

        // Selecting Custom local never overwrites the user's typed address.
        vm.SelectedLocalPreset = LlmModelCatalog.LocalPresetCustom;
        Assert.Equal("http://127.0.0.1:8080/v1", vm.ApiBaseUrl);

        vm.SelectedLocalPreset = LlmModelCatalog.LocalPresetOllama;
        Assert.Equal(LlmProviderCatalog.LocalDefaultBaseEndpoint, vm.ApiBaseUrl);
        Assert.Equal(LlmModelCatalog.LocalPresetOllama, vm.SelectedLocalPreset);

        vm.SelectedLocalPreset = LlmModelCatalog.LocalPresetCustom;
        Assert.Equal(LlmProviderCatalog.LocalDefaultBaseEndpoint, vm.ApiBaseUrl);
        vm.ApiBaseUrl = "http://127.0.0.1:11434/v1";
        Assert.Equal(LlmModelCatalog.LocalPresetCustom, vm.SelectedLocalPreset);
    }

    [Fact]
    public async Task Model_refresh_button_uses_secondary_style_only_after_discovery_results()
    {
        var discovery = new FakeLlmModelDiscoveryService();
        using ToastService toasts = SettingsHarness.CreateToasts();
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            new FakeConfigService(ConfigDefaultsCatalog.CreateDefaultView()),
            new FakeAudioDeviceService(SettingsHarness.CreateDevices()),
            modelDiscovery: discovery,
            autoSaveDebounceDelay: TimeSpan.Zero);
        await vm.EnsureLoadedAsync();
        Assert.False(vm.ModelRefreshButtonUsesSecondaryStyle);

        discovery.Handler = (provider, _, _) => Task.FromResult(new LlmModelDiscoverySnapshot(
            provider,
            [],
            DateTimeOffset.UtcNow,
            FromCache: false,
            Stale: false,
            Error: "Local server not reachable."));
        vm.Provider = LlmProviderCatalog.Local;
        await vm.FlushPendingSaveAsync();
        await WaitUntilAsync(() => vm.ModelDiscoveryStatusText.Contains("not reachable", StringComparison.OrdinalIgnoreCase));
        Assert.False(vm.ModelRefreshButtonUsesSecondaryStyle);

        discovery.Handler = (provider, _, _) => Task.FromResult(SettingsHarness.CreateDiscoverySnapshot(
            provider,
            ("llama3.2:latest", "Llama 3.2"),
            ("qwen2.5vl:7b", "Qwen 2.5 VL 7B")));
        vm.Provider = LlmProviderCatalog.Claude;
        await vm.FlushPendingSaveAsync();
        await WaitUntilAsync(() => vm.ModelDiscoveryStatusText.StartsWith("Live", StringComparison.Ordinal));
        Assert.True(vm.ModelRefreshButtonUsesSecondaryStyle);

        vm.Provider = LlmProviderCatalog.Local;
        await vm.FlushPendingSaveAsync();
        await WaitUntilAsync(() => vm.ModelDiscoveryStatusText.Contains("2 models", StringComparison.Ordinal));
        Assert.True(vm.ModelRefreshButtonUsesSecondaryStyle);

        // A later discovery failure reverts the button from secondary back to its initial style.
        discovery.Handler = (provider, _, _) => Task.FromResult(new LlmModelDiscoverySnapshot(
            provider,
            [],
            DateTimeOffset.UtcNow,
            FromCache: false,
            Stale: false,
            Error: "Local server stopped."));
        await vm.RefreshModelsCommand.ExecuteAsync();
        await WaitUntilAsync(() => !vm.ModelRefreshButtonUsesSecondaryStyle);
        Assert.False(vm.ModelRefreshButtonUsesSecondaryStyle);

        // Zero discovered models without an error also reverts the button style.
        discovery.Handler = (provider, _, _) => Task.FromResult(SettingsHarness.CreateDiscoverySnapshot(
            provider,
            ("llama3.2:latest", "Llama 3.2")));
        await vm.RefreshModelsCommand.ExecuteAsync();
        await WaitUntilAsync(() => vm.ModelRefreshButtonUsesSecondaryStyle);
        Assert.True(vm.ModelRefreshButtonUsesSecondaryStyle);
        discovery.Handler = (provider, _, _) => Task.FromResult(new LlmModelDiscoverySnapshot(
            provider,
            [],
            DateTimeOffset.UtcNow,
            FromCache: false,
            Stale: false,
            Error: null));
        await vm.RefreshModelsCommand.ExecuteAsync();
        await WaitUntilAsync(() => !vm.ModelRefreshButtonUsesSecondaryStyle);
        Assert.False(vm.ModelRefreshButtonUsesSecondaryStyle);
    }

    [Fact]
    public async Task Local_loopback_validation_rejects_remote_urls_and_accepts_loopback_forms()
    {
        var configService = new FakeConfigService(ConfigDefaultsCatalog.CreateDefaultView());
        using ToastService toasts = SettingsHarness.CreateToasts();
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            new FakeAudioDeviceService(SettingsHarness.CreateDevices()),
            autoSaveDebounceDelay: TimeSpan.Zero);
        await vm.EnsureLoadedAsync();

        vm.Provider = LlmProviderCatalog.Local;
        await vm.FlushPendingSaveAsync();

        vm.ApiBaseUrl = "https://api.openai.com/v1";
        Assert.NotNull(vm.ApiBaseUrlError);
        Assert.Contains("loopback", vm.ApiBaseUrlError, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("llm.api_base_url", vm.ApiBaseUrlError!, StringComparison.Ordinal);
        Assert.True(vm.HasValidationErrors);
        configService.Patches.Clear();
        await vm.FlushPendingSaveAsync();
        Assert.Empty(configService.Patches);
        Assert.NotEqual("https://api.openai.com/v1", configService.View.Llm.ApiBaseUrl);

        foreach (string valid in new[]
                 {
                     "http://localhost:11434/v1",
                     "http://127.0.0.1:1234/v1",
                     "http://[::1]:8080/v1",
                 })
        {
            vm.ApiBaseUrl = valid;
            Assert.Null(vm.ApiBaseUrlError);
            Assert.False(vm.HasValidationErrors);
        }
    }

    [Fact]
    public async Task Local_switching_resets_remote_base_url_and_clears_loopback_url_in_one_patch()
    {
        ConfigView initial = ConfigDefaultsCatalog.CreateDefaultView();
        initial.Llm.Provider = LlmProviderCatalog.OpenAi;
        initial.Llm.Model = "gpt-5-remote-custom";
        initial.Llm.ApiBaseUrl = "https://proxy.example.com/v1";
        var configService = new FakeConfigService(initial);
        var discovery = new FakeLlmModelDiscoveryService
        {
            Handler = (provider, _, _) => Task.FromResult(SettingsHarness.CreateDiscoverySnapshot(
                provider,
                ("llama3.2:latest", "Llama 3.2"))),
        };
        using ToastService toasts = SettingsHarness.CreateToasts();
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            new FakeAudioDeviceService(SettingsHarness.CreateDevices()),
            modelDiscovery: discovery,
            autoSaveDebounceDelay: TimeSpan.Zero);
        await vm.EnsureLoadedAsync();

        configService.Patches.Clear();
        vm.Provider = LlmProviderCatalog.Local;
        await vm.FlushPendingSaveAsync();
        ConfigPatch toLocal = Assert.Single(configService.Patches);
        LlmConfigPatch toLocalLlm = Assert.IsType<LlmConfigPatch>(toLocal.Llm);
        Assert.Equal(LlmProviderCatalog.Local, toLocalLlm.Provider);
        Assert.Equal(LlmProviderCatalog.LocalDefaultBaseEndpoint, toLocalLlm.ApiBaseUrl);
        Assert.Equal(string.Empty, toLocalLlm.Model);
        Assert.Equal(LlmProviderCatalog.LocalDefaultBaseEndpoint, configService.View.Llm.ApiBaseUrl);

        vm.Model = "my-custom-local-model";
        await vm.FlushPendingSaveAsync();
        configService.Patches.Clear();
        vm.Provider = LlmProviderCatalog.OpenRouter;
        await vm.FlushPendingSaveAsync();
        ConfigPatch toRemote = Assert.Single(configService.Patches);
        LlmConfigPatch remoteLlm = Assert.IsType<LlmConfigPatch>(toRemote.Llm);
        Assert.Equal(LlmProviderCatalog.OpenRouter, remoteLlm.Provider);
        Assert.Equal(string.Empty, remoteLlm.ApiBaseUrl);
        Assert.Equal(LlmProviderCatalog.OpenRouterDefaultModel, remoteLlm.Model);
        Assert.NotEqual("my-custom-local-model", remoteLlm.Model);
        Assert.NotEqual("gpt-5-remote-custom", remoteLlm.Model);
        Assert.Equal(string.Empty, configService.View.Llm.ApiBaseUrl);
    }

    [Fact]
    public async Task Local_discovery_failure_and_connection_test_show_friendly_server_guidance()
    {
        var discovery = new FakeLlmModelDiscoveryService
        {
            Handler = (provider, _, _) => Task.FromResult(new LlmModelDiscoverySnapshot(
                provider,
                [],
                DateTimeOffset.UtcNow,
                FromCache: false,
                Stale: false,
                Error: "Couldn't reach Local LLM at http://localhost:11434/v1: No connection could be made.")),
        };
        string? testedProvider = null;
        string? testedKey = null;
        var configService = new FakeConfigService(ConfigDefaultsCatalog.CreateDefaultView());
        using ToastService toasts = SettingsHarness.CreateToasts();
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            new FakeAudioDeviceService(SettingsHarness.CreateDevices()),
            secretStore: new InMemorySecretStore(),
            modelDiscovery: discovery,
            testHttpApiConnectionAsync: (provider, key, _) =>
            {
                testedProvider = provider;
                testedKey = key;
                return Task.FromResult(new HttpConnectionTestResult(
                    false,
                    "Couldn't reach Local LLM. Check your connection and try again.",
                    [],
                    HttpLlmErrorCodes.Network));
            },
            autoSaveDebounceDelay: TimeSpan.Zero);
        await vm.EnsureLoadedAsync();

        vm.Provider = LlmProviderCatalog.Local;
        await vm.FlushPendingSaveAsync();

        Assert.Contains("Local server not reachable", vm.ModelDiscoveryStatusText, StringComparison.Ordinal);
        Assert.Contains("Start Ollama or LM Studio", vm.ModelDiscoveryStatusText, StringComparison.Ordinal);
        Assert.True(vm.CanTestApiKey);

        HttpConnectionTestResult? result = await vm.TestApiKeyConnectionAsync();
        Assert.NotNull(result);
        Assert.False(result!.Ok);
        Assert.Equal(LlmProviderCatalog.Local, testedProvider);
        Assert.Equal(string.Empty, testedKey);
        Assert.True(vm.ApiKeyStatusIsError);
        Assert.Contains("Start Ollama or LM Studio", vm.ApiKeyStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Local_optional_api_key_test_empty_key_save_clear_and_test_connection_status()
    {
        const string localToken = "local-optional-token";
        var secrets = new InMemorySecretStore();
        string? testedKey = null;
        var discovery = new FakeLlmModelDiscoveryService
        {
            Handler = (provider, _, _) => Task.FromResult(SettingsHarness.CreateDiscoverySnapshot(
                provider,
                ("llama3.2:latest", "Llama 3.2"))),
        };
        using ToastService toasts = SettingsHarness.CreateToasts();
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            new FakeConfigService(ConfigDefaultsCatalog.CreateDefaultView()),
            new FakeAudioDeviceService(SettingsHarness.CreateDevices()),
            secretStore: secrets,
            modelDiscovery: discovery,
            testHttpApiConnectionAsync: (provider, key, _) =>
            {
                testedKey = key;
                return Task.FromResult(new HttpConnectionTestResult(
                    Ok: true,
                    Summary: "Local LLM reachable. 1 models available.",
                    Models: [new DiscoveredLlmModel(provider, "llama3.2:latest", "Llama 3.2")]));
            },
            autoSaveDebounceDelay: TimeSpan.Zero);
        await vm.EnsureLoadedAsync();

        vm.Provider = LlmProviderCatalog.Local;
        await vm.FlushPendingSaveAsync();

        Assert.Equal("API key (optional)", vm.ApiKeyTitle);
        Assert.Equal("Not required for Ollama or LM Studio", vm.ApiKeyPlaceholder);
        Assert.False(vm.ShowApiKeyGetKeyLink);
        Assert.Equal("Optional for local servers", vm.ApiKeyStatusText);

        HttpConnectionTestResult? result = await vm.TestApiKeyConnectionAsync();
        Assert.NotNull(result);
        Assert.True(result!.Ok);
        Assert.Equal(string.Empty, testedKey);
        Assert.Equal("Local server reachable - 1 models", vm.ApiKeyStatusText);
        Assert.Equal(["llama3.2:latest"], vm.ModelPresets);

        Assert.True(vm.SaveApiKey(localToken));
        Assert.Equal(localToken, secrets.GetSecret(SecretKeys.LocalApiKey));
        Assert.True(vm.ClearApiKeyCommand.CanExecute(null));

        testedKey = null;
        await vm.TestApiKeyConnectionAsync();
        Assert.Equal(localToken, testedKey);

        vm.ClearApiKey();
        Assert.Null(secrets.GetSecret(SecretKeys.LocalApiKey));
        Assert.False(vm.ClearApiKeyCommand.CanExecute(null));
    }

    [Fact]
    public async Task Local_detect_and_test_flush_validated_draft_endpoint_without_using_saved_url()
    {
        const string savedUrl = "http://localhost:11434/v1";
        const string lmStudioUrl = "http://localhost:1234/v1";
        const string customUrl = "http://127.0.0.1:8080/v1";
        ConfigView initial = ConfigDefaultsCatalog.CreateDefaultView();
        initial.Llm.Provider = LlmProviderCatalog.Local;
        initial.Llm.Model = "ollama-model";
        initial.Llm.ApiBaseUrl = savedUrl;
        var configService = new FakeConfigService(initial);
        var discoveryUrls = new List<string>();
        var discovery = new FakeLlmModelDiscoveryService
        {
            Handler = (provider, _, _) =>
            {
                string url = configService.View.Llm.ApiBaseUrl;
                discoveryUrls.Add(url);
                string model = LocalEndpointModel(url);
                return Task.FromResult(SettingsHarness.CreateDiscoverySnapshot(provider, (model, model)));
            },
        };
        var testedUrls = new List<string>();
        using ToastService toasts = SettingsHarness.CreateToasts();
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            new FakeAudioDeviceService(SettingsHarness.CreateDevices()),
            secretStore: new InMemorySecretStore(),
            modelDiscovery: discovery,
            testHttpApiConnectionAsync: (provider, _, _) =>
            {
                string url = configService.View.Llm.ApiBaseUrl;
                testedUrls.Add(url);
                string model = LocalEndpointModel(url);
                return Task.FromResult(new HttpConnectionTestResult(
                    Ok: true,
                    Summary: "Local LLM reachable.",
                    Models: [new DiscoveredLlmModel(provider, model, model)]));
            },
            autoSaveDebounceDelay: TimeSpan.FromSeconds(30));
        await vm.EnsureLoadedAsync();
        discoveryUrls.Clear();
        testedUrls.Clear();

        vm.ApiBaseUrl = lmStudioUrl;
        Assert.Equal(savedUrl, configService.View.Llm.ApiBaseUrl);
        Assert.Empty(discoveryUrls);
        Assert.Empty(vm.ModelPresets);
        Assert.False(vm.IsRefreshingModels);

        await vm.RefreshModelsCommand.ExecuteAsync();
        Assert.Equal(lmStudioUrl, configService.View.Llm.ApiBaseUrl);
        Assert.Equal([lmStudioUrl], discoveryUrls);
        Assert.Equal(["lmstudio-model"], vm.ModelPresets);
        Assert.Equal("Local server reachable - 1 models", vm.ModelDiscoveryStatusText);
        Assert.False(vm.IsRefreshingModels);

        vm.ApiBaseUrl = customUrl;
        Assert.Empty(vm.ModelPresets);
        testedUrls.Clear();
        discoveryUrls.Clear();
        HttpConnectionTestResult? testResult = await vm.TestApiKeyConnectionAsync();
        Assert.NotNull(testResult);
        Assert.True(testResult!.Ok);
        Assert.Equal(customUrl, configService.View.Llm.ApiBaseUrl);
        Assert.Equal([customUrl], testedUrls);
        Assert.Empty(discoveryUrls);
        Assert.Equal(["custom-model"], vm.ModelPresets);
        Assert.Equal("Local server reachable - 1 models", vm.ApiKeyStatusText);
        Assert.Equal("Local server reachable - 1 models", vm.ModelDiscoveryStatusText);
        Assert.True(vm.ApiKeyStatusIsVerified);
        Assert.False(vm.IsTestingApiKey);

        discoveryUrls.Clear();
        testedUrls.Clear();
        vm.ApiBaseUrl = "https://api.openai.com/v1";
        Assert.True(vm.HasValidationErrors);
        Assert.Empty(vm.ModelPresets);
        HttpConnectionTestResult? invalidTest = await vm.TestApiKeyConnectionAsync();
        Assert.NotNull(invalidTest);
        Assert.False(invalidTest!.Ok);
        Assert.Equal(customUrl, configService.View.Llm.ApiBaseUrl);
        Assert.Empty(testedUrls);
        Assert.True(vm.ApiKeyStatusIsError);
        Assert.Contains("loopback", vm.ApiKeyStatusText, StringComparison.OrdinalIgnoreCase);
        Assert.False(vm.ApiKeyStatusIsVerified);
        await vm.RefreshModelsCommand.ExecuteAsync();
        Assert.Empty(discoveryUrls);
        Assert.False(vm.IsRefreshingModels);
        Assert.Equal(customUrl, configService.View.Llm.ApiBaseUrl);
        Assert.Empty(vm.ModelPresets);
        Assert.Contains("loopback", vm.ModelDiscoveryStatusText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Local_url_change_mid_detect_discards_stale_endpoint_models_and_resets_refreshing()
    {
        const string savedUrl = "http://localhost:11434/v1";
        const string nextUrl = "http://localhost:1234/v1";
        ConfigView initial = ConfigDefaultsCatalog.CreateDefaultView();
        initial.Llm.Provider = LlmProviderCatalog.Local;
        initial.Llm.Model = "ollama-model";
        initial.Llm.ApiBaseUrl = savedUrl;
        var configService = new FakeConfigService(initial);
        var pendingGate = new TaskCompletionSource<LlmModelDiscoverySnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var discovery = new FakeLlmModelDiscoveryService
        {
            Handler = (provider, _, _) =>
            {
                string url = configService.View.Llm.ApiBaseUrl;
                if (calls++ == 0)
                {
                    string initialModel = LocalEndpointModel(url);
                    return Task.FromResult(SettingsHarness.CreateDiscoverySnapshot(
                        provider,
                        (initialModel, initialModel)));
                }

                if (url == savedUrl)
                {
                    return pendingGate.Task;
                }

                string model = LocalEndpointModel(url);
                return Task.FromResult(SettingsHarness.CreateDiscoverySnapshot(provider, (model, model)));
            },
        };
        using ToastService toasts = SettingsHarness.CreateToasts();
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            new FakeAudioDeviceService(SettingsHarness.CreateDevices()),
            modelDiscovery: discovery,
            autoSaveDebounceDelay: TimeSpan.FromSeconds(30));
        await vm.EnsureLoadedAsync();
        Assert.Equal(["ollama-model"], vm.ModelPresets);
        Assert.False(vm.IsRefreshingModels);

        Task pendingDetect = vm.RefreshModelsCommand.ExecuteAsync();
        Assert.True(vm.IsRefreshingModels);
        Assert.False(pendingDetect.IsCompleted);

        vm.ApiBaseUrl = nextUrl;
        Assert.False(vm.IsRefreshingModels);
        Assert.Empty(vm.ModelPresets);
        Assert.DoesNotContain("Checking local server", vm.ModelDiscoveryStatusText, StringComparison.Ordinal);

        pendingGate.SetResult(SettingsHarness.CreateDiscoverySnapshot(
            LlmProviderCatalog.Local,
            ("stale-ollama-model", "Stale Ollama Model")));
        await pendingDetect;

        Assert.False(vm.IsRefreshingModels);
        Assert.Empty(vm.ModelPresets);
        Assert.DoesNotContain("stale-ollama-model", vm.ModelPresets);
        Assert.DoesNotContain("reachable", vm.ModelDiscoveryStatusText, StringComparison.OrdinalIgnoreCase);

        await vm.RefreshModelsCommand.ExecuteAsync();
        Assert.Equal(nextUrl, configService.View.Llm.ApiBaseUrl);
        Assert.Equal(["lmstudio-model"], vm.ModelPresets);
        Assert.Contains("Local server reachable", vm.ModelDiscoveryStatusText, StringComparison.Ordinal);
        Assert.False(vm.IsRefreshingModels);
    }

    [Fact]
    public async Task Local_url_change_mid_test_discards_stale_verified_status_and_models()
    {
        const string savedUrl = "http://localhost:11434/v1";
        const string nextUrl = "http://localhost:1234/v1";
        ConfigView initial = ConfigDefaultsCatalog.CreateDefaultView();
        initial.Llm.Provider = LlmProviderCatalog.Local;
        initial.Llm.Model = "ollama-model";
        initial.Llm.ApiBaseUrl = savedUrl;
        var configService = new FakeConfigService(initial);
        var discovery = new FakeLlmModelDiscoveryService
        {
            Handler = (provider, _, _) =>
            {
                string model = LocalEndpointModel(configService.View.Llm.ApiBaseUrl);
                return Task.FromResult(SettingsHarness.CreateDiscoverySnapshot(provider, (model, model)));
            },
        };
        var staleTestGate = new TaskCompletionSource<HttpConnectionTestResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        bool staleGateUsed = false;
        using ToastService toasts = SettingsHarness.CreateToasts();
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            new FakeAudioDeviceService(SettingsHarness.CreateDevices()),
            secretStore: new InMemorySecretStore(),
            modelDiscovery: discovery,
            testHttpApiConnectionAsync: (provider, _, _) =>
            {
                string url = configService.View.Llm.ApiBaseUrl;
                if (url == savedUrl && !staleGateUsed)
                {
                    staleGateUsed = true;
                    return staleTestGate.Task;
                }

                string model = LocalEndpointModel(url);
                return Task.FromResult(new HttpConnectionTestResult(
                    Ok: true,
                    Summary: "Local LLM reachable.",
                    Models: [new DiscoveredLlmModel(provider, model, model)]));
            },
            autoSaveDebounceDelay: TimeSpan.FromSeconds(30));
        await vm.EnsureLoadedAsync();
        Assert.Equal(["ollama-model"], vm.ModelPresets);

        Task<HttpConnectionTestResult?> pending = vm.TestApiKeyConnectionAsync();
        Assert.False(pending.IsCompleted);
        Assert.True(vm.IsTestingApiKey);
        Assert.Equal("Testing connection...", vm.ApiKeyStatusText);

        vm.ApiBaseUrl = nextUrl;
        Assert.False(vm.IsTestingApiKey);
        Assert.False(vm.ApiKeyStatusIsVerified);
        Assert.DoesNotContain("reachable", vm.ApiKeyStatusText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Verified", vm.ApiKeyStatusText, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(vm.ModelPresets);

        staleTestGate.SetResult(new HttpConnectionTestResult(
            Ok: true,
            Summary: "Local LLM reachable.",
            Models: [new DiscoveredLlmModel("local", "stale-endpoint-model", "Stale Endpoint Model")]));
        HttpConnectionTestResult? staleResult = await pending;
        Assert.NotNull(staleResult);
        Assert.False(vm.IsTestingApiKey);
        Assert.False(vm.ApiKeyStatusIsVerified);
        Assert.DoesNotContain("reachable", vm.ApiKeyStatusText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Verified", vm.ApiKeyStatusText, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(vm.ModelPresets);
        Assert.DoesNotContain("stale-endpoint-model", vm.ModelPresets);

        HttpConnectionTestResult? nextResult = await vm.TestApiKeyConnectionAsync();
        Assert.NotNull(nextResult);
        Assert.True(nextResult!.Ok);
        Assert.Equal(nextUrl, configService.View.Llm.ApiBaseUrl);
        Assert.Equal(["lmstudio-model"], vm.ModelPresets);
        Assert.Equal("Local server reachable - 1 models", vm.ApiKeyStatusText);
        Assert.True(vm.ApiKeyStatusIsVerified);
        Assert.False(vm.IsTestingApiKey);
    }

    [Fact]
    public async Task Local_same_endpoint_test_failure_zero_models_and_exception_clear_stale_reachable_state()
    {
        const string localUrl = "http://localhost:11434/v1";
        ConfigView initial = ConfigDefaultsCatalog.CreateDefaultView();
        initial.Llm.Provider = LlmProviderCatalog.Local;
        initial.Llm.Model = "ollama-model";
        initial.Llm.ApiBaseUrl = localUrl;
        var configService = new FakeConfigService(initial);
        var discovery = new FakeLlmModelDiscoveryService
        {
            Handler = (provider, _, _) => Task.FromResult(SettingsHarness.CreateDiscoverySnapshot(
                provider,
                ("ollama-model", "Ollama Model"))),
        };
        HttpConnectionTestResult nextResult = new(
            Ok: true,
            Summary: "Local LLM reachable.",
            Models:
            [
                new DiscoveredLlmModel("local", "model-a", "Model A"),
                new DiscoveredLlmModel("local", "model-b", "Model B"),
            ]);
        bool throwNext = false;
        using ToastService toasts = SettingsHarness.CreateToasts();
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            new FakeAudioDeviceService(SettingsHarness.CreateDevices()),
            secretStore: new InMemorySecretStore(),
            modelDiscovery: discovery,
            testHttpApiConnectionAsync: (_, _, _) =>
            {
                if (throwNext)
                {
                    throw new InvalidOperationException("boom");
                }

                return Task.FromResult(nextResult);
            },
            autoSaveDebounceDelay: TimeSpan.Zero);
        await vm.EnsureLoadedAsync();
        Assert.Equal(["ollama-model"], vm.ModelPresets);
        Assert.Contains("Local server reachable", vm.ModelDiscoveryStatusText, StringComparison.Ordinal);

        await vm.TestApiKeyConnectionAsync();
        Assert.Equal(["model-a", "model-b"], vm.ModelPresets);
        Assert.Equal("Local server reachable - 2 models", vm.ModelDiscoveryStatusText);

        nextResult = new HttpConnectionTestResult(
            Ok: false,
            Summary: "Couldn't reach Local LLM. Check your connection and try again.",
            Models: [],
            ErrorCode: HttpLlmErrorCodes.Network);
        await vm.TestApiKeyConnectionAsync();
        Assert.True(vm.ApiKeyStatusIsError);
        Assert.Empty(vm.ModelPresets);
        Assert.False(vm.IsRefreshingModels);
        Assert.DoesNotContain("Local server reachable", vm.ModelDiscoveryStatusText, StringComparison.Ordinal);
        Assert.DoesNotContain("2 models", vm.ModelDiscoveryStatusText, StringComparison.Ordinal);
        Assert.Contains("Start Ollama or LM Studio", vm.ModelDiscoveryStatusText, StringComparison.Ordinal);

        nextResult = new HttpConnectionTestResult(
            Ok: true,
            Summary: "Local LLM reachable.",
            Models: [new DiscoveredLlmModel("local", "model-a", "Model A")]);
        await vm.TestApiKeyConnectionAsync();
        Assert.Equal(["model-a"], vm.ModelPresets);
        Assert.Equal("Local server reachable - 1 models", vm.ModelDiscoveryStatusText);

        nextResult = new HttpConnectionTestResult(
            Ok: true,
            Summary: "Local LLM reachable.",
            Models: []);
        await vm.TestApiKeyConnectionAsync();
        Assert.Equal("Local server reachable - 0 models", vm.ApiKeyStatusText);
        Assert.Empty(vm.ModelPresets);
        Assert.False(vm.IsRefreshingModels);
        Assert.DoesNotContain("Local server reachable", vm.ModelDiscoveryStatusText, StringComparison.Ordinal);
        Assert.Contains("No local models", vm.ModelDiscoveryStatusText, StringComparison.Ordinal);

        nextResult = new HttpConnectionTestResult(
            Ok: true,
            Summary: "Local LLM reachable.",
            Models: [new DiscoveredLlmModel("local", "model-a", "Model A")]);
        await vm.TestApiKeyConnectionAsync();
        Assert.Equal(["model-a"], vm.ModelPresets);

        throwNext = true;
        await vm.TestApiKeyConnectionAsync();
        Assert.True(vm.ApiKeyStatusIsError);
        Assert.Empty(vm.ModelPresets);
        Assert.False(vm.IsRefreshingModels);
        Assert.DoesNotContain("Local server reachable", vm.ModelDiscoveryStatusText, StringComparison.Ordinal);
        Assert.Contains("Local server problem", vm.ModelDiscoveryStatusText, StringComparison.Ordinal);
        Assert.Contains("boom", vm.ModelDiscoveryStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reset_ai_model_mid_detect_resets_refreshing_state_and_discards_stale_local_result()
    {
        const string localUrl = "http://localhost:11434/v1";
        ConfigView initial = ConfigDefaultsCatalog.CreateDefaultView();
        initial.Llm.Provider = LlmProviderCatalog.Local;
        initial.Llm.Model = "ollama-model";
        initial.Llm.ApiBaseUrl = localUrl;
        var configService = new FakeConfigService(initial);
        var pendingGate = new TaskCompletionSource<LlmModelDiscoverySnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var discovery = new FakeLlmModelDiscoveryService
        {
            Handler = (provider, _, _) =>
            {
                if (provider == LlmProviderCatalog.Local && calls++ == 0)
                {
                    return Task.FromResult(SettingsHarness.CreateDiscoverySnapshot(
                        provider,
                        ("ollama-model", "Ollama Model")));
                }

                return pendingGate.Task;
            },
        };
        using ToastService toasts = SettingsHarness.CreateToasts();
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            new FakeAudioDeviceService(SettingsHarness.CreateDevices()),
            modelDiscovery: discovery,
            autoSaveDebounceDelay: TimeSpan.Zero);
        await vm.EnsureLoadedAsync();
        Assert.Equal(["ollama-model"], vm.ModelPresets);

        Task pendingDetect = vm.RefreshModelsCommand.ExecuteAsync();
        Assert.True(vm.IsRefreshingModels);
        Assert.False(pendingDetect.IsCompleted);

        var resetCommand = Assert.IsType<AsyncRelayCommand>(vm.ResetAiAndModelCommand);
        await resetCommand.ExecuteAsync();
        Assert.False(vm.IsRefreshingModels);
        Assert.DoesNotContain("Refreshing", vm.ModelDiscoveryStatusText, StringComparison.Ordinal);
        Assert.DoesNotContain("Checking local server", vm.ModelDiscoveryStatusText, StringComparison.Ordinal);
        Assert.Equal(LlmProviderCatalog.Agy, configService.View.Llm.Provider);

        pendingGate.SetResult(SettingsHarness.CreateDiscoverySnapshot(
            LlmProviderCatalog.Local,
            ("stale-local-model", "Stale Local Model")));
        await pendingDetect;

        Assert.False(vm.IsRefreshingModels);
        Assert.DoesNotContain("Refreshing", vm.ModelDiscoveryStatusText, StringComparison.Ordinal);
        Assert.DoesNotContain("Checking local server", vm.ModelDiscoveryStatusText, StringComparison.Ordinal);
        Assert.DoesNotContain("stale-local-model", vm.ModelPresets);
        Assert.Equal(LlmProviderCatalog.Agy, configService.View.Llm.Provider);
    }

    [Fact]
    public async Task Switching_from_cli_mid_refresh_to_remote_provider_resets_refreshing_state()
    {
        ConfigView initial = ConfigDefaultsCatalog.CreateDefaultView();
        initial.Llm.Provider = LlmProviderCatalog.Claude;
        initial.Llm.Model = "sonnet";
        var configService = new FakeConfigService(initial);
        var pendingGate = new TaskCompletionSource<LlmModelDiscoverySnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var discovery = new FakeLlmModelDiscoveryService
        {
            Handler = (provider, _, _) =>
            {
                if (provider == LlmProviderCatalog.Claude && calls++ == 0)
                {
                    return Task.FromResult(SettingsHarness.CreateDiscoverySnapshot(
                        provider,
                        ("sonnet-live", "Sonnet Live")));
                }

                return pendingGate.Task;
            },
        };
        using ToastService toasts = SettingsHarness.CreateToasts();
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            new FakeAudioDeviceService(SettingsHarness.CreateDevices()),
            modelDiscovery: discovery,
            autoSaveDebounceDelay: TimeSpan.Zero);
        await vm.EnsureLoadedAsync();
        Assert.Equal(["sonnet-live"], vm.ModelPresets);
        Assert.False(vm.IsRefreshingModels);

        Task pendingRefresh = vm.RefreshModelsCommand.ExecuteAsync();
        Assert.True(vm.IsRefreshingModels);
        Assert.False(pendingRefresh.IsCompleted);

        vm.Provider = LlmProviderCatalog.OpenAi;
        Assert.False(vm.IsRefreshingModels);
        Assert.DoesNotContain("Refreshing", vm.ModelDiscoveryStatusText, StringComparison.Ordinal);
        await vm.FlushPendingSaveAsync();
        Assert.False(vm.IsRefreshingModels);
        Assert.Equal(LlmProviderCatalog.OpenAi, configService.View.Llm.Provider);

        pendingGate.SetResult(SettingsHarness.CreateDiscoverySnapshot(
            LlmProviderCatalog.Claude,
            ("stale-sonnet", "Stale Sonnet")));
        await pendingRefresh;

        Assert.False(vm.IsRefreshingModels);
        Assert.DoesNotContain("Refreshing", vm.ModelDiscoveryStatusText, StringComparison.Ordinal);
        Assert.DoesNotContain("stale-sonnet", vm.ModelPresets);
    }

    [Theory]
    [InlineData(LlmProviderCatalog.Gemini)]
    [InlineData(LlmProviderCatalog.OpenAi)]
    [InlineData(LlmProviderCatalog.OpenRouter)]
    public async Task Switching_from_local_mid_detect_to_remote_provider_resets_refreshing_state(
        string nextProvider)
    {
        const string localUrl = "http://localhost:11434/v1";
        ConfigView initial = ConfigDefaultsCatalog.CreateDefaultView();
        initial.Llm.Provider = LlmProviderCatalog.Local;
        initial.Llm.Model = "ollama-model";
        initial.Llm.ApiBaseUrl = localUrl;
        var configService = new FakeConfigService(initial);
        var pendingGate = new TaskCompletionSource<LlmModelDiscoverySnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var discovery = new FakeLlmModelDiscoveryService
        {
            Handler = (provider, _, _) =>
            {
                if (provider == LlmProviderCatalog.Local && calls++ == 0)
                {
                    return Task.FromResult(SettingsHarness.CreateDiscoverySnapshot(
                        provider,
                        ("ollama-model", "Ollama Model")));
                }

                return pendingGate.Task;
            },
        };
        using ToastService toasts = SettingsHarness.CreateToasts();
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            new FakeAudioDeviceService(SettingsHarness.CreateDevices()),
            modelDiscovery: discovery,
            autoSaveDebounceDelay: TimeSpan.Zero);
        await vm.EnsureLoadedAsync();
        Assert.Equal(["ollama-model"], vm.ModelPresets);
        Assert.False(vm.IsRefreshingModels);

        Task pendingDetect = vm.RefreshModelsCommand.ExecuteAsync();
        Assert.True(vm.IsRefreshingModels);
        Assert.False(pendingDetect.IsCompleted);

        vm.Provider = nextProvider;
        Assert.False(vm.IsRefreshingModels);
        Assert.DoesNotContain("Refreshing", vm.ModelDiscoveryStatusText, StringComparison.Ordinal);
        Assert.DoesNotContain("Checking local server", vm.ModelDiscoveryStatusText, StringComparison.Ordinal);

        await vm.FlushPendingSaveAsync();
        Assert.False(vm.IsRefreshingModels);
        Assert.Equal(nextProvider, configService.View.Llm.Provider);

        pendingGate.SetResult(SettingsHarness.CreateDiscoverySnapshot(
            LlmProviderCatalog.Local,
            ("stale-ollama-model", "Stale Ollama Model")));
        await pendingDetect;

        Assert.False(vm.IsRefreshingModels);
        Assert.DoesNotContain("Refreshing", vm.ModelDiscoveryStatusText, StringComparison.Ordinal);
        Assert.DoesNotContain("Checking local server", vm.ModelDiscoveryStatusText, StringComparison.Ordinal);
        Assert.DoesNotContain("stale-ollama-model", vm.ModelPresets);
    }

    [Fact]
    public async Task Local_switch_waits_for_saved_patch_before_discovering_new_endpoint()
    {
        const string remoteBase = "https://proxy.example.com/v1";
        const string localUrl = "http://localhost:11434/v1";
        ConfigView initial = ConfigDefaultsCatalog.CreateDefaultView();
        initial.Llm.Provider = LlmProviderCatalog.OpenAi;
        initial.Llm.Model = LlmProviderCatalog.OpenAiDefaultModel;
        initial.Llm.ApiBaseUrl = remoteBase;
        var configService = new FakeConfigService(initial);
        var patchGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        configService.PatchHandler = async patch =>
        {
            await patchGate.Task.ConfigureAwait(false);
            FakeConfigService.ApplyPatch(configService.View, patch);
            return new ConfigPatchResult
            {
                Config = configService.View,
                RestartRequired = [],
            };
        };
        var discoveryUrls = new List<string>();
        var discovery = new FakeLlmModelDiscoveryService
        {
            Handler = (provider, _, _) =>
            {
                string url = configService.View.Llm.ApiBaseUrl;
                discoveryUrls.Add(url);
                return Task.FromResult(SettingsHarness.CreateDiscoverySnapshot(
                    provider,
                    ("local-after-save", "Local After Save")));
            },
        };
        using ToastService toasts = SettingsHarness.CreateToasts();
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            new FakeAudioDeviceService(SettingsHarness.CreateDevices()),
            modelDiscovery: discovery,
            autoSaveDebounceDelay: TimeSpan.Zero);
        await vm.EnsureLoadedAsync();
        discoveryUrls.Clear();

        vm.Provider = LlmProviderCatalog.Local;
        Assert.Equal(LlmProviderCatalog.OpenAi, configService.View.Llm.Provider);
        Assert.Empty(discoveryUrls);
        Assert.False(vm.IsRefreshingModels);

        patchGate.SetResult();
        await WaitUntilAsync(() =>
            configService.View.Llm.Provider == LlmProviderCatalog.Local
            && discoveryUrls.Count > 0
            && !vm.IsRefreshingModels
            && vm.ModelPresets.Count > 0);

        Assert.Equal(localUrl, configService.View.Llm.ApiBaseUrl);
        Assert.Equal([localUrl], discoveryUrls);
        Assert.Equal(["local-after-save"], vm.ModelPresets);
        Assert.Contains("Local server reachable", vm.ModelDiscoveryStatusText, StringComparison.Ordinal);
        Assert.False(vm.IsRefreshingModels);
    }

    [Fact]
    public void SettingsView_local_server_renders_cleanly_in_both_themes_at_560_760_and_1280()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                string? exportDir = Environment.GetEnvironmentVariable("BACKSEAT_EXPORT_BACK50_PNGS");
                var secrets = new InMemorySecretStore();
                var discovery = new FakeLlmModelDiscoveryService
                {
                    Handler = (provider, _, _) => Task.FromResult(SettingsHarness.CreateDiscoverySnapshot(
                        provider,
                        ("llama3.2:latest", "Llama 3.2"),
                        ("qwen2.5vl:7b", "Qwen 2.5 VL 7B"),
                        ("llava:latest", "LLaVA"))),
                };
                using ToastService toasts = SettingsHarness.CreateToasts();
                var configService = new FakeConfigService(ConfigDefaultsCatalog.CreateDefaultView());
                var deviceService = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
                using var vm = new SettingsViewModel(
                    new ImmediateUiDispatcher(),
                    toasts,
                    configService,
                    deviceService,
                    secretStore: secrets,
                    modelDiscovery: discovery,
                    testHttpApiConnectionAsync: (provider, _, _) => Task.FromResult(new HttpConnectionTestResult(
                        true,
                        "Local LLM reachable. 3 models available.",
                        [
                            new DiscoveredLlmModel(provider, "llama3.2:latest", "Llama 3.2"),
                            new DiscoveredLlmModel(provider, "qwen2.5vl:7b", "Qwen 2.5 VL 7B"),
                            new DiscoveredLlmModel(provider, "llava:latest", "LLaVA"),
                        ])),
                    autoSaveDebounceDelay: TimeSpan.Zero);
                vm.EnsureLoadedAsync().GetAwaiter().GetResult();
                vm.Update(SettingsHarness.CreateSnapshot());
                vm.OpenSection(SettingsSection.AiAndModel);
                vm.Provider = LlmProviderCatalog.Local;
                vm.FlushPendingSaveAsync().GetAwaiter().GetResult();
                vm.TestApiKeyConnectionAsync().GetAwaiter().GetResult();
                var view = new SettingsView { DataContext = vm };
                var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                string? previousTheme = ThemePaletteService.CurrentThemeKey;
                try
                {
                    foreach (string theme in new[] { ThemeCatalog.CarbonCobalt, ThemeCatalog.ObsidianAzure })
                    {
                        ThemePaletteService.ApplyTheme(theme, Application.Current!.Resources);
                        foreach (int width in new[] { 560, 760, 1280 })
                        {
                            byte[] png = VisualFixture.RenderPng(view, width, 800);
                            Assert.True(png.Length > 200, $"{theme}@{width}: rendered PNG was unexpectedly tiny.");
                            if (!string.IsNullOrWhiteSpace(exportDir))
                            {
                                Directory.CreateDirectory(exportDir);
                                File.WriteAllBytes(
                                    Path.Combine(exportDir, $"settings-local-{theme}-{width}.png"),
                                    png);
                            }

                            Assert.True(
                                scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                                $"{theme}@{width}: extent {scroll.ExtentWidth} > viewport {scroll.ViewportWidth}.");
                            AssertNoHorizontalClipping(view, width, $"{theme}@{width}");
                            AssertNoEmDash(view);

                            string visible = CollectVisibleText(view);
                            Assert.Contains("Local server", visible, StringComparison.Ordinal);
                            Assert.Contains("Server preset", visible, StringComparison.Ordinal);
                            Assert.Contains("Server URL", visible, StringComparison.Ordinal);
                            Assert.Contains("API key (optional)", visible, StringComparison.Ordinal);
                            Assert.Contains("Detect models", visible, StringComparison.Ordinal);
                            Assert.Contains(LlmModelCatalog.LocalVisionCaption, visible, StringComparison.Ordinal);
                            Assert.DoesNotContain("ChatGPT sign-in", visible, StringComparison.Ordinal);
                            Assert.DoesNotContain("Google Search grounding", visible, StringComparison.Ordinal);
                            Assert.DoesNotContain("Oh My Pi", visible, StringComparison.Ordinal);
                            Assert.DoesNotContain("(omp)", visible, StringComparison.Ordinal);
                            Assert.DoesNotContain("Apache", visible, StringComparison.OrdinalIgnoreCase);
                            Assert.DoesNotContain("MIT", visible, StringComparison.Ordinal);
                        }
                    }
                }
                finally
                {
                    ThemePaletteService.ApplyTheme(previousTheme, Application.Current!.Resources);
                }

                // Local optional API key row: label, placeholder, hidden Get a key link, empty-key test works.
                Assert.Equal(
                    Visibility.Collapsed,
                    Assert.IsType<Button>(view.FindName("GetApiKeyLinkButton")).Visibility);
                var apiKeyPlaceholder = FindVisualChildren<TextBlock>(view)
                    .Single(block => AutomationProperties.GetAutomationId(block) == "SettingsApiKeyPlaceholder");
                Assert.Equal(Visibility.Visible, apiKeyPlaceholder.Visibility);
                Assert.Equal("Not required for Ollama or LM Studio", apiKeyPlaceholder.Text);
                var presetCombo = FindVisualChildren<ComboBox>(view)
                    .Single(combo => AutomationProperties.GetName(combo) == "Local server preset");
                Assert.Equal("ollama", presetCombo.SelectedValue);
                Assert.Equal(3, presetCombo.Items.Count);
                var detectButton = FindVisualChildren<Button>(view)
                    .Single(button => AutomationProperties.GetAutomationId(button) == "SettingsRefreshModelsButton");
                Assert.Equal("Detect models", detectButton.Content);
                Assert.Equal("Detect models", AutomationProperties.GetName(detectButton));

                // Invalid server URL surfaces the validation error in the visible form.
                vm.ApiBaseUrl = "https://api.openai.com/v1";
                byte[] invalidPng = VisualFixture.RenderPng(view, 1280, 800);
                Assert.NotEmpty(invalidPng);
                invalidPng = VisualFixture.RenderPng(view, 560, 800);
                Assert.NotEmpty(invalidPng);
                var urlRow = Assert.IsType<SettingRowControl>(view.FindName("LocalServerUrlRow"));
                Assert.NotNull(urlRow.Error);
                Assert.Contains("loopback", urlRow.Error, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("llm.api_base_url", urlRow.Error!, StringComparison.Ordinal);
                AssertNoHorizontalClipping(view, 560, "invalid@560");
            });
        });
    }

    [Fact]
    public void SettingsView_server_url_fills_row_and_detect_uses_secondary_style_with_results()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                string? exportDir = Environment.GetEnvironmentVariable("BACKSEAT_EXPORT_BACK60_PNGS");
                var discovery = new FakeLlmModelDiscoveryService
                {
                    Handler = (provider, _, _) => Task.FromResult(SettingsHarness.CreateDiscoverySnapshot(
                        provider,
                        ("llama3.2:latest", "Llama 3.2"),
                        ("qwen2.5vl:7b", "Qwen 2.5 VL 7B"))),
                };
                using ToastService toasts = SettingsHarness.CreateToasts();
                var configService = new FakeConfigService(ConfigDefaultsCatalog.CreateDefaultView());
                var deviceService = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
                using var vm = new SettingsViewModel(
                    new ImmediateUiDispatcher(),
                    toasts,
                    configService,
                    deviceService,
                    secretStore: new InMemorySecretStore(),
                    modelDiscovery: discovery,
                    autoSaveDebounceDelay: TimeSpan.Zero);
                vm.EnsureLoadedAsync().GetAwaiter().GetResult();
                vm.Update(SettingsHarness.CreateSnapshot());
                vm.OpenSection(SettingsSection.AiAndModel);
                vm.Provider = LlmProviderCatalog.Local;
                vm.FlushPendingSaveAsync().GetAwaiter().GetResult();
                Assert.True(vm.ModelRefreshButtonUsesSecondaryStyle);

                var view = new SettingsView { DataContext = vm };
                var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                string? previousTheme = ThemePaletteService.CurrentThemeKey;
                try
                {
                    foreach (string theme in new[] { ThemeCatalog.CarbonCobalt, ThemeCatalog.ObsidianAzure })
                    {
                        ThemePaletteService.ApplyTheme(theme, Application.Current!.Resources);
                        foreach ((int width, int height) in new[] { (560, 560), (1280, 800) })
                        {
                            VisualFixture.RenderPng(view, width, height);
                            var localGroup = Assert.IsType<StackPanel>(view.FindName("LocalServerGroup"));
                            double groupTop = localGroup
                                .TransformToAncestor(scroll)
                                .Transform(new Point(0, 0)).Y + scroll.VerticalOffset;
                            scroll.ScrollToVerticalOffset(Math.Max(0, groupTop - 8));
                            scroll.UpdateLayout();

                            byte[] png = VisualFixture.RenderPng(view, width, height);
                            Assert.True(png.Length > 200);
                            if (!string.IsNullOrWhiteSpace(exportDir))
                            {
                                Directory.CreateDirectory(exportDir);
                                File.WriteAllBytes(
                                    Path.Combine(exportDir, $"settings-local-url-{theme}-{width}x{height}.png"),
                                    png);
                            }

                            Assert.True(
                                scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                                $"{theme}@{width}x{height}: extent {scroll.ExtentWidth} > viewport {scroll.ViewportWidth}.");
                            AssertNoHorizontalClipping(view, width, $"{theme}@{width}x{height}");
                            AssertNoEmDash(view);

                            string visible = CollectVisibleText(view);
                            Assert.Contains("Local server", visible, StringComparison.Ordinal);
                            Assert.Contains("Server URL", visible, StringComparison.Ordinal);
                            Assert.Contains("Detect models", visible, StringComparison.Ordinal);
                            Assert.Contains(
                                "Local server on this PC. No key needed for Ollama or LM Studio; add one only if your server requires a token.",
                                visible,
                                StringComparison.Ordinal);
                            Assert.DoesNotContain("No API key required", visible, StringComparison.Ordinal);

                            var urlRow = Assert.IsType<SettingRowControl>(view.FindName("LocalServerUrlRow"));
                            Assert.True(urlRow.StretchRowContent);
                            TextBox urlBox = FindVisualChildren<TextBox>(urlRow)
                                .Single(box => AutomationProperties.GetAutomationId(box) == "SettingsLocalServerUrlTextBox");
                            Assert.True(
                                urlBox.ActualWidth >= urlRow.ActualWidth - 2.0,
                                $"{theme}@{width}x{height}: Server URL box {urlBox.ActualWidth:F1} did not fill row {urlRow.ActualWidth:F1}.");
                            Assert.True(urlBox.ActualWidth >= (width <= 560 ? 300.0 : 500.0));

                            Button detectButton = FindVisualChildren<Button>(view)
                                .Single(button => AutomationProperties.GetAutomationId(button) == "SettingsRefreshModelsButton");
                            Assert.Equal("Detect models", detectButton.Content);
                            Assert.Same(
                                Application.Current!.FindResource("SecondaryButtonStyle"),
                                detectButton.Style);
                        }
                    }

                    // A failed later discovery reverts Detect models to its initial pill style.
                    discovery.Handler = (provider, _, _) => Task.FromResult(new LlmModelDiscoverySnapshot(
                        provider,
                        [],
                        DateTimeOffset.UtcNow,
                        FromCache: false,
                        Stale: false,
                        Error: "Local server not reachable."));
                    vm.RefreshModelsCommand.ExecuteAsync().GetAwaiter().GetResult();
                    view.UpdateLayout();
                    Assert.False(vm.ModelRefreshButtonUsesSecondaryStyle);
                    Button revertedDetectButton = FindVisualChildren<Button>(view)
                        .Single(button => AutomationProperties.GetAutomationId(button) == "SettingsRefreshModelsButton");
                    Assert.Same(
                        Application.Current!.FindResource("PillButtonStyle"),
                        revertedDetectButton.Style);
                    Assert.Equal(1.0, revertedDetectButton.Opacity);
                }
                finally
                {
                    ThemePaletteService.ApplyTheme(previousTheme, Application.Current!.Resources);
                }
            });
        });
    }

    [Fact]
    public void SettingsView_codex_and_gemini_and_MainWindow_onboarding_render_cleanly_at_wide_and_compact()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                var fakeCodex = new FakeSettingsCodexRuntime
                {
                    SignedIn = true,
                };
                var secrets = new InMemorySecretStore();
                using ToastService toasts = SettingsHarness.CreateToasts();
                var configService = new FakeConfigService(ConfigDefaultsCatalog.CreateDefaultView());
                var deviceService = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
                using var vm = new SettingsViewModel(
                    new ImmediateUiDispatcher(),
                    toasts,
                    configService,
                    deviceService,
                    codexRuntime: fakeCodex,
                    secretStore: secrets,
                    testHttpApiConnectionAsync: (_, _, _) => Task.FromResult(new HttpConnectionTestResult(
                        Ok: true,
                        Summary: "OK",
                        Models: [new DiscoveredLlmModel("gemini", "gemini-2.5-flash", "Gemini 2.5 Flash")])),
                    openOnboardingWizard: () => { },
                    autoSaveDebounceDelay: TimeSpan.Zero);
                vm.EnsureLoadedAsync().GetAwaiter().GetResult();
                vm.Update(SettingsHarness.CreateSnapshot());
                vm.OpenSection(SettingsSection.AiAndModel);

                var view = new SettingsView { DataContext = vm };

                // 1. Codex state at 1280x800 and 560x800
                vm.Provider = LlmProviderCatalog.Codex;
                vm.RefreshCodexStatusAsync().GetAwaiter().GetResult();
                AssertSettingsStateClean(view, "codex", ["SettingsCodexSignInButton", "SettingsRunSetupWizardButton", "ResetAiModelDefaultsButton"]);

                fakeCodex.SignedIn = false;
                vm.RefreshCodexStatusAsync().GetAwaiter().GetResult();
                Assert.True(vm.ShowCodexUseDeviceCode);
                AssertSettingsStateClean(
                    view,
                    "codex_signed_out",
                    [
                        "SettingsCodexSignInButton",
                        "SettingsCodexUseDeviceCodeButton",
                        "SettingsRunSetupWizardButton",
                        "ResetAiModelDefaultsButton",
                    ]);

                fakeCodex.DeviceCodeLine = "Visit https://auth.openai.com/codex/device and enter code WXYZ-4829";
                fakeCodex.DeviceGate = new TaskCompletionSource<CodexLoginResult>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                Task deviceTask = vm.CodexUseDeviceCodeAsync();
                Assert.True(vm.CodexIsBusy);
                AssertSettingsStateClean(
                    view,
                    "codex_device_code",
                    [
                        "SettingsCodexSignInButton",
                        "SettingsCodexCancelAuthButton",
                        "SettingsCodexCopyDeviceCodeButton",
                        "SettingsRunSetupWizardButton",
                        "ResetAiModelDefaultsButton",
                    ]);
                vm.CodexCancelAuthCommand.Execute(null);
                deviceTask.GetAwaiter().GetResult();
                Assert.False(vm.CodexIsBusy);
                Assert.False(vm.ShowCodexDeviceCodePanel);

                // 2. Gemini state at 1280x800 and 560x800
                vm.Provider = LlmProviderCatalog.Gemini;
                vm.SaveApiKey("AIzaSyFakeKeyForVisualTest1234567890");
                vm.GeminiSearchGrounding = true;
                AssertSettingsStateClean(view, "gemini", ["SettingsSaveApiKeyButton", "SettingsTestApiKeyButton", "SettingsClearApiKeyButton", "SettingsGeminiSearchGroundingToggle", "SettingsRunSetupWizardButton", "ResetAiModelDefaultsButton"]);

                // 3. MainWindow with OnboardingView overlay open at 1280x800 and 560x800
                using var shellHarness = CreateShellHarness();
                using var onboarding = new OnboardingViewModel(codexRuntime: fakeCodex, secretStore: secrets);
                shellHarness.Shell.ShowOnboarding(onboarding);
                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    var window = new MainWindow(shellHarness.Shell);
                    byte[] png = VisualFixture.RenderPng(window, width, height);
                    Assert.NotEmpty(png);
                    var overlayHost = Assert.IsType<Grid>(window.FindName("OnboardingOverlayHost"));
                    Assert.Equal(Visibility.Visible, overlayHost.Visibility);
                    var overlay = Assert.IsType<OnboardingView>(window.FindName("OnboardingOverlay"));
                    double contentWidth = ((FrameworkElement)window.Content).ActualWidth;
                    Assert.True(overlay.ActualWidth >= contentWidth - 1, $"Overlay width {overlay.ActualWidth} vs content width {contentWidth} at {width}");
                    AssertNoEmDash(overlay);
                }
            });
        });
    }

    private static void AssertSettingsStateClean(SettingsView view, string stateName, string[] buttonNames)
    {
        var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
        var header = Assert.IsType<TextBlock>(view.FindName("AiProviderGroupHeader"));
        Assert.Equal("AI provider", header.Text);

        foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
        {
            byte[] png = VisualFixture.RenderPng(view, width, height);
            Assert.NotEmpty(png);
            Assert.True(
                scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                $"{stateName} at {width}: extent {scroll.ExtentWidth} > viewport {scroll.ViewportWidth}.");

            foreach (string name in buttonNames)
            {
                FrameworkElement? control = view.FindName(name) as FrameworkElement
                    ?? FindVisualChildren<FrameworkElement>(view)
                        .FirstOrDefault(el => string.Equals(System.Windows.Automation.AutomationProperties.GetAutomationId(el), name, StringComparison.Ordinal));
                Assert.NotNull(control);
                Assert.Equal(Visibility.Visible, control!.Visibility);
                Assert.True(control.ActualWidth > 0 && control.ActualHeight > 0, $"{stateName}/{name} at {width} has zero size.");
                Rect bounds = control.TransformToAncestor(view)
                    .TransformBounds(new Rect(0, 0, control.ActualWidth, control.ActualHeight));
                Assert.True(
                    bounds.Left >= -0.5 && bounds.Right <= width + 0.5,
                    $"{stateName}/{name} at {width} clipped horizontally ({bounds.Left}..{bounds.Right}).");
            }

            AssertNoEmDash(view);
        }
    }

    private static void AssertNoEmDash(DependencyObject root)
    {
        foreach (TextBlock tb in FindVisualChildren<TextBlock>(root))
        {
            if (tb.Visibility == Visibility.Visible && !string.IsNullOrEmpty(tb.Text))
            {
                Assert.DoesNotContain(EmDash, tb.Text);
            }
        }
    }

    private static string LocalEndpointModel(string apiBaseUrl)
    {
        if (apiBaseUrl.Contains("11434", StringComparison.Ordinal))
        {
            return "ollama-model";
        }

        if (apiBaseUrl.Contains("1234", StringComparison.Ordinal))
        {
            return "lmstudio-model";
        }

        return "custom-model";
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(2);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), "Timed out waiting for expected ViewModel state.");
    }

    private static void AssertNoHorizontalClipping(FrameworkElement root, double width, string label)
    {
        foreach (FrameworkElement element in FindVisualChildren<FrameworkElement>(root))
        {
            if (!IsEffectivelyVisible(element, root) || element.ActualWidth <= 0 || element.ActualHeight <= 0)
            {
                continue;
            }

            Rect bounds;
            try
            {
                bounds = element.TransformToAncestor(root)
                    .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            Assert.True(
                bounds.Right <= width + 1.0,
                $"{label}: {element.GetType().Name} ('{element.Name}') right edge {bounds.Right:0.0} exceeded {width}.");
            Assert.True(
                bounds.Left >= -1.0,
                $"{label}: {element.GetType().Name} ('{element.Name}') left edge {bounds.Left:0.0} clipped.");
        }
    }

    private static string CollectVisibleText(FrameworkElement root)
    {
        var builder = new StringBuilder();
        foreach (FrameworkElement element in FindVisualChildren<FrameworkElement>(root))
        {
            if (!IsEffectivelyVisible(element, root))
            {
                continue;
            }

            if (element is TextBlock textBlock && !string.IsNullOrWhiteSpace(textBlock.Text))
            {
                builder.AppendLine(textBlock.Text);
            }
            else if (element is Button button && button.Content is string text && !string.IsNullOrWhiteSpace(text))
            {
                builder.AppendLine(text);
            }
        }

        return builder.ToString();
    }

    private static bool IsEffectivelyVisible(DependencyObject element, FrameworkElement root)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is UIElement ui && ui.Visibility != Visibility.Visible)
            {
                return false;
            }

            if (ReferenceEquals(current, root))
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private static void RunWithBindingTrace(Action action)
    {
        var listener = new BindingTraceListener();
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
        try
        {
            action();
        }
        finally
        {
            PresentationTraceSources.DataBindingSource.Listeners.Remove(listener);
        }

        Assert.Empty(listener.Messages);
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root)
        where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed)
            {
                yield return typed;
            }

            foreach (T descendant in FindVisualChildren<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private static ShellTestHarness CreateShellHarness()
    {
        var dispatcher = new ImmediateUiDispatcher();
        ToastService toasts = SettingsHarness.CreateToasts();
        var configService = new AppTestConfigService();
        var deviceService = new AppTestAudioDeviceService();
        var orchestrator = new AppTestOrchestrator();
        var profileDocs = new AppTestProfileDocumentService();
        var guides = new AppTestGuideService();
        var clipboard = new AppTestClipboard();
        var memory = new AppTestMemoryService();
        ShellViewModel? shell = null;
        var live = new LiveViewModel(
            dispatcher,
            toasts,
            orchestrator,
            memory,
            clipboard,
            () => shell?.ShowCharacterNotes(),
            slot => shell?.ShowCharacterGearSlot(slot),
            () => shell?.ShowGuides(),
            profileDocs,
            () => true);
        var events = new StubEventSource();
        var character = new CharacterViewModel(dispatcher, toasts, orchestrator, memory, clipboard, events);
        var guidesVm = new GuidesViewModel(dispatcher, toasts, profileDocs, guides, () => []);
        var settings = new SettingsViewModel(dispatcher, toasts, configService, deviceService);
        shell = new ShellViewModel(
            dispatcher,
            toasts,
            orchestrator,
            configService,
            profileDocs,
            guides,
            deviceService,
            clipboard,
            memory,
            live,
            character,
            guidesVm,
            settings,
            events: events);
        return new ShellTestHarness(shell, toasts);
    }

    private sealed class ShellTestHarness(ShellViewModel shell, ToastService toasts) : IDisposable
    {
        public ShellViewModel Shell { get; } = shell;

        public void Dispose()
        {
            Shell.Dispose();
            toasts.Dispose();
        }
    }

    private sealed class FakeSettingsCodexRuntime : ICodexRuntimeManager
    {
        public bool SignedIn { get; set; }

        public CodexLoginResult? BrowserLoginResult { get; set; }

        public TaskCompletionSource? LoginStarted { get; set; }

        public TaskCompletionSource<CodexLoginResult>? LoginGate { get; set; }

        public string? DeviceCodeLine { get; set; }

        public TaskCompletionSource? DeviceStarted { get; set; }

        public TaskCompletionSource<CodexLoginResult>? DeviceGate { get; set; }

        public int BrowserLoginCalls { get; private set; }

        public int DeviceAuthCalls { get; private set; }

        public CancellationToken LastBrowserLoginToken { get; private set; }

        public CancellationToken LastDeviceAuthToken { get; private set; }

        public bool BrowserLoginCancelled { get; private set; }

        public bool DeviceAuthCancelled { get; private set; }

        public Task<CodexRuntimeStatus> GetStatusAsync(CancellationToken ct = default)
        {
            return Task.FromResult(new CodexRuntimeStatus(
                InstallState: CodexRuntimeInstallState.Installed,
                IsInstalled: true,
                BinaryPath: @"C:\Local\codex\codex.exe",
                Source: "managed",
                InstalledVersion: new CodexInstalledVersionMetadata { Tag = "rust-v0.180.0" },
                AuthState: SignedIn ? CodexAuthState.SignedIn : CodexAuthState.SignedOut,
                AuthSummary: SignedIn ? "Signed in with ChatGPT" : "Not signed in",
                UpdateAvailable: true,
                LatestTag: "rust-v0.181.0"));
        }

        public Task<CodexRuntimeStatus> InstallOrUpdateAsync(IProgress<CodexDownloadProgress>? progress = null, CancellationToken ct = default)
            => GetStatusAsync(ct);

        public void CancelActiveDownload()
        {
        }

        public async Task<CodexLoginResult> StartBrowserLoginAsync(CancellationToken ct = default)
        {
            BrowserLoginCalls++;
            LastBrowserLoginToken = ct;
            LoginStarted?.TrySetResult();
            if (LoginGate is not null)
            {
                try
                {
                    return await LoginGate.Task.WaitAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    BrowserLoginCancelled = true;
                    throw;
                }
            }

            if (BrowserLoginResult is not null)
            {
                return BrowserLoginResult;
            }

            SignedIn = true;
            return new CodexLoginResult(true, CodexAuthState.SignedIn, "Signed in with ChatGPT");
        }

        public async Task<CodexLoginResult> StartDeviceAuthLoginAsync(
            Action<string>? onDeviceCodeLine = null,
            CancellationToken ct = default)
        {
            DeviceAuthCalls++;
            LastDeviceAuthToken = ct;
            if (!string.IsNullOrWhiteSpace(DeviceCodeLine))
            {
                onDeviceCodeLine?.Invoke(DeviceCodeLine);
            }

            DeviceStarted?.TrySetResult();
            if (DeviceGate is not null)
            {
                try
                {
                    return await DeviceGate.Task.WaitAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    DeviceAuthCancelled = true;
                    throw;
                }
            }

            SignedIn = true;
            return new CodexLoginResult(true, CodexAuthState.SignedIn, "Signed in with ChatGPT");
        }

        public Task<CodexLoginResult> CheckLoginStatusAsync(CancellationToken ct = default)
            => Task.FromResult(new CodexLoginResult(SignedIn, SignedIn ? CodexAuthState.SignedIn : CodexAuthState.SignedOut, SignedIn ? "Signed in with ChatGPT" : "Not signed in"));

        public Task<CodexLoginResult> LogoutAsync(CancellationToken ct = default)
        {
            SignedIn = false;
            return Task.FromResult(new CodexLoginResult(true, CodexAuthState.SignedOut, "Signed out"));
        }

        public Task<CodexUpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
            => Task.FromResult(new CodexUpdateCheckResult(true, true, "rust-v0.180.0", "rust-v0.181.0"));

        public string? ResolveExecutablePath() => @"C:\Local\codex\codex.exe";
    }

    private sealed class StubEventSource : IUiEventSource
    {
        public UiSnapshot Snapshot { get; } = new();

        public IDisposable Subscribe(Action<UiEvent> handler, SynchronizationContext? context = null) => new NoopDisposable();

        private sealed class NoopDisposable : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }

    private sealed class BindingTraceListener : TraceListener
    {
        private readonly StringBuilder _buffer = new();

        public List<string> Messages { get; } = [];

        public override void Write(string? message)
        {
            if (!string.IsNullOrEmpty(message))
            {
                _buffer.Append(message);
            }
        }

        public override void WriteLine(string? message)
        {
            Write(message);
            string line = _buffer.ToString();
            _buffer.Clear();
            if (!string.IsNullOrWhiteSpace(line))
            {
                Messages.Add(line);
            }
        }

        public override void Fail(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                Messages.Add(message);
            }
        }
    }
}
