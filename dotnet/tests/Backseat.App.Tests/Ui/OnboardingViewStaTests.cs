using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Backseat.App.Tests.Infrastructure;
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
    public void Source_files_contain_no_em_dashes_or_personal_paths()
    {
        string repoRoot = LocateRepoRoot();
        string[] paths =
        [
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "ViewModels", "OnboardingViewModel.cs"),
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "Views", "OnboardingView.xaml"),
            Path.Combine(repoRoot, "dotnet", "src", "Backseat.App", "Views", "OnboardingView.xaml.cs"),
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

            if (checkJargon)
            {
                string visibleText = CollectVisibleText(view);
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

            if (element is TextBlock tb && !string.IsNullOrWhiteSpace(tb.Text))
            {
                sb.AppendLine(tb.Text);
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

    private static CodexRuntimeStatus CreateInstalledStatus(string tag = CodexRuntimeManifest.Tag)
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
            AuthState: CodexAuthState.SignedOut,
            AuthSummary: "Not signed in");
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AGENTS.md")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root.");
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

        public CodexLoginResult LoginResult { get; set; } =
            new(true, CodexAuthState.SignedIn, "Signed in with ChatGPT");

        public TaskCompletionSource? InstallStarted { get; set; }

        public TaskCompletionSource<CodexRuntimeStatus>? InstallGate { get; set; }

        public TaskCompletionSource? LoginStarted { get; set; }

        public TaskCompletionSource<CodexLoginResult>? LoginGate { get; set; }

        public TaskCompletionSource? DeviceStarted { get; set; }

        public TaskCompletionSource<CodexLoginResult>? DeviceGate { get; set; }

        public bool CancelDownloadCalled { get; private set; }

        public int InstallCalls { get; private set; }

        public int BrowserLoginCalls { get; private set; }

        public void ReportProgress(CodexDownloadProgress progress)
            => _activeProgress?.Report(progress);

        public void EmitDeviceLine(string line)
            => _activeDeviceLine?.Invoke(line);

        public Task<CodexRuntimeStatus> GetStatusAsync(CancellationToken ct = default)
            => Task.FromResult(InitialStatus);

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
                return await LoginGate.Task.WaitAsync(ct).ConfigureAwait(false);
            }

            return LoginResult;
        }

        public async Task<CodexLoginResult> StartDeviceAuthLoginAsync(
            Action<string>? onDeviceCodeLine = null,
            CancellationToken ct = default)
        {
            _activeDeviceLine = onDeviceCodeLine;
            DeviceStarted?.TrySetResult();
            if (DeviceGate is not null)
            {
                return await DeviceGate.Task.WaitAsync(ct).ConfigureAwait(false);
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
