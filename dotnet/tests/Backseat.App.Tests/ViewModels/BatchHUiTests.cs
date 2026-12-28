using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Backseat.App.Controls.Character;
using Backseat.App.Controls.Settings;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Tests.Services;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Poe2;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class BatchHUiTests
{
    private static readonly DateTimeOffset DefaultNow = new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset DefaultSynced = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Settings_auto_stage_saves_immediately_and_pob2_path_saves_debounced_without_restart()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded(
            autoSaveDebounceDelay: TimeSpan.FromHours(1));
        configService.PatchHandler = patch =>
        {
            ApplyPoe2Patch(configService.View, patch);
            var restart = new List<string>();
            if (patch.Poe2?.Enabled is not null)
            {
                restart.Add("poe2.enabled");
            }

            if (patch.Poe2?.ClientLogPath is not null)
            {
                restart.Add("poe2.client_log_path");
            }

            return Task.FromResult(new ConfigPatchResult
            {
                Config = configService.View,
                RestartRequired = restart,
            });
        };

        Assert.False(vm.AutoStageCopiedItems);
        Assert.Equal(string.Empty, vm.Pob2BuildPath);
        Assert.True(vm.CanEditAutoStageCopiedItems);

        vm.AutoStageCopiedItems = true;

        Assert.Single(configService.Patches);
        ConfigPatch first = configService.Patches[0];
        Assert.True(first.Poe2!.AutoStageCopiedItems);
        Assert.Null(first.Poe2.Pob2BuildPath);
        Assert.Null(first.Poe2.Enabled);
        Assert.Null(first.Poe2.ClientLogPath);
        Assert.False(vm.HasRestartRequired);
        Assert.Empty(vm.RestartRequired);
        await WaitUntilAsync(() => !vm.IsSaving && vm.SaveStatusText == "Saved");

        vm.Pob2BuildPath = @"C:\Builds\deadeye.xml";

        Assert.Single(configService.Patches);
        Assert.True(vm.HasPendingDebouncedSave);
        Assert.True(vm.IsDirty);

        await vm.FlushPendingSaveAsync();

        Assert.Equal(2, configService.Patches.Count);
        ConfigPatch second = configService.Patches[1];
        Assert.Equal(@"C:\Builds\deadeye.xml", second.Poe2!.Pob2BuildPath);
        Assert.Null(second.Poe2.AutoStageCopiedItems);
        Assert.Null(second.Poe2.Enabled);
        Assert.Null(second.Poe2.ClientLogPath);
        Assert.False(vm.HasRestartRequired);
        Assert.Empty(vm.RestartRequired);
        Assert.Equal(@"C:\Builds\deadeye.xml", vm.Draft!.Poe2.Pob2BuildPath);
        Assert.True(vm.Draft.Poe2.AutoStageCopiedItems);
        Assert.Equal(@"C:\Builds\deadeye.xml", vm.Baseline!.Poe2.Pob2BuildPath);
        Assert.True(vm.Baseline.Poe2.AutoStageCopiedItems);
        Assert.False(vm.IsDirty);

        vm.Poe2Enabled = false;

        Assert.False(vm.CanEditAutoStageCopiedItems);
        Assert.True(vm.AutoStageCopiedItems);
        Assert.Equal(@"C:\Builds\deadeye.xml", vm.Pob2BuildPath);
    }

    [Fact]
    public async Task SettingsServiceAdapter_invokes_poe2_callbacks_for_auto_stage_pob2_path_and_enabled()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        int autoStageCalls = 0;
        var pathCalls = new List<(string Profile, string? Path)>();
        using var adapter = new SettingsServiceAdapter(
            inner,
            onAutoStageConfigChanged: () => autoStageCalls++,
            onPob2PathChanged: (profile, path) => pathCalls.Add((profile, path)));

        ConfigPatchResult autoStageResult = await adapter.PatchAsync(new ConfigPatch
        {
            Poe2 = new Poe2ConfigPatch { AutoStageCopiedItems = true },
        });

        Assert.True(config.Poe2.AutoStageCopiedItems);
        Assert.Equal(1, autoStageCalls);
        Assert.Empty(pathCalls);
        Assert.Empty(autoStageResult.RestartRequired);

        ConfigPatchResult pathResult = await adapter.PatchAsync(new ConfigPatch
        {
            Poe2 = new Poe2ConfigPatch { Pob2BuildPath = @"C:\Builds\deadeye.xml" },
        });

        Assert.Equal(@"C:\Builds\deadeye.xml", config.Poe2.Pob2BuildPath);
        Assert.Equal(1, autoStageCalls);
        Assert.Single(pathCalls);
        Assert.Equal(("poe2", @"C:\Builds\deadeye.xml"), pathCalls[0]);
        Assert.Empty(pathResult.RestartRequired);

        ConfigPatchResult enabledResult = await adapter.PatchAsync(new ConfigPatch
        {
            Poe2 = new Poe2ConfigPatch { Enabled = false },
        });

        Assert.False(config.Poe2.Enabled);
        Assert.Equal(2, autoStageCalls);
        Assert.Equal(2, pathCalls.Count);
        Assert.Equal("poe2", pathCalls[1].Profile);
        Assert.Null(pathCalls[1].Path);
        Assert.Equal(["poe2.enabled"], enabledResult.RestartRequired);

        using var throwingAdapter = new SettingsServiceAdapter(
            new ConfigService(configPath, config),
            onAutoStageConfigChanged: () => throw new InvalidOperationException("boom"),
            onPob2PathChanged: (_, _) => throw new InvalidOperationException("boom"));
        ConfigPatchResult recovered = await throwingAdapter.PatchAsync(new ConfigPatch
        {
            Poe2 = new Poe2ConfigPatch { AutoStageCopiedItems = false, Pob2BuildPath = @"C:\Builds\other.xml" },
        });

        Assert.Empty(recovered.RestartRequired);
        Assert.False(config.Poe2.AutoStageCopiedItems);
        Assert.Equal(@"C:\Builds\other.xml", config.Poe2.Pob2BuildPath);
    }

    [Fact]
    public async Task Pob2BuildViewModel_manages_empty_import_share_sync_clear_and_error_preserves_previous()
    {
        var clock = new BatchHFakeClock { UtcNow = DefaultNow };
        Pob2BuildSummary summary = DefaultSummary();
        var service = new BatchHFakePob2Service();
        var vm = new Pob2BuildViewModel(
            service,
            "poe2",
            pickXmlFile: () => @"C:\Builds\deadeye.xml",
            clock: clock);

        Assert.True(vm.IsEmpty);
        Assert.False(vm.HasSummary);
        Assert.False(vm.HasSourcePath);
        Assert.False(vm.HasError);
        Assert.Equal(string.Empty, vm.StatusText);
        Assert.Equal(string.Empty, vm.SourceLine);
        Assert.False(vm.SyncNowCommand.CanExecute(null));
        Assert.False(vm.RequestClearCommand.CanExecute(null));
        Assert.True(vm.ImportXmlCommand.CanExecute(null));
        Assert.True(vm.TogglePasteCodeCommand.CanExecute(null));

        service.ImportXmlHandler = (_, _) => Task.FromResult(new Pob2SyncResult
        {
            Succeeded = true,
            Snapshot = SnapshotFromSummary(summary),
        });

        await vm.ImportXmlCommand.ExecuteAsync();

        Assert.Single(service.XmlImports);
        Assert.Equal(("poe2", @"C:\Builds\deadeye.xml"), service.XmlImports[0]);
        Assert.True(vm.HasSummary);
        Assert.False(vm.IsEmpty);
        Assert.False(vm.IsSyncing);
        Assert.Equal(88, vm.Summary!.Level);
        Assert.Equal("Lv 88 Deadeye", vm.BuildLine);
        Assert.Equal("Life 1,950 \u00B7 ES 2,100 \u00B7 Mana 980 \u00B7 Spirit 130", vm.PoolsLine);
        Assert.Equal("F/C/L/Ch 75/75/75/42% \u00B7 DPS 142.5k", vm.DefencesLine);
        Assert.Equal("6 skills \u00B7 11 gear \u00B7 96 passives", vm.CountsLine);
        Assert.Equal("deadeye.xml \u00B7 2h ago", vm.SourceLine);
        Assert.Equal(string.Empty, vm.ErrorMessage);
        Assert.True(vm.SyncNowCommand.CanExecute(null));
        Assert.True(vm.RequestClearCommand.CanExecute(null));

        Pob2BuildSummary previous = vm.Summary!;
        service.ImportXmlHandler = (_, _) => Task.FromResult(new Pob2SyncResult
        {
            Succeeded = false,
            ErrorMessage = "File is not a Path of Building 2 XML export.",
        });

        await vm.ImportXmlCommand.ExecuteAsync();

        Assert.Same(previous, vm.Summary);
        Assert.True(vm.HasError);
        Assert.Equal("File is not a Path of Building 2 XML export.", vm.ErrorMessage);
        Assert.Equal("Lv 88 Deadeye", vm.BuildLine);
        Assert.False(vm.IsSyncing);

        service.SyncHandler = _ => Task.FromResult(new Pob2SyncResult
        {
            Succeeded = true,
            Snapshot = SnapshotFromSummary(summary with { SyncedAtUtc = clock.UtcNow }),
        });

        await vm.SyncNowCommand.ExecuteAsync();

        Assert.Equal(["poe2"], service.SyncCalls);
        Assert.Equal("deadeye.xml \u00B7 just now", vm.SourceLine);
        Assert.False(vm.HasError);

        vm.TogglePasteCodeCommand.Execute(null);
        Assert.True(vm.IsPasteCodeOpen);
        vm.ShareCodeText = "   ";

        await vm.SubmitShareCodeCommand.ExecuteAsync();

        Assert.True(vm.HasError);
        Assert.Equal("Paste a PoB2 export code or pobb.in link to import.", vm.ErrorMessage);
        Assert.True(vm.IsPasteCodeOpen);

        vm.ShareCodeText = "export-code";
        service.ImportShareCodeHandler = (_, code) => Task.FromResult(new Pob2SyncResult
        {
            Succeeded = true,
            Snapshot = SnapshotFromSummary(DefaultSummary() with
            {
                SourceKind = "share_code",
                SourcePath = string.Empty,
                SourceLabel = "Shared code",
                SyncedAtUtc = clock.UtcNow,
            }),
        });

        await vm.SubmitShareCodeCommand.ExecuteAsync();

        Assert.Single(service.ShareImports);
        Assert.Equal(("poe2", "export-code"), service.ShareImports[0]);
        Assert.False(vm.IsPasteCodeOpen);
        Assert.Equal(string.Empty, vm.ShareCodeText);
        Assert.Equal("Shared code \u00B7 just now", vm.SourceLine);
        Assert.False(vm.HasError);
        Assert.False(vm.HasSourcePath);

        vm.RequestClearCommand.Execute(null);
        Assert.True(vm.IsConfirmingClear);
        vm.CancelClearCommand.Execute(null);
        Assert.False(vm.IsConfirmingClear);
        Assert.True(vm.HasSummary);

        vm.RequestClearCommand.Execute(null);
        service.ClearHandler = profile =>
        {
            service.Summaries.Remove(profile);
            return Task.CompletedTask;
        };

        await vm.ConfirmClearCommand.ExecuteAsync();

        Assert.Equal(["poe2"], service.ClearCalls);
        Assert.False(vm.IsConfirmingClear);
        Assert.True(vm.IsEmpty);
        Assert.Null(vm.Summary);
        Assert.False(vm.HasError);
    }

    [Fact]
    public void Pob2BuildViewModel_omits_zero_and_missing_stats_from_summary_lines()
    {
        var clock = new BatchHFakeClock { UtcNow = DefaultNow };
        var summary = new Pob2BuildSummary
        {
            ProfileKey = "poe2",
            SourceKind = "xml_file",
            SourcePath = string.Empty,
            SourceLabel = "Build",
            SyncedAtUtc = DefaultSynced,
            Level = 12,
            ClassName = "Witch",
            AscendClassName = string.Empty,
            Stats = new Pob2BuildStats
            {
                Life = 980,
                EnergyShield = null,
                Mana = 0,
                Spirit = 0,
                FireResist = 75,
                ColdResist = 75,
                LightningResist = 75,
                ChaosResist = 0,
                TotalDps = 850,
            },
            ActiveSkillCount = 1,
            EquippedItemCount = 0,
            AllocatedNodeCount = 0,
        };
        var service = new BatchHFakePob2Service();
        service.Summaries["poe2"] = summary;

        var vm = new Pob2BuildViewModel(service, "poe2", clock: clock);

        Assert.Equal("Build \u00B7 2h ago", vm.SourceLine);
        Assert.Equal("Lv 12 Witch", vm.BuildLine);
        Assert.Equal("Life 980", vm.PoolsLine);
        Assert.Equal("Fire 75% \u00B7 Cold 75% \u00B7 Lightning 75% \u00B7 DPS 850", vm.DefencesLine);
        Assert.Equal("1 skill", vm.CountsLine);
        Assert.DoesNotContain("ES", vm.PoolsLine);
        Assert.DoesNotContain("Mana", vm.PoolsLine);
        Assert.DoesNotContain("Spirit", vm.PoolsLine);
        Assert.DoesNotContain("Chaos", vm.DefencesLine);
        Assert.DoesNotContain("gear", vm.CountsLine);
        Assert.DoesNotContain("passive", vm.CountsLine);
    }

    [Fact]
    public void CharacterViewModel_keeps_pob2_card_parked_while_build_state_stays_available()
    {
        var clock = new BatchHFakeClock { UtcNow = DefaultNow };
        var service = new BatchHFakePob2Service();
        Pob2BuildSummary poe2Summary = DefaultSummary();
        Pob2BuildSummary generalSummary = DefaultSummary() with { ProfileKey = "general", SourceLabel = "general.xml" };
        service.Summaries["general"] = generalSummary;
        var pob2Vm = new Pob2BuildViewModel(service, "poe2", clock: clock);
        var dispatcher = new ImmediateUiDispatcher();
        using var toasts = new ToastService(dispatcher, timerFactory: (_, _) => new NoopDisposable());
        var events = new FakeEventSource
        {
            Snapshot = TestData.Snapshot(memory: TestData.Poe2Memory(), gearSlots: TestData.GearSlots()),
        };
        using var vm = new CharacterViewModel(
            dispatcher,
            toasts,
            new FakeOrchestrator(),
            new FakeMemoryService(),
            new FakeClipboard(),
            events,
            pob2Vm);

        Assert.False(vm.ShowPob2BuildCard);
        Assert.Same(pob2Vm, vm.Pob2Build);
        Assert.Null(pob2Vm.Summary);

        events.Emit(new UiPob2BuildEvent(poe2Summary));
        Assert.NotNull(pob2Vm.Summary);
        Assert.Equal("Lv 88 Deadeye", pob2Vm.BuildLine);
        Assert.False(vm.ShowPob2BuildCard);

        events.Emit(new UiPob2BuildEvent(null));
        Assert.Null(pob2Vm.Summary);
        Assert.True(pob2Vm.IsEmpty);
        Assert.False(vm.ShowPob2BuildCard);

        vm.Update(TestData.Snapshot(memory: TestData.Poe2Memory(), gearSlots: TestData.GearSlots()) with
        {
            Pob2Build = poe2Summary,
        });
        Assert.NotNull(pob2Vm.Summary);
        Assert.False(vm.ShowPob2BuildCard);

        events.Emit(new UiProfileChangedEvent("general", TestData.Profiles(), 0, 20));
        Assert.False(vm.IsPoe2);
        Assert.False(vm.ShowPob2BuildCard);
        Assert.Equal("general.xml", pob2Vm.Summary!.SourceLabel);

        service.Summaries["poe2"] = poe2Summary;
        events.Emit(new UiProfileChangedEvent("poe2", TestData.Profiles(), 0, 20));
        Assert.True(vm.IsPoe2);
        Assert.False(vm.ShowPob2BuildCard);
        Assert.NotNull(pob2Vm.Summary);
    }

    [Fact]
    public void SettingsView_renders_poe2_auto_stage_row_and_hides_parked_pob2_path_at_wide_and_compact()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
                vm.Update(SettingsHarness.CreateSnapshot());
                vm.OpenSection(SettingsSection.GamesAndProfiles);
                var view = new SettingsView { DataContext = vm };
                try
                {
                    var autoRow = Assert.IsType<SettingRowControl>(view.FindName("AutoStageRow"));
                    var pathRow = Assert.IsType<SettingRowControl>(view.FindName("ClientLogPathRow"));
                    Assert.Null(view.FindName("Pob2BuildPathRow"));
                    VisualFixture.RenderPng(view, 1280, 800);
                    var toggle = FindVisualChildren<CheckBox>(autoRow).Single();
                    var box = FindVisualChildren<TextBox>(pathRow).Single();
                    Assert.Equal("Auto-stage copied items", autoRow.Title);
                    Assert.Equal(
                        "Automatically stage valid Ctrl+C PoE2 items while a PoE2 profile is active. Ignores URLs, chat, and non-item text.",
                        autoRow.Description);
                    Assert.Equal("Client.txt path", pathRow.Title);
                    Assert.Equal(
                        "Leave empty to auto-detect. Paste a full path to override.",
                        pathRow.Description);
                    Assert.Equal(string.Empty, box.Text);

                    foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                    {
                        byte[] png = VisualFixture.RenderPng(view, width, height);
                        Assert.True(png.Length > 8);
                        Assert.True(toggle.IsEnabled);
                        Assert.Equal(Visibility.Visible, autoRow.Visibility);
                        Assert.True(autoRow.ActualHeight > 0);
                        Assert.True(pathRow.ActualHeight > 0);
                        TextBlock placeholder = FindVisualChildren<TextBlock>(pathRow)
                            .Single(block => block.Text == "Auto-detect Steam / Standalone Client.txt");
                        Assert.Equal(Visibility.Visible, placeholder.Visibility);
                        AssertNoHorizontalOverflow(view, width);
                        var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                        Assert.True(
                            scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                            $"Width {width}: extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");
                    }

                    vm.Poe2Enabled = false;
                    view.UpdateLayout();

                    Assert.False(toggle.IsEnabled);
                    Assert.False(vm.CanEditAutoStageCopiedItems);
                    VisualFixture.RenderPng(view, 560, 800);
                    AssertNoHorizontalOverflow(view, 560);
                }
                finally
                {
                    view.DataContext = null;
                }
            });
        });
    }

    [Fact]
    public void Pob2BuildCardControl_renders_empty_synced_paste_clear_and_error_states_at_both_widths()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                var clock = new BatchHFakeClock { UtcNow = DefaultNow };
                Pob2BuildSummary summary = DefaultSummary();
                var service = new BatchHFakePob2Service();
                var vm = new Pob2BuildViewModel(service, "poe2", clock: clock);
                var host = new Grid();
                var card = new Pob2BuildCardControl
                {
                    DataContext = vm,
                    VerticalAlignment = VerticalAlignment.Top,
                };
                host.Children.Add(card);
                try
                {
                    RenderBoth(host, _ =>
                    {
                        Assert.Contains("No local build synced yet. Works 100% offline.", CollectVisibleText(host));
                        Assert.Contains("Detect latest PoB2 build", ButtonTexts(host));
                        Assert.Contains("Import XML...", ButtonTexts(host));
                        Assert.Contains("Paste code", ButtonTexts(host));
                    });

                    vm.UpdateSummary(summary);
                    RenderBoth(host, _ =>
                    {
                        List<string> texts = CollectVisibleText(host);
                        Assert.Contains("Path of Building 2", texts);
                        Assert.Contains("deadeye.xml \u00B7 2h ago", texts);
                        Assert.Contains("Lv 88 Deadeye", texts);
                        Assert.Contains("Life 1,950 \u00B7 ES 2,100 \u00B7 Mana 980 \u00B7 Spirit 130", texts);
                        Assert.Contains("F/C/L/Ch 75/75/75/42% \u00B7 DPS 142.5k", texts);
                        Assert.Contains("6 skills \u00B7 11 gear \u00B7 96 passives", texts);
                        List<string> buttons = ButtonTexts(host);
                        Assert.Contains("Sync now", buttons);
                        Assert.Contains("Import XML...", buttons);
                        Assert.Contains("Paste code", buttons);
                        Assert.Contains("Clear", buttons);
                    });

                    vm.TogglePasteCodeCommand.Execute(null);
                    RenderBoth(host, _ =>
                    {
                        Assert.True(vm.IsPasteCodeOpen);
                        Assert.Contains("Paste a PoB2 share code or https://pobb.in/... link...", CollectVisibleText(host));
                        Assert.Contains("Import", ButtonTexts(host));
                        Assert.Contains("Cancel", ButtonTexts(host));
                        Assert.NotNull(card.FindName("PasteCodeTextBox") as TextBox);
                    });

                    vm.CancelPasteCodeCommand.Execute(null);
                    vm.RequestClearCommand.Execute(null);
                    RenderBoth(host, _ =>
                    {
                        Assert.True(vm.IsConfirmingClear);
                        Assert.Contains("Clear this build snapshot?", CollectVisibleText(host));
                        Assert.Contains("Confirm clear", ButtonTexts(host));
                        Assert.Contains("Cancel", ButtonTexts(host));
                    });

                    vm.CancelClearCommand.Execute(null);
                    vm.TogglePasteCodeCommand.Execute(null);
                    vm.ShareCodeText = "invalid";
                    service.ImportShareCodeHandler = (_, _) => Task.FromResult(new Pob2SyncResult
                    {
                        Succeeded = false,
                        ErrorMessage = "PoB2 share code is not valid Base64.",
                    });
                    vm.SubmitShareCodeCommand.ExecuteAsync().GetAwaiter().GetResult();
                    RenderBoth(host, _ =>
                    {
                        List<string> texts = CollectVisibleText(host);
                        Assert.Contains("PoB2 share code is not valid Base64.", texts);
                        Assert.Contains("Lv 88 Deadeye", texts);
                        Assert.Contains("Life 1,950 \u00B7 ES 2,100 \u00B7 Mana 980 \u00B7 Spirit 130", texts);
                    });
                }
                finally
                {
                    card.DataContext = null;
                }
            });
        });
    }

    [Fact]
    public void Pob2BuildCardControl_stacks_actions_below_title_and_source_at_compact_widths()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                var clock = new BatchHFakeClock { UtcNow = DefaultNow };
                var vm = new Pob2BuildViewModel(new BatchHFakePob2Service(), "poe2", clock: clock);
                vm.UpdateSummary(DefaultSummary());
                var host = new Grid();
                var card = new Pob2BuildCardControl
                {
                    DataContext = vm,
                    VerticalAlignment = VerticalAlignment.Top,
                };
                host.Children.Add(card);
                try
                {
                    byte[] widePng = VisualFixture.RenderPng(host, 1280, 800);
                    Assert.True(widePng.Length > 8);
                    AssertNoHorizontalOverflow(host, 1280);
                    var wideActions = Assert.IsType<WrapPanel>(card.FindName("SyncedActionsPanel"));
                    Assert.Equal(0, Grid.GetRow(wideActions));
                    Assert.Equal(1, Grid.GetColumn(wideActions));
                    Assert.Equal(1, Grid.GetColumnSpan(wideActions));

                    foreach ((int width, int height) in new[] { (503, 800), (560, 800) })
                    {
                        byte[] png = VisualFixture.RenderPng(host, width, height);
                        Assert.True(png.Length > 8);
                        AssertNoHorizontalOverflow(host, width);

                        var titleBlock = Assert.IsType<StackPanel>(card.FindName("SyncedTitleBlock"));
                        var actions = Assert.IsType<WrapPanel>(card.FindName("SyncedActionsPanel"));
                        Assert.Equal(1, Grid.GetRow(actions));
                        Assert.Equal(0, Grid.GetColumn(actions));
                        Assert.Equal(2, Grid.GetColumnSpan(actions));
                        Assert.Equal(2, Grid.GetColumnSpan(titleBlock));
                        Assert.True(actions.ActualWidth <= card.ActualWidth + 0.5);

                        TextBlock title = FindVisualChildren<TextBlock>(titleBlock)
                            .Single(block => block.Text == "Path of Building 2");
                        TextBlock source = FindVisualChildren<TextBlock>(titleBlock)
                            .Single(block => block.Text == "deadeye.xml \u00B7 2h ago");
                        Assert.True(
                            title.ActualHeight <= title.FontSize * 1.8,
                            $"Width {width}: title wrapped to multiple lines (height {title.ActualHeight:0.#}).");
                        Assert.True(
                            source.ActualHeight <= source.FontSize * 1.8,
                            $"Width {width}: source line wrapped to multiple lines (height {source.ActualHeight:0.#}).");

                        double titleBottom = titleBlock
                            .TranslatePoint(new Point(0, titleBlock.ActualHeight), card)
                            .Y;
                        double actionsTop = actions.TranslatePoint(new Point(0, 0), card).Y;
                        Assert.True(
                            actionsTop >= titleBottom + 4,
                            $"Width {width}: actions row ({actionsTop:0.#}) did not stack below title block ({titleBottom:0.#}).");

                        List<string> buttons = ButtonTexts(card);
                        Assert.Contains("Sync now", buttons);
                        Assert.Contains("Import XML...", buttons);
                        Assert.Contains("Paste code", buttons);
                        Assert.Contains("Clear", buttons);
                    }
                }
                finally
                {
                    card.DataContext = null;
                }
            });
        });
    }

    [Fact]
    public void Pob2BuildCardControl_escape_inside_paste_box_cancels_paste_drawer()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                var vm = new Pob2BuildViewModel(new BatchHFakePob2Service(), "poe2");
                var card = new Pob2BuildCardControl { DataContext = vm };
                var window = new Window
                {
                    Width = 560,
                    Height = 800,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Left = -32000,
                    Top = -32000,
                    Content = card,
                };
                window.Show();
                try
                {
                    vm.TogglePasteCodeCommand.Execute(null);
                    Assert.True(vm.IsPasteCodeOpen);
                    window.UpdateLayout();
                    var textBox = Assert.IsType<TextBox>(card.FindName("PasteCodeTextBox"));
                    PresentationSource source = PresentationSource.FromVisual(window)
                        ?? throw new InvalidOperationException("Window presentation source unavailable.");
                    var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Escape)
                    {
                        RoutedEvent = Keyboard.PreviewKeyDownEvent,
                    };

                    textBox.RaiseEvent(args);

                    Assert.True(args.Handled);
                    Assert.False(vm.IsPasteCodeOpen);
                    Assert.Equal(string.Empty, vm.ShareCodeText);
                }
                finally
                {
                    window.Close();
                    card.DataContext = null;
                }
            });
        });
    }

    [Fact]
    public void CharacterView_hides_pob2_card_for_poe2_with_zero_height_at_wide_and_compact()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                var clock = new BatchHFakeClock { UtcNow = DefaultNow };
                var service = new BatchHFakePob2Service();
                service.Summaries["poe2"] = DefaultSummary();
                var pob2Vm = new Pob2BuildViewModel(service, "poe2", clock: clock);
                var dispatcher = new ImmediateUiDispatcher();
                var events = new FakeEventSource
                {
                    Snapshot = TestData.Snapshot(memory: TestData.Poe2Memory(), gearSlots: TestData.GearSlots()),
                };
                var toasts = new ToastService(dispatcher, timerFactory: (_, _) => new NoopDisposable());
                using var vm = new CharacterViewModel(
                    dispatcher,
                    toasts,
                    new FakeOrchestrator(),
                    new FakeMemoryService(),
                    new FakeClipboard(),
                    events,
                    pob2Vm);
                var view = new CharacterView { DataContext = vm };
                try
                {
                    foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                    {
                        byte[] png = VisualFixture.RenderPng(view, width, height);
                        Assert.True(png.Length > 8);
                        Assert.True(vm.IsPoe2);
                        Assert.False(vm.ShowPob2BuildCard);
                        var card = Assert.IsType<Pob2BuildCardControl>(view.FindName("Pob2BuildCard"));
                        Assert.Same(pob2Vm, card.DataContext);
                        Assert.False(IsEffectivelyVisible(card));
                        FrameworkElement? host = view.FindName("Pob2BuildHost") as FrameworkElement;
                        Assert.NotNull(host);
                        Assert.Equal(Visibility.Collapsed, host!.Visibility);
                        Assert.Equal(0, host.ActualHeight);
                        List<string> texts = CollectVisibleText(view);
                        Assert.DoesNotContain("Path of Building 2", texts);
                        Assert.DoesNotContain("Lv 88 Deadeye", texts);
                        AssertNoHorizontalOverflow(view, width);
                    }

                    vm.Update(TestData.Snapshot(
                        memory: TestData.GenericMemory(),
                        activeProfile: "general",
                        gearSlots: []));
                    foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                    {
                        VisualFixture.RenderPng(view, width, height);
                        Assert.False(vm.IsPoe2);
                        Assert.False(vm.ShowPob2BuildCard);
                        var card = Assert.IsType<Pob2BuildCardControl>(view.FindName("Pob2BuildCard"));
                        Assert.False(IsEffectivelyVisible(card));
                        List<string> texts = CollectVisibleText(view);
                        Assert.DoesNotContain("Path of Building 2", texts);
                        Assert.DoesNotContain("Lv 88 Deadeye", texts);
                        AssertNoHorizontalOverflow(view, width);
                    }
                }
                finally
                {
                    view.DataContext = null;
                    toasts.Dispose();
                }
            });
        });
    }

    private static void RenderBoth(FrameworkElement host, Action<int> assert)
    {
        foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
        {
            byte[] png = VisualFixture.RenderPng(host, width, height);
            Assert.True(png.Length > 8);
            AssertNoHorizontalOverflow(host, width);
            assert(width);
        }
    }

    private static void ApplyPoe2Patch(ConfigView view, ConfigPatch patch)
    {
        if (patch.Poe2 is null)
        {
            return;
        }

        Poe2ConfigPatch poe2 = patch.Poe2;
        if (poe2.Enabled is bool enabled)
        {
            view.Poe2.Enabled = enabled;
        }

        if (poe2.ClientLogPath is not null)
        {
            view.Poe2.ClientLogPath = poe2.ClientLogPath;
        }

        if (poe2.AutoStageCopiedItems is bool autoStage)
        {
            view.Poe2.AutoStageCopiedItems = autoStage;
        }

        if (poe2.Pob2BuildPath is not null)
        {
            view.Poe2.Pob2BuildPath = poe2.Pob2BuildPath;
        }
    }

    private static Pob2BuildSummary DefaultSummary() => new()
    {
        ProfileKey = "poe2",
        SourceKind = "xml_file",
        SourcePath = @"C:\Builds\deadeye.xml",
        SourceLabel = "deadeye.xml",
        SyncedAtUtc = DefaultSynced,
        Level = 88,
        ClassName = "Ranger",
        AscendClassName = "Deadeye",
        Stats = new Pob2BuildStats
        {
            Life = 1950,
            EnergyShield = 2100,
            Mana = 980,
            Spirit = 130,
            Armour = 1400,
            Evasion = 12800,
            FireResist = 75,
            ColdResist = 75,
            LightningResist = 75,
            ChaosResist = 42,
            CombinedDps = 142500,
            TotalDps = 142500,
            Str = 64,
            Dex = 212,
            Int = 118,
        },
        ActiveSkillCount = 6,
        EquippedItemCount = 11,
        AllocatedNodeCount = 96,
        TreeVersion = "0_2",
        ActiveSpecTitle = "Endgame",
    };

    private static Pob2BuildSnapshot SnapshotFromSummary(
        Pob2BuildSummary summary,
        int skillCount = 6,
        int gearCount = 11,
        int passiveCount = 96)
    {
        return new Pob2BuildSnapshot
        {
            ProfileKey = summary.ProfileKey,
            SourceKind = summary.SourceKind,
            SourcePath = summary.SourcePath,
            SourceLabel = summary.SourceLabel,
            SyncedAtUtc = summary.SyncedAtUtc,
            Build = new Pob2BuildInfo
            {
                Level = summary.Level,
                ClassName = summary.ClassName,
                AscendClassName = summary.AscendClassName,
                Stats = summary.Stats,
            },
            Skills = new Pob2SkillsSection
            {
                Groups =
                [
                    .. Enumerable.Range(0, skillCount).Select(index => new Pob2SkillGroup
                    {
                        Index = index + 1,
                        Enabled = true,
                        ActiveGems = [new Pob2GemInfo { Name = $"Skill {index + 1}", Enabled = true }],
                    }),
                ],
            },
            Items = new Pob2ItemsSection
            {
                Equipped =
                [
                    .. Enumerable.Range(0, gearCount).Select(index => new Pob2EquippedItem
                    {
                        Slot = $"Slot {index + 1}",
                        ItemId = index + 1,
                    }),
                ],
            },
            Tree = new Pob2TreeSection
            {
                AllocatedNodeCount = passiveCount,
                AllocatedNodeIds = [.. Enumerable.Range(0, passiveCount)],
                TreeVersion = summary.TreeVersion,
                ActiveSpecTitle = summary.ActiveSpecTitle,
            },
        };
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(2);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), "Timed out waiting for expected ViewModel state.");
    }

    private static void AssertNoHorizontalOverflow(FrameworkElement root, double width)
    {
        foreach (FrameworkElement element in FindVisualChildren<FrameworkElement>(root))
        {
            if (!IsEffectivelyVisible(element) || element.ActualWidth <= 0 || element.ActualHeight <= 0)
            {
                continue;
            }

            Rect bounds;
            try
            {
                bounds = element.TransformToAncestor(root)
                    .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            string detail = element is TextBlock textBlock ? $" text='{textBlock.Text}'" : string.Empty;
            Assert.True(
                bounds.Right <= width + 1.0,
                $"{element.GetType().Name}{detail} overflowed at width {width}: left {bounds.Left:0.#}, right {bounds.Right:0.#}.");
        }

        foreach (ScrollViewer scrollViewer in FindVisualChildren<ScrollViewer>(root))
        {
            if (IsEffectivelyVisible(scrollViewer))
            {
                Assert.NotEqual(Visibility.Visible, scrollViewer.ComputedHorizontalScrollBarVisibility);
            }
        }
    }

    private static bool IsEffectivelyVisible(DependencyObject element)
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

    private static List<string> CollectVisibleText(DependencyObject root)
    {
        var texts = new List<string>();
        foreach (DependencyObject child in FindVisualChildren<DependencyObject>(root))
        {
            if (child is TextBlock textBlock && !string.IsNullOrEmpty(textBlock.Text) && IsEffectivelyVisible(textBlock))
            {
                texts.Add(textBlock.Text);
            }
            else if (child is TextBox textBox && !string.IsNullOrEmpty(textBox.Text) && IsEffectivelyVisible(textBox))
            {
                texts.Add(textBox.Text);
            }
        }

        return texts;
    }

    private static List<string> ButtonTexts(DependencyObject root)
    {
        var texts = new List<string>();
        foreach (Button button in FindVisualChildren<Button>(root))
        {
            if (IsEffectivelyVisible(button) && button.Content is string text)
            {
                texts.Add(text);
            }
        }

        return texts;
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root)
        where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T typed)
            {
                yield return typed;
            }

            foreach (T nested in FindVisualChildren<T>(child))
            {
                yield return nested;
            }
        }
    }

    private sealed class BatchHFakeClock : IClock
    {
        public double MonotonicSeconds => 0;

        public double UnixSeconds => UtcNow.ToUnixTimeMilliseconds() / 1000.0;

        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
    }

    private sealed class BatchHFakePob2Service : IPob2BuildService
    {
        public Dictionary<string, Pob2BuildSummary> Summaries { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<(string Profile, string Path)> XmlImports { get; } = [];

        public List<(string Profile, string Code)> ShareImports { get; } = [];

        public List<string> SyncCalls { get; } = [];

        public List<string> ClearCalls { get; } = [];

        public Func<string, string, Task<Pob2SyncResult>>? ImportXmlHandler { get; set; }

        public Func<string, string, Task<Pob2SyncResult>>? ImportShareCodeHandler { get; set; }

        public Func<string, Task<Pob2SyncResult>>? SyncHandler { get; set; }

        public Func<string, Task>? ClearHandler { get; set; }

        public event Action<string, Pob2BuildSnapshot?>? SnapshotChanged;

        public Pob2BuildSnapshot? GetSnapshot(string profileKey) => null;

        public Pob2BuildSummary? GetSummary(string profileKey)
        {
            return Summaries.TryGetValue(profileKey, out Pob2BuildSummary? summary) ? summary : null;
        }

        public Task<Pob2SyncResult> ImportXmlFileAsync(string profileKey, string filePath, CancellationToken ct = default)
        {
            XmlImports.Add((profileKey, filePath));
            if (ImportXmlHandler is not null)
            {
                return ImportXmlHandler(profileKey, filePath);
            }

            return Task.FromResult(new Pob2SyncResult
            {
                Succeeded = false,
                ErrorMessage = "Import XML is not configured.",
            });
        }

        public Task<Pob2SyncResult> ImportShareCodeAsync(string profileKey, string shareCode, CancellationToken ct = default)
        {
            ShareImports.Add((profileKey, shareCode));
            if (ImportShareCodeHandler is not null)
            {
                return ImportShareCodeHandler(profileKey, shareCode);
            }

            return Task.FromResult(new Pob2SyncResult
            {
                Succeeded = false,
                ErrorMessage = "Share code import is not configured.",
            });
        }

        public Task<Pob2SyncResult> SyncFromConfiguredPathAsync(string profileKey, CancellationToken ct = default)
        {
            SyncCalls.Add(profileKey);
            if (SyncHandler is not null)
            {
                return SyncHandler(profileKey);
            }

            return Task.FromResult(new Pob2SyncResult
            {
                Succeeded = false,
                ErrorMessage = "Sync is not configured.",
            });
        }

        public Task ClearAsync(string profileKey, CancellationToken ct = default)
        {
            ClearCalls.Add(profileKey);
            if (ClearHandler is not null)
            {
                return ClearHandler(profileKey);
            }

            Summaries.Remove(profileKey);
            RaiseSnapshotChanged(profileKey, null);
            return Task.CompletedTask;
        }

        public string RenderPromptBlock(string profileKey, DateTimeOffset? nowUtc = null) => string.Empty;

        public void WatchConfiguredPath(string profileKey, string? filePath)
        {
        }

        public void RaiseSnapshotChanged(string profileKey, Pob2BuildSnapshot? snapshot)
        {
            SnapshotChanged?.Invoke(profileKey, snapshot);
        }

        public void Dispose()
        {
        }
    }
}
