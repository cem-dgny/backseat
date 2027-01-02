using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Services;
using Backseat.App.ViewModels;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Orchestration;
using Backseat.Core.Poe2;
using Backseat.Core.Profiles;
using Backseat.Core.Storage;
using Xunit;

namespace Backseat.App.Tests.Integration;

public sealed class BatchHCompositionTests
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

[poe2]
enabled = true
auto_stage_copied_items = false
pob2_build_path = ""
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

    private const string SecondHelmText = """
Item Class: Helmets
Rarity: Rare
Ember Crown
Vaal Mask
--------
+60 to maximum Life
""";

    private const string SelfCopyHelmText = """
Item Class: Helmets
Rarity: Rare
Self Copy Crown
Vaal Mask
--------
+20 to maximum Life
""";

    private const string BuildXml = """
<PathOfBuilding2>
  <Build level="88" className="Ranger" ascendClassName="Deadeye" mainSocketGroup="1" targetVersion="0_2">
    <PlayerStat stat="Life" value="1950"/>
    <PlayerStat stat="EnergyShield" value="2100"/>
    <PlayerStat stat="Spirit" value="130"/>
    <PlayerStat stat="FireResist" value="75"/>
    <PlayerStat stat="CombinedDPS" value="142500"/>
  </Build>
  <Skills activeSkillSet="1">
    <SkillSet id="1" title="Mapping">
      <Skill slot="Weapon 1" label="Lightning Arrow" enabled="true">
        <Gem nameSpec="Lightning Arrow" skillId="LightningArrow" level="19" quality="20"/>
        <Gem nameSpec="Scattershot" skillId="SupportScattershot" level="19" quality="0"/>
      </Skill>
    </SkillSet>
  </Skills>
  <Items activeItemSet="1">
    <Item id="3">Rarity: Rare
Storm Song
Dualstring Bow
--------
Item Level: 68
--------
+48% increased Physical Damage
+1 to Level of all Projectile Skills
</Item>
    <ItemSet id="1" title="Default">
      <Slot name="Weapon 1" itemId="3"/>
    </ItemSet>
  </Items>
  <Tree activeSpec="1">
    <Spec title="Endgame" treeVersion="0_2" classId="2" ascendClassId="1" nodes="104,211,899">
      <Sockets>
        <Socket nodeId="123" itemId="3"/>
      </Sockets>
    </Spec>
  </Tree>
</PathOfBuilding2>
""";

    [Fact]
    public async Task Auto_stage_toggle_gates_clipboard_and_stages_items_with_gear_diff_and_self_copy_suppression()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        temp.WriteFile("profiles/poe2.md", "# PoE2");
        temp.WriteFile("profiles/general.md", "# General");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var clipboard = new NotifyingTestClipboard();
        var watcher = new FakeClipboardWatcher();
        var llm = new RecordingLlmBackend();
        var memory = new AppTestMemoryService
        {
            GearSlotsResult =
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
            ],
        };
        (AppHost host, _) = CreateHost(
            temp,
            configPath,
            logger,
            clipboard,
            watcher,
            llm,
            useDefaultOrchestrator: true,
            memory: memory);
        try
        {
            await host.StartAsync();
            Assert.False(watcher.IsRunning);
            Assert.Equal(0, watcher.StartCalls);

            clipboard.Text = CandidateHelmText;
            watcher.Raise(sequenceNumber: 1);
            // The auto-stage gate is closed, so the watcher handler rejects synchronously.
            Assert.Equal(0, clipboard.ReadTextCalls);
            Assert.Empty(host.Orchestrator.GetStagingState().Clips);
            Assert.Empty(host.Bus.Snapshot.Staging.Clips);

            ConfigPatchResult enable = await host.Settings.PatchAsync(new ConfigPatch
            {
                Poe2 = new Poe2ConfigPatch { AutoStageCopiedItems = true },
            });
            Assert.Empty(enable.RestartRequired);
            Assert.True(host.Config.Poe2.AutoStageCopiedItems);
            Assert.True(watcher.IsRunning);
            Assert.Equal(1, watcher.StartCalls);

            clipboard.Text = CandidateHelmText;
            watcher.Raise(sequenceNumber: 2);
            await WaitUntilAsync(() =>
                host.Orchestrator.GetStagingState().Clips.Count == 1
                && host.Bus.Snapshot.Staging.Clips.Count == 1
                && host.Shell.Live.GearDiff.HasComparison);

            StagedItemInfo firstClip = Assert.Single(host.Orchestrator.GetStagingState().Clips);
            Assert.Contains("Brimstone Crown", firstClip.ItemText, StringComparison.Ordinal);
            Assert.Equal("Helm", host.Shell.Live.GearDiff.SlotLabel);
            Assert.Equal("Brimstone Crown", host.Shell.Live.GearDiff.CandidateName);
            Assert.NotNull(host.Shell.Live.GearDiff.Comparison);
            GearStatDelta life = host.Shell.Live.GearDiff.Comparison!.StatDeltas
                .Single(delta => delta.Label == "Life");
            Assert.Equal(40d, life.EquippedValue);
            Assert.Equal(80d, life.CandidateValue);
            Assert.Equal("+40", life.DeltaText);
            Assert.Contains(host.Shell.Live.GearDiff.Deltas, delta => delta.Label == "Life");

            clipboard.Text = SecondHelmText;
            watcher.Raise(sequenceNumber: 3);
            await WaitUntilAsync(() =>
                host.Orchestrator.GetStagingState().Clips.Count == 2
                && host.Bus.Snapshot.Staging.Clips.Count == 2);

            StagedItemInfo secondClip = host.Orchestrator.GetStagingState().Clips[1];
            Assert.Contains("Ember Crown", secondClip.ItemText, StringComparison.Ordinal);
            Assert.True(host.Shell.Live.GearDiff.HasComparison);

            int readsBeforeNonItem = clipboard.ReadTextCalls;
            clipboard.Text = "https://example.com/not-an-item";
            watcher.Raise(sequenceNumber: 4);
            await WaitUntilAsync(() => clipboard.ReadTextCalls > readsBeforeNonItem);
            Assert.Equal(2, host.Orchestrator.GetStagingState().Clips.Count);
            Assert.DoesNotContain(
                host.Orchestrator.GetStagingState().Clips,
                clip => clip.ItemText.Contains("https://example.com", StringComparison.Ordinal));

            int readsBeforeSelfCopy = clipboard.ReadTextCalls;
            clipboard.NextSelfWriteSequence = 5;
            clipboard.WriteText(SelfCopyHelmText);
            watcher.Raise(sequenceNumber: 5);
            // Self-write sequence suppression rejects before any clipboard read.
            Assert.Equal(readsBeforeSelfCopy, clipboard.ReadTextCalls);
            Assert.Equal(2, host.Orchestrator.GetStagingState().Clips.Count);
            Assert.DoesNotContain(
                host.Orchestrator.GetStagingState().Clips,
                clip => clip.ItemText.Contains("Self Copy Crown", StringComparison.Ordinal));
        }
        finally
        {
            await host.ShutdownAsync();
        }

        Assert.True(watcher.Disposed);
        Assert.Equal(1, watcher.DisposeCalls);
        Assert.False(watcher.IsRunning);
    }

    [Fact]
    public async Task Profile_switch_and_poe2_disable_stop_clipboard_watcher_and_leave_pob2_parked()
    {
        using var temp = new TempDirectory();
        string xmlPath = temp.WriteFile("Builds/deadeye.xml", BuildXml);
        string configText = ConfigText
            .Replace("auto_stage_copied_items = false", "auto_stage_copied_items = true", StringComparison.Ordinal)
            .Replace(
                "pob2_build_path = \"\"",
                $"pob2_build_path = \"{xmlPath.Replace('\\', '/')}\"",
                StringComparison.Ordinal);
        string configPath = temp.WriteFile("config.toml", configText);
        temp.WriteFile("profiles/poe2.md", "# PoE2");
        temp.WriteFile("profiles/general.md", "# General");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var clipboard = new NotifyingTestClipboard();
        var watcher = new FakeClipboardWatcher();
        var llm = new RecordingLlmBackend();
        var pob2 = CreateRecordingPob2Service(temp, logger);
        (AppHost host, _) = CreateHost(
            temp,
            configPath,
            logger,
            clipboard,
            watcher,
            llm,
            useDefaultOrchestrator: true,
            pob2Service: pob2);
        string poe2Snapshot = temp.Combine("profiles", "poe2_pob2.json");
        string generalSnapshot = temp.Combine("profiles", "general_pob2.json");
        try
        {
            await host.StartAsync();
            Assert.True(watcher.IsRunning);
            Assert.True(host.Config.Poe2.Enabled);
            Assert.True(host.Config.Poe2.AutoStageCopiedItems);
            Assert.Equal("poe2", host.Config.ActiveProfileKey);
            Assert.False(host.Shell.Character.ShowPob2BuildCard);
            Assert.Null(host.Bus.Snapshot.Pob2Build);
            Assert.False(File.Exists(poe2Snapshot));
            Assert.False(File.Exists(generalSnapshot));
            AssertPob2ServiceParked(pob2);

            await host.Profiles.ActivateProfileAsync("general");
            Assert.Equal("general", host.Config.ActiveProfileKey);
            await WaitUntilAsync(() => !watcher.IsRunning);
            AssertPob2ServiceParked(pob2);

            File.WriteAllText(xmlPath, BuildXml.Replace("level=\"88\"", "level=\"91\"", StringComparison.Ordinal));
            AssertPob2ServiceParked(pob2);
            Assert.False(File.Exists(generalSnapshot));
            Assert.False(File.Exists(poe2Snapshot));
            Assert.Null(host.Pob2BuildService.GetSnapshot("poe2"));
            Assert.Null(host.Bus.Snapshot.Pob2Build);

            await host.Profiles.ActivateProfileAsync("poe2");
            Assert.Equal("poe2", host.Config.ActiveProfileKey);
            await WaitUntilAsync(() => watcher.IsRunning);
            AssertPob2ServiceParked(pob2);

            File.WriteAllText(xmlPath, BuildXml.Replace("level=\"88\"", "level=\"92\"", StringComparison.Ordinal));
            AssertPob2ServiceParked(pob2);
            Assert.False(File.Exists(poe2Snapshot));
            Assert.Null(host.Pob2BuildService.GetSnapshot("poe2"));
            Assert.Null(host.Bus.Snapshot.Pob2Build);
            Assert.False(host.Shell.Character.ShowPob2BuildCard);
            Assert.False(File.Exists(generalSnapshot));

            ConfigPatchResult disable = await host.Settings.PatchAsync(new ConfigPatch
            {
                Poe2 = new Poe2ConfigPatch { Enabled = false },
            });
            Assert.Contains("poe2.enabled", disable.RestartRequired);
            Assert.False(host.Config.Poe2.Enabled);
            await WaitUntilAsync(() => !watcher.IsRunning);
            AssertPob2ServiceParked(pob2);

            File.WriteAllText(xmlPath, BuildXml.Replace("level=\"88\"", "level=\"95\"", StringComparison.Ordinal));
            AssertPob2ServiceParked(pob2);
            Assert.Null(host.Pob2BuildService.GetSnapshot("poe2"));
            Assert.Null(host.Bus.Snapshot.Pob2Build);
            Assert.False(File.Exists(generalSnapshot));
        }
        finally
        {
            await host.ShutdownAsync();
        }

        Assert.False(watcher.IsRunning);
    }

    [Fact]
    public async Task Dormant_pob2_import_writes_service_snapshot_without_ui_bus_or_prompt_injection()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        temp.WriteFile("profiles/poe2.md", "# PoE2");
        temp.WriteFile("profiles/general.md", "# General");
        const string gearSentinel = "# gear sentinel\nWeapon: untouched\n";
        const string characterSentinel = "{\"sentinel\":\"untouched\"}\n";
        temp.WriteFile("profiles/poe2_gear.md", gearSentinel);
        temp.WriteFile("profiles/poe2_character.json", characterSentinel);
        string xmlPath = temp.WriteFile("Builds/deadeye.xml", BuildXml);
        string snapshotPath = temp.Combine("profiles", "poe2_pob2.json");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var clipboard = new NotifyingTestClipboard();
        var watcher = new FakeClipboardWatcher();
        var llm = new RecordingLlmBackend();
        var pob2 = CreateRecordingPob2Service(temp, logger);
        (AppHost host, _) = CreateHost(
            temp,
            configPath,
            logger,
            clipboard,
            watcher,
            llm,
            useDefaultOrchestrator: true,
            pob2Service: pob2);
        try
        {
            await host.StartAsync();
            AssertPob2ServiceParked(pob2);
            Pob2BuildViewModel? pob2ViewModel = host.Shell.Character.Pob2Build;
            Assert.NotNull(pob2ViewModel);
            Assert.True(pob2ViewModel!.IsEmpty);
            Assert.False(host.Shell.Character.ShowPob2BuildCard);
            Assert.Null(host.Bus.Snapshot.Pob2Build);
            Assert.False(File.Exists(snapshotPath));

            Pob2SyncResult result = await host.Pob2BuildService.ImportXmlFileAsync("poe2", xmlPath);
            Assert.True(result.Succeeded);
            Assert.False(result.Unchanged);
            Assert.True(File.Exists(snapshotPath));
            byte[] snapshotBytes = File.ReadAllBytes(snapshotPath);
            Assert.False(snapshotBytes.Length >= 3
                && snapshotBytes[0] == 0xEF
                && snapshotBytes[1] == 0xBB
                && snapshotBytes[2] == 0xBF);
            string snapshotJson = System.Text.Encoding.UTF8.GetString(snapshotBytes);
            Assert.Contains("\"schema_version\": 1", snapshotJson, StringComparison.Ordinal);
            Assert.Contains("\"source_kind\": \"xml_file\"", snapshotJson, StringComparison.Ordinal);
            Assert.Contains("\"profile_key\": \"poe2\"", snapshotJson, StringComparison.Ordinal);
            Assert.Equal(88, host.Pob2BuildService.GetSnapshot("poe2")?.Build.Level);
            Assert.Equal(gearSentinel, File.ReadAllText(temp.Combine("profiles", "poe2_gear.md")));
            Assert.Equal(characterSentinel, File.ReadAllText(temp.Combine("profiles", "poe2_character.json")));
            AssertPob2ServiceParked(pob2);

            Assert.True(pob2ViewModel.IsEmpty);
            Assert.Null(host.Bus.Snapshot.Pob2Build);
            Assert.False(host.Shell.Character.ShowPob2BuildCard);
            AssertPob2ServiceParked(pob2);

            var orchestrator = Assert.IsType<CopilotOrchestrator>(host.Orchestrator);
            Assert.True(await orchestrator.SubmitTextTurnAsync("What should I upgrade?", false));
            await orchestrator.WaitForTurnIdleAsync();
            CopilotRequest snapshotTurn = Assert.Single(llm.Requests);
            Assert.DoesNotContain("[POB2 BUILD SNAPSHOT]", snapshotTurn.ExtraContext, StringComparison.Ordinal);
            Assert.DoesNotContain("deadeye.xml", snapshotTurn.ExtraContext, StringComparison.Ordinal);
            Assert.DoesNotContain("Storm Song", snapshotTurn.ExtraContext, StringComparison.Ordinal);
            Assert.DoesNotContain("Lightning Arrow", snapshotTurn.ExtraContext, StringComparison.Ordinal);
            AssertPob2ServiceParked(pob2);

            await host.Pob2BuildService.ClearAsync("poe2");
            Assert.False(File.Exists(snapshotPath));
            Assert.Null(host.Pob2BuildService.GetSnapshot("poe2"));
            Assert.Equal(gearSentinel, File.ReadAllText(temp.Combine("profiles", "poe2_gear.md")));
            Assert.Equal(characterSentinel, File.ReadAllText(temp.Combine("profiles", "poe2_character.json")));
            AssertPob2ServiceParked(pob2);

            Assert.True(await orchestrator.SubmitTextTurnAsync("Did you clear it?", false));
            await orchestrator.WaitForTurnIdleAsync();
            Assert.Equal(2, llm.Requests.Count);
            Assert.DoesNotContain(
                "[POB2 BUILD SNAPSHOT CLEARED]",
                llm.Requests[1].ExtraContext,
                StringComparison.Ordinal);
            AssertPob2ServiceParked(pob2);

            ConfigPatchResult pathPatch = await host.Settings.PatchAsync(new ConfigPatch
            {
                Poe2 = new Poe2ConfigPatch { Pob2BuildPath = xmlPath },
            });
            Assert.Empty(pathPatch.RestartRequired);
            AssertPob2ServiceParked(pob2);
            Assert.False(File.Exists(snapshotPath));
            Assert.Null(host.Pob2BuildService.GetSnapshot("poe2"));
            Assert.Null(host.Bus.Snapshot.Pob2Build);
            Assert.True(pob2ViewModel.IsEmpty);
            Assert.False(host.Shell.Character.ShowPob2BuildCard);
            Assert.Equal(gearSentinel, File.ReadAllText(temp.Combine("profiles", "poe2_gear.md")));
            Assert.Equal(characterSentinel, File.ReadAllText(temp.Combine("profiles", "poe2_character.json")));
            AssertPob2ServiceParked(pob2);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task AppHost_pob2_context_provider_is_parked_for_all_cli_session_setups_by_default()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        temp.WriteFile("profiles/poe2.md", "# PoE2");
        temp.WriteFile("profiles/general.md", "# General");
        string xmlPath = temp.WriteFile("Builds/deadeye.xml", BuildXml);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var pob2 = CreateRecordingPob2Service(temp, logger);
        (AppHost host, _) = CreateHost(
            temp,
            configPath,
            logger,
            new NotifyingTestClipboard(),
            new FakeClipboardWatcher(),
            llm: null,
            useDefaultOrchestrator: false,
            pob2Service: pob2);
        var created = new List<ILlmBackend>();
        try
        {
            Pob2SyncResult result = await host.Pob2BuildService.ImportXmlFileAsync("poe2", xmlPath);
            Assert.True(result.Succeeded);
            AssertPob2ServiceParked(pob2);

            AssertCliSessionPromptPartsExclude(
                host,
                created,
                ["poe2", "general"],
                "[POB2 BUILD SNAPSHOT]",
                "deadeye.xml");
            AssertPob2ServiceParked(pob2);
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
    public async Task AppHost_leaves_injected_pob2_service_parked_without_watch_sync_or_prompt_context()
    {
        using var temp = new TempDirectory();
        string xmlPath = temp.WriteFile("Builds/deadeye.xml", BuildXml);
        string configPath = temp.WriteFile("config.toml", ConfigText);
        temp.WriteFile("profiles/poe2.md", "# PoE2");
        temp.WriteFile("profiles/general.md", "# General");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var pob2Service = new RecordingPob2BuildService();
        (AppHost host, _) = CreateHost(
            temp,
            configPath,
            logger,
            new NotifyingTestClipboard(),
            new FakeClipboardWatcher(),
            llm: null,
            useDefaultOrchestrator: false,
            pob2Service: pob2Service);
        var created = new List<ILlmBackend>();
        try
        {
            await host.StartAsync();
            Assert.Same(pob2Service, host.Pob2BuildService);
            Assert.False(host.Shell.Character.ShowPob2BuildCard);
            Assert.Null(host.Bus.Snapshot.Pob2Build);
            Assert.Equal(0, pob2Service.SnapshotSubscriberCount);

            await host.Profiles.ActivateProfileAsync("general");
            await host.Profiles.ActivateProfileAsync("poe2");
            await host.Settings.PatchAsync(new ConfigPatch
            {
                Poe2 = new Poe2ConfigPatch { Pob2BuildPath = xmlPath },
            });

            AssertPob2ServiceParked(pob2Service);
            Assert.Null(host.Bus.Snapshot.Pob2Build);
            Assert.False(host.Shell.Character.ShowPob2BuildCard);

            AssertCliSessionPromptPartsExclude(
                host,
                created,
                ["poe2"],
                "[POB2 BUILD SNAPSHOT]");
            AssertPob2ServiceParked(pob2Service);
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

    private static (AppHost Host, AppTestOrchestrator? Orchestrator) CreateHost(
        TempDirectory temp,
        string configPath,
        RotatingFileLogger logger,
        IClipboard clipboard,
        IClipboardWatcher watcher,
        ILlmBackend? llm,
        bool useDefaultOrchestrator = false,
        AppTestMemoryService? memory = null,
        IPob2BuildService? pob2Service = null)
    {
        var orchestrator = useDefaultOrchestrator ? null : new AppTestOrchestrator();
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
                Dispatcher = new ImmediateUiDispatcher(),
                MemoryService = memory ?? new AppTestMemoryService(),
                SpeechToText = new AppTestSpeechToText(),
                TextToSpeech = new AppTestTextToSpeech(),
                LlmBackend = llm,
                Orchestrator = orchestrator,
                Hotkeys = new AppTestHotkeyService(),
                Recorder = new AppTestRecorder(),
                Player = new AppTestPlayer(),
                ScreenCapture = new AppTestScreenCapture(),
                Clipboard = clipboard,
                ClipboardWatcher = watcher,
                Pob2BuildService = pob2Service,
                AudioDeviceService = new AppTestAudioDeviceService(),
                DisableChimes = true,
                DisableClientLog = true,
                PrepareCuda = _ => Task.CompletedTask,
            });
        return (host, orchestrator);
    }

    private static RecordingPob2BuildService CreateRecordingPob2Service(
        TempDirectory temp,
        RotatingFileLogger logger)
    {
        var inner = new Pob2BuildService(
            temp.Combine("profiles"),
            new AtomicFileStore(),
            logger);
        return new RecordingPob2BuildService(inner);
    }

    private static void AssertPob2ServiceParked(RecordingPob2BuildService service)
    {
        Assert.Empty(service.WatchCalls);
        Assert.Equal(0, service.SyncCalls);
        Assert.Equal(0, service.RenderPromptCalls);
        Assert.Equal(0, service.SnapshotSubscriberCount);
    }

    private static void AssertCliSessionPromptPartsExclude(
        AppHost host,
        List<ILlmBackend> created,
        string[] profileKeys,
        params string[] forbiddenParts)
    {
        SwitchableLlmBackend switchable = Assert.IsType<SwitchableLlmBackend>(host.LlmBackend);
        Func<string, ILlmBackend> factory = GetBackendFactory(switchable);
        foreach (string provider in new[] { "agy", "claude", "codex", "pi" })
        {
            ILlmBackend backend = factory(provider);
            created.Add(backend);
            object? setup = ReadPrivateField(backend, "_sessionSetup");
            Assert.NotNull(setup);
            foreach (string profileKey in profileKeys)
            {
                GameProfile profile = host.Config.Profiles[profileKey];
                IReadOnlyList<string> parts = setup switch
                {
                    BackseatAgySetup agy => agy.SystemPromptParts(profile),
                    CliSessionSetup cli => cli.SystemPromptParts(profile),
                    _ => throw new InvalidOperationException($"Unexpected session setup for {provider}."),
                };
                foreach (string forbidden in forbiddenParts)
                {
                    Assert.DoesNotContain(
                        parts,
                        part => part.Contains(forbidden, StringComparison.Ordinal));
                }
            }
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

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(3);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), "Timed out waiting for expected composition state.");
    }

    private sealed class RecordingPob2BuildService : IPob2BuildService
    {
        private readonly IPob2BuildService? _inner;
        private int _snapshotSubscriberCount;

        public RecordingPob2BuildService(IPob2BuildService? inner = null)
        {
            _inner = inner;
        }

        public List<(string ProfileKey, string? FilePath)> WatchCalls { get; } = [];

        public int SyncCalls { get; private set; }

        public int RenderPromptCalls { get; private set; }

        public int SnapshotSubscriberCount => Volatile.Read(ref _snapshotSubscriberCount);

        public event Action<string, Pob2BuildSnapshot?>? SnapshotChanged
        {
            add
            {
                Interlocked.Increment(ref _snapshotSubscriberCount);
                if (_inner is not null)
                {
                    _inner.SnapshotChanged += value;
                }
            }
            remove
            {
                Interlocked.Decrement(ref _snapshotSubscriberCount);
                if (_inner is not null)
                {
                    _inner.SnapshotChanged -= value;
                }
            }
        }

        public Pob2BuildSnapshot? GetSnapshot(string profileKey) => _inner?.GetSnapshot(profileKey);

        public Pob2BuildSummary? GetSummary(string profileKey) => _inner?.GetSummary(profileKey);

        public Task<Pob2SyncResult> ImportXmlFileAsync(
            string profileKey,
            string filePath,
            CancellationToken ct = default) =>
            _inner is not null
                ? _inner.ImportXmlFileAsync(profileKey, filePath, ct)
                : Task.FromResult(new Pob2SyncResult());

        public Task<Pob2SyncResult> ImportShareCodeAsync(
            string profileKey,
            string shareCode,
            CancellationToken ct = default) =>
            _inner is not null
                ? _inner.ImportShareCodeAsync(profileKey, shareCode, ct)
                : Task.FromResult(new Pob2SyncResult());

        public Task<Pob2SyncResult> SyncFromConfiguredPathAsync(
            string profileKey,
            CancellationToken ct = default)
        {
            SyncCalls++;
            return _inner is not null
                ? _inner.SyncFromConfiguredPathAsync(profileKey, ct)
                : Task.FromResult(new Pob2SyncResult());
        }

        public Task ClearAsync(string profileKey, CancellationToken ct = default) =>
            _inner is not null
                ? _inner.ClearAsync(profileKey, ct)
                : Task.CompletedTask;

        public string RenderPromptBlock(string profileKey, DateTimeOffset? nowUtc = null)
        {
            RenderPromptCalls++;
            return _inner?.RenderPromptBlock(profileKey, nowUtc) ?? "[POB2 BUILD SNAPSHOT]";
        }

        public void WatchConfiguredPath(string profileKey, string? filePath)
        {
            WatchCalls.Add((profileKey, filePath));
            _inner?.WatchConfiguredPath(profileKey, filePath);
        }

        public void Dispose()
        {
            _inner?.Dispose();
        }
    }

    private sealed class FakeClipboardWatcher : IClipboardWatcher
    {
        public event Action<uint>? ClipboardUpdated;

        public bool IsRunning { get; private set; }

        public int StartCalls { get; private set; }

        public int StopCalls { get; private set; }

        public bool Disposed { get; private set; }

        public int DisposeCalls { get; private set; }

        public void Start()
        {
            StartCalls++;
            IsRunning = true;
        }

        public void Stop()
        {
            StopCalls++;
            IsRunning = false;
        }

        public void Raise(uint sequenceNumber) => ClipboardUpdated?.Invoke(sequenceNumber);

        public void Dispose()
        {
            DisposeCalls++;
            Disposed = true;
            Stop();
        }
    }

    private sealed class NotifyingTestClipboard : IClipboard, IClipboardWriteNotifier
    {
        public event Action<ClipboardWriteRecord>? TextWritten;

        public string? Text { get; set; }

        public int ReadTextCalls { get; private set; }

        public uint NextSelfWriteSequence { get; set; }

        public string? ReadText(int maxChars = 12000)
        {
            ReadTextCalls++;
            return Text;
        }

        public void WriteText(string text)
        {
            Text = text;
            TextWritten?.Invoke(new ClipboardWriteRecord(NextSelfWriteSequence, text, 0.0));
        }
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
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            lock (_gate)
            {
                _requests.Add(request);
            }

            await Task.CompletedTask.ConfigureAwait(false);
            yield return "OK";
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
