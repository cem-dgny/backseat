using System.Text;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Packs;
using Backseat.Core.Packs.Runtime;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Packs.Runtime;

public sealed class GamePackRuntimeCoordinatorTests : IDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly TempDirectory _temp = new();

    public void Dispose()
    {
        _temp.Dispose();
        GC.SuppressFinalize(this);
    }

    private SafePackPathResolver CreateResolver() => PackTestData.CreateResolver(_temp);

    private string CreateWorkspace() => _temp.CreateDirectory("workspace");

    private string LogPath(string packId)
    {
        string directory = _temp.Combine("fake-roots", "appdata", "TestGame");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, $"{packId}.log");
    }

    private GamePackStore CreateStore(string workspace) =>
        new(workspace, validator: new GamePackValidator(CreateResolver()));

    private GamePackStore InstallPack(
        string workspace,
        string packId,
        bool clipboardAutoStage = false,
        string manualLogPath = "",
        string version = "1.0.0",
        bool includeLog = true,
        bool includeClipboard = true)
    {
        string packDirectory = Path.Combine(workspace, "profiles", "packs", packId);
        Directory.CreateDirectory(packDirectory);
        JsonObject manifest = PackTestData.FullManifest(packId, version);
        var capabilities = (JsonObject)manifest["capabilities"]!;
        if (includeLog)
        {
            var logWatcher = (JsonObject)manifest["logWatcher"]!;
            logWatcher["pollIntervalSeconds"] = 0.5;
            logWatcher["candidatePaths"] = new JsonArray($"%APPDATA%/TestGame/{packId}.log");
        }
        else
        {
            manifest.Remove("logWatcher");
            manifest.Remove("companionCards");
            capabilities["readsGameLog"] = false;
        }

        if (!includeClipboard)
        {
            manifest.Remove("clipboardMatcher");
            capabilities["watchesClipboard"] = false;
        }

        File.WriteAllText(
            Path.Combine(packDirectory, "pack.json"),
            manifest.ToJsonString(),
            Utf8NoBom);
        File.WriteAllText(
            Path.Combine(packDirectory, "prompt.md"),
            PackTestData.PromptText,
            Utf8NoBom);
        var metadata = new PackInstallMetadata
        {
            InstalledAtUtc = DateTimeOffset.UtcNow,
            SourceKind = GamePackSourceKinds.Folder,
            Sha256 = new string('a', 64),
            ClipboardAutoStageEnabled = clipboardAutoStage,
            ManualLogPath = manualLogPath,
        };
        File.WriteAllText(
            Path.Combine(packDirectory, GamePackLimits.InstalledMetadataFileName),
            GamePackJson.Serialize(metadata),
            Utf8NoBom);

        return CreateStore(workspace);
    }

    [Fact]
    public async Task Activate_with_empty_poe2_or_missing_pack_stops_and_clears_state()
    {
        string workspace = CreateWorkspace();
        GamePackStore store = CreateStore(workspace);
        var sink = new RecordingPackSink();
        await using var coordinator = new GamePackRuntimeCoordinator(store, sink, CreateResolver());

        (string Profile, string? PackId)[] cases =
        [
            ("poe2", null),
            ("poe2", "poe2"),
            ("general", ""),
            ("general", "not-installed"),
        ];

        foreach ((string profile, string? packId) in cases)
        {
            await coordinator.ActivateProfileAsync(profile, packId);
            Assert.Null(coordinator.ActivePack);
            Assert.Null(coordinator.ActiveLogPoller);
            Assert.Null(coordinator.ActiveLogTracker);
            Assert.Null(coordinator.ActiveClipboardMatcher);
            Assert.Null(coordinator.CurrentLiveState);
            Assert.Null(coordinator.FormatLiveContext());
            Assert.False(coordinator.TryMatchClipboard("0eN" + new string('a', 30), out _));
            Assert.NotEmpty(sink.States);
            Assert.Null(sink.States[^1]);
        }
    }

    [Fact]
    public async Task Activate_installed_pack_starts_log_poller_and_publishes_pack_state()
    {
        string workspace = CreateWorkspace();
        string logPath = LogPath("factorio");
        File.WriteAllText(logPath, "Version 1.0.0\n");
        GamePackStore store = InstallPack(workspace, "factorio");
        var sink = new RecordingPackSink();
        await using var coordinator = new GamePackRuntimeCoordinator(store, sink, CreateResolver());

        await coordinator.ActivateProfileAsync("factorio", "factorio");

        Assert.NotNull(coordinator.ActivePack);
        Assert.Equal("factorio", coordinator.ActivePack!.PackId);
        Assert.NotNull(coordinator.ActiveLogPoller);
        Assert.NotNull(coordinator.ActiveLogTracker);
        Assert.Null(coordinator.ActiveClipboardMatcher);
        Assert.True(sink.WaitUntil(states => states.Any(state =>
            state is not null && state.GetValue("version") == "1.0.0")));

        PackLiveState state = Assert.IsType<PackLiveState>(coordinator.CurrentLiveState);
        Assert.Equal("Test Game", state.PackName);
        Assert.True(state.IsLogConnected);
        Assert.Equal(logPath, state.ResolvedLogPath);
        Assert.Contains("[LIVE TEST STATE: Test Game]", state.ContextSummary, StringComparison.Ordinal);
        Assert.Equal("1.0.0", state.GetValue("version"));

        File.AppendAllText(logPath, "Version 2.0.0\n");
        Assert.True(sink.WaitUntil(states => states.Any(item =>
            item is not null && item.GetValue("version") == "2.0.0")));
        Assert.Equal("2.0.0", coordinator.CurrentLiveState!.GetValue("version"));
        Assert.Contains("Version: 2.0.0", coordinator.FormatLiveContext(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Switching_packs_stops_previous_log_poller()
    {
        string workspace = CreateWorkspace();
        string alphaLog = LogPath("alpha-game");
        string betaLog = LogPath("beta-game");
        File.WriteAllText(alphaLog, "Version 1.0.0\n");
        File.WriteAllText(betaLog, "Version 1.0.0\n");
        GamePackStore store = InstallPack(workspace, "alpha-game");
        InstallPack(workspace, "beta-game");
        var sink = new RecordingPackSink();
        await using var coordinator = new GamePackRuntimeCoordinator(store, sink, CreateResolver());

        await coordinator.ActivateProfileAsync("alpha-game", "alpha-game");
        Assert.Equal("alpha-game", coordinator.ActivePack!.PackId);
        GenericLogPoller previousPoller = Assert.IsType<GenericLogPoller>(coordinator.ActiveLogPoller);
        GenericLogTracker previousTracker = Assert.IsType<GenericLogTracker>(coordinator.ActiveLogTracker);
        Assert.True(sink.WaitUntil(states => states.Any(state =>
            state is not null && state.PackId == "alpha-game" && state.GetValue("version") == "1.0.0")));

        await coordinator.ActivateProfileAsync("beta-game", "beta-game");
        Assert.Equal("beta-game", coordinator.ActivePack!.PackId);
        Assert.NotNull(coordinator.ActiveLogPoller);
        Assert.NotSame(previousPoller, coordinator.ActiveLogPoller);
        Assert.NotSame(previousTracker, coordinator.ActiveLogTracker);
        Assert.True(sink.WaitUntil(states => states.Any(state =>
            state is not null && state.PackId == "beta-game" && state.GetValue("version") == "1.0.0")));

        int betaEvents = sink.States.Count;
        File.AppendAllText(alphaLog, "Version 9.9.9\n");
        File.AppendAllText(betaLog, "Version 2.0.0\n");
        Assert.True(sink.WaitUntil(states => states.Any(state =>
            state is not null && state.PackId == "beta-game" && state.GetValue("version") == "2.0.0")));
        // No poller-stop seam exists, so a bounded settle window covering the
        // 500 ms poll interval catches a stale poller whose tick fires late.
        await Task.Delay(TimeSpan.FromMilliseconds(900));
        Assert.Equal("1.0.0", previousPoller.LastState!.GetValue("version"));
        Assert.DoesNotContain(sink.States.Skip(betaEvents), state =>
            state is not null && state.GetValue("version") == "9.9.9");
        Assert.Equal("beta-game", coordinator.ActivePack!.PackId);
    }

    [Fact]
    public async Task Clipboard_matcher_is_gated_by_install_flag_and_refresh_toggles_it()
    {
        string workspace = CreateWorkspace();
        string logPath = LogPath("factorio");
        File.WriteAllText(logPath, "Version 1.0.0\n");
        GamePackStore store = InstallPack(workspace, "factorio", clipboardAutoStage: false);
        var sink = new RecordingPackSink();
        await using var coordinator = new GamePackRuntimeCoordinator(store, sink, CreateResolver());
        string blueprint = "0eN" + new string('a', 30);

        await coordinator.ActivateProfileAsync("factorio", "factorio");
        Assert.Null(coordinator.ActiveClipboardMatcher);
        Assert.False(coordinator.TryMatchClipboard(blueprint, out _));
        Assert.Equal(0, coordinator.CurrentLiveState!.ClipboardStagedCount);
        Assert.Equal("", coordinator.CurrentLiveState.LastClipboardLabel);

        store.UpdateInstallMetadata(
            "factorio",
            metadata => metadata with { ClipboardAutoStageEnabled = true });
        await coordinator.RefreshActivePackAsync();
        Assert.NotNull(coordinator.ActiveClipboardMatcher);
        Assert.True(coordinator.TryMatchClipboard(blueprint, out PackClipboardMatch? match));
        Assert.NotNull(match);
        Assert.Equal("Test Blueprint", match!.Label);
        Assert.Equal("[COPIED TEST BLUEPRINT]", match.LlmPrefix);
        Assert.Equal(blueprint, match.Text);
        Assert.Equal(0, coordinator.CurrentLiveState!.ClipboardStagedCount);
        Assert.Equal("", coordinator.CurrentLiveState.LastClipboardLabel);

        coordinator.RecordClipboardStaged(match);
        Assert.Equal(1, coordinator.CurrentLiveState!.ClipboardStagedCount);
        Assert.Equal("Test Blueprint", coordinator.CurrentLiveState.LastClipboardLabel);
        Assert.Equal(match.Detail, coordinator.CurrentLiveState.LastClipboardDetail);
        Assert.Equal(1, sink.States[^1]!.ClipboardStagedCount);
        Assert.Equal("Test Blueprint", sink.States[^1]!.LastClipboardLabel);

        coordinator.RecordClipboardStaged(new PackClipboardMatch { Label = "Other", Detail = "other detail" });
        Assert.Equal(2, coordinator.CurrentLiveState.ClipboardStagedCount);
        Assert.Equal("Other", coordinator.CurrentLiveState.LastClipboardLabel);
        Assert.Equal("other detail", coordinator.CurrentLiveState.LastClipboardDetail);
        Assert.Equal(2, sink.States[^1]!.ClipboardStagedCount);

        store.UpdateInstallMetadata(
            "factorio",
            metadata => metadata with { ClipboardAutoStageEnabled = false });
        await coordinator.RefreshActivePackAsync();
        Assert.Null(coordinator.ActiveClipboardMatcher);
        Assert.False(coordinator.TryMatchClipboard(blueprint, out _));
    }

    [Fact]
    public async Task Clipboard_only_pack_activates_without_log_poller()
    {
        string workspace = CreateWorkspace();
        GamePackStore store = InstallPack(
            workspace,
            "clip-only",
            clipboardAutoStage: true,
            includeLog: false);
        var sink = new RecordingPackSink();
        await using var coordinator = new GamePackRuntimeCoordinator(store, sink, CreateResolver());

        await coordinator.ActivateProfileAsync("clip-only", "clip-only");

        Assert.NotNull(coordinator.ActivePack);
        Assert.Null(coordinator.ActiveLogPoller);
        Assert.Null(coordinator.ActiveLogTracker);
        Assert.NotNull(coordinator.ActiveClipboardMatcher);
        Assert.NotNull(coordinator.CurrentLiveState);
        Assert.Equal("clip-only", coordinator.CurrentLiveState!.PackId);
        Assert.False(coordinator.CurrentLiveState.IsLogConnected);
        Assert.Null(coordinator.FormatLiveContext());
        Assert.True(coordinator.TryMatchClipboard("0eN" + new string('b', 30), out PackClipboardMatch? match));
        Assert.NotNull(match);
        Assert.Equal(0, coordinator.CurrentLiveState.ClipboardStagedCount);
        Assert.Equal("", coordinator.CurrentLiveState.LastClipboardLabel);

        coordinator.RecordClipboardStaged(match!);
        Assert.Equal(1, coordinator.CurrentLiveState.ClipboardStagedCount);
        Assert.Equal("Test Blueprint", coordinator.CurrentLiveState.LastClipboardLabel);
        Assert.Equal("clip-only", coordinator.CurrentLiveState.PackId);
        Assert.Equal(1, sink.States[^1]!.ClipboardStagedCount);
        Assert.Equal("clip-only", sink.States[^1]!.PackId);
    }

    [Fact]
    public async Task Clipboard_only_stage_emits_ui_pack_live_state_event()
    {
        string workspace = CreateWorkspace();
        GamePackStore store = InstallPack(
            workspace,
            "clip-ui",
            clipboardAutoStage: true,
            includeLog: false);
        var bus = new UiEventBus();
        var gate = new object();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(evt =>
        {
            lock (gate)
            {
                events.Add(evt);
            }
        });
        await using var coordinator = new GamePackRuntimeCoordinator(store, bus, CreateResolver());

        await coordinator.ActivateProfileAsync("clip-ui", "clip-ui");
        string blueprint = "0eN" + new string('c', 30);
        Assert.True(coordinator.TryMatchClipboard(blueprint, out PackClipboardMatch? match));
        Assert.NotNull(match);
        coordinator.RecordClipboardStaged(match!);

        DateTime deadline = DateTime.UtcNow.AddSeconds(4);
        while (DateTime.UtcNow <= deadline)
        {
            lock (gate)
            {
                if (events.OfType<UiPackLiveStateEvent>().Any(evt =>
                    evt.State is not null && evt.State.ClipboardStagedCount == 1))
                {
                    break;
                }
            }

            await Task.Delay(20);
        }

        lock (gate)
        {
            UiPackLiveStateEvent emitted = Assert.Single(
                events.OfType<UiPackLiveStateEvent>(),
                evt => evt.State is not null && evt.State.ClipboardStagedCount == 1);
            Assert.Equal("clip-ui", emitted.State!.PackId);
            Assert.Equal("Test Blueprint", emitted.State.LastClipboardLabel);
        }
    }

    [Fact]
    public async Task Refresh_restarts_log_poller_when_manual_log_path_changes()
    {
        string workspace = CreateWorkspace();
        string candidateLog = LogPath("factorio");
        File.WriteAllText(candidateLog, "Version 1.0.0\n");
        GamePackStore store = InstallPack(workspace, "factorio");
        var sink = new RecordingPackSink();
        await using var coordinator = new GamePackRuntimeCoordinator(store, sink, CreateResolver());
        await coordinator.ActivateProfileAsync("factorio", "factorio");
        Assert.True(sink.WaitUntil(states => states.Any(state =>
            state is not null && state.GetValue("version") == "1.0.0")));

        string manualPath = _temp.WriteFile("manual/factorio-override.txt", "Version 5.0.0\n");
        store.UpdateInstallMetadata(
            "factorio",
            metadata => metadata with { ManualLogPath = manualPath });
        await coordinator.RefreshActivePackAsync();

        Assert.True(sink.WaitUntil(states => states.Any(state =>
            state is not null && state.GetValue("version") == "5.0.0")));
        Assert.Equal(manualPath, coordinator.CurrentLiveState!.ResolvedLogPath);
        Assert.Equal("5.0.0", coordinator.CurrentLiveState.GetValue("version"));
    }

    [Fact]
    public async Task Dispose_stops_runtime_and_emits_cleared_state()
    {
        string workspace = CreateWorkspace();
        string logPath = LogPath("factorio");
        File.WriteAllText(logPath, "Version 1.0.0\n");
        GamePackStore store = InstallPack(workspace, "factorio");
        var sink = new RecordingPackSink();
        var coordinator = new GamePackRuntimeCoordinator(store, sink, CreateResolver());
        await coordinator.ActivateProfileAsync("factorio", "factorio");
        Assert.NotNull(coordinator.ActivePack);

        await coordinator.DisposeAsync();

        Assert.Null(coordinator.ActivePack);
        Assert.Null(coordinator.ActiveLogPoller);
        Assert.Null(coordinator.ActiveClipboardMatcher);
        Assert.Null(coordinator.CurrentLiveState);
        Assert.Null(coordinator.FormatLiveContext());
        Assert.NotEmpty(sink.States);
        Assert.Null(sink.States[^1]);
    }

    [Fact]
    public async Task Concurrent_lifecycle_calls_and_dispose_never_throw()
    {
        string workspace = CreateWorkspace();
        File.WriteAllText(LogPath("factorio"), "Version 1.0.0\n");
        File.WriteAllText(LogPath("alpha-game"), "Version 1.0.0\n");
        GamePackStore store = InstallPack(workspace, "factorio");
        InstallPack(workspace, "alpha-game");
        var sink = new RecordingPackSink();
        var coordinator = new GamePackRuntimeCoordinator(store, sink, CreateResolver());

        var tasks = new List<Task>();
        for (int i = 0; i < 12; i++)
        {
            int captured = i;
            tasks.Add(Task.Run(async () =>
            {
                string profile = captured % 2 == 0 ? "factorio" : "alpha-game";
                await coordinator.ActivateProfileAsync(profile, profile);
                await coordinator.RefreshActivePackAsync();
                if (captured % 3 == 0)
                {
                    await coordinator.StopAsync();
                }
            }));
        }

        tasks.Add(Task.Run(async () =>
        {
            await Task.Delay(5);
            await coordinator.DisposeAsync();
        }));

        await Task.WhenAll(tasks);
        await coordinator.DisposeAsync();
        await coordinator.StopAsync();
        Assert.Null(coordinator.ActivePack);
    }

    [Fact]
    public async Task RecordClipboardStaged_ignores_stale_pack_and_disposed_calls()
    {
        string workspace = CreateWorkspace();
        GamePackStore store = InstallPack(
            workspace,
            "clip-pack-a",
            clipboardAutoStage: true,
            includeLog: false);
        InstallPack(
            workspace,
            "clip-pack-b",
            clipboardAutoStage: true,
            includeLog: false);
        var sink = new RecordingPackSink();
        var coordinator = new GamePackRuntimeCoordinator(store, sink, CreateResolver());

        await coordinator.ActivateProfileAsync("clip-pack-a", "clip-pack-a");
        Assert.True(coordinator.TryMatchClipboard("0eN" + new string('z', 30), out PackClipboardMatch? match));
        Assert.NotNull(match);

        await coordinator.ActivateProfileAsync("clip-pack-b", "clip-pack-b");
        Assert.Equal(0, coordinator.CurrentLiveState!.ClipboardStagedCount);
        coordinator.RecordClipboardStaged(match!, "clip-pack-a");
        Assert.Equal(0, coordinator.CurrentLiveState.ClipboardStagedCount);
        Assert.Equal("", coordinator.CurrentLiveState.LastClipboardLabel);

        coordinator.RecordClipboardStaged(match!, "clip-pack-b");
        Assert.Equal(1, coordinator.CurrentLiveState.ClipboardStagedCount);

        await coordinator.DisposeAsync();
        coordinator.RecordClipboardStaged(match!, "clip-pack-b");
        Assert.Null(coordinator.CurrentLiveState);
    }
}
