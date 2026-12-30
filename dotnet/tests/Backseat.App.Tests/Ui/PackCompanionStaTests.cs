using Backseat.App.Services;
using Backseat.App.Tests.Services;
using Backseat.Core.Events;
using Backseat.Core.Orchestration;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Backseat.App.Controls.Live;
using Backseat.App.Controls.Settings;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Themes;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Packs;
using Backseat.Core.Packs.Runtime;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class PackCompanionStaTests
{
    [Fact]
    public void PackCompanionViewModel_resolves_bindings_tones_and_recent_list_items()
    {
        InstalledGamePack pack = CreateFactorioPack();
        var vm = new PackCompanionViewModel();

        vm.Update(
            pack,
            new PackLiveState
            {
                PackId = "factorio",
                PackName = "Factorio",
                IsLogConnected = true,
                State = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["saveName"] = "Nauvis-Main.zip",
                    ["version"] = "2.0.28",
                    ["events"] = "Autosave 1 | Loaded Nauvis-Main.zip",
                },
                LastClipboardLabel = "Factorio Blueprint",
                LastClipboardDetail = "312 chars",
                ClipboardStagedCount = 1,
            },
            new StagingState(),
            "Factorio");

        Assert.True(vm.ShowOverviewRow);
        Assert.Equal("Factorio", vm.OverviewTitle);
        Assert.Equal("Nauvis-Main.zip", vm.OverviewSubtitle);
        Assert.True(vm.IsLogConnected);
        Assert.Equal(2, vm.Cards.Count);

        PackCompanionCardViewModel gridCard = vm.Cards[0];
        Assert.True(gridCard.IsKeyValueGrid);
        Assert.False(gridCard.ShowEmptyState);
        Assert.Equal("Connected", gridCard.Rows[0].Value);
        Assert.Equal("StateReadyBrush", gridCard.Rows[0].ToneBrushKey);
        Assert.Equal("Nauvis-Main.zip", gridCard.Rows[1].Value);
        Assert.Equal("2.0.28", gridCard.Rows[2].Value);
        Assert.Equal("Factorio Blueprint", gridCard.Rows[3].Value);
        Assert.Equal("AccentInkBrush", gridCard.Rows[3].ToneBrushKey);

        PackCompanionCardViewModel bulletCard = vm.Cards[1];
        Assert.True(bulletCard.IsBulletList);
        Assert.Equal(2, bulletCard.Items.Count);
        Assert.Equal("Autosave 1", bulletCard.Items[0]);
        Assert.Equal("Loaded Nauvis-Main.zip", bulletCard.Items[1]);

        vm.UpdateLiveState(new PackLiveState
        {
            PackId = "factorio",
            PackName = "Factorio",
            IsLogConnected = false,
            State = new Dictionary<string, string>(StringComparer.Ordinal),
        });
        Assert.Equal("Waiting for Factorio log", vm.OverviewSubtitle);
        Assert.True(gridCard.ShowEmptyState);
    }

    [Fact]
    public void StatusRow_only_pack_has_no_cards_and_resets_PackStatus_subview_on_profile_switch()
    {
        InstalledGamePack statusOnly = CreateBg3Pack() with
        {
            PackId = "status-only",
            Manifest = new GamePackManifest
            {
                SchemaVersion = 1,
                Id = "status-only",
                Name = "Status Only",
                Version = "1.0.0",
                CompanionCards =
                [
                    new CompanionCardSpec
                    {
                        Id = "row-only",
                        Title = "Status Only",
                        Layout = "statusRow",
                        ShowInOverview = true,
                        OverviewSubtitleTemplate = "Compact row",
                    },
                ],
            },
        };

        var store = new InMemoryPackStore(CreateFactorioPack(), statusOnly);
        var companion = new CompanionViewModel(
            new ImmediateUiDispatcher(),
            new FakeProfileDocService(),
            packStore: store);

        companion.ApplySnapshot(LiveTestData.Ready() with
        {
            ActiveProfile = "status-only",
            Profiles =
            [
                new ProfileSummary { Key = "status-only", DisplayName = "Status Only", PackId = "status-only" },
            ],
        });
        Assert.True(companion.ShowPackOverviewRow);
        Assert.False(companion.PackCompanion.HasCards);
        Assert.Null(companion.PackOverviewCommand);
        companion.NavigateSubViewCommand.Execute(CompanionSubView.PackStatus);
        Assert.Equal(CompanionSubView.Overview, companion.ActiveSubView);

        companion.ApplySnapshot(LiveTestData.Ready() with
        {
            ActiveProfile = "factorio",
            Profiles =
            [
                new ProfileSummary { Key = "factorio", DisplayName = "Factorio", PackId = "factorio" },
            ],
        });
        Assert.NotNull(companion.PackOverviewCommand);
        companion.NavigateTo(CompanionSubView.PackStatus);
        Assert.True(companion.IsPackStatusSubView);

        // Switching to a non-pack profile must reset PackStatus back to Overview.
        companion.ApplySnapshot(LiveTestData.Ready() with
        {
            ActiveProfile = "poe2",
            Profiles =
            [
                new ProfileSummary { Key = "poe2", DisplayName = "Path of Exile 2" },
            ],
        });
        Assert.Equal(CompanionSubView.Overview, companion.ActiveSubView);
        Assert.False(companion.ShowPackOverviewRow);
    }

    [Fact]
    public void PackCompanionViewModel_rebuilds_cards_on_same_version_sha_or_timestamp_update()
    {
        var vm = new PackCompanionViewModel();
        InstalledGamePack original = CreateBg3Pack() with
        {
            Metadata = new PackInstallMetadata { Sha256 = "aaa", InstalledAtUtc = DateTimeOffset.Parse("2026-12-01T00:00:00Z") },
        };
        vm.Update(original, liveState: null, staging: null, "BG3");
        Assert.Equal("BG3 Coaching", vm.Cards[0].Title);

        InstalledGamePack updated = original with
        {
            Manifest = new GamePackManifest
            {
                SchemaVersion = 1,
                Id = "baldurs-gate-3",
                Name = "Baldur's Gate 3",
                Version = "1.0.0",
                CompanionCards =
                [
                    new CompanionCardSpec
                    {
                        Id = "bg3-tips-v2",
                        Title = "BG3 Updated Tips",
                        Icon = "IconBook",
                        Layout = "bulletList",
                        ShowInOverview = true,
                        Items = ["Updated tip"],
                    },
                ],
            },
            Metadata = new PackInstallMetadata { Sha256 = "bbb", InstalledAtUtc = DateTimeOffset.Parse("2026-12-02T00:00:00Z") },
        };
        vm.Update(updated, liveState: null, staging: null, "BG3");
        Assert.Equal("BG3 Updated Tips", vm.Cards[0].Title);

        // Mismatched PackLiveState.PackId is ignored and never leaks into active pack.
        vm.Update(updated, new PackLiveState
        {
            PackId = "other-pack",
            PackName = "Other Pack",
            IsLogConnected = true,
            State = new Dictionary<string, string>(StringComparer.Ordinal) { ["saveName"] = "Leak.zip" },
        }, staging: null, "BG3");
        Assert.False(vm.IsLogConnected);
    }

    [Fact]
    public void LiveViewModel_uses_pack_starter_prompts_reloads_on_update_and_marshals_pack_live_state()
    {
        var queued = new Queue<Action>();
        var dispatcher = new RecordingUiDispatcher(queued, onUiThread: true);
        InstalledGamePack initial = CreateFactorioPack();
        var store = new InMemoryPackStore(initial);
        var runtime = new GamePackRuntimeCoordinator(store);
        using var live = new LiveViewModel(
            dispatcher,
            new ToastService(dispatcher),
            new StubOrchestrator(),
            memory: null,
            clipboard: new StubClipboard(),
            packStore: store,
            packRuntime: runtime);

        live.ApplySnapshot(LiveTestData.Ready() with
        {
            ActiveProfile = "factorio",
            Profiles =
            [
                new ProfileSummary
                {
                    Key = "factorio",
                    DisplayName = "Factorio",
                    PackId = "factorio",
                    StarterPrompts = ["Check the ratios on this production block"],
                },
                new ProfileSummary { Key = "poe2", DisplayName = "Path of Exile 2" },
            ],
        });
        Assert.Equal(["Check the ratios on this production block"], live.StarterPrompts);

        // In-place pack update refreshes starter prompts and cards without profile switch.
        InstalledGamePack updated = initial with
        {
            Manifest = new GamePackManifest
            {
                SchemaVersion = 1,
                Id = "factorio",
                Name = "Factorio",
                Version = "1.2.0",
                StarterPrompts = ["New updated prompt"],
                CompanionCards = initial.Manifest.CompanionCards,
            },
            Metadata = new PackInstallMetadata { Sha256 = "updated-sha", InstalledAtUtc = DateTimeOffset.UtcNow },
        };
        store.Put(updated);
        live.RefreshActivePack();
        Assert.Equal(["New updated prompt"], live.StarterPrompts);

        // Clearing StarterPrompts on an in-place update falls back to built-in prompts, not stale summary.
        store.Put(updated with
        {
            Manifest = new GamePackManifest
            {
                SchemaVersion = 1,
                Id = "factorio",
                Name = "Factorio",
                Version = "1.3.0",
                StarterPrompts = [],
                CompanionCards = initial.Manifest.CompanionCards,
            },
            Metadata = new PackInstallMetadata { Sha256 = "cleared-sha", InstalledAtUtc = DateTimeOffset.UtcNow },
        });
        live.RefreshActivePack();
        Assert.Contains("What can you help me with in Factorio?", live.StarterPrompts);

        // Background-thread ApplyPackLiveState marshals onto dispatcher cleanly.
        dispatcher.OnUiThread = false;
        live.ApplyPackLiveState(new PackLiveState
        {
            PackId = "factorio",
            PackName = "Factorio",
            IsLogConnected = true,
            State = new Dictionary<string, string>(StringComparer.Ordinal) { ["saveName"] = "Vulcanus.zip" },
        });
        Assert.Single(queued);
        dispatcher.OnUiThread = true;
        queued.Dequeue().Invoke();
        Assert.Equal("Vulcanus.zip", live.Companion.PackCompanion.OverviewSubtitle);

        // Switching back to non-pack PoE2 profile restores built-in starter prompts.
        live.ApplySnapshot(LiveTestData.Ready() with
        {
            ActiveProfile = "poe2",
            Profiles =
            [
                new ProfileSummary { Key = "poe2", DisplayName = "Path of Exile 2" },
            ],
        });
        Assert.Contains("Review my current build goals", live.StarterPrompts);
    }

    [Fact]
    public void Pack_controls_render_cleanly_in_both_themes_and_widths_without_overflow_or_em_dashes()
    {
        StaTestApplication.RunOnSta(() =>
        {
            var appResources = Application.Current.Resources;
            try
            {
                foreach (string theme in new[] { "carbon_cobalt", "obsidian_azure" })
                {
                    ThemePaletteService.ApplyTheme(theme, appResources);

                    // 1. PackImportDialogControl preview (expanded coaching rules) + validation error state
                    var previewVm = BuildPreviewViewModel();
                    previewVm.TogglePromptPreview();
                    var importControl = new PackImportDialogControl { DataContext = previewVm };
                    foreach (int width in new[] { 1280, 560 })
                    {
                        byte[] png = VisualFixture.RenderPng(importControl, width, 800);
                        Assert.NotEmpty(png);
                        AssertNoHorizontalOverflow(importControl, width);
                    }

                    var errorVm = new PackImportViewModel();
                    errorVm.ApplyPreviewResult(
                        "demo.zip",
                        GamePackSourceKinds.Zip,
                        new GamePackImportResult
                        {
                            Errors =
                            [
                                new GamePackValidationError(
                                    GamePackValidationCodes.ScriptsNotSupported,
                                    "scripts",
                                    "This pack uses custom scripts, which requires Jint parser support (coming in Phase 3). Only declarative Game Packs are supported in this version of Backseat."),
                            ],
                        });
                    var errorControl = new PackImportDialogControl { DataContext = errorVm };
                    foreach (int width in new[] { 1280, 560 })
                    {
                        byte[] png = VisualFixture.RenderPng(errorControl, width, 800);
                        Assert.NotEmpty(png);
                        AssertNoHorizontalOverflow(errorControl, width);
                    }

                    // 2. PackCompanionCardsControl at 320px drawer width (Factorio live + BG3 tips)
                    var factorioPackVm = new PackCompanionViewModel();
                    factorioPackVm.Update(
                        CreateFactorioPack(),
                        new PackLiveState
                        {
                            PackId = "factorio",
                            PackName = "Factorio",
                            IsLogConnected = true,
                            State = new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["saveName"] = "SpaceAge-Nauvis.zip",
                                ["version"] = "2.0.28",
                                ["events"] = "Autosave 3 | Loaded SpaceAge-Nauvis.zip",
                            },
                            LastClipboardLabel = "Factorio Blueprint",
                        },
                        new StagingState(),
                        "Factorio");
                    var cardsControl = new PackCompanionCardsControl { DataContext = factorioPackVm };
                    byte[] cardsPng = VisualFixture.RenderPng(cardsControl, 320, 620);
                    Assert.NotEmpty(cardsPng);
                    AssertNoHorizontalOverflow(cardsControl, 320);

                    var bg3Vm = new PackCompanionViewModel();
                    bg3Vm.Update(CreateBg3Pack(), liveState: null, staging: new StagingState(), "Baldur's Gate 3");
                    var bg3CardsControl = new PackCompanionCardsControl { DataContext = bg3Vm };
                    byte[] bg3Png = VisualFixture.RenderPng(bg3CardsControl, 320, 420);
                    Assert.NotEmpty(bg3Png);
                    AssertNoHorizontalOverflow(bg3CardsControl, 320);

                    // 2b. CompanionPanelControl overview at 320px drawer width with Factorio pack overview row
                    var companionStore = new InMemoryPackStore(CreateFactorioPack());
                    var companionVm = new CompanionViewModel(
                        new ImmediateUiDispatcher(),
                        new FakeProfileDocService(),
                        packStore: companionStore);
                    companionVm.ApplySnapshot(LiveTestData.Ready() with
                    {
                        ActiveProfile = "factorio",
                        Profiles =
                        [
                            new ProfileSummary
                            {
                                Key = "factorio",
                                DisplayName = "Factorio",
                                PackId = "factorio",
                            },
                        ],
                        PackLiveState = new PackLiveState
                        {
                            PackId = "factorio",
                            PackName = "Factorio",
                            IsLogConnected = true,
                            State = new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["saveName"] = "SpaceAge-Nauvis.zip",
                                ["version"] = "2.0.28",
                            },
                        },
                    });
                    Assert.True(companionVm.ShowPackOverviewRow);
                    Assert.False(companionVm.ShowClientLog);
                    var companionPanel = new CompanionPanelControl { ViewModel = companionVm };
                    byte[] overviewPng = VisualFixture.RenderPng(companionPanel, 320, 628);
                    Assert.NotEmpty(overviewPng);
                    AssertNoHorizontalOverflow(companionPanel, 320);

                    // 3. ProfileManagerPanelControl showing Import Game Pack button + pack badge on dark canvas
                    var managerVm = new ProfileManagerViewModel(
                        new FakePackProfileManager(),
                        new ImmediateUiDispatcher(),
                        packStore: new InMemoryPackStore(CreateFactorioPack()),
                        packImporter: new GamePackImporter());
                    var profilePanel = new ProfileManagerPanelControl { DataContext = managerVm };
                    var darkHost = new Border
                    {
                        Background = (Brush)appResources["BgCanvasBrush"],
                        Padding = new Thickness(16),
                        Child = profilePanel,
                    };
                    foreach (int width in new[] { 1280, 560 })
                    {
                        byte[] png = VisualFixture.RenderPng(darkHost, width, 320);
                        Assert.NotEmpty(png);
                        AssertNoHorizontalOverflow(profilePanel, width);
                    }
                }
            }
            finally
            {
                ThemePaletteService.ApplyTheme("carbon_cobalt", appResources);
            }
        });
    }

    private static PackImportViewModel BuildPreviewViewModel()
    {
        var vm = new PackImportViewModel();
        InstalledGamePack factorio = CreateFactorioPack();
        vm.ApplyPreviewResult(
            @"C:\Downloads\factorio-1.1.0.zip",
            GamePackSourceKinds.Zip,
            new GamePackImportResult
            {
                Preview = new GamePackInstallPreview
                {
                    Manifest = factorio.Manifest,
                    PromptText = "# Factorio Copilot Profile\n\nLead with exact machine ratios, belt counts, and rail signal advice in 1 to 3 short spoken sentences.\n\n## Blueprints\n- Summarize copied blueprints and ask for the player's target SPM.",
                    SourceKind = GamePackSourceKinds.Zip,
                    ExistingInstalledVersion = "1.0.0",
                    IsUpdate = true,
                    ResolvedLogCandidates = [@"C:\Users\Player\AppData\Roaming\Factorio\factorio-current.log"],
                    Warnings = [],
                },
            });
        return vm;
    }

    [Theory]
    [InlineData("poe2", CompanionSubView.GameStatus, CompanionSubView.Overview)]
    [InlineData("poe2", CompanionSubView.EquippedGear, CompanionSubView.Overview)]
    [InlineData("factorio", CompanionSubView.PackStatus, CompanionSubView.Overview)]
    [InlineData("poe2", CompanionSubView.Session, CompanionSubView.Session)]
    public async Task Shell_switch_to_chess_keeps_only_applicable_pages(
        string source, CompanionSubView page, CompanionSubView expected)
    {
        var config = new AppTestConfigService();
        var cfg = config.Config;
        cfg.Memory.Enabled = false;
        cfg.Audio.ChimesEnabled = false;
        cfg.ActiveProfileKey = "general";
        cfg.Profiles["chess"] = new GameProfile("chess", "Chess");
        cfg.Profiles["factorio"] = new GameProfile("factorio", "Factorio") { PackId = "factorio" };
        var bus = new UiEventBus();
        var clipboard = new AppTestClipboard();
        await using var core = new CopilotOrchestrator(cfg, new AppTestSpeechToText(),
            new AppTestTextToSpeech(), new AppTestLlmBackend(), new AppTestRecorder(),
            new AppTestPlayer(), new AppTestScreenCapture(), clipboard, eventSink: bus);
        await core.SwitchProfileToAsync(source);
        var dispatcher = new ImmediateUiDispatcher();
        using var toasts = new ToastService(dispatcher, timerFactory: (_, _) => new NoopDisposable());
        var profiles = new ProfileDocumentService(cfg, core);
        var guides = new AppTestGuideService();
        var audio = new AppTestAudioDeviceService();
        var memory = new AppTestMemoryService();
        var live = new LiveViewModel(dispatcher, toasts, core, memory, clipboard,
            profileDocuments: profiles, configService: config, packStore: new InMemoryPackStore(CreateFactorioPack()));
        using var shell = new ShellViewModel(dispatcher, toasts, core, config, profiles, guides, audio,
            clipboard, memory, live, new CharacterViewModel(dispatcher, toasts, core, memory, clipboard, bus),
            new GuidesViewModel(dispatcher, toasts, profiles, guides, () => []),
            new SettingsViewModel(dispatcher, toasts, config, audio), bus);
        var companion = live.Companion;
        Assert.Equal(source, companion.ActiveProfileKey);
        companion.NavigateTo(page);
        Assert.Equal(page, companion.ActiveSubView);
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        companion.PropertyChanged += (_, evt) =>
        {
            if (evt.PropertyName == nameof(companion.HasSnapshot) && companion.ActiveProfileKey == "chess")
                changed.TrySetResult();
        };
        await shell.ActivateProfileAsync("chess");
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("chess", cfg.ActiveProfileKey);
        Assert.Equal("chess", companion.ActiveProfileKey);
        Assert.Equal(expected, companion.ActiveSubView);
    }

    private static InstalledGamePack CreateFactorioPack() => new()
    {
        PackId = "factorio",
        InstallDirectory = @"C:\Backseat\profiles\packs\factorio",
        Manifest = new GamePackManifest
        {
            SchemaVersion = 1,
            Id = "factorio",
            Name = "Factorio",
            Version = "1.1.0",
            Author = "Backseat Community",
            Description = "Factory ratios, throughput math, train signaling, Space Age logistics, and blueprint review for Factorio.",
            Homepage = "https://wiki.factorio.com/",
            License = "MIT",
            Icon = "IconCpu",
            StarterPrompts = ["Check the ratios on this production block"],
            TrustedSites =
            [
                new PackTrustedSite { Url = "https://wiki.factorio.com/", Label = "Factorio Wiki" },
                new PackTrustedSite { Url = "https://factoriocheatsheet.com/", Label = "Cheat Sheet" },
            ],
            LogWatcher = new LogWatcherSpec
            {
                DisplayName = "Factorio Log",
                CandidatePaths = ["%APPDATA%/Factorio/factorio-current.log"],
                StateSchema = new Dictionary<string, LogStateFieldSpec>(StringComparer.Ordinal)
                {
                    ["saveName"] = new() { Type = "string", Label = "Save" },
                    ["version"] = new() { Type = "string", Label = "Version" },
                    ["events"] = new() { Type = "recentList", Label = "Recent events" },
                },
            },
            ClipboardMatcher = new ClipboardMatcherSpec
            {
                DisplayName = "Factorio Blueprints",
            },
            CompanionCards =
            [
                new CompanionCardSpec
                {
                    Id = "factorio-live",
                    Title = "Factorio",
                    Icon = "IconActivity",
                    Layout = "keyValueGrid",
                    ShowInOverview = true,
                    OverviewSubtitleTemplate = "{state.saveName|Waiting for Factorio log}",
                    EmptyText = "Launch Factorio to track your active save and version automatically.",
                    Rows =
                    [
                        new CompanionCardRowSpec { Label = "Status", Bind = "state.connected", Fallback = "Waiting for log", Tone = "ready" },
                        new CompanionCardRowSpec { Label = "Save", Bind = "state.saveName", Fallback = "None loaded" },
                        new CompanionCardRowSpec { Label = "Version", Bind = "state.version", Fallback = "Unknown" },
                        new CompanionCardRowSpec { Label = "Blueprint", Bind = "clipboard.lastLabel", Fallback = "None staged", Tone = "accent" },
                    ],
                },
                new CompanionCardSpec
                {
                    Id = "factorio-events",
                    Title = "Recent Events",
                    Icon = "IconInfo",
                    Layout = "bulletList",
                    Items = ["{state.events}"],
                },
            ],
        },
        Metadata = new PackInstallMetadata
        {
            SourceKind = GamePackSourceKinds.Zip,
            ClipboardAutoStageEnabled = false,
        },
    };

    private static InstalledGamePack CreateBg3Pack() => new()
    {
        PackId = "baldurs-gate-3",
        InstallDirectory = @"C:\Backseat\profiles\packs\baldurs-gate-3",
        Manifest = new GamePackManifest
        {
            SchemaVersion = 1,
            Id = "baldurs-gate-3",
            Name = "Baldur's Gate 3",
            Version = "1.0.0",
            Author = "Backseat Community",
            Description = "Class builds, multiclass breakpoints, and spoiler-safe quest coaching.",
            Icon = "IconBook",
            CompanionCards =
            [
                new CompanionCardSpec
                {
                    Id = "bg3-tips",
                    Title = "BG3 Coaching",
                    Icon = "IconBook",
                    Layout = "bulletList",
                    ShowInOverview = true,
                    OverviewSubtitleTemplate = "Spoiler-aware CRPG coach",
                    Items =
                    [
                        "Press F9 over a spellbook, combat log, or item tooltip for fast advice.",
                        "Tell Backseat your difficulty to save it in notes.",
                        "Adjust spoiler guard anytime in Settings.",
                    ],
                },
            ],
        },
    };

    private static void AssertNoHorizontalOverflow(FrameworkElement root, double maxWidth)
    {
        Assert.True(root.ActualWidth <= maxWidth + 0.5, $"ActualWidth {root.ActualWidth} exceeded {maxWidth}.");
        Assert.True(root.DesiredSize.Width <= maxWidth + 0.5, $"DesiredSize.Width {root.DesiredSize.Width} exceeded {maxWidth}.");
    }

    private sealed class InMemoryPackStore : IGamePackStore
    {
        private readonly Dictionary<string, InstalledGamePack> _packs;

        public InMemoryPackStore(params InstalledGamePack[] packs)
        {
            _packs = packs.ToDictionary(pack => pack.PackId, StringComparer.Ordinal);
        }

        public string GetPacksRoot() => @"C:\Backseat\profiles\packs";

        public IReadOnlyList<InstalledGamePack> ListInstalled() => [.. _packs.Values];

        public bool TryGetInstalled(string packId, [NotNullWhen(true)] out InstalledGamePack? pack) =>
            _packs.TryGetValue(packId, out pack);

        public string ReadUpstreamPrompt(string packId) => "# Pack prompt";

        public PackInstallMetadata UpdateInstallMetadata(string packId, Func<PackInstallMetadata, PackInstallMetadata> updater)
        {
            InstalledGamePack current = _packs[packId];
            PackInstallMetadata updated = updater(current.Metadata);
            _packs[packId] = current with { Metadata = updated };
            return updated;
        }

        public bool Uninstall(string packId) => _packs.Remove(packId);

        public void Put(InstalledGamePack pack) => _packs[pack.PackId] = pack;
    }

    private sealed class RecordingUiDispatcher : IUiDispatcher
    {
        private readonly Queue<Action> _queue;

        public RecordingUiDispatcher(Queue<Action> queue, bool onUiThread)
        {
            _queue = queue;
            OnUiThread = onUiThread;
        }

        public bool OnUiThread { get; set; }

        public bool CheckAccess() => OnUiThread;

        public void BeginInvoke(Action action) => _queue.Enqueue(action);

        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }

        public Task InvokeAsync(Func<Task> action) => action();

        public Task<T> InvokeAsync<T>(Func<T> action) => Task.FromResult(action());

        public Task<T> InvokeAsync<T>(Func<Task<T>> action) => action();
    }

    private sealed class StubClipboard : IClipboard
    {
        public string? ReadText(int maxChars = 12000) => string.Empty;

        public void WriteText(string text)
        {
        }
    }

    private sealed class StubOrchestrator : IOrchestrator
    {
        public CopilotOrchestratorSnapshot Snapshot { get; } = new();

        public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

        public Task CloseAsync() => Task.CompletedTask;

        public Task HandlePttAsync(PttEvent evt) => Task.CompletedTask;

        public Task HandleActionAsync(ActionEvent evt) => Task.CompletedTask;

        public int StageClipboardText(string text) => 0;

        public bool RemoveStagedItem(string itemId) => false;

        public void ClearStaging()
        {
        }

        public StagingState GetStagingState() => new();

        public IReadOnlyList<GearSlotInfo> GetGearSlots() => [];

        public Task<string> RequestCompactionAsync(CompactionReason reason, string when = "now") =>
            Task.FromResult("skipped");

        public Task<GameProfile> SwitchProfileToAsync(string key) =>
            Task.FromResult(new GameProfile(key, key));

        public Task ResetSessionAsync() => Task.CompletedTask;

        public Task StopSpeakingAsync() => Task.CompletedTask;

        public Task CancelCurrentTurnAsync() => Task.CompletedTask;

        public Task ReloadProfilePromptAsync(string key, string content) => Task.CompletedTask;

        public void HandleBackendRecycle(string reason)
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakePackProfileManager : IProfileManager
    {
        public IReadOnlyList<ProfileTemplate> Templates => [];

        public IReadOnlyList<ProfileRecord> List() =>
        [
            new ProfileRecord { Key = "poe2", DisplayName = "Path of Exile 2", MemorySchema = "poe2", IsActive = true },
            new ProfileRecord { Key = "factorio", DisplayName = "Factorio", MemorySchema = "generic", PackId = "factorio" },
        ];

        public string SuggestKey(string? displayName) => "custom";

        public string? ValidateKey(string? key, string? currentKey = null) => null;

        public Task<ProfilePromptSnapshot> ReadPromptAsync(string key, CancellationToken ct = default) =>
            Task.FromResult(new ProfilePromptSnapshot { Key = key, DisplayName = key, Content = "" });

        public Task<ProfileRecord> CreateAsync(ProfileCreateRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ProfileRecord> CreateQuickGameProfileAsync(string displayName, bool activate = true, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ProfileRecord> DuplicateAsync(ProfileDuplicateRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ProfileRecord> UpdateAsync(string key, ProfileUpdateRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ProfileDeleteResult> DeleteAsync(string key, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeProfileDocService : IProfileDocumentService
    {
        public Task<ProfileDocument> GetAsync(string profileKey) =>
            Task.FromResult(new ProfileDocument { Key = profileKey, DisplayName = profileKey, Content = "" });

        public Task SaveAsync(string profileKey, string content) => Task.CompletedTask;

        public Task ActivateProfileAsync(string profileKey) => Task.CompletedTask;
    }
}
