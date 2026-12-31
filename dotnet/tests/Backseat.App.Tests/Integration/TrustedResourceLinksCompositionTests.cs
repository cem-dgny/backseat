using System.IO;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Tests.Services;
using Backseat.App.Tests.Ui;
using Backseat.App.ViewModels;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Orchestration;
using Backseat.Core.State;
using Xunit;

namespace Backseat.App.Tests.Integration;

public sealed class TrustedResourceLinksCompositionTests
{
    private static DrainingUiDispatcher? _dispatcher;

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

    private const string Poe2Prompt = "# Path of Exile 2 Copilot Profile\n\n"
        + "## Act 1\n"
        + "- Follow the Spark leveling plan.\n";

    [Fact]
    public async Task AppHost_constructs_store_seeds_poe2_defaults_and_wires_companion()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        temp.WriteFile("profiles/poe2.md", Poe2Prompt);
        temp.WriteFile("profiles/general.md", "# General Gaming\n");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));

        AppHost host = CreateHost(temp, configPath, logger);
        try
        {
            TrustedResourceLinksStore store = host.ResourceLinksStore;
            Assert.Equal(
                Path.Combine(
                    temp.Root,
                    "profiles",
                    "memory",
                    "poe2",
                    TrustedResourceLinksStore.FileName),
                store.GetPath("poe2"));
            Assert.True(File.Exists(store.GetPath("poe2")));

            string seeded = File.ReadAllText(store.GetPath("poe2"));
            Assert.Contains("https://www.poe2wiki.net/wiki/Path_of_Exile_2_Wiki", seeded, StringComparison.Ordinal);
            Assert.Contains("https://poe.ninja/poe2", seeded, StringComparison.Ordinal);
            Assert.Contains(
                "https://poe.ninja/poe2/economy/conquerorsofwraeclast/currency",
                seeded,
                StringComparison.Ordinal);
            Assert.Contains("mobalytics.gg/poe-2", seeded, StringComparison.Ordinal);
            Assert.Contains("maxroll.gg/poe2", seeded, StringComparison.Ordinal);
            Assert.Contains("poe2db.tw", seeded, StringComparison.Ordinal);
            Assert.True(store.Read("poe2").IsDefault);

            Assert.False(File.Exists(store.GetPath("general")));
            Assert.False(store.Read("general").Exists);

            await host.StartAsync();
            await WaitUntilAsync(() =>
                host.Shell.Live.State == UiState.Ready
                && string.Equals(
                    host.Shell.Live.Companion.TrustedLinks.ProfileKey,
                    "poe2",
                    StringComparison.Ordinal));

            CompanionViewModel companion = host.Shell.Live.Companion;
            Assert.True(companion.TrustedLinks.IsAvailable);
            Assert.Equal("6 sites", companion.TrustedLinks.SummaryText);
            Assert.Equal(6, companion.TrustedLinks.Sites.Count);
            Assert.Equal("6 sites", companion.TrustedLinksRowValueText);
            Assert.Contains("poe2wiki.net", companion.TrustedLinks.Content, StringComparison.Ordinal);
            Assert.Contains("poe.ninja/poe2", companion.TrustedLinks.Content, StringComparison.Ordinal);
            Assert.Contains("mobalytics.gg/poe-2", companion.TrustedLinks.Content, StringComparison.Ordinal);

            // AppHost passes its shared store through SettingsViewModel into
            // the Settings-owned ProfileManagerViewModel.
            ProfileManagerViewModel settingsProfiles = host.Shell.Settings.Profiles;
            ProfileRowViewModel settingsPoe2Row = settingsProfiles.Profiles.Single(
                row => row.Key == "poe2");
            await settingsProfiles.BeginEditAsync(settingsPoe2Row);
            Assert.True(settingsProfiles.ShowEditResourceLinks);
            Assert.Equal(store.Read("poe2").Content, settingsProfiles.EditResourceLinksContent);
            settingsProfiles.RevertEdit();
            Assert.False(settingsProfiles.HasEditingProfile);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Companion_save_and_reset_persist_hot_reload_orchestrator_and_sync_profile_manager()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        temp.WriteFile("profiles/poe2.md", Poe2Prompt);
        temp.WriteFile("profiles/general.md", "# General Gaming\n");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));

        AppHost host = CreateHost(temp, configPath, logger);
        try
        {
            await host.StartAsync();
            await WaitUntilAsync(() =>
                host.Shell.Live.State == UiState.Ready
                && string.Equals(
                    host.Shell.Live.Companion.TrustedLinks.ProfileKey,
                    "poe2",
                    StringComparison.Ordinal));

            CopilotOrchestrator orchestrator = Assert.IsType<CopilotOrchestrator>(host.Orchestrator);
            CompanionViewModel companion = host.Shell.Live.Companion;
            TrustedResourceLinksViewModel links = companion.TrustedLinks;
            string defaultContent = TrustedResourceLinksStore.GetDefaultTemplate(
                "poe2",
                "Path of Exile 2");
            Assert.Equal(defaultContent, links.Content);

            const string customLinks =
                "# Trusted Resource Links\n- https://custom-poe2.example/ - Personal guide\n";
            links.Content = customLinks;
            Assert.True(links.IsDirty);

            await links.SaveCommand.ExecuteAsync();

            Assert.False(links.IsDirty);
            Assert.Equal("Saved", links.StatusText);
            Assert.Equal(customLinks, File.ReadAllText(host.ResourceLinksStore.GetPath("poe2")));
            Assert.Equal(customLinks, host.ResourceLinksStore.Read("poe2").Content);
            Assert.Contains(
                orchestrator.PendingContextUpdates,
                update => update.Contains("[TRUSTED RESOURCE LINKS UPDATED]", StringComparison.Ordinal)
                    && update.Contains("custom-poe2.example", StringComparison.Ordinal));

            // ProfileManagerViewModel shares the host store and sees the saved content.
            using ToastService toasts = SettingsHarness.CreateToasts();
            var profileManager = new ProfileManagerViewModel(
                host.ProfileManager,
                host.Dispatcher,
                toasts,
                resourceLinksStore: host.ResourceLinksStore);
            ProfileRowViewModel poe2Row = profileManager.Profiles.Single(row => row.Key == "poe2");
            await profileManager.BeginEditAsync(poe2Row);

            Assert.True(profileManager.ShowEditResourceLinks);
            Assert.Equal(customLinks, profileManager.EditResourceLinksContent);

            const string profileManagerLinks =
                "# Trusted Resource Links\n- https://profile-manager.example/ - Updated via settings\n";
            profileManager.EditResourceLinksContent = profileManagerLinks;
            await profileManager.SaveEditAsync();
            await WaitUntilAsync(() => string.Equals(
                links.Content,
                profileManagerLinks,
                StringComparison.Ordinal));

            Assert.False(profileManager.HasEditingProfile);
            Assert.Equal(
                profileManagerLinks,
                File.ReadAllText(host.ResourceLinksStore.GetPath("poe2")));
            Assert.Equal(profileManagerLinks, links.Content);
            Assert.Contains(
                orchestrator.PendingContextUpdates,
                update => update.Contains("[TRUSTED RESOURCE LINKS UPDATED]", StringComparison.Ordinal)
                    && update.Contains("profile-manager.example", StringComparison.Ordinal));

            // Reset to default from Companion restores the shipped PoE2 defaults cleanly.
            await links.ResetToDefaultCommand.ExecuteAsync();

            Assert.Equal(defaultContent, links.Content);
            Assert.True(links.IsDefault);
            Assert.Equal("Restored default sites", links.StatusText);
            Assert.Equal(6, links.Sites.Count);
            Assert.Equal(defaultContent, File.ReadAllText(host.ResourceLinksStore.GetPath("poe2")));
            Assert.Equal(defaultContent, host.ResourceLinksStore.Read("poe2").Content);
            Assert.Contains("https://www.poe2wiki.net/wiki/Path_of_Exile_2_Wiki", links.Content, StringComparison.Ordinal);
            Assert.Contains("https://poe.ninja/poe2", links.Content, StringComparison.Ordinal);
            Assert.Contains(
                "https://poe.ninja/poe2/economy/conquerorsofwraeclast/currency",
                links.Content,
                StringComparison.Ordinal);
            Assert.Contains("mobalytics.gg/poe-2", links.Content, StringComparison.Ordinal);
            Assert.Contains(
                orchestrator.PendingContextUpdates,
                update => update.Contains("[TRUSTED RESOURCE LINKS UPDATED]", StringComparison.Ordinal)
                    && update.Contains("mobalytics.gg/poe-2", StringComparison.Ordinal));

            // Structured add and remove persist losslessly and hot-reload orchestrator.
            links.NewSiteUrl = "poe2tracker.example";
            links.NewSiteNote = "League tracker";
            await links.AddSiteCommand.ExecuteAsync();

            Assert.Equal(7, links.Sites.Count);
            Assert.Equal("7 sites", companion.TrustedLinksRowValueText);
            string afterStructuredAdd = File.ReadAllText(host.ResourceLinksStore.GetPath("poe2"));
            Assert.Contains("# Trusted Resource Links (Path of Exile 2)", afterStructuredAdd, StringComparison.Ordinal);
            Assert.Contains("- https://poe2tracker.example/ - League tracker", afterStructuredAdd, StringComparison.Ordinal);
            Assert.Contains(
                orchestrator.PendingContextUpdates,
                update => update.Contains("[TRUSTED RESOURCE LINKS UPDATED]", StringComparison.Ordinal)
                    && update.Contains("poe2tracker.example", StringComparison.Ordinal));

            TrustedSiteItemViewModel added = links.Sites[^1];
            await added.RemoveCommand.ExecuteAsync();
            Assert.Equal(6, links.Sites.Count);
            Assert.Equal("6 sites", companion.TrustedLinksRowValueText);
            string afterStructuredRemove = File.ReadAllText(host.ResourceLinksStore.GetPath("poe2"));
            Assert.Contains("# Trusted Resource Links (Path of Exile 2)", afterStructuredRemove, StringComparison.Ordinal);
            Assert.DoesNotContain("poe2tracker.example", afterStructuredRemove, StringComparison.Ordinal);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task General_gaming_stays_stateless_and_inactive_profile_changes_do_not_notify_orchestrator()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        temp.WriteFile("profiles/poe2.md", Poe2Prompt);
        temp.WriteFile("profiles/general.md", "# General Gaming\n");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));

        AppHost host = CreateHost(temp, configPath, logger);
        try
        {
            TrustedResourceLinksStore store = host.ResourceLinksStore;
            Assert.False(store.EnsureSeeded("general", "General Gaming"));
            Assert.False(File.Exists(store.GetPath("general")));
            TrustedResourceLinksDocument generalDoc = store.Read("general", "General Gaming");
            Assert.False(generalDoc.Exists);
            Assert.Equal(string.Empty, generalDoc.Content);
            Assert.True(generalDoc.IsDefault);
            Assert.Throws<InvalidOperationException>(() =>
                store.Save("general", "- https://example.com/\n", "General Gaming"));

            await host.StartAsync();
            await WaitUntilAsync(() => host.Shell.Live.State == UiState.Ready);
            await host.Orchestrator.SwitchProfileToAsync("general");

            CompanionViewModel companion = host.Shell.Live.Companion;
            await WaitUntilAsync(() => string.Equals(
                companion.TrustedLinks.ProfileKey,
                "general",
                StringComparison.Ordinal));

            Assert.True(companion.TrustedLinks.IsStateless);
            Assert.False(companion.TrustedLinks.IsAvailable);
            Assert.Equal("Stateless", companion.TrustedLinks.SummaryText);
            Assert.Equal("Stateless", companion.TrustedLinksRowValueText);
            Assert.False(File.Exists(store.GetPath("general")));

            CopilotOrchestrator orchestrator = Assert.IsType<CopilotOrchestrator>(host.Orchestrator);
            store.Save("poe2", "- https://inactive-profile.example/\n", "Path of Exile 2");
            Assert.DoesNotContain(
                orchestrator.PendingContextUpdates,
                update => update.Contains("inactive-profile.example", StringComparison.Ordinal));
            Assert.False(File.Exists(store.GetPath("general")));
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    private static AppHost CreateHost(
        TempDirectory temp,
        string configPath,
        RotatingFileLogger logger)
    {
        var dispatcher = new DrainingUiDispatcher();
        _dispatcher = dispatcher;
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
                LlmBackend = new AppTestLlmBackend(),
                Orchestrator = null,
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

    private static async Task WaitUntilAsync(Func<bool> condition, Func<string>? describe = null)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            _dispatcher?.Drain();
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

        _dispatcher?.Drain();
        Assert.True(
            condition(),
            describe is null
                ? "Timed out waiting for expected composition state."
                : "Timed out waiting for expected composition state: " + describe());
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
