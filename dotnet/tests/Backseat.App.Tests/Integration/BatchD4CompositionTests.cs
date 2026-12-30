using System.IO;
using Backseat.App.Services;
using Backseat.App.Tests.Services;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Backseat.Core.Poe2;
using Backseat.Core.Storage;
using Xunit;

namespace Backseat.App.Tests.Integration;

public sealed class BatchD4CompositionTests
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

    private const string GuideMarkdown = """
## Act 1
- Spell: Fireball

## Act 2
- Gear: Cap

## Act 3
- Maps: Waystone
""";

    private const string EquippedHelmText = """
Item Class: Helmets
Rarity: Rare
Gale Crown
Expert Hood
--------
+40 to maximum Life
""";

    private const string CandidateHelmText = """
Item Class: Helmets
Rarity: Rare
Brimstone Crown
Vaal Mask
--------
+80 to maximum Life
""";

    [Fact]
    public async Task AppHost_wires_profile_manager_and_settings_profiles_panel()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        (AppHost host, _) = CreateHost(temp, configPath, logger);
        try
        {
            Assert.NotNull(host.ProfileManager);

            IReadOnlyList<ProfileRecord> records = host.ProfileManager.List();
            Assert.Equal(["poe2", "general"], records.Select(record => record.Key).ToArray());
            Assert.True(records.Single(record => record.Key == "poe2").IsActive);
            Assert.False(records.Single(record => record.Key == "general").IsActive);
            Assert.True(host.Shell.Settings.Profiles.IsAvailable);
            Assert.Equal(5, host.Shell.Settings.Profiles.Templates.Count);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task ProfileManager_create_activate_and_delete_updates_config_snapshot_and_orchestrator()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        (AppHost host, AppTestOrchestrator orchestrator) = CreateHost(temp, configPath, logger);
        orchestrator.OnSwitchProfile = key =>
        {
            host.Config.ActiveProfileKey = key;
            return new GameProfile(key, key);
        };
        try
        {
            ProfileRecord created = await host.ProfileManager.CreateAsync(new ProfileCreateRequest
            {
                DisplayName = "Test Game",
                Key = "testgame",
                TemplateId = "general",
                Activate = false,
            });

            Assert.Equal("testgame", created.Key);
            string promptPath = Path.Combine(temp.Root, "profiles", "testgame.md");
            Assert.True(File.Exists(promptPath));
            string prompt = File.ReadAllText(promptPath);
            Assert.Contains("# General Gaming Companion Profile", prompt, StringComparison.Ordinal);
            string configText = File.ReadAllText(configPath);
            Assert.Contains("[profiles.testgame]", configText, StringComparison.Ordinal);
            Assert.Contains("display_name = \"Test Game\"", configText, StringComparison.Ordinal);
            Assert.Contains(host.Bus.Snapshot.Profiles, profile => profile.Key == "testgame");
            Assert.Equal("testgame", host.ProfileManager.List().Single(record => record.Key == "testgame").Key);

            ProfileDeleteResult deleted = await host.ProfileManager.DeleteAsync("testgame");
            Assert.Equal("testgame", deleted.DeletedKey);
            Assert.Equal("poe2", deleted.ActiveProfileKey);
            Assert.True(deleted.PromptFileDeleted);
            Assert.False(File.Exists(promptPath));
            Assert.DoesNotContain("[profiles.testgame]", File.ReadAllText(configPath), StringComparison.Ordinal);
            Assert.DoesNotContain(host.Bus.Snapshot.Profiles, profile => profile.Key == "testgame");

            await host.ProfileManager.CreateAsync(new ProfileCreateRequest
            {
                DisplayName = "Activated Game",
                Key = "activated",
                TemplateId = "general",
                Activate = true,
            });
            Assert.Contains("activated", orchestrator.SwitchProfileCalls);
            Assert.Contains(host.Bus.Snapshot.Profiles, profile => profile.Key == "activated");

            ProfileDeleteResult deletedActive = await host.ProfileManager.DeleteAsync("activated");
            Assert.Equal("poe2", deletedActive.ActiveProfileKey);
            Assert.True(deletedActive.PromptFileDeleted);
            Assert.Equal(["activated", "poe2"], orchestrator.SwitchProfileCalls);
            Assert.False(File.Exists(Path.Combine(temp.Root, "profiles", "activated.md")));
            Assert.DoesNotContain(host.Bus.Snapshot.Profiles, profile => profile.Key == "activated");
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task AppHost_wires_real_build_stage_matcher_into_live_companion()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        temp.WriteFile("profiles/poe2.md", GuideMarkdown);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        (AppHost host, _) = CreateHost(temp, configPath, logger);
        try
        {
            await host.StartAsync();
            await host.Shell.Live.Companion.BuildNotesLoadTask;

            host.Shell.Live.Companion.UpdateClientLog(new ClientLogState
            {
                Connected = true,
                Zone = "Traitor's Passage",
                AreaLevel = 21,
            });

            ActiveBuildStageInfo? stage = host.Shell.Live.Companion.ActiveBuildStage;
            Assert.NotNull(stage);
            Assert.Equal("Act 2", stage!.StageTitle);
            Assert.Equal("Act 2 \u00b7 Area 21", stage.MatchReason);
            Assert.Equal("Act 3", stage.NextMilestone);
            Assert.True(host.Shell.Live.Companion.HasActiveBuildStage);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task AppHost_wires_real_gear_diff_calculator_into_live_gear_diff()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        (AppHost host, _) = CreateHost(temp, configPath, logger);
        try
        {
            host.Shell.Live.ApplyGearSlots(
            [
                new GearSlotInfo
                {
                    Slot = "Helm",
                    Occupied = true,
                    Name = "Gale Crown",
                    BaseType = "Expert Hood",
                    Rarity = "Rare",
                    ItemClass = "Helmets",
                    RawText = EquippedHelmText,
                },
            ]);
            host.Shell.Live.ApplyStaging(new StagingState
            {
                Clips =
                [
                    new StagedItemInfo
                    {
                        Id = "clip-helm",
                        Kind = "clipboard",
                        Label = "Brimstone Crown",
                        ItemText = CandidateHelmText,
                    },
                ],
            });

            GearDiffViewModel diff = host.Shell.Live.GearDiff;
            Assert.True(diff.HasComparison);
            Assert.NotNull(diff.Comparison);
            Assert.Equal("Helm", diff.Comparison!.Slot);
            GearStatDelta life = diff.Comparison.StatDeltas.Single(delta => delta.Label == "Life");
            Assert.Equal(40d, life.EquippedValue);
            Assert.Equal(80d, life.CandidateValue);
            Assert.Equal("+40", life.DeltaText);
            Assert.Equal(GearDiffDirection.Up, life.Direction);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task AppHost_shutdown_disposes_profile_manager()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        (AppHost host, _) = CreateHost(temp, configPath, logger);
        await host.ShutdownAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => host.ProfileManager.CreateAsync(
            new ProfileCreateRequest
            {
                DisplayName = "After Shutdown",
                Key = "late",
                TemplateId = "general",
            }));
    }

    private static (AppHost Host, AppTestOrchestrator Orchestrator) CreateHost(
        TempDirectory temp,
        string configPath,
        RotatingFileLogger logger)
    {
        var orchestrator = new AppTestOrchestrator();
        AppHost host = CompositionRoot.Create(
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
            });
        return (host, orchestrator);
    }
}
