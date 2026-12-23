using System.IO;
using Backseat.App.Services;
using Backseat.App.Tests.Services;
using Backseat.App.Tests.Ui;
using Backseat.Core.Contracts;
using Backseat.Core.Orchestration;
using Backseat.Core.Sessions;
using Backseat.Core.Storage;
using Backseat.Windows.Audio;
using Xunit;

namespace Backseat.App.Tests.Integration;

public sealed class BatchD2SessionsCompositionTests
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
    public async Task AppHost_resolves_profiles_directory_and_creates_session_store_under_backseat_sessions()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        AppHost host = CreateHost(temp, configPath, logger);
        try
        {
            string expectedProfiles = Path.GetFullPath(Path.Combine(temp.Root, "profiles"));
            string expectedSessionsRoot = Path.GetFullPath(
                Path.Combine(expectedProfiles, ChatSessionPath.SessionsDirectoryName));
            Assert.Equal(expectedProfiles, host.ProfilesDirectory);

            FileChatSessionStore store = Assert.IsType<FileChatSessionStore>(host.SessionStore);
            Assert.Equal(expectedSessionsRoot, store.SessionsRoot);
            Assert.False(Directory.Exists(expectedSessionsRoot));

            await host.StartAsync();
            Assert.False(Directory.Exists(expectedSessionsRoot));
        }
        finally
        {
            await host.ShutdownAsync();
        }

        Assert.False(Directory.Exists(Path.Combine(temp.Root, "profiles", ChatSessionPath.SessionsDirectoryName)));
    }

    [Fact]
    public async Task AppHost_uses_injected_chat_session_store()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var injected = new FileChatSessionStore(temp.Combine("custom-sessions"));
        var host = CreateHost(temp, configPath, logger, chatSessionStore: injected);
        try
        {
            Assert.Same(injected, host.SessionStore);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task AppHost_wires_session_store_into_default_orchestrator_for_startup_restore()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var host = CreateHost(temp, configPath, logger, useDefaultOrchestrator: true);
        try
        {
            Assert.IsType<CopilotOrchestrator>(host.Orchestrator);
            const string sessionId = "20261217-090000-aaaaaaaa";
            Assert.True(host.SessionStore.AppendTurn(
                "poe2",
                sessionId,
                new ChatSessionTurnRecord
                {
                    TurnId = "turn-old",
                    Question = "Where should I go next?",
                    Answer = "Head to Clearfell.",
                    Mode = "vision",
                    Status = "done",
                    Model = "gemini-4-neon-low",
                    CreatedAt = "2026-12-17T10:00:00.0000000+00:00",
                }));

            await host.StartAsync();

            UiSessionRestoredInfo? restored = host.Bus.Snapshot.SessionRestored;
            Assert.NotNull(restored);
            Assert.Equal(sessionId, restored!.SessionId);
            Assert.Equal(0, host.Bus.Snapshot.TurnCount);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task AppHost_wires_settings_clear_chat_and_compact_now_commands_to_live()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        AppHost host = CreateHost(temp, configPath, logger);
        try
        {
            Assert.NotNull(host.Shell.Settings.ClearChatCommand);
            Assert.NotNull(host.Shell.Settings.CompactNowCommand);
            Assert.Same(host.Shell.Live.ResetSessionCommand, host.Shell.Settings.ClearChatCommand);
            Assert.Same(host.Shell.Live.CompactCommand, host.Shell.Settings.CompactNowCommand);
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
        IChatSessionStore? chatSessionStore = null,
        bool useDefaultOrchestrator = false)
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
                Dispatcher = new Backseat.App.Infrastructure.ImmediateUiDispatcher(),
                MemoryService = new AppTestMemoryService(),
                SpeechToText = new AppTestSpeechToText(),
                TextToSpeech = new AppTestTextToSpeech(),
                LlmBackend = new AppTestLlmBackend(),
                Orchestrator = useDefaultOrchestrator ? null : new AppTestOrchestrator(),
                Hotkeys = new AppTestHotkeyService(),
                Recorder = new AppTestRecorder(),
                Player = new AppTestPlayer(),
                ScreenCapture = new AppTestScreenCapture(),
                Clipboard = new AppTestClipboard(),
                AudioDeviceService = new AppTestAudioDeviceService(),
                DisableChimes = true,
                DisableClientLog = true,
                PrepareCuda = _ => Task.CompletedTask,
                ChatSessionStore = chatSessionStore,
            });
    }
}
