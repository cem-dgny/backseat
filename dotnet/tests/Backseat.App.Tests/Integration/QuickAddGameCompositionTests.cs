using System.IO;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Tests.Services;
using Backseat.App.Tests.Ui;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Xunit;

namespace Backseat.App.Tests.Integration;

public sealed class QuickAddGameCompositionTests
{
    private const string GeneralActiveConfigText = """
[profiles]
active = "general"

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
    public async Task AppHost_quick_add_game_from_general_switches_profile_initializes_memory_and_starts_clean_interview()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", GeneralActiveConfigText);
        temp.WriteFile("profiles/poe2.md", "# Path of Exile 2\n");
        temp.WriteFile("profiles/general.md", "# General Gaming\n");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var llm = new RecordingLlmBackend();
        var dispatcher = new DrainingUiDispatcher();

        AppHost host = CreateHost(temp, configPath, logger, llm, dispatcher);
        try
        {
            await host.StartAsync();
            await WaitUntilAsync(dispatcher, () => host.Shell.Live.State == UiState.Ready);

            // Starts on stateless General Gaming.
            Assert.Equal("general", host.Shell.ActiveProfileKey);
            Assert.True(host.Shell.Live.IsStateless);
            Assert.False(host.Shell.Live.ShowPlayerProfilePrompt);
            Assert.True(host.Shell.Live.ShowStatelessQuickAddCard);
            Assert.Equal("Stateless", host.Shell.Live.Companion.MemoryRowValueText);
            Assert.False(host.Shell.ShowCharacterNav);

            // Quick add Elden Ring from the Live welcome card.
            host.Shell.Live.QuickAddGame.GameName = "Elden Ring";
            ProfileRecord? created = await host.Shell.Live.QuickAddGame.SubmitAsync();

            Assert.NotNull(created);
            Assert.Equal("elden-ring", created!.Key);
            Assert.Equal("Elden Ring", created.DisplayName);

            await WaitUntilAsync(
                dispatcher,
                () => host.Shell.ActiveProfileKey == "elden-ring"
                    && host.Shell.Live.ActiveProfileKey == "elden-ring"
                    && host.Shell.Live.Companion.ActiveProfileKey == "elden-ring"
                    && host.Shell.Live.Companion.MemoryFileCount >= 1);

            // Prompt file and per-game MEMORY.md workspace exist on disk.
            string promptPath = temp.Combine("profiles", "elden-ring.md");
            string memoryPath = temp.Combine("profiles", "memory", "elden-ring", "MEMORY.md");
            Assert.True(File.Exists(promptPath), "Expected starter prompt file for elden-ring.");
            Assert.True(File.Exists(memoryPath), "Expected MEMORY.md workspace for elden-ring.");
            string promptContent = File.ReadAllText(promptPath);
            Assert.Contains("Elden Ring", promptContent, StringComparison.Ordinal);

            // Live, Companion, Shell, and Settings -> Games & Profiles are completely in sync.
            Assert.False(host.Shell.Live.IsStateless);
            Assert.True(host.Shell.Live.SupportsMemory);
            Assert.False(host.Shell.Live.ShowStatelessQuickAddCard);
            Assert.True(host.Shell.Live.ShowPlayerProfilePrompt);
            Assert.Equal("Personalize Elden Ring", host.Shell.Live.PlayerProfilePromptTitle);
            Assert.Equal("1 saved note", host.Shell.Live.Companion.MemoryRowValueText);
            Assert.False(host.Shell.ShowCharacterNav);
            Assert.Contains(
                host.Shell.ProfileMenuItems,
                item => item.Key == "elden-ring" && item.DisplayName == "Elden Ring" && item.IsActive);
            Assert.Contains(
                host.Shell.Settings.Profiles.Profiles,
                row => row.Key == "elden-ring" && row.DisplayName == "Elden Ring" && row.IsActive);

            // Personalize prompt triggers Wave 1 jargon-free interview message for Elden Ring.
            Assert.True(host.Shell.Live.StartPlayerProfileInterviewCommand.CanExecute(null));
            await host.Shell.Live.StartPlayerProfileInterviewCommand.ExecuteAsync();
            await WaitUntilAsync(
                dispatcher,
                () => llm.Requests.Any(request =>
                    request.Transcript.Contains(
                        "Let's personalize my coaching profile for Elden Ring",
                        StringComparison.Ordinal)));
            Assert.DoesNotContain(
                host.Shell.Live.Turns,
                turn => turn.Question.Contains("[PLAYER PROFILE INTERVIEW]", StringComparison.Ordinal));
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task AppHost_quick_add_from_profile_switcher_and_companion_memory_stay_in_sync()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", GeneralActiveConfigText);
        temp.WriteFile("profiles/poe2.md", "# Path of Exile 2\n");
        temp.WriteFile("profiles/general.md", "# General Gaming\n");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var llm = new RecordingLlmBackend();
        var dispatcher = new DrainingUiDispatcher();

        AppHost host = CreateHost(temp, configPath, logger, llm, dispatcher);
        try
        {
            await host.StartAsync();
            await WaitUntilAsync(dispatcher, () => host.Shell.Live.State == UiState.Ready);

            // 1. Add Factorio from Companion Memory stateless sub-view.
            host.Shell.Live.IsCompanionOpen = true;
            host.Shell.Live.Companion.NavigateTo(CompanionSubView.Memory);
            Assert.True(host.Shell.Live.Companion.ShowStatelessMemoryCard);

            host.Shell.Live.Companion.QuickAddGame.GameName = "Factorio";
            ProfileRecord? factorio = await host.Shell.Live.Companion.QuickAddGame.SubmitAsync();
            Assert.NotNull(factorio);
            await WaitUntilAsync(dispatcher, () => host.Shell.ActiveProfileKey == "factorio");

            Assert.Equal(CompanionSubView.Overview, host.Shell.Live.Companion.ActiveSubView);
            Assert.False(host.Shell.Live.Companion.IsStateless);
            Assert.True(host.Shell.Live.ShowPlayerProfilePrompt);
            Assert.Equal("Personalize Factorio", host.Shell.Live.PlayerProfilePromptTitle);

            // 2. Add Red Dead Redemption 2 from Profile Switcher while on Settings.
            host.Shell.Navigate(AppView.Settings);
            host.Shell.IsProfileMenuOpen = true;
            host.Shell.QuickAddGame.GameName = "Red Dead Redemption 2";
            ProfileRecord? rdr2 = await host.Shell.QuickAddGame.SubmitAsync();
            Assert.NotNull(rdr2);
            await WaitUntilAsync(dispatcher, () => host.Shell.ActiveProfileKey == "red-dead-redemption-2");

            Assert.False(host.Shell.IsProfileMenuOpen);
            Assert.Equal(AppView.Live, host.Shell.ActiveView);
            Assert.Equal("Red Dead Redemption 2", host.Shell.ActiveProfileDisplayName);
            Assert.True(host.Shell.Live.ShowPlayerProfilePrompt);
            Assert.Equal("Personalize Red Dead Redemption 2", host.Shell.Live.PlayerProfilePromptTitle);
            Assert.Contains(host.Shell.Settings.Profiles.Profiles, row => row.Key == "factorio");
            Assert.Contains(
                host.Shell.Settings.Profiles.Profiles,
                row => row.Key == "red-dead-redemption-2" && row.IsActive);

            // 3. Switch back to PoE2: ShowCharacterNav turns true again.
            await host.Shell.ActivateProfileAsync("poe2");
            await WaitUntilAsync(dispatcher, () => host.Shell.ActiveProfileKey == "poe2");
            Assert.True(host.Shell.ShowCharacterNav);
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
        ILlmBackend llm,
        DrainingUiDispatcher dispatcher)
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
                Dispatcher = dispatcher,
                SpeechToText = new AppTestSpeechToText(),
                TextToSpeech = new AppTestTextToSpeech(),
                LlmBackend = llm,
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

    private static async Task WaitUntilAsync(DrainingUiDispatcher dispatcher, Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            dispatcher.Drain();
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

        dispatcher.Drain();
        Assert.True(condition(), "Timed out waiting for expected Quick Add Game composition state.");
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
            yield return "What kind of build are you aiming for in Elden Ring?";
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
