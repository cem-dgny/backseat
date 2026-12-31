using System.ComponentModel;
using System.IO;
using System.Text;
using System.Text.Json;
using Backseat.App.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Security;
using Backseat.Core.State;
using Backseat.Windows.Audio;
using Xunit;

namespace Backseat.App.Tests.ViewModels;

public sealed class OnboardingStepsViewModelTests
{
    [Fact]
    public void Chooser_privacy_copy_separates_setup_calls_from_live_sharing()
    {
        using var vm = new OnboardingViewModel();
        string setup = vm.PrivacySetupNoteText;
        string live = vm.PrivacyLiveNoteText;

        Assert.Equal(OnboardingViewModel.SetupPrivacyNoteText, setup);
        Assert.Equal(OnboardingViewModel.LivePrivacyNoteText, live);
        Assert.DoesNotContain('\u2014', setup + live);
        Assert.DoesNotContain("Nothing is sent to any server", setup + live, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("until you press Talk", setup + live, StringComparison.OrdinalIgnoreCase);

        Assert.StartsWith("Setup: ", setup, StringComparison.Ordinal);
        Assert.Contains("Signing in", setup, StringComparison.Ordinal);
        Assert.Contains("Test & Connect", setup, StringComparison.Ordinal);
        Assert.Contains("chosen AI provider", setup, StringComparison.Ordinal);
        Assert.Contains("verify access", setup, StringComparison.Ordinal);

        Assert.StartsWith("Live: ", live, StringComparison.Ordinal);
        Assert.Contains("Pressing \"Send\"", live, StringComparison.Ordinal);
        Assert.Contains("voice shortcut", live, StringComparison.Ordinal);
        Assert.Contains("screenshots", live, StringComparison.Ordinal);
        Assert.Contains("clipboard items", live, StringComparison.Ordinal);
        Assert.Contains("Nothing is captured or sent in the background", live, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Skipping_ai_allows_live_without_recommending_or_starting_an_interview()
    {
        bool completed = false;
        using var vm = new OnboardingViewModel(
            onFullWizardCompleted: () => completed = true,
            onCompleteAndPersonalize: () => Assert.Fail("Interview requires a coach"));
        await vm.ContinueFromAiAsync();
        vm.GameStep.SelectedChoice = OnboardingGameChoice.Poe2;
        vm.SkipGameStep();
        vm.SkipVoiceStep();
        vm.SkipControlsStep();

        Assert.False(vm.IsAiStageCompleted);
        Assert.Equal("AI setup skipped", vm.PersonalizeHeading);
        Assert.False(vm.CanPersonalizeSelectedGame);
        await vm.CompleteWizardAsync();
        Assert.True(completed);
    }

    [Fact]
    public async Task Back_to_ai_after_skip_restores_interview_as_soon_as_a_provider_connects()
    {
        using var vm = new OnboardingViewModel();
        await vm.ContinueFromAiAsync();
        vm.GameStep.SelectedChoice = OnboardingGameChoice.Poe2;
        vm.SkipGameStep();
        vm.VoiceStep.SelectedEngineId = TtsEngineCatalog.Supertonic;
        vm.SkipVoiceStep();
        vm.ControlsStep.ControllerEnabled = true;
        vm.SkipControlsStep();

        vm.BackStage();
        vm.BackStage();
        vm.BackStage();
        vm.BackStage();
        Assert.True(vm.IsAiStage);
        vm.SelectDetectedProvider(new DetectedCliProvider("claude", "Claude Code", @"C:\bin\claude.exe", "sonnet"));
        Assert.True(vm.IsAiStageCompleted);
        vm.GoToStage(OnboardingWizardStage.Personalize);
        Assert.True(vm.IsPersonalizeStage);
        Assert.True(vm.CanPersonalizeSelectedGame);
        Assert.Equal("Personalize Path of Exile 2", vm.PersonalizeHeading);
        Assert.True(vm.GameStep.IsPoe2Selected);
        Assert.Equal(TtsEngineCatalog.Supertonic, vm.VoiceStep.SelectedEngineId);
        Assert.True(vm.ControlsStep.ControllerEnabled);
        Assert.Contains(vm.GameStep.SummaryLabel, vm.LaunchSummaryText, StringComparison.Ordinal);
        Assert.Contains("Claude Code", vm.LaunchSummaryText, StringComparison.Ordinal);
        Assert.Contains(vm.VoiceStep.SummaryLabel, vm.LaunchSummaryText, StringComparison.Ordinal);
        Assert.Contains(vm.ControlsStep.SummaryLabel, vm.LaunchSummaryText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Late_gemini_check_after_back_and_skip_keeps_skipped_summary_and_saves_nothing()
    {
        var check = new DelayedApiKeyCheck();
        var secrets = new InMemorySecretStore();
        var providerSelections = new List<(string Provider, string? Model)>();
        int clearRequests = 0;
        int interviewsStarted = 0;
        bool fullWizardCompleted = false;

        using var vm = new OnboardingViewModel(
            secretStore: secrets,
            testApiKeyAsync: check.WaitAsync,
            onFullWizardCompleted: () => fullWizardCompleted = true,
            onCompleteAndPersonalize: () => interviewsStarted++);
        vm.ProviderSelected += (provider, model) => providerSelections.Add((provider, model));
        vm.ClearApiKeyRequested += (_, _) => clearRequests++;

        // First skip AI setup and reach Personalize, then use Connect AI provider to return to the AI stage.
        await vm.ContinueFromAiCommand.ExecuteAsync();
        vm.GameStep.SelectedChoice = OnboardingGameChoice.Poe2;
        vm.SkipGameStep();
        vm.SkipVoiceStep();
        vm.SkipControlsStep();
        Assert.True(vm.IsPersonalizeStage);
        Assert.False(vm.IsAiStageCompleted);

        vm.GoToStage(OnboardingWizardStage.Ai);
        Assert.True(vm.IsAiStage);
        vm.OpenApiKeyPath("gemini");
        Assert.Equal("gemini", vm.SelectedApiProvider.Key);
        Assert.Equal(1, clearRequests);

        Task<bool> pending = vm.TestAndConnectApiKeyAsync("AIzaSyDelayedGeminiKey1234567890");
        (string ProviderKey, string ApiKey, CancellationToken Token) call = Assert.Single(check.Calls);
        Assert.Equal("gemini", call.ProviderKey);
        Assert.True(call.Token.CanBeCanceled);
        Assert.False(call.Token.IsCancellationRequested);
        Assert.True(vm.IsTestingApiKey);

        // Back navigation from the API key sub-view cancels and invalidates the pending check.
        vm.BackToChoiceCommand.Execute(null);
        Assert.Equal(OnboardingStep.Choice, vm.CurrentStep);
        Assert.True(call.Token.IsCancellationRequested);
        Assert.False(vm.IsTestingApiKey);

        // Skip AI again and finish the remaining stages to reach Personalize.
        await vm.ContinueFromAiCommand.ExecuteAsync();
        vm.SkipGameStep();
        vm.SkipVoiceStep();
        vm.SkipControlsStep();
        Assert.True(vm.IsPersonalizeStage);

        // The delayed Gemini success arrives after the player already skipped AI.
        check.CompleteNext(new OnboardingApiKeyTestResult(true, "Connected", ["gemini-2.5-flash"]));
        Assert.False(await pending);

        Assert.False(vm.IsAiStageCompleted);
        Assert.False(vm.CanPersonalizeSelectedGame);
        Assert.Equal("AI setup skipped", vm.PersonalizeHeading);
        Assert.Equal("Connect an AI provider now or anytime in Settings > AI & Model.", vm.PersonalizeIntro);
        Assert.DoesNotContain("gemini", vm.LaunchSummaryText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Google Gemini", vm.LaunchSummaryText, StringComparison.OrdinalIgnoreCase);
        Assert.False(secrets.HasSecret(SecretKeys.GeminiApiKey));
        Assert.Equal(string.Empty, vm.SelectedProviderKey);
        Assert.Null(vm.SelectedModel);
        Assert.Empty(providerSelections);
        // Entering the API key path cleared the password box once; the late
        // Gemini success must not raise any additional clear request.
        Assert.Equal(1, clearRequests);
        Assert.Equal(0, interviewsStarted);
        Assert.False(fullWizardCompleted);
        Assert.Equal(OnboardingStep.Choice, vm.CurrentStep);
        Assert.False(vm.IsTestingApiKey);
    }

    [Fact]
    public async Task Late_gemini_check_after_switching_to_claude_keeps_claude_selected()
    {
        var check = new DelayedApiKeyCheck();
        var secrets = new InMemorySecretStore();
        var providerSelections = new List<(string Provider, string? Model)>();
        using var vm = new OnboardingViewModel(
            secretStore: secrets,
            testApiKeyAsync: check.WaitAsync,
            detectClisAsync: _ => Task.FromResult<IReadOnlyList<DetectedCliProvider>>(
            [
                new DetectedCliProvider("claude", "Claude Code (claude)", @"C:\bin\claude.exe", "sonnet"),
            ]));
        vm.ProviderSelected += (provider, model) => providerSelections.Add((provider, model));

        vm.OpenApiKeyPath("gemini");
        Task<bool> pending = vm.TestAndConnectApiKeyAsync("AIzaSyDelayedGeminiKey1234567890");
        (string ProviderKey, string ApiKey, CancellationToken Token) call = Assert.Single(check.Calls);
        Assert.True(call.Token.CanBeCanceled);

        // Switch to the detected Claude provider and complete that connection.
        vm.OpenDetectPath();
        Assert.True(call.Token.IsCancellationRequested);
        await vm.DetectAssistantsAsync();
        DetectedCliProvider claude = Assert.Single(vm.DetectedProviders);
        vm.SelectDetectedProvider(claude);
        Assert.Equal("claude", vm.SelectedProviderKey);
        Assert.Equal("sonnet", vm.SelectedModel);
        Assert.True(vm.IsAiStageCompleted);
        Assert.Equal("Connected to Claude Code (claude)", vm.ConnectedTitle);
        (string Provider, string? Model) claudeSelection = Assert.Single(providerSelections);
        Assert.Equal("claude", claudeSelection.Provider);
        Assert.Equal("sonnet", claudeSelection.Model);

        // Release the stale Gemini success; Claude must remain selected.
        check.CompleteNext(new OnboardingApiKeyTestResult(true, "Connected", ["gemini-2.5-flash"]));
        Assert.False(await pending);

        Assert.Equal("claude", vm.SelectedProviderKey);
        Assert.Equal("sonnet", vm.SelectedModel);
        Assert.True(vm.IsAiStageCompleted);
        Assert.Equal("Connected to Claude Code (claude)", vm.ConnectedTitle);
        Assert.Equal(OnboardingStep.Connected, vm.CurrentStep);
        Assert.Contains("Claude Code (claude)", vm.LaunchSummaryText, StringComparison.Ordinal);
        Assert.DoesNotContain("gemini", vm.LaunchSummaryText, StringComparison.OrdinalIgnoreCase);
        Assert.False(secrets.HasSecret(SecretKeys.GeminiApiKey));
        Assert.Single(providerSelections);
        Assert.Equal("claude", providerSelections[0].Provider);
        Assert.False(vm.IsTestingApiKey);
    }

    [Fact]
    public async Task Back_and_skip_cancel_pending_cli_detection_and_ignore_late_results()
    {
        var firstDetect = new TaskCompletionSource<IReadOnlyList<DetectedCliProvider>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var secondDetect = new TaskCompletionSource<IReadOnlyList<DetectedCliProvider>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var gates = new Queue<TaskCompletionSource<IReadOnlyList<DetectedCliProvider>>>();
        gates.Enqueue(firstDetect);
        gates.Enqueue(secondDetect);
        var tokens = new List<CancellationToken>();
        using var vm = new OnboardingViewModel(
            detectClisAsync: ct =>
            {
                tokens.Add(ct);
                return gates.Dequeue().Task;
            });

        vm.OpenDetectPath();
        Task firstTask = vm.DetectAssistantsAsync();
        Assert.True(vm.IsDetectingClis);
        Assert.Single(tokens);
        Assert.True(tokens[0].CanBeCanceled);

        vm.BackToChoiceCommand.Execute(null);
        Assert.Equal(OnboardingStep.Choice, vm.CurrentStep);
        Assert.True(tokens[0].IsCancellationRequested);
        Assert.False(vm.IsDetectingClis);

        firstDetect.SetResult([new DetectedCliProvider("claude", "Claude Code (claude)", @"C:\bin\claude.exe", "sonnet")]);
        await firstTask;
        Assert.Empty(vm.DetectedProviders);
        Assert.False(vm.HasSearchedClis);
        Assert.False(vm.ShowNoClisFoundState);

        vm.OpenDetectPath();
        Task secondTask = vm.DetectAssistantsAsync();
        Assert.Equal(2, tokens.Count);
        Assert.True(vm.IsDetectingClis);
        vm.SkipWizard();
        Assert.True(tokens[1].IsCancellationRequested);
        Assert.False(vm.IsDetectingClis);
        secondDetect.SetResult([new DetectedCliProvider("agy", "Antigravity (agy)", @"C:\bin\agy.exe", "gemini-4-neon-low")]);
        await secondTask;
        Assert.Empty(vm.DetectedProviders);
        Assert.False(vm.HasSearchedClis);
    }

    [Fact]
    public async Task Switching_selected_api_provider_cancels_in_flight_check_and_discards_stale_result()
    {
        var check = new DelayedApiKeyCheck();
        var secrets = new InMemorySecretStore();
        var providerSelections = new List<string>();
        using var vm = new OnboardingViewModel(
            secretStore: secrets,
            testApiKeyAsync: check.WaitAsync);
        vm.ProviderSelected += (provider, _) => providerSelections.Add(provider);

        vm.OpenApiKeyPath("gemini");
        Task<bool> pending = vm.TestAndConnectApiKeyAsync("AIzaSyDelayedGeminiKey1234567890");
        (string ProviderKey, string ApiKey, CancellationToken Token) call = Assert.Single(check.Calls);
        Assert.Equal("gemini", call.ProviderKey);

        vm.SelectedApiProvider = vm.ApiKeyProviders.First(p => p.Key == "openrouter");
        Assert.True(call.Token.IsCancellationRequested);
        Assert.False(vm.IsTestingApiKey);
        Assert.Equal("openrouter", vm.SelectedApiProvider.Key);

        check.CompleteNext(new OnboardingApiKeyTestResult(true, "Connected", ["gemini-2.5-flash"]));
        Assert.False(await pending);

        Assert.False(secrets.HasSecret(SecretKeys.GeminiApiKey));
        Assert.Equal(string.Empty, vm.SelectedProviderKey);
        Assert.Null(vm.SelectedModel);
        Assert.Empty(providerSelections);
        Assert.Equal("openrouter", vm.SelectedApiProvider.Key);
        Assert.Equal(OnboardingStep.ApiKey, vm.CurrentStep);
        Assert.False(vm.IsAiStageCompleted);
        Assert.False(vm.IsTestingApiKey);
    }

    [Fact]
    public async Task Starting_a_newer_api_key_check_supersedes_the_previous_check()
    {
        var check = new DelayedApiKeyCheck();
        var secrets = new InMemorySecretStore();
        var providerSelections = new List<(string Provider, string? Model)>();
        using var vm = new OnboardingViewModel(
            secretStore: secrets,
            testApiKeyAsync: check.WaitAsync);
        vm.ProviderSelected += (provider, model) => providerSelections.Add((provider, model));

        vm.OpenApiKeyPath("gemini");
        Task<bool> older = vm.TestAndConnectApiKeyAsync("AIzaSyOlderGeminiKey1234567890");
        Task<bool> newer = vm.TestAndConnectApiKeyAsync("AIzaSyNewerGeminiKey1234567890");
        Assert.Equal(2, check.Calls.Count);
        CancellationToken olderToken = check.Calls[0].Token;
        CancellationToken newerToken = check.Calls[1].Token;
        Assert.True(olderToken.IsCancellationRequested);
        Assert.False(newerToken.IsCancellationRequested);
        Assert.True(vm.IsTestingApiKey);

        check.CompleteNext(new OnboardingApiKeyTestResult(true, "Connected", ["gemini-2.5-flash"]));
        Assert.False(await older);
        Assert.False(secrets.HasSecret(SecretKeys.GeminiApiKey));
        Assert.Empty(providerSelections);
        Assert.Equal(string.Empty, vm.SelectedProviderKey);
        Assert.True(vm.IsTestingApiKey);
        Assert.Contains("Checking your key", vm.ApiKeyStatusMessage, StringComparison.Ordinal);

        check.CompleteNext(new OnboardingApiKeyTestResult(true, "Connected", ["gemini-2.5-pro"]));
        Assert.True(await newer);
        Assert.Equal("AIzaSyNewerGeminiKey1234567890", secrets.GetSecret(SecretKeys.GeminiApiKey));
        Assert.Equal("gemini", vm.SelectedProviderKey);
        Assert.Equal("gemini-2.5-pro", vm.SelectedModel);
        Assert.False(vm.IsTestingApiKey);
        (string Provider, string? Model) selection = Assert.Single(providerSelections);
        Assert.Equal("gemini", selection.Provider);
        Assert.Equal("gemini-2.5-pro", selection.Model);
    }

    [Fact]
    public async Task Selecting_detected_provider_cancels_in_flight_api_key_check()
    {
        var check = new DelayedApiKeyCheck();
        var secrets = new InMemorySecretStore();
        var providerSelections = new List<string>();
        using var vm = new OnboardingViewModel(
            secretStore: secrets,
            testApiKeyAsync: check.WaitAsync);
        vm.ProviderSelected += (provider, _) => providerSelections.Add(provider);

        vm.OpenApiKeyPath("gemini");
        Task<bool> pending = vm.TestAndConnectApiKeyAsync("AIzaSyDelayedGeminiKey1234567890");
        CancellationToken token = Assert.Single(check.Calls).Token;

        vm.SelectDetectedProvider(new DetectedCliProvider(
            "claude", "Claude Code (claude)", @"C:\bin\claude.exe", "sonnet"));
        Assert.True(token.IsCancellationRequested);
        Assert.Equal("claude", vm.SelectedProviderKey);
        Assert.Equal("sonnet", vm.SelectedModel);
        Assert.Equal(new[] { "claude" }, providerSelections);

        check.CompleteNext(new OnboardingApiKeyTestResult(true, "Connected", ["gemini-2.5-flash"]));
        Assert.False(await pending);
        Assert.Equal("claude", vm.SelectedProviderKey);
        Assert.Equal("sonnet", vm.SelectedModel);
        Assert.False(secrets.HasSecret(SecretKeys.GeminiApiKey));
        Assert.Equal(new[] { "claude" }, providerSelections);
    }

    [Fact]
    public async Task Skip_ai_and_stage_exit_cancel_in_flight_checks()
    {
        var check = new DelayedApiKeyCheck();
        var secrets = new InMemorySecretStore();
        using var vm = new OnboardingViewModel(
            secretStore: secrets,
            testApiKeyAsync: check.WaitAsync);

        vm.OpenApiKeyPath("gemini");
        Task<bool> skipPending = vm.TestAndConnectApiKeyAsync("AIzaSyFirstGeminiKey1234567890");
        CancellationToken skipToken = Assert.Single(check.Calls).Token;
        Assert.False(skipToken.IsCancellationRequested);

        // The skip-AI command ("Set up game & voice first") cancels the in-flight check.
        await vm.ContinueFromAiCommand.ExecuteAsync();
        Assert.True(vm.IsGameStage);
        Assert.True(skipToken.IsCancellationRequested);
        check.CompleteNext(new OnboardingApiKeyTestResult(true, "Connected", ["gemini-2.5-flash"]));
        Assert.False(await skipPending);
        Assert.False(secrets.HasSecret(SecretKeys.GeminiApiKey));
        Assert.False(vm.IsAiStageCompleted);

        // Returning to AI and leaving through stepper stage navigation also cancels.
        vm.BackStage();
        Assert.True(vm.IsAiStage);
        vm.OpenApiKeyPath("gemini");
        Task<bool> stagePending = vm.TestAndConnectApiKeyAsync("AIzaSySecondGeminiKey1234567890");
        Assert.Equal(2, check.Calls.Count);
        CancellationToken stageToken = check.Calls[1].Token;
        Assert.False(stageToken.IsCancellationRequested);

        vm.GoToStage(OnboardingWizardStage.Game);
        Assert.True(vm.IsGameStage);
        Assert.True(stageToken.IsCancellationRequested);
        check.CompleteNext(new OnboardingApiKeyTestResult(true, "Connected", ["gemini-2.5-flash"]));
        Assert.False(await stagePending);
        Assert.False(secrets.HasSecret(SecretKeys.GeminiApiKey));
        Assert.False(vm.IsAiStageCompleted);
    }

    [Fact]
    public async Task Dispose_cancels_pending_checks_and_ignores_late_completion()
    {
        var check = new DelayedApiKeyCheck();
        var secrets = new InMemorySecretStore();
        var providerSelections = new List<string>();
        var vm = new OnboardingViewModel(
            secretStore: secrets,
            testApiKeyAsync: check.WaitAsync);
        vm.ProviderSelected += (provider, _) => providerSelections.Add(provider);

        vm.OpenApiKeyPath("gemini");
        Task<bool> pending = vm.TestAndConnectApiKeyAsync("AIzaSyDisposedGeminiKey1234567890");
        CancellationToken token = Assert.Single(check.Calls).Token;
        Assert.False(token.IsCancellationRequested);

        vm.Dispose();
        Assert.True(token.IsCancellationRequested);
        Assert.False(vm.IsTestingApiKey);

        check.CompleteNext(new OnboardingApiKeyTestResult(true, "Connected", ["gemini-2.5-flash"]));
        Assert.False(await pending);
        Assert.False(secrets.HasSecret(SecretKeys.GeminiApiKey));
        Assert.Empty(providerSelections);
        Assert.Equal(string.Empty, vm.SelectedProviderKey);

        // Disposing while CLI detection is pending is equally safe.
        var detectGate = new TaskCompletionSource<IReadOnlyList<DetectedCliProvider>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken detectToken = default;
        var detectVm = new OnboardingViewModel(
            detectClisAsync: ct =>
            {
                detectToken = ct;
                return detectGate.Task;
            });
        detectVm.OpenDetectPath();
        Task detectTask = detectVm.DetectAssistantsAsync();
        Assert.True(detectVm.IsDetectingClis);
        Assert.True(detectToken.CanBeCanceled);

        detectVm.Dispose();
        Assert.True(detectToken.IsCancellationRequested);
        Assert.False(detectVm.IsDetectingClis);
        detectGate.SetResult([new DetectedCliProvider("claude", "Claude Code (claude)", @"C:\bin\claude.exe", "sonnet")]);
        await detectTask;
        Assert.Empty(detectVm.DetectedProviders);
        Assert.False(detectVm.HasSearchedClis);
    }

    [Fact]
    public async Task Delayed_verifier_can_access_token_wait_handle_after_stage_exit_invalidation()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secrets = new InMemorySecretStore();
        CancellationToken observedToken = default;
        bool accessedWaitHandle = false;
        Exception? consumerError = null;
        using var vm = new OnboardingViewModel(
            secretStore: secrets,
            testApiKeyAsync: async (_, _, ct) =>
            {
                observedToken = ct;
                await gate.Task.ConfigureAwait(false);
                try
                {
                    _ = ct.WaitHandle;
                    accessedWaitHandle = true;
                }
                catch (Exception ex)
                {
                    consumerError = ex;
                    throw;
                }

                return new OnboardingApiKeyTestResult(true, "Connected", ["gemini-2.5-flash"]);
            });

        await vm.ContinueFromAiCommand.ExecuteAsync();
        Assert.True(vm.IsGameStage);
        vm.BackStage();
        Assert.True(vm.IsAiStage);
        vm.OpenApiKeyPath("gemini");
        Task<bool> pending = vm.TestAndConnectApiKeyAsync("AIzaSyDelayedGeminiKey1234567890");
        Assert.True(observedToken.CanBeCanceled);
        Assert.False(observedToken.IsCancellationRequested);

        // Invalidate while the verifier is still running, before it touches WaitHandle.
        vm.GoToStage(OnboardingWizardStage.Game);
        Assert.True(observedToken.IsCancellationRequested);
        Assert.False(vm.IsTestingApiKey);

        gate.SetResult();
        Assert.False(await pending);

        Assert.True(accessedWaitHandle);
        Assert.Null(consumerError);
        Assert.False(secrets.HasSecret(SecretKeys.GeminiApiKey));
        Assert.Equal(string.Empty, vm.SelectedProviderKey);
        Assert.False(vm.IsAiStageCompleted);
        Assert.Equal(string.Empty, vm.ApiKeyStatusMessage);
    }

    [Fact]
    public async Task Detect_assistants_surfaces_unexpected_operation_canceled_with_live_token()
    {
        using var vm = new OnboardingViewModel(
            detectClisAsync: _ => Task.FromException<IReadOnlyList<DetectedCliProvider>>(
                new OperationCanceledException("Detect timed out.")));
        vm.OpenDetectPath();
        await vm.DetectAssistantsAsync();

        Assert.True(vm.HasDetectError);
        Assert.True(vm.HasSearchedClis);
        Assert.Contains("Detect timed out.", vm.DetectErrorMessage, StringComparison.Ordinal);
        Assert.False(vm.IsDetectingClis);
        Assert.False(vm.ShowNoClisFoundState);
    }

    [Fact]
    public async Task Detect_assistants_swallows_cancelled_operation_via_token_without_error()
    {
        using var vm = new OnboardingViewModel(
            detectClisAsync: async ct =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return Array.Empty<DetectedCliProvider>();
            });
        vm.OpenDetectPath();
        Task detectTask = vm.DetectAssistantsAsync();
        Assert.True(vm.IsDetectingClis);

        vm.BackToChoiceCommand.Execute(null);
        await detectTask;

        Assert.False(vm.IsDetectingClis);
        Assert.False(vm.HasDetectError);
        Assert.False(vm.HasSearchedClis);
    }

    // ----- UiWindowState persistence -----

    [Fact]
    public void UiWindowState_legacy_json_without_new_fields_defaults_onboarding_version_and_hints()
    {
        const string legacyJson =
            "{\"version\":1,\"left\":10,\"top\":20,\"width\":1200,\"height\":800,"
            + "\"onboarding_completed\":true,\"onboarding_dismissed\":false,"
            + "\"last_selected_onboarding_path\":\"gemini\"}";

        UiWindowState? state = JsonSerializer.Deserialize<UiWindowState>(legacyJson);

        Assert.NotNull(state);
        Assert.Equal(1, state!.Version);
        Assert.True(state.OnboardingCompleted);
        Assert.False(state.OnboardingDismissed);
        Assert.Equal("gemini", state.LastSelectedOnboardingPath);
        Assert.Equal(0, state.OnboardingVersion);
        Assert.False(state.FirstRunHintsDismissed);
    }

    [Fact]
    public void UiWindowState_new_fields_round_trip_with_snake_case_and_defaults()
    {
        var defaults = new UiWindowState();
        Assert.Equal(0, defaults.OnboardingVersion);
        Assert.False(defaults.FirstRunHintsDismissed);

        var state = new UiWindowState
        {
            OnboardingCompleted = true,
            OnboardingVersion = 2,
            FirstRunHintsDismissed = true,
        };
        string json = JsonSerializer.Serialize(state);

        Assert.Contains("\"onboarding_version\":2", json, StringComparison.Ordinal);
        Assert.Contains("\"first_run_hints_dismissed\":true", json, StringComparison.Ordinal);

        UiWindowState? roundTrip = JsonSerializer.Deserialize<UiWindowState>(json);
        Assert.Equal(state, roundTrip);
    }

    [Fact]
    public void UiWindowStateStore_round_trips_new_fields_and_loads_legacy_file_without_recovery()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "backseat-onboarding-state-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var store = new UiWindowStateStore(directory);
            var state = new UiWindowState
            {
                Width = 1200,
                Height = 800,
                OnboardingCompleted = true,
                OnboardingVersion = 2,
                FirstRunHintsDismissed = true,
            };

            Assert.True(store.Save(state));
            string json = File.ReadAllText(store.StatePath, Encoding.UTF8);
            Assert.Contains("\"onboarding_version\": 2", json, StringComparison.Ordinal);
            Assert.Contains("\"first_run_hints_dismissed\": true", json, StringComparison.Ordinal);

            UiWindowStateLoadResult loaded = store.Load();
            Assert.False(loaded.Recovered);
            Assert.Equal(state, loaded.State);
            Assert.Equal(2, loaded.State.OnboardingVersion);
            Assert.True(loaded.State.FirstRunHintsDismissed);

            File.WriteAllText(
                store.StatePath,
                "{\"version\": 1, \"width\": 1000, \"height\": 700, \"onboarding_completed\": true}");
            UiWindowStateLoadResult legacy = store.Load();
            Assert.False(legacy.Recovered);
            Assert.True(legacy.State.OnboardingCompleted);
            Assert.Equal(0, legacy.State.OnboardingVersion);
            Assert.False(legacy.State.FirstRunHintsDismissed);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // ----- OnboardingGameStepViewModel -----

    [Fact]
    public void Game_step_detects_client_log_and_handles_manual_and_missing_paths()
    {
        const string detectedPath = @"C:\Game\logs\Client.txt";
        var vm = new OnboardingGameStepViewModel(discoverClientLog: () => detectedPath);

        Assert.True(vm.IsClientLogDetected);
        Assert.Equal(detectedPath, vm.ClientLogPath);
        Assert.Equal(detectedPath, vm.ClientLogDisplayPath);
        Assert.Equal(OnboardingGameStepViewModel.ClientLogFoundText, vm.ClientLogStatusText);
        Assert.True(vm.AutoStageCopiedItems);

        vm.SetClientLogPath(@"  D:\Custom\Client.txt  ");
        Assert.True(vm.IsClientLogDetected);
        Assert.Equal(@"D:\Custom\Client.txt", vm.ClientLogPath);
        Assert.Equal(@"D:\Custom\Client.txt", vm.ClientLogDisplayPath);
        Assert.Equal(OnboardingGameStepViewModel.ClientLogManualText, vm.ClientLogStatusText);

        vm.RefreshClientLogDetection();
        Assert.Equal(@"D:\Custom\Client.txt", vm.ClientLogPath);
        Assert.True(vm.IsClientLogDetected);

        vm.SetClientLogPath("   ");
        Assert.True(vm.IsClientLogDetected);
        Assert.Equal(detectedPath, vm.ClientLogPath);
        Assert.Equal(OnboardingGameStepViewModel.ClientLogFoundText, vm.ClientLogStatusText);

        var missing = new OnboardingGameStepViewModel(discoverClientLog: () => null);
        Assert.False(missing.IsClientLogDetected);
        Assert.Equal(string.Empty, missing.ClientLogPath);
        Assert.Equal(OnboardingGameStepViewModel.ClientLogDisplayFallback, missing.ClientLogDisplayPath);
        Assert.Equal(OnboardingGameStepViewModel.ClientLogNotFoundText, missing.ClientLogStatusText);

        missing.ClientLogPath = @"E:\Logs\Client.txt";
        Assert.True(missing.IsClientLogDetected);
        Assert.Equal(@"E:\Logs\Client.txt", missing.ClientLogPath);

        missing.SetClientLogPath(string.Empty);
        Assert.False(missing.IsClientLogDetected);
        Assert.Equal(string.Empty, missing.ClientLogPath);

        var failing = new OnboardingGameStepViewModel(
            discoverClientLog: () => throw new InvalidOperationException("disk unavailable"));
        Assert.False(failing.IsClientLogDetected);
        Assert.Equal(OnboardingGameStepViewModel.ClientLogCheckFailedText, failing.ClientLogStatusText);
    }

    [Fact]
    public void Game_step_selects_choices_by_enum_and_string_and_labels_summary()
    {
        var vm = new OnboardingGameStepViewModel(discoverClientLog: () => null);

        Assert.Equal(OnboardingGameChoice.Poe2, vm.SelectedChoice);
        Assert.True(vm.IsPoe2Selected);
        Assert.False(vm.IsAnotherGameSelected);
        Assert.False(vm.IsGeneralSelected);
        Assert.Equal("Path of Exile 2", vm.SummaryLabel);

        vm.SelectGameChoiceCommand.Execute(OnboardingGameChoice.General);
        Assert.True(vm.IsGeneralSelected);
        Assert.Equal("General Gaming", vm.SummaryLabel);

        vm.SelectGameChoiceCommand.Execute(" ANOTHER ");
        Assert.True(vm.IsAnotherGameSelected);
        Assert.Equal("Another game", vm.SummaryLabel);

        vm.CustomGameName = "Elden Ring";
        Assert.Equal("Elden Ring", vm.SummaryLabel);

        vm.SelectGameChoiceCommand.Execute("poe2");
        Assert.True(vm.IsPoe2Selected);
        vm.SelectGameChoiceCommand.Execute("general");
        Assert.True(vm.IsGeneralSelected);
        vm.SelectGameChoiceCommand.Execute("unknown");
        Assert.True(vm.IsGeneralSelected);
        vm.SelectGameChoiceCommand.Execute(null);
        Assert.True(vm.IsGeneralSelected);
    }

    [Fact]
    public async Task Game_step_imports_guide_success_and_reports_failures()
    {
        var importedPaths = new List<string>();
        var vm = new OnboardingGameStepViewModel(
            discoverClientLog: () => null,
            importGuideFileAsync: (path, _) =>
            {
                importedPaths.Add(path);
                if (path == "boom")
                {
                    throw new IOException("read failure");
                }

                if (path == "null-result")
                {
                    return Task.FromResult<OnboardingGuideImportResult>(null!);
                }

                if (path == "fail")
                {
                    return Task.FromResult(new OnboardingGuideImportResult(false, null, 0, "Unsupported file."));
                }

                if (path == "blocked")
                {
                    return Task.FromResult(new OnboardingGuideImportResult(false, null, 0, null, BlockedBySite: true));
                }

                return Task.FromResult(new OnboardingGuideImportResult(
                    true,
                    "Lightning Arrow Deadeye",
                    6,
                    null));
            });

        Assert.False(vm.HasImportedGuide);
        bool ok = await vm.ImportGuideFileAsync(@"  C:\Guides\build.json  ");

        Assert.True(ok);
        Assert.Equal(@"C:\Guides\build.json", Assert.Single(importedPaths));
        Assert.True(vm.HasImportedGuide);
        Assert.Equal("Lightning Arrow Deadeye", vm.ImportedGuideTitle);
        Assert.Equal(6, vm.ImportedGuideSectionCount);
        Assert.Empty(vm.GuideErrorText);
        Assert.Contains("Lightning Arrow Deadeye", vm.GuideStatusText, StringComparison.Ordinal);
        Assert.Contains("6 sections", vm.GuideStatusText, StringComparison.Ordinal);

        int callsBeforeEmpty = importedPaths.Count;
        Assert.False(await vm.ImportGuideFileAsync("   "));
        Assert.Equal(callsBeforeEmpty, importedPaths.Count);
        Assert.NotEmpty(vm.GuideErrorText);

        var failureVm = new OnboardingGameStepViewModel(
            discoverClientLog: () => null,
            importGuideFileAsync: (path, _) =>
            {
                if (path == "fail")
                {
                    return Task.FromResult(new OnboardingGuideImportResult(false, null, 0, "Unsupported file."));
                }

                if (path == "blocked")
                {
                    return Task.FromResult(new OnboardingGuideImportResult(false, null, 0, null, BlockedBySite: true));
                }

                if (path == "boom")
                {
                    throw new IOException("read failure");
                }

                return Task.FromResult<OnboardingGuideImportResult>(null!);
            });

        Assert.False(await failureVm.ImportGuideFileAsync("fail"));
        Assert.Equal("Unsupported file.", failureVm.GuideErrorText);
        Assert.Empty(failureVm.GuideStatusText);
        Assert.False(failureVm.HasImportedGuide);

        Assert.False(await failureVm.ImportGuideFileAsync("blocked"));
        Assert.Contains("blocked", failureVm.GuideErrorText, StringComparison.OrdinalIgnoreCase);

        Assert.False(await failureVm.ImportGuideFileAsync("boom"));
        Assert.NotEmpty(failureVm.GuideErrorText);

        Assert.False(await failureVm.ImportGuideFileAsync("null-result"));
        Assert.NotEmpty(failureVm.GuideErrorText);
    }

    [Fact]
    public async Task Game_step_default_guide_import_reads_markdown_file_and_default_mobalytics_is_calm()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "backseat-onboarding-guide-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string guidePath = Path.Combine(directory, "lightning-arrow.md");
            await File.WriteAllTextAsync(
                guidePath,
                "# Lightning Arrow\n\n## Passives\n- Take bow nodes\n\n## Gear\n- Stormrider Bow\n");
            string emptyPath = Path.Combine(directory, "empty.md");
            await File.WriteAllTextAsync(emptyPath, "   ");

            var vm = new OnboardingGameStepViewModel(discoverClientLog: () => null);

            Assert.True(await vm.ImportGuideFileAsync(guidePath));
            Assert.True(vm.HasImportedGuide);
            Assert.NotEmpty(vm.ImportedGuideTitle);
            Assert.True(vm.ImportedGuideSectionCount >= 2);
            Assert.Contains("sections", vm.GuideStatusText, StringComparison.Ordinal);
            Assert.Empty(vm.GuideErrorText);

            var missingVm = new OnboardingGameStepViewModel(discoverClientLog: () => null);
            Assert.False(await missingVm.ImportGuideFileAsync(Path.Combine(directory, "missing.md")));
            Assert.NotEmpty(missingVm.GuideErrorText);

            var emptyVm = new OnboardingGameStepViewModel(discoverClientLog: () => null);
            Assert.False(await emptyVm.ImportGuideFileAsync(emptyPath));
            Assert.Contains("empty", emptyVm.GuideErrorText, StringComparison.OrdinalIgnoreCase);

            vm.MobalyticsUrl = "https://mobalytics.gg/poe-2/builds/example";
            Assert.False(await vm.DownloadMobalyticsAsync());
            Assert.NotEmpty(vm.MobalyticsErrorText);
            Assert.Contains("Mobalytics", vm.MobalyticsErrorText, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Game_step_mobalytics_download_updates_guide_state_and_command_reports_progress()
    {
        var capturedUrls = new List<string>();
        var tcs = new TaskCompletionSource<OnboardingGuideImportResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = new OnboardingGameStepViewModel(
            discoverClientLog: () => null,
            downloadMobalyticsGuideAsync: (url, _) =>
            {
                capturedUrls.Add(url);
                return tcs.Task;
            });

        Assert.False(vm.IsDownloadingMobalytics);
        vm.MobalyticsUrl = "  https://mobalytics.gg/poe-2/builds/lightning-arrow  ";

        Task run = vm.DownloadMobalyticsCommand.ExecuteAsync();

        Assert.True(vm.IsDownloadingMobalytics);
        Assert.Equal("https://mobalytics.gg/poe-2/builds/lightning-arrow", Assert.Single(capturedUrls));
        Assert.False(vm.DownloadMobalyticsCommand.CanExecute(null));
        Assert.NotEmpty(vm.MobalyticsStatusText);

        tcs.SetResult(new OnboardingGuideImportResult(
            true,
            "Lightning Arrow Deadeye",
            4,
            null));
        await run;

        Assert.False(vm.IsDownloadingMobalytics);
        Assert.True(vm.HasImportedGuide);
        Assert.Equal("Lightning Arrow Deadeye", vm.ImportedGuideTitle);
        Assert.Equal(4, vm.ImportedGuideSectionCount);
        Assert.Empty(vm.MobalyticsErrorText);
        Assert.Empty(vm.GuideErrorText);
        Assert.NotEmpty(vm.MobalyticsStatusText);
        Assert.Contains("Lightning Arrow Deadeye", vm.GuideStatusText, StringComparison.Ordinal);
        Assert.Contains("4 sections", vm.GuideStatusText, StringComparison.Ordinal);
        Assert.True(vm.DownloadMobalyticsCommand.CanExecute(null));
    }

    [Fact]
    public async Task Game_step_mobalytics_guards_empty_url_and_surfaces_calm_errors()
    {
        int calls = 0;
        OnboardingGuideImportResult next = new(true, "Build", 2, null);
        var vm = new OnboardingGameStepViewModel(
            discoverClientLog: () => null,
            downloadMobalyticsGuideAsync: (_, _) =>
            {
                calls++;
                return Task.FromResult(next);
            });

        vm.MobalyticsUrl = "   ";
        Assert.False(await vm.DownloadMobalyticsAsync());
        Assert.Equal(0, calls);
        Assert.NotEmpty(vm.MobalyticsErrorText);
        Assert.Empty(vm.ImportedGuideTitle);

        vm.MobalyticsUrl = "https://mobalytics.gg/poe-2/builds/blocked";
        next = new OnboardingGuideImportResult(false, null, 0, null, BlockedBySite: true);
        Assert.False(await vm.DownloadMobalyticsAsync());
        Assert.Equal(1, calls);
        Assert.False(vm.IsDownloadingMobalytics);
        Assert.Contains("Mobalytics blocked", vm.MobalyticsErrorText, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(vm.ImportedGuideTitle);

        next = new OnboardingGuideImportResult(false, null, 0, "Site asked for a browser session.", BlockedBySite: true);
        Assert.False(await vm.DownloadMobalyticsAsync());
        Assert.Equal("Site asked for a browser session.", vm.MobalyticsErrorText);

        next = new OnboardingGuideImportResult(false, null, 0, null);
        Assert.False(await vm.DownloadMobalyticsAsync());
        Assert.Contains("Could not download", vm.MobalyticsErrorText, StringComparison.OrdinalIgnoreCase);

        next = new OnboardingGuideImportResult(false, null, 0, "Network timeout");
        Assert.False(await vm.DownloadMobalyticsAsync());
        Assert.Equal("Network timeout", vm.MobalyticsErrorText);

        var throwingVm = new OnboardingGameStepViewModel(
            discoverClientLog: () => null,
            downloadMobalyticsGuideAsync: (_, _) => Task.FromException<OnboardingGuideImportResult>(
                new InvalidOperationException("network down")));
        throwingVm.MobalyticsUrl = "https://mobalytics.gg/poe-2/builds/error";
        Assert.False(await throwingVm.DownloadMobalyticsAsync());
        Assert.False(throwingVm.IsDownloadingMobalytics);
        Assert.NotEmpty(throwingVm.MobalyticsErrorText);

        var cancelledVm = new OnboardingGameStepViewModel(
            discoverClientLog: () => null,
            downloadMobalyticsGuideAsync: (_, _) => Task.FromException<OnboardingGuideImportResult>(
                new OperationCanceledException()));
        cancelledVm.MobalyticsUrl = "https://mobalytics.gg/poe-2/builds/cancel";
        Assert.False(await cancelledVm.DownloadMobalyticsAsync());
        Assert.False(cancelledVm.IsDownloadingMobalytics);
        Assert.Equal("Download cancelled.", cancelledVm.MobalyticsErrorText);

        var nullResultVm = new OnboardingGameStepViewModel(
            discoverClientLog: () => null,
            downloadMobalyticsGuideAsync: (_, _) => Task.FromResult<OnboardingGuideImportResult>(null!));
        nullResultVm.MobalyticsUrl = "https://mobalytics.gg/poe-2/builds/null";
        Assert.False(await nullResultVm.DownloadMobalyticsAsync());
        Assert.NotEmpty(nullResultVm.MobalyticsErrorText);
    }

    [Fact]
    public void Game_step_open_mobalytics_builds_command_invokes_external_opener()
    {
        var opened = new List<string>();
        var vm = new OnboardingGameStepViewModel(
            discoverClientLog: () => null,
            openExternalUrl: url => opened.Add(url));

        Assert.False(vm.IsMobalyticsExpanded);
        vm.IsMobalyticsExpanded = true;
        Assert.True(vm.IsMobalyticsExpanded);

        vm.OpenMobalyticsBuildsCommand.Execute(null);
        Assert.Equal("https://mobalytics.gg/poe-2/builds", Assert.Single(opened));

        var throwing = new OnboardingGameStepViewModel(
            discoverClientLog: () => null,
            openExternalUrl: _ => throw new InvalidOperationException("no browser"));
        throwing.OpenMobalyticsBuildsCommand.Execute(null);
    }

    [Fact]
    public async Task Game_step_custom_game_validation_quick_fill_and_creation()
    {
        Assert.Equal(
            ["Elden Ring", "Diablo IV", "Factorio"],
            new OnboardingGameStepViewModel(discoverClientLog: () => null).QuickFillSuggestions);

        var createdNames = new List<string>();
        var applied = new List<OnboardingGameApplyRequest>();
        var vm = new OnboardingGameStepViewModel(
            discoverClientLog: () => null,
            createCustomGameAsync: (name, _) =>
            {
                createdNames.Add(name);
                return Task.FromResult("elden-ring");
            },
            applySettingsAsync: (request, _) =>
            {
                applied.Add(request);
                return Task.CompletedTask;
            });

        vm.SelectGameChoiceCommand.Execute("another");
        Assert.False(await vm.ApplyAsync());
        Assert.NotEmpty(vm.CustomGameErrorText);
        Assert.Empty(createdNames);
        Assert.Empty(applied);

        vm.PickQuickGameSuggestionCommand.Execute("  Elden Ring  ");
        Assert.True(vm.IsAnotherGameSelected);
        Assert.Equal("Elden Ring", vm.CustomGameName);
        Assert.Empty(vm.CustomGameErrorText);
        Assert.Equal("Elden Ring", vm.SummaryLabel);

        vm.PickQuickGameSuggestionCommand.Execute("   ");
        Assert.Equal("Elden Ring", vm.CustomGameName);

        Assert.True(await vm.ApplyAsync());
        Assert.Equal("Elden Ring", Assert.Single(createdNames));
        OnboardingGameApplyRequest request = Assert.Single(applied);
        Assert.Equal(OnboardingGameChoice.AnotherGame, request.Choice);
        Assert.Equal("elden-ring", request.TargetProfileKey);
        Assert.Equal("Elden Ring", request.CustomGameName);
        Assert.Null(request.ClientLogPath);
        Assert.False(request.AutoStageCopiedItems);

        var blankKeyVm = new OnboardingGameStepViewModel(
            discoverClientLog: () => null,
            createCustomGameAsync: (_, _) => Task.FromResult("   "));
        blankKeyVm.SelectGameChoiceCommand.Execute("another");
        blankKeyVm.CustomGameName = "Elden Ring";
        Assert.False(await blankKeyVm.ApplyAsync());
        Assert.NotEmpty(blankKeyVm.CustomGameErrorText);

        var failingVm = new OnboardingGameStepViewModel(
            discoverClientLog: () => null,
            createCustomGameAsync: (_, _) => Task.FromException<string>(new InvalidOperationException("nope")));
        failingVm.SelectGameChoiceCommand.Execute("another");
        failingVm.CustomGameName = "Elden Ring";
        Assert.False(await failingVm.ApplyAsync());
        Assert.NotEmpty(failingVm.CustomGameErrorText);

        var slugApplied = new List<OnboardingGameApplyRequest>();
        var slugVm = new OnboardingGameStepViewModel(
            discoverClientLog: () => null,
            applySettingsAsync: (request, _) =>
            {
                slugApplied.Add(request);
                return Task.CompletedTask;
            });
        slugVm.SelectGameChoiceCommand.Execute("another");
        slugVm.CustomGameName = "Elden Ring";
        Assert.True(await slugVm.ApplyAsync());
        Assert.Equal("elden-ring", Assert.Single(slugApplied).TargetProfileKey);
    }

    [Fact]
    public async Task Game_step_another_game_reuses_existing_profile_from_loaded_config()
    {
        var config = new AppConfig { ActiveProfileKey = "elden-ring" };
        config.Profiles["elden-ring"] = new GameProfile("elden-ring", "Elden Ring");
        int createCalls = 0;
        var applied = new List<OnboardingGameApplyRequest>();
        var vm = new OnboardingGameStepViewModel(
            discoverClientLog: () => null,
            createCustomGameAsync: (_, _) =>
            {
                createCalls++;
                return Task.FromResult("new-key");
            },
            applySettingsAsync: (request, _) =>
            {
                applied.Add(request);
                return Task.CompletedTask;
            });

        vm.LoadFromConfig(config);

        Assert.True(vm.IsAnotherGameSelected);
        Assert.Equal("Elden Ring", vm.CustomGameName);
        Assert.Equal("Elden Ring", vm.SummaryLabel);

        Assert.True(await vm.ApplyAsync());
        Assert.Equal(0, createCalls);
        OnboardingGameApplyRequest request = Assert.Single(applied);
        Assert.Equal("elden-ring", request.TargetProfileKey);
        Assert.Equal("Elden Ring", request.CustomGameName);
    }

    [Fact]
    public async Task Game_step_general_and_poe2_apply_payloads_and_load_from_config()
    {
        var applied = new List<OnboardingGameApplyRequest>();
        Func<OnboardingGameApplyRequest, CancellationToken, Task> apply = (request, _) =>
        {
            applied.Add(request);
            return Task.CompletedTask;
        };

        var generalVm = new OnboardingGameStepViewModel(
            discoverClientLog: () => null,
            applySettingsAsync: apply);
        generalVm.SelectGameChoiceCommand.Execute("general");
        Assert.True(await generalVm.ApplyAsync());
        OnboardingGameApplyRequest generalRequest = applied[^1];
        Assert.Equal(OnboardingGameChoice.General, generalRequest.Choice);
        Assert.Equal("general", generalRequest.TargetProfileKey);
        Assert.Null(generalRequest.CustomGameName);
        Assert.Null(generalRequest.ClientLogPath);
        Assert.False(generalRequest.AutoStageCopiedItems);

        var poe2Vm = new OnboardingGameStepViewModel(
            discoverClientLog: () => null,
            applySettingsAsync: apply);
        poe2Vm.SetClientLogPath(@"D:\PoE2\logs\Client.txt");
        poe2Vm.AutoStageCopiedItems = true;
        Assert.True(await poe2Vm.ApplyAsync());
        OnboardingGameApplyRequest poe2Request = applied[^1];
        Assert.Equal(OnboardingGameChoice.Poe2, poe2Request.Choice);
        Assert.Equal("poe2", poe2Request.TargetProfileKey);
        Assert.Null(poe2Request.CustomGameName);
        Assert.Equal(@"D:\PoE2\logs\Client.txt", poe2Request.ClientLogPath);
        Assert.True(poe2Request.AutoStageCopiedItems);

        var emptyLogVm = new OnboardingGameStepViewModel(
            discoverClientLog: () => null,
            applySettingsAsync: apply);
        Assert.True(await emptyLogVm.ApplyAsync());
        Assert.Null(applied[^1].ClientLogPath);

        var config = new AppConfig { ActiveProfileKey = "general" };
        config.Poe2.ClientLogPath = @"E:\Logs\Client.txt";
        config.Poe2.AutoStageCopiedItems = true;
        applied.Clear();
        var loadedVm = new OnboardingGameStepViewModel(
            discoverClientLog: () => null,
            applySettingsAsync: apply);
        loadedVm.LoadFromConfig(config);

        Assert.True(loadedVm.IsGeneralSelected);
        Assert.Equal("General Gaming", loadedVm.SummaryLabel);
        Assert.Equal(@"E:\Logs\Client.txt", loadedVm.ClientLogPath);
        Assert.True(loadedVm.IsClientLogDetected);
        Assert.True(loadedVm.AutoStageCopiedItems);

        var poe2Config = new AppConfig { ActiveProfileKey = "poe2" };
        var discoveredVm = new OnboardingGameStepViewModel(
            discoverClientLog: () => @"C:\Found\Client.txt");
        discoveredVm.LoadFromConfig(poe2Config);
        Assert.True(discoveredVm.IsPoe2Selected);
        Assert.Equal(@"C:\Found\Client.txt", discoveredVm.ClientLogPath);
        Assert.False(discoveredVm.AutoStageCopiedItems);

        Assert.Throws<ArgumentNullException>(() => loadedVm.LoadFromConfig(null!));
    }

    [Fact]
    public async Task Game_step_apply_failure_returns_false_and_another_game_surfaces_error()
    {
        var poe2Vm = new OnboardingGameStepViewModel(
            discoverClientLog: () => null,
            applySettingsAsync: (_, _) => Task.FromException(new InvalidOperationException("save failed")));
        Assert.False(await poe2Vm.ApplyAsync());

        var anotherVm = new OnboardingGameStepViewModel(
            discoverClientLog: () => null,
            applySettingsAsync: (_, _) => Task.FromException(new InvalidOperationException("save failed")));
        anotherVm.SelectGameChoiceCommand.Execute("another");
        anotherVm.CustomGameName = "Elden Ring";
        Assert.False(await anotherVm.ApplyAsync());
        Assert.NotEmpty(anotherVm.CustomGameErrorText);

        var cancelledVm = new OnboardingGameStepViewModel(
            discoverClientLog: () => null,
            applySettingsAsync: (_, _) => Task.FromException(new OperationCanceledException()));
        Assert.False(await cancelledVm.ApplyAsync());

        var noSeamVm = new OnboardingGameStepViewModel(discoverClientLog: () => null);
        Assert.True(await noSeamVm.ApplyAsync());
    }

    // ----- OnboardingVoiceStepViewModel -----

    [Fact]
    public async Task Voice_step_refreshes_input_devices_with_windows_default_first_and_preserves_selection()
    {
        var service = new FakeAudioDeviceService
        {
            Handler = () => Task.FromResult(new DevicesResponse
            {
                Inputs =
                [
                    new AudioDeviceInfo { Name = "Microphone (Blue Yeti)", Index = 0 },
                    new AudioDeviceInfo { Name = "Headset Mic", Index = 1 },
                    new AudioDeviceInfo { Name = "  ", Index = 2 },
                    new AudioDeviceInfo { Name = "Windows default", Index = 3 },
                    new AudioDeviceInfo { Name = "microphone (blue yeti)", Index = 4 },
                ],
                Outputs = [],
            }),
        };
        var vm = new OnboardingVoiceStepViewModel(audioDevices: service);

        Assert.Equal(["Windows default"], vm.InputDevices);
        Assert.Equal("Windows default", vm.SelectedInputDevice);

        await vm.RefreshDevices();

        Assert.Equal(1, service.Calls);
        Assert.Equal(["Windows default", "Microphone (Blue Yeti)", "Headset Mic"], vm.InputDevices);
        Assert.Equal("Windows default", vm.SelectedInputDevice);

        vm.SelectedInputDevice = "Headset Mic";
        await vm.RefreshDevices();
        Assert.Equal("Headset Mic", vm.SelectedInputDevice);

        service.Handler = () => Task.FromException<DevicesResponse>(new InvalidOperationException("enumeration failed"));
        await vm.RefreshDevices();
        Assert.Equal(["Windows default"], vm.InputDevices);
        Assert.Equal("Windows default", vm.SelectedInputDevice);

        var noServiceVm = new OnboardingVoiceStepViewModel();
        await noServiceVm.RefreshDevices();
        Assert.Equal(["Windows default"], noServiceVm.InputDevices);
        Assert.Equal("Windows default", noServiceVm.SelectedInputDevice);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => noServiceVm.RefreshDevices(cts.Token));
    }

    [Fact]
    public void Voice_step_builds_three_engine_rows_from_catalog_with_honest_subtitles()
    {
        var pocket = new FakePocketModels
        {
            Status = new PocketTtsModelStatus(
                PocketTtsDownloadState.NotDownloaded,
                false,
                0,
                OnboardingVoiceStepViewModel.DefaultPocketTtsCoreBytes,
                0.0,
                []),
        };
        var supertonic = new FakeSupertonicModels
        {
            Status = new TtsEngineDownloadStatus(
                TtsEngineDownloadState.NotDownloaded,
                false,
                0,
                OnboardingVoiceStepViewModel.DefaultSupertonicCoreBytes,
                0.0,
                []),
        };
        var vm = new OnboardingVoiceStepViewModel(
            pocketModels: pocket,
            supertonicModels: supertonic,
            voicePreview: new FakeVoicePreviewService());

        Assert.Equal(["kokoro", "pocket_tts", "supertonic"], vm.TtsEngines.Select(row => row.Id));
        Assert.Equal(["Kokoro-82M", "Kyutai Pocket TTS", "Supertonic 3"], vm.TtsEngines.Select(row => row.DisplayName));

        TtsEngineDescriptor[] onboardingDescriptors = TtsEngineCatalog.Engines
            .Where(static d => !TtsEngineCatalog.IsZonos(d.Key))
            .ToArray();
        for (int index = 0; index < onboardingDescriptors.Length; index++)
        {
            TtsEngineDescriptor descriptor = onboardingDescriptors[index];
            OnboardingTtsEngineOptionViewModel row = vm.TtsEngines[index];
            Assert.Equal(descriptor.SystemUsage.Summary, row.Subtitle);
        }

        Assert.Contains("CPU", vm.TtsEngines[0].Subtitle, StringComparison.Ordinal);
        Assert.Contains("disk", vm.TtsEngines[0].Subtitle, StringComparison.Ordinal);
        Assert.Contains("RAM", vm.TtsEngines[1].Subtitle, StringComparison.Ordinal);
        Assert.Contains("disk", vm.TtsEngines[2].Subtitle, StringComparison.Ordinal);

        OnboardingTtsEngineOptionViewModel kokoro = vm.TtsEngines[0];
        OnboardingTtsEngineOptionViewModel pocketRow = vm.TtsEngines[1];
        OnboardingTtsEngineOptionViewModel supertonicRow = vm.TtsEngines[2];

        Assert.True(kokoro.IsInstalled);
        Assert.False(kokoro.IsDownloading);
        Assert.Equal(1.0, kokoro.DownloadProgress);
        Assert.False(kokoro.CanDownload);
        Assert.True(kokoro.CanPreview);
        Assert.NotEmpty(kokoro.DownloadStatusText);
        Assert.False(kokoro.IsDownloadable);

        Assert.False(pocketRow.IsInstalled);
        Assert.False(pocketRow.IsDownloading);
        Assert.Equal(0.0, pocketRow.DownloadProgress);
        Assert.True(pocketRow.CanDownload);
        Assert.False(pocketRow.CanPreview);
        Assert.Contains("Not downloaded", pocketRow.DownloadStatusText, StringComparison.Ordinal);

        Assert.False(supertonicRow.IsInstalled);
        Assert.True(supertonicRow.CanDownload);
        Assert.False(supertonicRow.CanPreview);

        var noManagersVm = new OnboardingVoiceStepViewModel(voicePreview: new FakeVoicePreviewService());
        Assert.False(noManagersVm.TtsEngines[1].CanDownload);
        Assert.False(noManagersVm.TtsEngines[2].CanDownload);
        Assert.False(noManagersVm.TtsEngines[1].CanPreview);

        var readyVm = new OnboardingVoiceStepViewModel(
            pocketModels: new FakePocketModels
            {
                Status = new PocketTtsModelStatus(
                    PocketTtsDownloadState.Ready,
                    true,
                    125_459_750,
                    125_459_750,
                    1.0,
                    ["alba"]),
            },
            voicePreview: new FakeVoicePreviewService());
        Assert.True(readyVm.TtsEngines[1].IsInstalled);
        Assert.Equal(1.0, readyVm.TtsEngines[1].DownloadProgress);
        Assert.Equal("Ready", readyVm.TtsEngines[1].DownloadStatusText);
        Assert.True(readyVm.TtsEngines[1].CanPreview);
        Assert.False(readyVm.TtsEngines[1].CanDownload);

        var throwingVm = new OnboardingVoiceStepViewModel(
            pocketModels: new FakePocketModels
            {
                ThrowOnGetStatus = true,
            },
            voicePreview: new FakeVoicePreviewService());
        Assert.False(throwingVm.TtsEngines[1].IsInstalled);
        Assert.True(throwingVm.TtsEngines[1].CanDownload);
    }

    [Fact]
    public void Voice_step_selects_engines_with_selection_flags_and_summary_label()
    {
        var vm = new OnboardingVoiceStepViewModel(
            pocketModels: new FakePocketModels(),
            supertonicModels: new FakeSupertonicModels());

        Assert.Equal("kokoro", vm.SelectedEngineId);
        Assert.False(vm.IsSupertonicSelected);
        Assert.Equal("Kokoro-82M", vm.SummaryLabel);
        Assert.True(vm.TtsEngines[0].IsSelected);
        Assert.False(vm.TtsEngines[2].IsSelected);
        Assert.False(vm.TtsEngines[0].SelectCommand.CanExecute(null));

        vm.TtsEngines[2].SelectCommand.Execute(null);

        Assert.Equal("supertonic", vm.SelectedEngineId);
        Assert.True(vm.IsSupertonicSelected);
        Assert.Equal("Supertonic 3", vm.SummaryLabel);
        Assert.True(vm.TtsEngines[2].IsSelected);
        Assert.False(vm.TtsEngines[0].IsSelected);

        vm.SelectedEngineId = " POCKET_TTS ";
        Assert.Equal("pocket_tts", vm.SelectedEngineId);
        Assert.False(vm.IsSupertonicSelected);
        Assert.Equal("Kyutai Pocket TTS", vm.SummaryLabel);
        Assert.True(vm.TtsEngines[1].IsSelected);

        vm.SelectedEngineId = "bogus";
        Assert.Equal("kokoro", vm.SelectedEngineId);
        Assert.Equal("Kokoro-82M", vm.SummaryLabel);
    }

    [Fact]
    public void Voice_step_supertonic_language_picker_normalizes_and_catalog_lists_31_plus_na()
    {
        var vm = new OnboardingVoiceStepViewModel();

        Assert.Equal(TtsEngineCatalog.SupertonicSupportedLanguages.Count, vm.SupertonicLanguages.Count);
        Assert.Equal(32, vm.SupertonicLanguages.Count);
        Assert.Contains("en", vm.SupertonicLanguages);
        Assert.Contains("ja", vm.SupertonicLanguages);
        Assert.Contains("na", vm.SupertonicLanguages);
        Assert.Equal("en", vm.SelectedSupertonicLanguage);

        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.SelectedSupertonicLanguage = " JA ";
        Assert.Equal("ja", vm.SelectedSupertonicLanguage);
        vm.SelectedSupertonicLanguage = "xx";
        Assert.Equal("en", vm.SelectedSupertonicLanguage);
        vm.SelectedSupertonicLanguage = "ko";
        Assert.Equal("ko", vm.SelectedSupertonicLanguage);
        Assert.Contains(nameof(OnboardingVoiceStepViewModel.SelectedSupertonicLanguage), changed);
    }

    [Fact]
    public void Voice_step_mic_test_reports_level_speech_probability_and_errors()
    {
        var audioTest = new FakeAudioTestService();
        var vm = new OnboardingVoiceStepViewModel(audioTest: audioTest);

        Assert.False(vm.IsMicTesting);
        Assert.Equal(string.Empty, vm.MicErrorText);

        vm.ToggleMicTestCommand.Execute(null);

        Assert.Equal(1, audioTest.StartCalls);
        Assert.Equal(string.Empty, audioTest.LastInputDevice);
        Assert.True(vm.IsMicTesting);
        Assert.NotEmpty(vm.MicStatusText);
        Assert.Empty(vm.MicErrorText);

        audioTest.OnLevel!(0.42f);
        Assert.Equal(0.42, vm.MicLevel, 3);
        audioTest.OnLevel!(7f);
        Assert.Equal(1.0, vm.MicLevel);
        audioTest.OnLevel!(-1f);
        Assert.Equal(0.0, vm.MicLevel);
        audioTest.OnLevel!(float.NaN);
        Assert.Equal(0.0, vm.MicLevel);

        audioTest.OnSpeechProbability!(0.9f);
        Assert.True(vm.VoiceDetected);
        Assert.Contains("Voice detected", vm.MicStatusText, StringComparison.Ordinal);
        audioTest.OnSpeechProbability!(0.1f);
        Assert.False(vm.VoiceDetected);
        audioTest.OnSpeechProbability!(null);
        Assert.False(vm.VoiceDetected);

        audioTest.OnError!("No microphone found");
        Assert.False(vm.IsMicTesting);
        Assert.Equal("No microphone found", vm.MicErrorText);
        Assert.Equal(0.0, vm.MicLevel);
        Assert.False(vm.VoiceDetected);
        Assert.Empty(vm.MicStatusText);

        vm.ToggleMicTestCommand.Execute(null);
        Assert.True(vm.IsMicTesting);
        Assert.Empty(vm.MicErrorText);
        Assert.Equal(2, audioTest.StartCalls);

        vm.ToggleMicTestCommand.Execute(null);
        Assert.False(vm.IsMicTesting);
        Assert.Equal(1, audioTest.StopCalls);
        Assert.Equal(0.0, vm.MicLevel);
        Assert.False(vm.VoiceDetected);

        vm.SelectedInputDevice = "Headset Mic";
        vm.ToggleMicTestCommand.Execute(null);
        Assert.Equal("Headset Mic", audioTest.LastInputDevice);
        vm.StopMicTest();

        var noAudioVm = new OnboardingVoiceStepViewModel();
        noAudioVm.ToggleMicTestCommand.Execute(null);
        Assert.False(noAudioVm.IsMicTesting);
        Assert.Equal(OnboardingVoiceStepViewModel.NoMicTestAvailableText, noAudioVm.MicErrorText);

        var throwingAudio = new FakeAudioTestService
        {
            StartException = new InvalidOperationException("Device busy"),
        };
        var throwingVm = new OnboardingVoiceStepViewModel(audioTest: throwingAudio);
        throwingVm.ToggleMicTestCommand.Execute(null);
        Assert.False(throwingVm.IsMicTesting);
        Assert.Equal("Device busy", throwingVm.MicErrorText);
    }

    [Fact]
    public async Task Voice_step_download_pocket_reports_progress_and_completes()
    {
        IProgress<double>? capturedProgress = null;
        CancellationToken capturedToken = default;
        TaskCompletionSource<PocketTtsModelStatus>? pending = null;
        var pocket = new FakePocketModels
        {
            EnsureCoreHandler = (progress, ct) =>
            {
                capturedProgress = progress;
                capturedToken = ct;
                var tcs = new TaskCompletionSource<PocketTtsModelStatus>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                ct.Register(() => tcs.TrySetCanceled(ct));
                pending = tcs;
                return tcs.Task;
            },
        };
        var vm = new OnboardingVoiceStepViewModel(pocketModels: pocket);
        OnboardingTtsEngineOptionViewModel row = vm.TtsEngines[1];

        Assert.True(row.CanDownload);
        Task task = row.DownloadCommand.ExecuteAsync();

        Assert.True(row.IsDownloading);
        Assert.False(row.IsInstalled);
        Assert.False(row.CanDownload);
        Assert.True(row.CancelDownloadCommand.CanExecute(null));
        Assert.Equal(0.0, row.DownloadProgress);
        Assert.Contains("Downloading", row.DownloadStatusText, StringComparison.Ordinal);
        Assert.NotNull(capturedProgress);
        Assert.NotNull(pending);
        Assert.False(capturedToken.IsCancellationRequested);

        capturedProgress!.Report(0.25);
        Assert.Equal(0.25, row.DownloadProgress, 3);
        Assert.Equal("Downloading 25%", row.DownloadStatusText);

        capturedProgress.Report(0.5);
        Assert.Equal(0.5, row.DownloadProgress, 3);
        Assert.Contains("50%", row.DownloadStatusText, StringComparison.Ordinal);

        var readyStatus = new PocketTtsModelStatus(
            PocketTtsDownloadState.Ready,
            true,
            125_459_750,
            125_459_750,
            1.0,
            ["alba"]);
        pocket.Status = readyStatus;
        pending!.SetResult(readyStatus);
        await task;

        Assert.False(row.IsDownloading);
        Assert.True(row.IsInstalled);
        Assert.Equal(1.0, row.DownloadProgress, 3);
        Assert.Equal("Ready", row.DownloadStatusText);
        Assert.Empty(row.ErrorText);
        Assert.False(row.CanDownload);
        Assert.False(row.CancelDownloadCommand.CanExecute(null));
    }

    [Fact]
    public async Task Voice_step_download_cancel_and_stop_active_tests_clean_up_downloads()
    {
        TaskCompletionSource<PocketTtsModelStatus>? pocketPending = null;
        CancellationToken pocketToken = default;
        var pocket = new FakePocketModels
        {
            EnsureCoreHandler = (_, ct) =>
            {
                pocketToken = ct;
                var tcs = new TaskCompletionSource<PocketTtsModelStatus>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                ct.Register(() => tcs.TrySetCanceled(ct));
                pocketPending = tcs;
                return tcs.Task;
            },
        };
        TaskCompletionSource<TtsEngineDownloadStatus>? supertonicPending = null;
        CancellationToken supertonicToken = default;
        var supertonic = new FakeSupertonicModels
        {
            EnsureCoreHandler = (_, ct) =>
            {
                supertonicToken = ct;
                var tcs = new TaskCompletionSource<TtsEngineDownloadStatus>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                ct.Register(() => tcs.TrySetCanceled(ct));
                supertonicPending = tcs;
                return tcs.Task;
            },
        };
        var vm = new OnboardingVoiceStepViewModel(
            pocketModels: pocket,
            supertonicModels: supertonic);
        OnboardingTtsEngineOptionViewModel pocketRow = vm.TtsEngines[1];
        OnboardingTtsEngineOptionViewModel supertonicRow = vm.TtsEngines[2];

        Task pocketTask = pocketRow.DownloadCommand.ExecuteAsync();
        Task supertonicTask = supertonicRow.DownloadCommand.ExecuteAsync();
        Assert.True(pocketRow.IsDownloading);
        Assert.True(supertonicRow.IsDownloading);
        Assert.NotNull(pocketPending);
        Assert.NotNull(supertonicPending);

        pocketRow.CancelDownloadCommand.Execute(null);

        Assert.Equal(1, pocket.CancelCalls);
        Assert.False(pocketRow.IsDownloading);
        Assert.False(pocketRow.IsInstalled);
        Assert.True(pocketRow.CanDownload);
        Assert.Equal(0.0, pocketRow.DownloadProgress);
        Assert.True(pocketToken.IsCancellationRequested);
        await pocketTask;

        Task secondPocketTask = pocketRow.DownloadCommand.ExecuteAsync();
        Assert.True(pocketRow.IsDownloading);
        Assert.True(supertonicRow.IsDownloading);

        vm.StopActiveTests();

        Assert.Equal(2, pocket.CancelCalls);
        Assert.Equal(1, supertonic.CancelCalls);
        Assert.False(pocketRow.IsDownloading);
        Assert.False(supertonicRow.IsDownloading);
        Assert.False(pocketRow.IsInstalled);
        Assert.False(supertonicRow.IsInstalled);
        Assert.True(pocketRow.CanDownload);
        Assert.True(supertonicRow.CanDownload);
        Assert.True(pocketToken.IsCancellationRequested);
        Assert.True(supertonicToken.IsCancellationRequested);
        await secondPocketTask;
        await supertonicTask;
    }

    [Fact]
    public async Task Voice_step_download_error_sets_error_text_and_resets_state()
    {
        var pocket = new FakePocketModels
        {
            EnsureCoreHandler = (_, _) => Task.FromException<PocketTtsModelStatus>(
                new InvalidOperationException("disk full")),
        };
        var vm = new OnboardingVoiceStepViewModel(pocketModels: pocket);
        OnboardingTtsEngineOptionViewModel row = vm.TtsEngines[1];

        await row.DownloadCommand.ExecuteAsync();

        Assert.False(row.IsDownloading);
        Assert.False(row.IsInstalled);
        Assert.True(row.CanDownload);
        Assert.NotEmpty(row.ErrorText);
        Assert.Contains("Download failed", row.ErrorText, StringComparison.Ordinal);
        Assert.Contains("Download failed", row.DownloadStatusText, StringComparison.Ordinal);

        var supertonic = new FakeSupertonicModels
        {
            EnsureCoreHandler = (_, _) => Task.FromResult(new TtsEngineDownloadStatus(
                TtsEngineDownloadState.Error,
                false,
                0,
                OnboardingVoiceStepViewModel.DefaultSupertonicCoreBytes,
                0.0,
                [],
                "Network error")),
        };
        var vm2 = new OnboardingVoiceStepViewModel(supertonicModels: supertonic);
        OnboardingTtsEngineOptionViewModel row2 = vm2.TtsEngines[2];

        await row2.DownloadCommand.ExecuteAsync();

        Assert.False(row2.IsDownloading);
        Assert.False(row2.IsInstalled);
        Assert.Equal("Network error", row2.ErrorText);
        Assert.Equal("Network error", row2.DownloadStatusText);
        Assert.True(row2.CanDownload);
    }

    [Fact]
    public async Task Voice_step_preview_plays_request_and_handles_errors_and_missing_voice()
    {
        var preview = new FakeVoicePreviewService();
        var pocket = new FakePocketModels
        {
            Status = new PocketTtsModelStatus(
                PocketTtsDownloadState.Ready,
                true,
                125_459_750,
                125_459_750,
                1.0,
                ["alba"]),
        };
        var supertonic = new FakeSupertonicModels
        {
            Status = new TtsEngineDownloadStatus(
                TtsEngineDownloadState.NotDownloaded,
                false,
                0,
                OnboardingVoiceStepViewModel.DefaultSupertonicCoreBytes,
                0.0,
                []),
        };
        var config = new AppConfig();
        config.Tts.PocketVoice = "alba";
        config.Tts.Speed = 1.25;
        config.Audio.OutputDevice = "Speakers";
        var vm = new OnboardingVoiceStepViewModel(
            pocketModels: pocket,
            supertonicModels: supertonic,
            voicePreview: preview);
        vm.LoadFromConfig(config);

        OnboardingTtsEngineOptionViewModel pocketRow = vm.TtsEngines[1];
        OnboardingTtsEngineOptionViewModel supertonicRow = vm.TtsEngines[2];
        OnboardingTtsEngineOptionViewModel kokoroRow = vm.TtsEngines[0];

        Assert.True(pocketRow.CanPreview);
        Assert.False(supertonicRow.CanPreview);
        Assert.True(kokoroRow.CanPreview);
        Assert.True(pocketRow.PreviewCommand.CanExecute(null));
        Assert.False(supertonicRow.PreviewCommand.CanExecute(null));

        await pocketRow.PreviewAsync();

        VoicePreviewRequest request = Assert.Single(preview.Requests);
        Assert.Equal(VoicePreviewDefaults.SampleText, request.Text);
        Assert.Equal("alba", request.Voice);
        Assert.Equal(1.25, request.Speed);
        Assert.Equal("Speakers", request.OutputDevice);
        Assert.Equal("pocket_tts", request.Engine);
        Assert.False(pocketRow.IsPreviewing);
        Assert.Empty(pocketRow.ErrorText);

        preview.Handler = (_, _) => Task.FromResult(new VoicePreviewResult(false, false, "Audio device busy"));
        await kokoroRow.PreviewAsync();
        Assert.Equal("Audio device busy", kokoroRow.ErrorText);
        Assert.False(kokoroRow.IsPreviewing);

        preview.Handler = (_, _) => Task.FromResult(new VoicePreviewResult(false, false, string.Empty));
        await kokoroRow.PreviewAsync();
        Assert.NotEmpty(kokoroRow.ErrorText);

        int requestsBefore = preview.Requests.Count;
        await supertonicRow.PreviewAsync();
        Assert.Equal(requestsBefore, preview.Requests.Count);
        Assert.Contains("Download", supertonicRow.ErrorText, StringComparison.Ordinal);

        var noVoicePocket = new FakePocketModels
        {
            Status = new PocketTtsModelStatus(
                PocketTtsDownloadState.Ready,
                true,
                125_459_750,
                125_459_750,
                1.0,
                []),
        };
        var ensureVm = new OnboardingVoiceStepViewModel(
            pocketModels: noVoicePocket,
            voicePreview: preview);
        await ensureVm.TtsEngines[1].PreviewAsync();
        Assert.Contains("alba", noVoicePocket.EnsuredVoices);
        Assert.Equal(requestsBefore + 1, preview.Requests.Count);
    }

    [Fact]
    public async Task Voice_step_preview_stops_cleanly_when_cancelled_and_ensures_missing_voice()
    {
        var preview = new FakeVoicePreviewService();
        TaskCompletionSource<VoicePreviewResult>? pending = null;
        CancellationToken previewToken = default;
        preview.Handler = (_, ct) =>
        {
            previewToken = ct;
            var tcs = new TaskCompletionSource<VoicePreviewResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            ct.Register(() => tcs.TrySetCanceled(ct));
            pending = tcs;
            return tcs.Task;
        };
        var pocket = new FakePocketModels
        {
            Status = new PocketTtsModelStatus(
                PocketTtsDownloadState.Ready,
                true,
                125_459_750,
                125_459_750,
                1.0,
                []),
        };
        var vm = new OnboardingVoiceStepViewModel(
            pocketModels: pocket,
            voicePreview: preview);
        OnboardingTtsEngineOptionViewModel pocketRow = vm.TtsEngines[1];

        Task previewTask = pocketRow.PreviewAsync();

        Assert.True(pocketRow.IsPreviewing);
        Assert.Contains("alba", pocket.EnsuredVoices);
        Assert.NotNull(pending);
        Assert.False(previewToken.IsCancellationRequested);

        vm.StopVoicePreview();

        Assert.Equal(1, preview.StopPreviewCalls);
        Assert.True(previewToken.IsCancellationRequested);
        Assert.False(pocketRow.IsPreviewing);
        await previewTask;

        preview.Handler = (_, _) => Task.FromResult(new VoicePreviewResult(true));
        pocket.Status = new PocketTtsModelStatus(
            PocketTtsDownloadState.Ready,
            true,
            125_459_750,
            125_459_750,
            1.0,
            ["alba"]);
        int requestsBeforeSecondPreview = preview.Requests.Count;
        pocketRow.PreviewCommand.Execute(null);
        await WaitUntilAsync(() => preview.Requests.Count == requestsBeforeSecondPreview + 1 && !pocketRow.IsPreviewing);
        Assert.Equal(requestsBeforeSecondPreview + 1, preview.Requests.Count);
        Assert.False(pocketRow.IsPreviewing);

        var noPreviewVm = new OnboardingVoiceStepViewModel();
        Assert.False(noPreviewVm.TtsEngines[0].CanPreview);
        Assert.False(noPreviewVm.TtsEngines[0].PreviewCommand.CanExecute(null));
        await noPreviewVm.TtsEngines[0].PreviewAsync();
    }

    [Fact]
    public void Voice_step_preview_toggle_command_stops_active_preview()
    {
        var preview = new FakeVoicePreviewService
        {
            Handler = (_, ct) =>
            {
                var tcs = new TaskCompletionSource<VoicePreviewResult>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                ct.Register(() => tcs.TrySetCanceled(ct));
                return tcs.Task;
            },
        };
        var vm = new OnboardingVoiceStepViewModel(voicePreview: preview);
        OnboardingTtsEngineOptionViewModel kokoro = vm.TtsEngines[0];

        kokoro.PreviewCommand.Execute(null);
        Assert.True(kokoro.IsPreviewing);

        kokoro.PreviewCommand.Execute(null);
        Assert.False(kokoro.IsPreviewing);
        Assert.Equal(1, preview.StopPreviewCalls);
    }

    [Fact]
    public async Task Voice_step_text_only_mute_toggles_summary_and_applies_request()
    {
        var applied = new List<OnboardingVoiceApplyRequest>();
        var vm = new OnboardingVoiceStepViewModel(
            applySettingsAsync: (request, _) =>
            {
                applied.Add(request);
                return Task.CompletedTask;
            });

        Assert.False(vm.IsTextOnlyMuted);
        Assert.Equal("Kokoro-82M", vm.SummaryLabel);

        vm.IsTextOnlyMuted = true;
        Assert.Equal("Text-only (muted)", vm.SummaryLabel);
        vm.SelectedEngineId = "supertonic";
        Assert.Equal("Text-only (muted)", vm.SummaryLabel);
        vm.IsTextOnlyMuted = false;
        Assert.Equal("Supertonic 3", vm.SummaryLabel);
        vm.IsTextOnlyMuted = true;

        Assert.True(await vm.ApplyAsync());
        OnboardingVoiceApplyRequest request = Assert.Single(applied);
        Assert.Null(request.InputDevice);
        Assert.Equal("supertonic", request.TtsEngineId);
        Assert.Equal("en", request.SupertonicLanguage);
        Assert.True(request.TtsMuted);
    }

    [Fact]
    public async Task Voice_step_load_from_config_and_apply_request_and_failures()
    {
        var applied = new List<OnboardingVoiceApplyRequest>();
        var pocket = new FakePocketModels();
        var supertonic = new FakeSupertonicModels();
        var config = new AppConfig();
        config.Audio.InputDevice = "Headset Mic";
        config.Audio.OutputDevice = "Speakers";
        config.Audio.TtsMuted = true;
        config.Tts.Engine = "supertonic";
        config.Tts.SupertonicLanguage = "JA";
        config.Tts.Speed = 1.25;
        config.Tts.SupertonicVoice = "m2";

        var vm = new OnboardingVoiceStepViewModel(
            audioDevices: new FakeAudioDeviceService
            {
                Handler = () => Task.FromResult(new DevicesResponse
                {
                    Inputs = [new AudioDeviceInfo { Name = "Headset Mic", Index = 0 }],
                    Outputs = [],
                }),
            },
            pocketModels: pocket,
            supertonicModels: supertonic,
            voicePreview: new FakeVoicePreviewService(),
            applySettingsAsync: (request, _) =>
            {
                applied.Add(request);
                return Task.CompletedTask;
            });

        vm.LoadFromConfig(config);

        Assert.Equal("Headset Mic", vm.SelectedInputDevice);
        Assert.Equal("supertonic", vm.SelectedEngineId);
        Assert.True(vm.IsSupertonicSelected);
        Assert.Equal("ja", vm.SelectedSupertonicLanguage);
        Assert.True(vm.IsTextOnlyMuted);
        Assert.Equal("Text-only (muted)", vm.SummaryLabel);
        Assert.True(vm.TtsEngines[2].IsSelected);

        await vm.RefreshDevices();
        Assert.Equal("Headset Mic", vm.SelectedInputDevice);

        Assert.True(await vm.ApplyAsync());
        OnboardingVoiceApplyRequest request = Assert.Single(applied);
        Assert.Equal("Headset Mic", request.InputDevice);
        Assert.Equal("supertonic", request.TtsEngineId);
        Assert.Equal("ja", request.SupertonicLanguage);
        Assert.True(request.TtsMuted);

        pocket.Status = new PocketTtsModelStatus(
            PocketTtsDownloadState.Ready,
            true,
            125_459_750,
            125_459_750,
            1.0,
            ["alba"]);
        vm.LoadFromConfig(config);
        Assert.True(vm.TtsEngines[1].IsInstalled);

        var failingVm = new OnboardingVoiceStepViewModel(
            applySettingsAsync: (_, _) => Task.FromException(new InvalidOperationException("save failed")));
        Assert.False(await failingVm.ApplyAsync());

        var cancelledVm = new OnboardingVoiceStepViewModel(
            applySettingsAsync: (_, _) => Task.FromException(new OperationCanceledException()));
        Assert.False(await cancelledVm.ApplyAsync());

        var noSeamVm = new OnboardingVoiceStepViewModel();
        Assert.True(await noSeamVm.ApplyAsync());
        Assert.Throws<ArgumentNullException>(() => noSeamVm.LoadFromConfig(null!));
    }

    [Fact]
    public async Task Voice_step_dispose_stops_mic_preview_and_cancels_active_download()
    {
        var audioTest = new FakeAudioTestService();
        CancellationToken downloadToken = default;
        var pocket = new FakePocketModels
        {
            EnsureCoreHandler = (_, ct) =>
            {
                downloadToken = ct;
                var tcs = new TaskCompletionSource<PocketTtsModelStatus>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                ct.Register(() => tcs.TrySetCanceled(ct));
                return tcs.Task;
            },
        };
        var vm = new OnboardingVoiceStepViewModel(
            audioTest: audioTest,
            pocketModels: pocket);
        OnboardingTtsEngineOptionViewModel pocketRow = vm.TtsEngines[1];

        vm.ToggleMicTestCommand.Execute(null);
        Task downloadTask = pocketRow.DownloadCommand.ExecuteAsync();

        Assert.True(vm.IsMicTesting);
        Assert.True(pocketRow.IsDownloading);

        vm.Dispose();

        Assert.False(vm.IsMicTesting);
        Assert.False(pocketRow.IsDownloading);
        Assert.Equal(1, audioTest.StopCalls);
        Assert.Equal(1, pocket.CancelCalls);
        Assert.True(downloadToken.IsCancellationRequested);
        await downloadTask;

        vm.Dispose();
        Assert.Equal(1, audioTest.StopCalls);
        Assert.Equal(1, pocket.CancelCalls);

        vm.ToggleMicTestCommand.Execute(null);
        Assert.False(vm.IsMicTesting);
        Assert.Equal(1, audioTest.StartCalls);

        var previewAudioTest = new FakeAudioTestService();
        var preview = new FakeVoicePreviewService
        {
            Handler = (_, ct) =>
            {
                var tcs = new TaskCompletionSource<VoicePreviewResult>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                ct.Register(() => tcs.TrySetCanceled(ct));
                return tcs.Task;
            },
        };
        var secondPocket = new FakePocketModels
        {
            EnsureCoreHandler = (_, ct) =>
            {
                var tcs = new TaskCompletionSource<PocketTtsModelStatus>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                ct.Register(() => tcs.TrySetCanceled(ct));
                return tcs.Task;
            },
        };
        var previewVm = new OnboardingVoiceStepViewModel(
            audioTest: previewAudioTest,
            pocketModels: secondPocket,
            voicePreview: preview);
        OnboardingTtsEngineOptionViewModel kokoro = previewVm.TtsEngines[0];
        OnboardingTtsEngineOptionViewModel secondPocketRow = previewVm.TtsEngines[1];
        Task previewTask = kokoro.PreviewAsync();
        Task secondDownloadTask = secondPocketRow.DownloadCommand.ExecuteAsync();

        Assert.True(kokoro.IsPreviewing);
        Assert.True(secondPocketRow.IsDownloading);

        previewVm.Dispose();

        Assert.False(kokoro.IsPreviewing);
        Assert.False(secondPocketRow.IsDownloading);
        Assert.Equal(1, preview.StopPreviewCalls);
        Assert.Equal(1, previewAudioTest.StopCalls);
        Assert.Equal(1, secondPocket.CancelCalls);
        await previewTask;
        await secondDownloadTask;
    }

    [Fact]
    public async Task Voice_step_stop_active_tests_cleans_mic_preview_and_download_together()
    {
        var audioTest = new FakeAudioTestService();
        var preview = new FakeVoicePreviewService
        {
            Handler = (_, ct) =>
            {
                var tcs = new TaskCompletionSource<VoicePreviewResult>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                ct.Register(() => tcs.TrySetCanceled(ct));
                return tcs.Task;
            },
        };
        var pocket = new FakePocketModels
        {
            EnsureCoreHandler = (_, ct) =>
            {
                var tcs = new TaskCompletionSource<PocketTtsModelStatus>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                ct.Register(() => tcs.TrySetCanceled(ct));
                return tcs.Task;
            },
        };
        var vm = new OnboardingVoiceStepViewModel(
            audioTest: audioTest,
            pocketModels: pocket,
            voicePreview: preview);
        OnboardingTtsEngineOptionViewModel kokoro = vm.TtsEngines[0];
        OnboardingTtsEngineOptionViewModel pocketRow = vm.TtsEngines[1];

        vm.ToggleMicTestCommand.Execute(null);
        Task downloadTask = pocketRow.DownloadCommand.ExecuteAsync();

        Assert.True(vm.IsMicTesting);
        Assert.True(pocketRow.IsDownloading);

        vm.StopActiveTests();

        Assert.False(vm.IsMicTesting);
        Assert.False(pocketRow.IsDownloading);
        Assert.Equal(1, audioTest.StopCalls);
        Assert.Equal(1, pocket.CancelCalls);
        await downloadTask;

        Task previewTask = kokoro.PreviewAsync();
        Task secondDownloadTask = pocketRow.DownloadCommand.ExecuteAsync();

        Assert.True(kokoro.IsPreviewing);
        Assert.True(pocketRow.IsDownloading);

        vm.StopActiveTests();

        Assert.False(kokoro.IsPreviewing);
        Assert.False(pocketRow.IsDownloading);
        Assert.Equal(1, preview.StopPreviewCalls);
        Assert.Equal(2, pocket.CancelCalls);
        await previewTask;
        await secondDownloadTask;

        vm.StopActiveTests();
        Assert.False(vm.IsMicTesting);
        Assert.False(kokoro.IsPreviewing);
        Assert.False(pocketRow.IsDownloading);
    }

    // ----- OnboardingControlsStepViewModel -----

    [Fact]
    public void Controls_step_builds_keyboard_rows_from_hotkey_defaults()
    {
        var vm = new OnboardingControlsStepViewModel();

        Assert.Equal(4, vm.KeyboardRows.Count);
        Assert.Equal(
            ["Talk (Hands-free)", "Talk + Screenshot", "Screenshot only", "Stage clipboard item"],
            vm.KeyboardRows.Select(row => row.ActionTitle));
        Assert.Equal(["F8", "F9", "Ctrl+F9", "Ctrl+F10"], vm.KeyboardRows.Select(row => row.PrimaryKeyLabel));
        Assert.All(vm.KeyboardRows, row => Assert.Null(row.SecondaryKeyLabel));
        Assert.All(vm.KeyboardRows, row => Assert.NotEmpty(row.Description));
        Assert.Equal(
            "Ctrl+Shift+X stops Backseat mid-sentence. Every bind is customizable in Settings -> Hotkeys.",
            vm.StopSpeakingHint);
        Assert.False(vm.ControllerEnabled);
        Assert.Equal("Keyboard", vm.SummaryLabel);
        Assert.Empty(vm.ControllerChordRows);
        Assert.Equal("auto", vm.GlyphStyle);
    }

    [Fact]
    public void Controls_step_load_from_config_updates_keyboard_rows_hint_and_auto_stage_note()
    {
        var config = new AppConfig();
        config.Hotkeys.Conversation = " f6 ";
        config.Hotkeys.PttVision = "F7";
        config.Hotkeys.SnapVision = "ctrl+f8";
        config.Hotkeys.SnapClipboard = "ctrl+f11";
        config.Hotkeys.StopSpeaking = "ctrl+shift+z";
        config.Poe2.AutoStageCopiedItems = true;
        var vm = new OnboardingControlsStepViewModel();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.LoadFromConfig(config);

        Assert.Equal(["F6", "F7", "Ctrl+F8", "Ctrl+F11"], vm.KeyboardRows.Select(row => row.PrimaryKeyLabel));
        Assert.Equal("or automatic on Ctrl+C", vm.KeyboardRows[3].SecondaryKeyLabel);
        Assert.Null(vm.KeyboardRows[0].SecondaryKeyLabel);
        Assert.Equal(
            "Ctrl+Shift+Z stops Backseat mid-sentence. Every bind is customizable in Settings -> Hotkeys.",
            vm.StopSpeakingHint);
        Assert.Contains(nameof(OnboardingControlsStepViewModel.KeyboardRows), changed);
        Assert.Contains(nameof(OnboardingControlsStepViewModel.StopSpeakingHint), changed);
        Assert.Contains(nameof(OnboardingControlsStepViewModel.ControllerChordRows), changed);
        Assert.Contains(nameof(OnboardingControlsStepViewModel.SummaryLabel), changed);
        Assert.Contains(nameof(OnboardingControlsStepViewModel.ControllerEnabled), changed);
        Assert.Contains(nameof(OnboardingControlsStepViewModel.GlyphStyle), changed);

        vm.UpdateAutoStageHint(false);
        Assert.Null(vm.KeyboardRows[3].SecondaryKeyLabel);
        vm.UpdateAutoStageHint(true);
        Assert.Equal("or automatic on Ctrl+C", vm.KeyboardRows[3].SecondaryKeyLabel);
    }

    [Fact]
    public async Task Controls_step_controller_toggle_formats_safe_preset_and_apply_request()
    {
        var service = new FakeControllerHotkeys();
        var applied = new List<OnboardingControlsApplyRequest>();
        var vm = new OnboardingControlsStepViewModel(
            controllerHotkeys: service,
            applySettingsAsync: (request, _) =>
            {
                applied.Add(request);
                return Task.CompletedTask;
            });
        vm.LoadFromConfig(new AppConfig());

        Assert.False(vm.ControllerEnabled);
        Assert.Empty(vm.ControllerChordRows);
        Assert.Equal("Keyboard", vm.SummaryLabel);
        Assert.True(await vm.ApplyAsync());
        Assert.Equal(new OnboardingControlsApplyRequest(false, "auto", false), applied[^1]);

        vm.ControllerEnabled = true;

        Assert.Equal(
            ["Talk", "Talk + Screenshot", "Stop speaking", "Mute / unmute voice"],
            vm.ControllerChordRows.Select(row => row.ActionTitle));
        Assert.Equal(
            ["View + D-Pad Up", "View + D-Pad Right", "View + D-Pad Down", "View + D-Pad Left"],
            vm.ControllerChordRows.Select(row => row.FormattedChord));
        Assert.Equal("Keyboard + Controller", vm.SummaryLabel);

        Assert.True(await vm.ApplyAsync());
        Assert.Equal(new OnboardingControlsApplyRequest(true, "auto", true), applied[^1]);

        vm.ControllerEnabled = false;
        Assert.Empty(vm.ControllerChordRows);
        Assert.True(await vm.ApplyAsync());
        Assert.Equal(new OnboardingControlsApplyRequest(false, "auto", false), applied[^1]);
    }

    [Fact]
    public async Task Controls_step_custom_controller_bindings_disable_safe_preset_and_format_with_glyphs()
    {
        var config = new AppConfig();
        config.ControllerHotkeys = new ControllerHotkeysConfig
        {
            Enabled = true,
            Conversation = "LB",
            PttVision = "RB",
            StopSpeaking = "VIEW+DPAD_DOWN",
        };
        var applied = new List<OnboardingControlsApplyRequest>();
        var vm = new OnboardingControlsStepViewModel(
            applySettingsAsync: (request, _) =>
            {
                applied.Add(request);
                return Task.CompletedTask;
            });
        vm.LoadFromConfig(config);

        Assert.True(vm.ControllerEnabled);
        Assert.Equal(["LB", "RB", "View + D-Pad Down"], vm.ControllerChordRows.Select(row => row.FormattedChord));
        Assert.Equal("Keyboard + Controller", vm.SummaryLabel);
        Assert.True(await vm.ApplyAsync());
        Assert.Equal(new OnboardingControlsApplyRequest(true, "auto", false), applied[^1]);

        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.SelectGlyphStyleCommand.Execute("playstation");
        Assert.Equal("playstation", vm.GlyphStyle);
        Assert.Equal(["L1", "R1", "Create + D-Pad Down"], vm.ControllerChordRows.Select(row => row.FormattedChord));
        Assert.Equal("Keyboard + PlayStation", vm.SummaryLabel);
        Assert.Contains(nameof(OnboardingControlsStepViewModel.GlyphStyle), changed);
        Assert.Contains(nameof(OnboardingControlsStepViewModel.ControllerChordRows), changed);
        Assert.Contains(nameof(OnboardingControlsStepViewModel.SummaryLabel), changed);

        vm.SelectGlyphStyleCommand.Execute("nintendo");
        Assert.Equal(["L", "R", "Minus + D-Pad Down"], vm.ControllerChordRows.Select(row => row.FormattedChord));
        Assert.Equal("Keyboard + Nintendo", vm.SummaryLabel);

        vm.SelectGlyphStyleCommand.Execute("xbox");
        Assert.Equal(["LB", "RB", "View + D-Pad Down"], vm.ControllerChordRows.Select(row => row.FormattedChord));
        Assert.Equal("Keyboard + Xbox", vm.SummaryLabel);

        vm.SelectGlyphStyleCommand.Execute(null);
        Assert.Equal("xbox", vm.GlyphStyle);

        vm.GlyphStyle = " BOGUS ";
        Assert.Equal("auto", vm.GlyphStyle);
        Assert.Equal("Keyboard + Controller", vm.SummaryLabel);
    }

    [Fact]
    public void Controls_step_live_status_changes_update_connection_text_and_auto_glyphs()
    {
        var service = new FakeControllerHotkeys
        {
            Status = new ControllerStatusSnapshot(
                true,
                true,
                "dev-xbox",
                "Xbox Wireless Controller",
                "xbox",
                []),
        };
        var config = new AppConfig();
        config.ControllerHotkeys.Enabled = true;
        var vm = new OnboardingControlsStepViewModel(controllerHotkeys: service);
        vm.LoadFromConfig(config);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.True(vm.IsControllerConnected);
        Assert.Equal("Xbox Wireless Controller", vm.ControllerStatusText);
        Assert.Equal("View + D-Pad Up", vm.ControllerChordRows[0].FormattedChord);
        Assert.Equal("Keyboard + Xbox", vm.SummaryLabel);

        service.RaiseStatus(new ControllerStatusSnapshot(
            true,
            true,
            "dev-dualsense",
            "DualSense Wireless Controller",
            "playstation",
            []));

        Assert.True(vm.IsControllerConnected);
        Assert.Equal("DualSense Wireless Controller", vm.ControllerStatusText);
        Assert.Equal("Create + D-Pad Up", vm.ControllerChordRows[0].FormattedChord);
        Assert.Equal("Keyboard + PlayStation", vm.SummaryLabel);
        Assert.Contains(nameof(OnboardingControlsStepViewModel.IsControllerConnected), changed);
        Assert.Contains(nameof(OnboardingControlsStepViewModel.ControllerStatusText), changed);
        Assert.Contains(nameof(OnboardingControlsStepViewModel.ControllerChordRows), changed);
        Assert.Contains(nameof(OnboardingControlsStepViewModel.SummaryLabel), changed);

        vm.GlyphStyle = "xbox";
        Assert.Equal("View + D-Pad Up", vm.ControllerChordRows[0].FormattedChord);
        Assert.Equal("Keyboard + Xbox", vm.SummaryLabel);

        service.RaiseStatus(new ControllerStatusSnapshot(false, false, null, string.Empty, string.Empty, []));

        Assert.False(vm.IsControllerConnected);
        Assert.Equal(OnboardingControlsStepViewModel.NoControllerDetectedText, vm.ControllerStatusText);
        Assert.Equal("Keyboard + Xbox", vm.SummaryLabel);

        vm.GlyphStyle = "auto";
        Assert.Equal("Keyboard + Controller", vm.SummaryLabel);
        Assert.Equal("View + D-Pad Up", vm.ControllerChordRows[0].FormattedChord);

        service.RaiseStatus(new ControllerStatusSnapshot(
            true,
            true,
            "dev-empty-label",
            "  ",
            "playstation",
            []));
        Assert.True(vm.IsControllerConnected);
        Assert.Equal(OnboardingControlsStepViewModel.ControllerConnectedFallbackText, vm.ControllerStatusText);
    }

    [Fact]
    public void Controls_step_subscribes_and_unsubscribes_status_changed_on_dispose()
    {
        var service = new FakeControllerHotkeys
        {
            Status = new ControllerStatusSnapshot(false, false, null, string.Empty, string.Empty, []),
        };
        var vm = new OnboardingControlsStepViewModel(controllerHotkeys: service);
        Assert.Equal(1, service.StatusSubscriberCount);

        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        service.RaiseStatus(new ControllerStatusSnapshot(
            true,
            true,
            "dev",
            "Xbox Controller",
            "xbox",
            []));
        Assert.Equal("Xbox Controller", vm.ControllerStatusText);
        Assert.Contains(nameof(OnboardingControlsStepViewModel.ControllerStatusText), changed);

        vm.Dispose();
        Assert.Equal(0, service.StatusSubscriberCount);
        changed.Clear();
        int countBefore = changed.Count;

        service.RaiseStatus(new ControllerStatusSnapshot(
            false,
            false,
            null,
            string.Empty,
            string.Empty,
            []));
        Assert.Equal("Xbox Controller", vm.ControllerStatusText);
        Assert.Equal(countBefore, changed.Count);

        vm.Dispose();
        Assert.Equal(0, service.StatusSubscriberCount);

        var noServiceVm = new OnboardingControlsStepViewModel();
        Assert.False(noServiceVm.IsControllerConnected);
        Assert.Equal(OnboardingControlsStepViewModel.NoControllerDetectedText, noServiceVm.ControllerStatusText);
        noServiceVm.Dispose();
    }

    [Fact]
    public async Task Controls_step_apply_failure_returns_false_and_load_requires_config()
    {
        var failingVm = new OnboardingControlsStepViewModel(
            applySettingsAsync: (_, _) => Task.FromException(new InvalidOperationException("save failed")));
        Assert.False(await failingVm.ApplyAsync());

        var cancelledVm = new OnboardingControlsStepViewModel(
            applySettingsAsync: (_, _) => Task.FromException(new OperationCanceledException()));
        Assert.False(await cancelledVm.ApplyAsync());

        var noSeamVm = new OnboardingControlsStepViewModel();
        Assert.True(await noSeamVm.ApplyAsync());
        Assert.Throws<ArgumentNullException>(() => noSeamVm.LoadFromConfig(null!));

        var config = new AppConfig();
        config.Hotkeys.Conversation = string.Empty;
        config.Hotkeys.PttVision = string.Empty;
        config.Hotkeys.SnapVision = string.Empty;
        config.Hotkeys.SnapClipboard = string.Empty;
        config.Hotkeys.StopSpeaking = string.Empty;
        config.ControllerHotkeys.Enabled = true;
        var blankVm = new OnboardingControlsStepViewModel();
        blankVm.LoadFromConfig(config);
        Assert.Equal(["Not set", "Not set", "Not set", "Not set"], blankVm.KeyboardRows.Select(row => row.PrimaryKeyLabel));
        Assert.Contains("unset", blankVm.StopSpeakingHint, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(4, blankVm.ControllerChordRows.Count);
    }

    [Fact]
    public async Task Onboarding_step_viewmodels_marshal_ui_updates_through_dispatcher()
    {
        var gameDispatcher = new QueuedUiDispatcher();
        var gameVm = new OnboardingGameStepViewModel(
            discoverClientLog: () => null,
            downloadMobalyticsGuideAsync: (_, _) => Task.FromResult(
                new OnboardingGuideImportResult(true, "Build", 2, null)),
            dispatcher: gameDispatcher);
        gameVm.MobalyticsUrl = "https://mobalytics.gg/poe-2/builds/dispatched";
        Assert.True(await gameVm.DownloadMobalyticsAsync());
        Assert.True(gameDispatcher.InvokeAsyncCalls > 0);
        Assert.Equal("Build", gameVm.ImportedGuideTitle);

        var voiceDispatcher = new QueuedUiDispatcher();
        var audioTest = new FakeAudioTestService();
        var voiceVm = new OnboardingVoiceStepViewModel(
            audioDevices: new FakeAudioDeviceService
            {
                Handler = () => Task.FromResult(new DevicesResponse
                {
                    Inputs = [new AudioDeviceInfo { Name = "Headset Mic", Index = 0 }],
                    Outputs = [],
                }),
            },
            audioTest: audioTest,
            dispatcher: voiceDispatcher);
        await voiceVm.RefreshDevices();
        Assert.True(voiceDispatcher.InvokeAsyncCalls > 0);
        Assert.Equal(["Windows default", "Headset Mic"], voiceVm.InputDevices);

        voiceVm.ToggleMicTestCommand.Execute(null);
        audioTest.OnLevel!(0.5f);
        Assert.True(voiceDispatcher.BeginInvokeCalls > 0);
        Assert.Equal(0.5, voiceVm.MicLevel, 3);
        voiceVm.StopMicTest();

        var controlsDispatcher = new QueuedUiDispatcher();
        var service = new FakeControllerHotkeys();
        var controlsVm = new OnboardingControlsStepViewModel(
            controllerHotkeys: service,
            dispatcher: controlsDispatcher);
        service.RaiseStatus(new ControllerStatusSnapshot(
            true,
            true,
            "dev",
            "Xbox Controller",
            "xbox",
            []));
        Assert.True(controlsDispatcher.BeginInvokeCalls > 0);
        Assert.Equal("Xbox Controller", controlsVm.ControllerStatusText);
    }

    // ----- Fakes and helpers -----

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (int attempt = 0; attempt < 200; attempt++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(5);
        }

        Assert.True(condition(), "Timed out waiting for condition.");
    }

    private sealed class DelayedApiKeyCheck
    {
        private readonly Queue<TaskCompletionSource<OnboardingApiKeyTestResult>> _gates = new();

        public List<(string ProviderKey, string ApiKey, CancellationToken Token)> Calls { get; } = [];

        public Task<OnboardingApiKeyTestResult> WaitAsync(
            string providerKey,
            string apiKey,
            CancellationToken ct)
        {
            var gate = new TaskCompletionSource<OnboardingApiKeyTestResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            Calls.Add((providerKey, apiKey, ct));
            _gates.Enqueue(gate);
            return gate.Task;
        }

        public void CompleteNext(OnboardingApiKeyTestResult result)
        {
            _gates.Dequeue().SetResult(result);
        }
    }

    private sealed class FakeAudioDeviceService : IAudioDeviceService
    {
        public Func<Task<DevicesResponse>> Handler { get; set; } =
            () => Task.FromResult(new DevicesResponse());

        public int Calls { get; private set; }

        public Task<DevicesResponse> GetAsync()
        {
            Calls++;
            return Handler();
        }
    }

    private sealed class FakeAudioTestService : IAudioTestService
    {
        public int StartCalls { get; private set; }

        public int StopCalls { get; private set; }

        public string? LastInputDevice { get; private set; }

        public Action<float>? OnLevel { get; private set; }

        public Action<string>? OnError { get; private set; }

        public Action<float?>? OnSpeechProbability { get; private set; }

        public Exception? StartException { get; set; }

        public void StartMicTest(string? inputDeviceName, Action<float> onLevel, Action<string> onError)
        {
            StartMicTest(inputDeviceName, onLevel, onError, null);
        }

        public void StartMicTest(
            string? inputDeviceName,
            Action<float> onLevel,
            Action<string> onError,
            Action<float?>? onSpeechProbability)
        {
            StartCalls++;
            LastInputDevice = inputDeviceName;
            OnLevel = onLevel;
            OnError = onError;
            OnSpeechProbability = onSpeechProbability;
            if (StartException is not null)
            {
                throw StartException;
            }
        }

        public void StopMicTest() => StopCalls++;

        public Task PlayTestChimeAsync(string? outputDeviceName, double volume, CancellationToken ct = default) =>
            Task.CompletedTask;

        public void Dispose()
        {
        }
    }

    private sealed class FakeVoicePreviewService : IVoicePreviewService
    {
        public bool CanPreview => true;

        public int StopPreviewCalls { get; private set; }

        public List<VoicePreviewRequest> Requests { get; } = [];

        public Func<VoicePreviewRequest, CancellationToken, Task<VoicePreviewResult>> Handler { get; set; } =
            (_, _) => Task.FromResult(new VoicePreviewResult(true));

        public Task<VoicePreviewResult> PlayPreviewAsync(VoicePreviewRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Handler(request, ct);
        }

        public void StopPreview() => StopPreviewCalls++;

        public void Dispose()
        {
        }
    }

    private sealed class FakePocketModels : IPocketTtsModelManager
    {
        public PocketTtsModelStatus Status { get; set; } = new(
            PocketTtsDownloadState.NotDownloaded,
            false,
            0,
            OnboardingVoiceStepViewModel.DefaultPocketTtsCoreBytes,
            0.0,
            []);

        public Func<IProgress<double>?, CancellationToken, Task<PocketTtsModelStatus>>? EnsureCoreHandler { get; set; }

        public Func<string, CancellationToken, Task<string>>? EnsureVoiceHandler { get; set; }

        public List<string> EnsuredVoices { get; } = [];

        public int CancelCalls { get; private set; }

        public bool ThrowOnGetStatus { get; set; }

        public PocketTtsModelStatus GetStatus()
        {
            if (ThrowOnGetStatus)
            {
                throw new InvalidOperationException("status unavailable");
            }

            return Status;
        }

        public Task<PocketTtsModelStatus> EnsureCoreModelsAsync(
            IProgress<double>? progress = null,
            CancellationToken ct = default)
        {
            if (EnsureCoreHandler is not null)
            {
                return EnsureCoreHandler(progress, ct);
            }

            Status = new PocketTtsModelStatus(
                PocketTtsDownloadState.Ready,
                true,
                OnboardingVoiceStepViewModel.DefaultPocketTtsCoreBytes,
                OnboardingVoiceStepViewModel.DefaultPocketTtsCoreBytes,
                1.0,
                []);
            return Task.FromResult(Status);
        }

        public Task<string> EnsureVoiceAsync(
            string voiceId,
            IProgress<double>? progress = null,
            CancellationToken ct = default)
        {
            EnsuredVoices.Add(voiceId);
            return EnsureVoiceHandler is not null
                ? EnsureVoiceHandler(voiceId, ct)
                : Task.FromResult(voiceId);
        }

        public void CancelActiveDownload() => CancelCalls++;
    }

    private sealed class FakeSupertonicModels : ISupertonicModelManager
    {
        public string EngineKey => TtsEngineCatalog.Supertonic;

        public TtsEngineDownloadStatus Status { get; set; } = new(
            TtsEngineDownloadState.NotDownloaded,
            false,
            0,
            OnboardingVoiceStepViewModel.DefaultSupertonicCoreBytes,
            0.0,
            []);

        public Func<IProgress<double>?, CancellationToken, Task<TtsEngineDownloadStatus>>? EnsureCoreHandler { get; set; }

        public Func<string, CancellationToken, Task<string>>? EnsureVoiceHandler { get; set; }

        public List<string> EnsuredVoices { get; } = [];

        public int CancelCalls { get; private set; }

        public TtsEngineDownloadStatus GetStatus() => Status;

        public Task<TtsEngineDownloadStatus> EnsureCoreModelsAsync(
            IProgress<double>? progress = null,
            CancellationToken ct = default)
        {
            if (EnsureCoreHandler is not null)
            {
                return EnsureCoreHandler(progress, ct);
            }

            Status = Status with
            {
                State = TtsEngineDownloadState.Ready,
                CoreFilesPresent = true,
                ProgressFraction = 1.0,
            };
            return Task.FromResult(Status);
        }

        public Task<string> EnsureVoiceAsync(
            string voiceId,
            IProgress<double>? progress = null,
            CancellationToken ct = default)
        {
            EnsuredVoices.Add(voiceId);
            return EnsureVoiceHandler is not null
                ? EnsureVoiceHandler(voiceId, ct)
                : Task.FromResult(voiceId);
        }

        public void CancelActiveDownload() => CancelCalls++;
    }

    private sealed class FakeControllerHotkeys : IControllerHotkeyService
    {
        private Action<ControllerStatusSnapshot>? _statusChanged;

        public ControllerStatusSnapshot Status { get; set; } = new(
            false,
            false,
            null,
            string.Empty,
            string.Empty,
            []);

        public ControllerStatusSnapshot CurrentStatus => Status;

        public bool IsRunning => false;

        public bool SuppressDispatch { get; set; }

        public int StatusSubscriberCount => _statusChanged?.GetInvocationList().Length ?? 0;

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

        public void RaiseStatus(ControllerStatusSnapshot status)
        {
            Status = status;
            _statusChanged?.Invoke(status);
        }

        public void Start()
        {
        }

        public void Stop()
        {
        }

        public void Reload(ControllerHotkeysConfig cfg)
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class QueuedUiDispatcher : IUiDispatcher
    {
        public bool Access { get; set; }

        public int BeginInvokeCalls { get; private set; }

        public int InvokeAsyncCalls { get; private set; }

        public bool CheckAccess() => Access;

        public void BeginInvoke(Action action)
        {
            BeginInvokeCalls++;
            action();
        }

        public Task InvokeAsync(Action action)
        {
            InvokeAsyncCalls++;
            action();
            return Task.CompletedTask;
        }

        public Task InvokeAsync(Func<Task> action)
        {
            InvokeAsyncCalls++;
            return action() ?? Task.CompletedTask;
        }

        public Task<T> InvokeAsync<T>(Func<T> action)
        {
            InvokeAsyncCalls++;
            return Task.FromResult(action());
        }

        public Task<T> InvokeAsync<T>(Func<Task<T>> action)
        {
            InvokeAsyncCalls++;
            return action();
        }
    }
}
