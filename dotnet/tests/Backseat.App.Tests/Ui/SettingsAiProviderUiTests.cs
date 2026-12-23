using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Backseat.App.Controls.Common;
using Backseat.App.Controls.Settings;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Tests.Services;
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

        public Task<CodexLoginResult> StartBrowserLoginAsync(CancellationToken ct = default)
        {
            SignedIn = true;
            return Task.FromResult(new CodexLoginResult(true, CodexAuthState.SignedIn, "Signed in with ChatGPT"));
        }

        public Task<CodexLoginResult> StartDeviceAuthLoginAsync(Action<string>? onDeviceCodeLine = null, CancellationToken ct = default)
            => StartBrowserLoginAsync(ct);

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
